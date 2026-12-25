using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace TinyViewer
{
    internal sealed class TargetFileExistsException : IOException
    {
        internal string TargetPath { get; }

        internal TargetFileExistsException(string targetPath, string message = null)
            : base(message ?? $"目标文件已存在：{Path.GetFileName(targetPath)}")
        {
            TargetPath = targetPath;
        }
    }

    /// <summary>
    /// 安全原子写入与保护原图公共工具（§2.3 第 5 条）：
    /// 1) 禁止覆盖源文件或输入文件；
    /// 2) 先在目标目录写入唯一临时文件 -> 刷盘并关闭 -> 校验 -> 原子提交；
    /// 3) 中断、取消或失败仅清理本次创建的临时文件，绝不破坏已有目标或源文件。
    /// </summary>
    internal static class SafeFileWriter
    {
        private const uint MoveFileReplaceExisting = 0x1;
        private const uint MoveFileWriteThrough = 0x8;
        private const int ErrorFileExists = 80;
        private const int ErrorAlreadyExists = 183;

        internal static bool PathsReferToSameFile(string pathA, string pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB))
            {
                return false;
            }

            string normA = NormalizeComparablePath(pathA);
            string normB = NormalizeComparablePath(pathB);
            if (string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Detect hardlinks, 8.3 short paths, subst drives or symlinks pointing to the same file.
            if (FileIdentitySnapshot.TryCapture(pathA, out FileIdentitySnapshot idA) &&
                FileIdentitySnapshot.TryCapture(pathB, out FileIdentitySnapshot idB) &&
                idA.HasFileIndex && idB.HasFileIndex &&
                idA.VolumeSerialNumber == idB.VolumeSerialNumber &&
                idA.FileIndexHigh == idB.FileIndexHigh &&
                idA.FileIndexLow == idB.FileIndexLow)
            {
                return true;
            }

            return false;
        }

        internal static string GenerateUniquePath(string desiredPath, int maxAttempts = 10000)
        {
            if (string.IsNullOrWhiteSpace(desiredPath))
            {
                throw new ArgumentException("目标路径不能为空。", nameof(desiredPath));
            }

            string display = ImageFiles.Display(desiredPath);
            if (!File.Exists(ImageFiles.Access(display)))
            {
                return display;
            }

            string dir = Path.GetDirectoryName(display) ?? "";
            string name = Path.GetFileNameWithoutExtension(display);
            string ext = Path.GetExtension(display);

            for (int i = 1; i <= maxAttempts; i++)
            {
                string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
                if (!File.Exists(ImageFiles.Access(candidate)))
                {
                    return candidate;
                }
            }

            throw new IOException("无法在目标目录生成不重名的输出路径。");
        }

        internal static void WriteAtomic(
            string targetPath,
            Action<Stream> writeAction,
            Func<string, bool> validator = null,
            IEnumerable<string> protectedSourcePaths = null,
            bool allowOverwriteExisting = false,
            bool createDirectory = false,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                throw new ArgumentException("目标路径不能为空。", nameof(targetPath));
            }
            if (writeAction == null)
            {
                throw new ArgumentNullException(nameof(writeAction));
            }

            cancellationToken.ThrowIfCancellationRequested();

            string normalizedTarget = ImageFiles.Display(targetPath);
            string dir = Path.GetDirectoryName(normalizedTarget);
            string fileName = Path.GetFileName(normalizedTarget);
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(fileName))
            {
                throw new ArgumentException("目标文件路径无效。", nameof(targetPath));
            }

            if (protectedSourcePaths != null)
            {
                foreach (string sourcePath in protectedSourcePaths)
                {
                    if (!string.IsNullOrWhiteSpace(sourcePath) && PathsReferToSameFile(normalizedTarget, sourcePath))
                    {
                        throw new InvalidOperationException("目标路径不能与源文件或输入文件相同。");
                    }
                }
            }

            string accessDir = ImageFiles.Access(dir);
            if (!Directory.Exists(accessDir))
            {
                if (createDirectory)
                {
                    Directory.CreateDirectory(accessDir);
                }
                else
                {
                    throw new DirectoryNotFoundException($"目标目录不存在：{dir}");
                }
            }

            string accessTarget = ImageFiles.Access(normalizedTarget);
            if (!allowOverwriteExisting && File.Exists(accessTarget))
            {
                throw new TargetFileExistsException(normalizedTarget);
            }

            string tempPath = Path.Combine(dir, $".{SanitizeTempPrefix(fileName)}.{Guid.NewGuid():N}.tvtmp");
            string accessTemp = ImageFiles.Access(tempPath);
            bool committed = false;

            try
            {
                using (var fs = new FileStream(accessTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    writeAction(fs);
                    cancellationToken.ThrowIfCancellationRequested();
                    fs.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (validator != null && !validator(tempPath))
                {
                    throw new IOException("写入的输出文件未通过完整性校验。");
                }

                cancellationToken.ThrowIfCancellationRequested();

                uint flags = MoveFileWriteThrough | (allowOverwriteExisting ? MoveFileReplaceExisting : 0u);
                if (!MoveFileEx(accessTemp, accessTarget, flags))
                {
                    int win32Error = Marshal.GetLastWin32Error();
                    if (!allowOverwriteExisting && win32Error is ErrorAlreadyExists or ErrorFileExists)
                    {
                        throw new TargetFileExistsException(normalizedTarget);
                    }
                    throw new IOException($"无法提交输出文件：{new Win32Exception(win32Error).Message}",
                        Marshal.GetHRForLastWin32Error());
                }

                committed = true;
            }
            finally
            {
                if (!committed)
                {
                    try
                    {
                        if (File.Exists(accessTemp))
                        {
                            File.Delete(accessTemp);
                        }
                    }
                    catch (Exception)
                    {
                        // Best-effort cleanup of only this operation's temporary file.
                    }
                }
            }
        }

        private static string NormalizeComparablePath(string path)
        {
            string display = ImageFiles.Display(path);
            try
            {
                return Path.GetFullPath(display).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                return display.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        private static string SanitizeTempPrefix(string fileName)
        {
            string stem = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrWhiteSpace(stem))
            {
                return "out";
            }
            if (stem.Length > 24)
            {
                stem = stem.Substring(0, 24);
            }
            return stem;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);
    }
}
