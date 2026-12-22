using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace TinyViewer
{
    internal static class ImageFiles
    {
        internal static readonly string[] CoreExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"];
        private static volatile string[] activeExtensions = CoreExtensions;

        internal static IReadOnlyList<string> ActiveExtensions => activeExtensions;

        internal static string Filter =>
            "图片文件|" + string.Join(";", activeExtensions.Select(extension => "*" + extension));

        internal static bool IsCoreExtension(string pathOrExtension) =>
            !string.IsNullOrEmpty(pathOrExtension) &&
            CoreExtensions.Any(extension => pathOrExtension.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

        internal static bool Supported(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            string[] current = activeExtensions;
            for (int i = 0; i < current.Length; i++)
            {
                if (path.EndsWith(current[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        internal static void SetPluginExtensions(IEnumerable<string> pluginExtensions)
        {
            if (pluginExtensions == null)
            {
                activeExtensions = CoreExtensions;
                return;
            }

            var merged = new List<string>(CoreExtensions);
            var seen = new HashSet<string>(CoreExtensions, StringComparer.OrdinalIgnoreCase);
            var extras = new List<string>();
            foreach (string raw in pluginExtensions)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }
                string ext = raw.Trim().ToLowerInvariant();
                if (!ext.StartsWith(".", StringComparison.Ordinal))
                {
                    ext = "." + ext;
                }
                if (seen.Add(ext))
                {
                    extras.Add(ext);
                }
            }
            extras.Sort(StringComparer.OrdinalIgnoreCase);
            merged.AddRange(extras);
            activeExtensions = merged.ToArray();
        }

        internal static bool Missing(string path)
        {
            uint attributes = GetFileAttributes(Access(path));
            return attributes == uint.MaxValue ? Marshal.GetLastWin32Error() is 2 or 3 :
                (attributes & (uint)FileAttributes.Directory) != 0;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributes(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathName(string shortPath, StringBuilder longPath, uint bufferLength);

        internal static string Display(string path) =>
            path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path.Substring(8) :
            path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;

        internal static string Access(string path) =>
            path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path :
            path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;

        internal static string Canonical(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }
            string display = Display(path);
            try
            {
                string access = Access(display);
                uint required = GetLongPathName(access, null, 0);
                if (required > 0 && required <= 32768)
                {
                    var buffer = new StringBuilder((int)required + 1);
                    uint written = GetLongPathName(access, buffer, (uint)buffer.Capacity);
                    if (written > 0 && written < buffer.Capacity)
                    {
                        return Display(buffer.ToString());
                    }
                }
            }
            catch (Exception)
            {
                // Fall back to display path if long-path lookup is unavailable.
            }
            return display;
        }

        internal static List<string> Scan(string path, CancellationToken token)
        {
            string folder = Path.GetDirectoryName(path);
            string target = Path.GetFileName(path);
            var directory = new DirectoryInfo(Access(folder));
            var names = new List<string>();
            foreach (FileInfo file in directory.EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 &&
                    !string.Equals(file.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (Supported(file.Name))
                {
                    names.Add(file.Name);
                }
            }
            names.Sort((a, b) =>
            {
                token.ThrowIfCancellationRequested();
                int order = StrCmpLogicalW(a, b);
                return order != 0 ? order : StringComparer.Ordinal.Compare(a, b);
            });
            return names.ConvertAll(name => Path.Combine(folder, name));
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int StrCmpLogicalW(string first, string second);
    }

    internal sealed class DecodeSupersededException : Exception { }

    // Each lane runs one job and keeps only the newest pending request.
    internal sealed class DecodeLane
    {
        private readonly object gate = new();
        private readonly bool background;
        private WorkItem pending;
        private bool running;

        private readonly AutoResetEvent wake;

        internal DecodeLane(bool background, bool dedicated = false)
        {
            this.background = background;
            if (dedicated)
            {
                wake = new AutoResetEvent(false);
                new Thread(() =>
                {
                    while (wake.WaitOne()) Pump();
                }) { IsBackground = true, Name = "Animation decoder" }.Start();
            }
        }

        internal Task<T> Run<T>(Func<T> work, CancellationToken token, Action<T> discard = null)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (token.IsCancellationRequested)
            {
                tcs.TrySetCanceled(token);
                return tcs.Task;
            }

            WorkItem superseded;
            bool start = false;
            var item = new WorkItem(() =>
            {
                var thread = Thread.CurrentThread;
                var priority = thread.Priority;
                try
                {
                    if (background)
                    {
                        thread.Priority = ThreadPriority.BelowNormal;
                    }
                    token.ThrowIfCancellationRequested();
                    T value = work();
                    if (token.IsCancellationRequested)
                    {
                        discard?.Invoke(value);
                        tcs.TrySetCanceled(token);
                    }
                    else
                    {
                        tcs.TrySetResult(value);
                    }
                }
                catch (OperationCanceledException)
                {
                    tcs.TrySetCanceled(token);
                }
                catch (Exception exception)
                {
                    tcs.TrySetException(exception);
                }
                finally
                {
                    if (background)
                    {
                        thread.Priority = priority;
                    }
                }
            }, () =>
            {
                if (token.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(token);
                }
                else
                {
                    tcs.TrySetException(new DecodeSupersededException());
                }
            });

            lock (gate)
            {
                superseded = pending;
                pending = item;
                if (!running)
                {
                    running = true;
                    start = true;
                }
            }
            superseded?.Replace();
            if (start)
            {
                if (wake != null) wake.Set();
                else _ = Task.Run(Pump);
            }
            return tcs.Task;
        }

        private void Pump()
        {
            while (true)
            {
                WorkItem next;
                lock (gate)
                {
                    next = pending;
                    pending = null;
                    if (next == null)
                    {
                        running = false;
                        return;
                    }
                }
                next.Execute();
            }
        }

        private sealed class WorkItem(Action execute, Action replace)
        {
            internal void Execute() => execute();
            internal void Replace() => replace();
        }
    }

    internal sealed class ImagePreview(StaticImage image, long bytes, DateTime modified)
    {
        internal static readonly DecodeLane ForegroundLane = new(background: false);
        private static readonly DecodeLane BackgroundLane = new(background: true);

        internal StaticImage Image { get; } = image;
        internal long Bytes { get; } = bytes;
        internal DateTime Modified { get; } = modified;

        // If shutdown stops dispatcher continuations after the lane produced
        // a result, close its stream even when the UI never resumes the await.
        internal static CancellationTokenRegistration ReleaseIfAbandoned(
            Task<ImagePreview> pending, CancellationToken token) =>
            token.Register(() =>
            {
                _ = pending.ContinueWith(t => t.Result?.Image.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            });

        internal static Task<ImagePreview> Load(string path, Size size, CancellationToken token,
            ImagePreview cached = null, bool background = false, long budget = long.MaxValue,
            bool allowAnimation = true)
        {
            DecodeLane lane = background ? BackgroundLane : ForegroundLane;
            return lane.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var file = new FileInfo(ImageFiles.Access(path));
                long length = file.Length;
                DateTime time = file.LastWriteTime;
                if (cached != null && cached.Bytes == length && cached.Modified == time)
                {
                    return cached;
                }
                var bitmap = StaticImage.Decode(path, size.Width, size.Height, token, budget, allowAnimation);
                if (bitmap == null || bitmap.MemoryBytes > budget)
                {
                    bitmap?.Dispose();
                    return null;
                }
                return new ImagePreview(bitmap, length, time);
            }, token, preview => preview?.Image.Dispose());
        }
    }
}
