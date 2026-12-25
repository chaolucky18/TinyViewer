using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using System.Text.RegularExpressions;
using System.Threading;

namespace TinyViewer;

internal static class OrganizeFiles
{
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static bool IsFolder(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) &&
        Path.GetPathRoot(path).Length >= 3 && Directory.Exists(ImageFiles.Access(path));

    internal static bool Gone(string path)
    {
        try
        {
            string root = Path.GetPathRoot(path);
            if (root.Length != 3 || !new DriveInfo(root).IsReady) return false;
            File.GetAttributes(ImageFiles.Access(path));
        }
        catch (FileNotFoundException)
        {
            // Require positive access to the parent. Missing mounts and inaccessible trees stay listed.
            try
            {
                return !Directory.EnumerateFileSystemEntries(ImageFiles.Access(Path.GetDirectoryName(path)))
                    .Any(p => Paths.Equals(Path.GetFileName(p), Path.GetFileName(path)));
            }
            catch (Exception) { return false; }
        }
        catch (Exception) { }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, High, Low, Links, IdHigh, IdLow;
    }
    [DllImport("kernel32", SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);
    [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError=true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref int data, int size);
    [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool MoveFileEx(string source, string target, int flags);

    internal static string Stamp(string path, bool delete = false, string expected = null)
    {
        using var h = CreateFile(ImageFiles.Access(path), delete ? 0x10080u : 128u, delete ? 1u : 7u,
            IntPtr.Zero, 3, 0x200000, IntPtr.Zero);
        if (h.IsInvalid || !GetFileInformationByHandle(h, out var i))
            throw new IOException(path + "\n" + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        if ((i.Attributes & 0x410) != 0 || (i.IdHigh | i.IdLow) == 0)
            throw new IOException("无法确认普通文件身份：" + path);
        // NTFS may restore an older creation time when a recently vacated name is reused.
        // Compare volume, file index, length, last-write time and attributes across renames.
        string stamp = $"{i.Volume}/{i.IdHigh}/{i.IdLow}/{i.High}/{i.Low}/{i.Written.dwHighDateTime}/{i.Written.dwLowDateTime}/{i.Attributes}";
        if ((delete || expected != null) && stamp != expected) throw new IOException("文件已修改或被替换：" + path);
        int yes = 1;
        if (delete && !SetFileInformationByHandle(h, 4, ref yes, 4))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return stamp;
    }

    internal sealed class Transfer
    {
        internal string Source, Target, Identity;
        internal byte[] ContentHash;
        internal bool Move;
        internal void Undo()
        {
            Stamp(Target, expected: Identity);
            if (!Move)
            {
                using var check = File.Open(ImageFiles.Access(Target), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var hash = SHA256.Create();
                if (!hash.ComputeHash(check).SequenceEqual(ContentHash)) throw new IOException("副本内容已改变：" + Target);
                Stamp(Target, true, Identity);
            }
            else
            {
                if (Occupied(Source)) throw new IOException("原路径已占用：" + Source);
                Send(Target, Source, true, Identity);
            }
        }
    }
    internal static bool Occupied(string path) => File.Exists(ImageFiles.Access(path)) || Directory.Exists(ImageFiles.Access(path));

    internal static Transfer Send(string source, string target, bool move, string expected = null)
    {
        string id = Stamp(source, expected: expected);
        if (Occupied(target)) throw new IOException("目标已存在：" + target);
        var result = new Transfer { Source = source, Target = target, Move = move, Identity = id };
        if (move && Paths.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target)))
        {
            // Never let Win32 implicitly copy/delete across volumes.
            if (MoveFileEx(ImageFiles.Access(source), ImageFiles.Access(target), 0)) return result;
            int error = Marshal.GetLastWin32Error();
            if (error != 17) throw new IOException(target + "\n" + new Win32Exception(error).Message);
        }
        using (var input = File.Open(ImageFiles.Access(source), FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var hash = SHA256.Create())
        {
            SafeFileWriter.WriteAtomic(target, stream => input.CopyTo(stream), temp =>
            {
                using var check = File.OpenRead(ImageFiles.Access(temp));
                input.Position = 0;
                result.Identity = Stamp(temp);
                result.ContentHash = hash.ComputeHash(input);
                return input.Length == check.Length && result.ContentHash.SequenceEqual(hash.ComputeHash(check));
            }, new[] { source });
        }
        if (move)
        {
            try
            {
                using var guard = File.OpenRead(ImageFiles.Access(target));
                Stamp(target, expected: result.Identity);
                Stamp(source, true, id);
            }
            catch (Exception e)
            {
                throw new IOException($"目标已复制：{target}\n源文件移除失败：{source}（请核对两处）\n{e.Message}");
            }
        }
        return result;
    }

    internal sealed class Row
    {
        internal string Source, Target, Current, Temp, Identity, Error, ProposedName;
        internal bool Skip => Source == Target;
        public override string ToString() => $"{Path.GetFileName(Source)}   →   {ProposedName ?? Path.GetFileName(Target)}    {Error ?? (Skip ? "跳过" : "")}";
    }

    internal static Row Preview(string source, string template, int dateMode, long seq, int digits)
    {
        var row = new Row { Source = source, Current = source };
        try
        {
            row.Identity = Stamp(source);
            DateTime date = dateMode == 2 ? File.GetCreationTime(ImageFiles.Access(source)) : File.GetLastWriteTime(ImageFiles.Access(source));
            if (dateMode == 0 && template.Contains("{date}") &&
                DateTime.TryParse(ImageDetails.Read(source, default).Camera["拍摄时间"], out var taken)) date = taken;
            int w = 0, h = 0;
            if (template.Contains("{width}") || template.Contains("{height}"))
            {
                using var img = StaticImage.Decode(source, 128, 128, CancellationToken.None, allowAnimation: true);
                if (img == null) throw new InvalidDataException("无法读取图片尺寸。");
                w = img.Width; h = img.Height;
            }
            string name = Regex.Replace(template, @"\{(date|name|seq|width|height)\}", m => m.Value switch {
                "{name}" => Path.GetFileNameWithoutExtension(source), "{date}" => date.ToString("yyyyMMdd"),
                "{width}" => w.ToString(), "{height}" => h.ToString(), _ => seq.ToString("D" + digits) });
            string file = name + Path.GetExtension(source);
            row.ProposedName = file;
            if (string.IsNullOrWhiteSpace(name)) row.Error = "空名称";
            else if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(" ") || name.EndsWith(".")) row.Error = "非法字符或结尾";
            else if (Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", RegexOptions.IgnoreCase)) row.Error = "系统保留名";
            else
            {
                row.Target = Path.Combine(Path.GetDirectoryName(source), file);
                if (file.Length > 255 || row.Target.Length >= 32760) row.Error = "路径过长";
            }
        }
        catch (Exception e) { row.Error = e.Message; }
        return row;
    }

    internal static bool Validate(List<Row> rows)
    {
        var inputs = new HashSet<string>(rows.Select(r => r.Source), Paths);
        foreach (var group in rows.Where(r => r.Target != null).GroupBy(r => r.Target, Paths))
        {
            bool duplicate = group.Count() > 1;
            foreach (var row in group)
                if (duplicate) row.Error = "批内重复";
                else if (!inputs.Contains(row.Target) && Occupied(row.Target)) row.Error = "目标已存在";
        }
        return rows.Count > 0 && rows.All(r => r.Error == null);
    }

    internal static string Rename(List<Row> rows)
    {
        if (!Validate(rows)) throw new IOException("预览已失效，请重新检查。\n" + string.Join("\n", rows));
        var changed = rows.Where(r => !r.Skip).ToList();
        Row active = null;
        void Step(Row r, string dest)
        {
            active = r;
            Stamp(r.Current, expected:r.Identity);
            if ((File.GetAttributes(ImageFiles.Access(r.Current)) & FileAttributes.ReadOnly) != 0)
                throw new IOException("只读文件：" + r.Current);
            File.Move(ImageFiles.Access(r.Current), ImageFiles.Access(dest));
            r.Current = dest;
        }
        try
        {
            foreach (var r in changed)
            {
                r.Temp = Path.Combine(Path.GetDirectoryName(r.Source), Guid.NewGuid().ToString("N") + ".tmp");
                Step(r, r.Temp);
            }
            foreach (var r in changed) Step(r, r.Target);
            return null;
        }
        catch (Exception e)
        {
            active.Error = e.Message;
            // Evacuate committed names before restoring cycles.
            void Recover(Row r, string dest)
            {
                try { Step(r, dest); } catch (Exception ex) { r.Error += " 恢复失败：" + ex.Message; }
            }
            foreach (var r in changed.Where(r => r.Current == r.Target)) Recover(r, r.Temp);
            foreach (var r in changed.Where(r => r.Current == r.Temp)) Recover(r, r.Source);
            string Status(Row r) => r.Error ?? (r.Skip ? "跳过" : r.Temp == null ? "未处理" :
                r.Current == r.Source ? "已恢复" : "请核对");
            return $"未完成批量重命名，以下为原路径 → 当前路径（共 {rows.Count} 项）\n" +
                string.Join("\n", rows.Select(r => $"{r.Source} → {r.Current}  {Status(r)}"));
        }
    }
}
