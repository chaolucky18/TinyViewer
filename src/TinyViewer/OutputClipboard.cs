using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyViewer;

internal static class OutputClipboard
{
    internal static string Text(ShortcutAction action, ImageOutputSnapshot source)
    {
        string path = source.FilePath, name = Path.GetFileName(path);
        switch (action)
        {
            case ShortcutAction.CopyName: return name;
            case ShortcutAction.CopyPath: return path;
            case ShortcutAction.CopyDirectory: return Path.GetDirectoryName(path);
            case ShortcutAction.CopyDimensions: return $"{source.DisplayWidth} × {source.DisplayHeight}";
            case ShortcutAction.CopyMarkdown:
                string alt = name.Replace("[", "\\[").Replace("]", "\\]").Replace("*", "\\*").Replace("_", "\\_");
                string url = new Uri(path).AbsoluteUri.Replace("(", "%28").Replace(")", "%29");
                return $"![{alt}]({url})";
            case ShortcutAction.CopyBase64:
                OutputEncoder.Verify(source);
                using (var stream = File.OpenRead(ImageFiles.Access(path)))
                {
                    if (stream.Length > 5 * 1024 * 1024) throw new IOException("文件超过 5 MiB，无法复制 Base64。");
                    var bytes = new BinaryReader(stream).ReadBytes((int)stream.Length);
                    OutputEncoder.Verify(source);
                    return Convert.ToBase64String(bytes);
                }
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    internal static Dictionary<uint, byte[]> Pixels(BitmapSource image)
    {
        byte[] Encode(BitmapEncoder encoder, BitmapSource pixels, int offset)
        {
            using var stream = new MemoryStream();
            encoder.Frames.Add(BitmapFrame.Create(pixels, null, null, null));
            encoder.Save(stream);
            if (offset == 0) return stream.ToArray();
            var result = new byte[stream.Length - offset];
            Buffer.BlockCopy(stream.GetBuffer(), offset, result, 0, result.Length);
            return result;
        }
        // CF_DIB starts at BITMAPINFOHEADER, without the 14-byte BMP file header.
        var opaque = OutputEncoder.Flatten(image, Colors.White, default);
        return new Dictionary<uint, byte[]>
        {
            [RegisterClipboardFormat("PNG")] = Encode(new PngBitmapEncoder(), image, 0),
            [8] = Encode(new BmpBitmapEncoder(), opaque, 14)
        };
    }

    internal static Dictionary<uint, byte[]> FileDrop(string path)
    {
        // DROPFILES followed by a double-null terminated Unicode list (CF_HDROP).
        byte[] drop = Encoding.Unicode.GetBytes(new string('\0', 10) + path + "\0\0");
        drop[0] = 20;
        drop[16] = 1;
        return new Dictionary<uint, byte[]> { [15] = drop };
    }

    internal static async Task WriteAsync(IntPtr owner, Dictionary<uint, byte[]> formats)
    {
        // Allocate and copy off the UI thread before taking the clipboard lock.
        var handles = new Dictionary<uint, IntPtr>();
        try
        {
            await Task.Run(() =>
            {
                foreach (var pair in formats)
                {
                    if (pair.Key == 0) throw new IOException("无法注册剪贴板格式。");
                    IntPtr memory = GlobalAlloc(2, (UIntPtr)(uint)pair.Value.Length);
                    handles.Add(pair.Key, memory);
                    IntPtr data = GlobalLock(memory);
                    if (data == IntPtr.Zero) throw new IOException("剪贴板内存不足。");
                    try { Marshal.Copy(pair.Value, 0, data, pair.Value.Length); }
                    finally { GlobalUnlock(memory); }
                }
            }).ConfigureAwait(false);

            for (int attempt = 0; !OpenClipboard(owner); attempt++)
            {
                if (attempt >= 5) throw new IOException("剪贴板被占用，重试后仍无法复制。");
                await Task.Delay(80).ConfigureAwait(false);
            }
            try
            {
                if (!EmptyClipboard()) throw new IOException("无法清空剪贴板。");
                foreach (uint format in formats.Keys)
                {
                    if (SetClipboardData(format, handles[format]) == IntPtr.Zero)
                        throw new IOException("写入剪贴板失败。");
                    handles.Remove(format); // Windows now owns this handle.
                }
            }
            finally { CloseClipboard(); }
        }
        finally
        {
            foreach (IntPtr memory in handles.Values)
                if (memory != IntPtr.Zero) GlobalFree(memory);
        }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
}
