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

        private readonly struct ScannedEntry(string name, string extension, DateTime modifiedUtc, DateTime createdUtc, long size)
        {
            public readonly string Name = name;
            public readonly string Extension = extension;
            public readonly DateTime ModifiedUtc = modifiedUtc;
            public readonly DateTime CreatedUtc = createdUtc;
            public readonly long Size = size;
        }

        internal static List<string> Scan(string path, CancellationToken token) =>
            Scan(path, token, AppSettings.Current.SortBy, AppSettings.Current.SortDescending, AppSettings.Current.IncludeHiddenFiles);

        internal static List<string> Scan(
            string path,
            CancellationToken token,
            ImageSortField sortBy,
            bool sortDescending,
            bool includeHiddenFiles)
        {
            string folder = Path.GetDirectoryName(path);
            string target = Path.GetFileName(path);
            var directory = new DirectoryInfo(Access(folder));
            var entries = new List<ScannedEntry>();
            foreach (FileInfo file in directory.EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                FileAttributes attributes = file.Attributes;
                bool isSystem = (attributes & FileAttributes.System) != 0;
                bool isHidden = (attributes & FileAttributes.Hidden) != 0;
                bool excluded = isSystem || (!includeHiddenFiles && isHidden);
                if (excluded && !string.Equals(file.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (Supported(file.Name))
                {
                    DateTime modifiedUtc = DateTime.MinValue;
                    DateTime createdUtc = DateTime.MinValue;
                    long size = 0;
                    if (sortBy == ImageSortField.ModifiedTime)
                    {
                        try { modifiedUtc = file.LastWriteTimeUtc; } catch (Exception) { }
                    }
                    else if (sortBy == ImageSortField.CreatedTime)
                    {
                        try { createdUtc = file.CreationTimeUtc; } catch (Exception) { }
                    }
                    else if (sortBy == ImageSortField.FileSize)
                    {
                        try { size = file.Length; } catch (Exception) { }
                    }
                    string ext = sortBy == ImageSortField.FileType ? Path.GetExtension(file.Name) ?? "" : "";
                    entries.Add(new ScannedEntry(file.Name, ext, modifiedUtc, createdUtc, size));
                }
            }
            entries.Sort((a, b) =>
            {
                token.ThrowIfCancellationRequested();
                int primary = sortBy switch
                {
                    ImageSortField.ModifiedTime => a.ModifiedUtc.CompareTo(b.ModifiedUtc),
                    ImageSortField.CreatedTime => a.CreatedUtc.CompareTo(b.CreatedUtc),
                    ImageSortField.FileSize => a.Size.CompareTo(b.Size),
                    ImageSortField.FileType => StringComparer.OrdinalIgnoreCase.Compare(a.Extension, b.Extension),
                    _ => StrCmpLogicalW(a.Name, b.Name)
                };
                if (primary != 0)
                {
                    return sortDescending ? -primary : primary;
                }
                if (sortBy != ImageSortField.NameNatural)
                {
                    int natural = StrCmpLogicalW(a.Name, b.Name);
                    if (natural != 0)
                    {
                        return natural;
                    }
                }
                return StringComparer.Ordinal.Compare(a.Name, b.Name);
            });
            return entries.ConvertAll(entry => Path.Combine(folder, entry.Name));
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
        internal static readonly DecodeLane BackgroundLane = new(background: true);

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
