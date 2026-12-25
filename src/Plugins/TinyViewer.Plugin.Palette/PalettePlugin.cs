using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.Palette
{
    public sealed class PalettePlugin : IDetailPanelPlugin
    {
        private const string SectionIconPath = "M12 3a9 9 0 0 0 0 18h1.5a2.5 2.5 0 0 0 0-5H12a2 2 0 0 1 0-4h4a5 5 0 0 0 0-10ZM7.5 10.5a1 1 0 1 1 0 .01M10.5 7.5a1 1 0 1 1 0 .01M15 7.5a1 1 0 1 1 0 .01";
        private static readonly TimeSpan PausedAnimationDebounce = TimeSpan.FromMilliseconds(120);

        private IPluginHostContext host;
        private PaletteView view;
        private DispatcherTimer debounceTimer;
        private ImageContextSnapshot latestSnapshot;
        private ImageContextSnapshot pendingDebouncedSnapshot;
        private CancellationTokenSource computeCts;
        private bool isVisible;
        private bool disposed;
        private long generation;
        private long lastSeenImageVersion = -1;
        private long lastComputedVersion = -1;
        private int lastComputedFrame = -1;
        private BitmapSource lastComputedBitmap;
        private int lastComputedColors = -1;
        private bool lastComputedIgnoreBlack;
        private bool lastComputedIgnoreWhite;
        private int startedComputations;
        private int completedComputations;

        public PalettePlugin()
        {
        }

        public string Id => "tinyviewer.palette";
        public int StartedComputations => Volatile.Read(ref startedComputations);
        public int CompletedComputations => Volatile.Read(ref completedComputations);
        public PaletteView View => view;

        public void Initialize(IPluginHostContext hostContext)
        {
            host = hostContext;
        }

        public DetailPanelSection CreateSection()
        {
            if (view == null)
            {
                view = new PaletteView();
                view.OptionsChanged += OnViewOptionsChanged;
                view.RefreshRequested += OnViewRefreshRequested;
                view.CopyRequested += OnViewCopyRequested;
            }

            return new DetailPanelSection
            {
                SectionId = Id,
                Title = "图片主色提取",
                IconPathData = SectionIconPath,
                Content = view,
                Order = 95
            };
        }

        /// <summary>
        /// 供宿主或 M4.4 A06 选区主色提取直接复用的入口（对指定 BitmapSource 提取代表主色）。
        /// </summary>
        public PaletteExtractionResult ExtractPalette(
            BitmapSource bitmap,
            int maxColors = PaletteExtractionOptions.DefaultColors,
            bool ignoreNearBlack = false,
            bool ignoreNearWhite = false,
            CancellationToken cancellationToken = default)
        {
            var options = new PaletteExtractionOptions
            {
                MaxColors = maxColors,
                IgnoreNearBlack = ignoreNearBlack,
                IgnoreNearWhite = ignoreNearWhite,
                IgnoreFullyTransparent = true
            };
            return PaletteExtractor.Extract(bitmap, options, cancellationToken);
        }

        public void OnImageContextChanged(ImageContextSnapshot snapshot, bool isPanelVisible)
        {
            if (disposed)
            {
                return;
            }

            isVisible = isPanelVisible;
            latestSnapshot = snapshot;

            if (!isPanelVisible)
            {
                CancelPendingWork();
                return;
            }

            if (snapshot == null || snapshot.DisplayBitmap == null)
            {
                CancelPendingWork();
                ResetTracking();
                view?.Clear();
                return;
            }

            bool imageSwitched = snapshot.ImageVersion != lastSeenImageVersion;
            if (imageSwitched)
            {
                CancelPendingWork();
                lastSeenImageVersion = snapshot.ImageVersion;
                ResetLastComputed();
            }

            view?.SetAnimationMode(snapshot.IsAnimated);

            // Animated images NEVER auto-recompute per frame while playing.
            // Only compute when paused/stopped or when the user explicitly clicks Refresh.
            if (snapshot.IsAnimated && snapshot.IsAnimationPlaying)
            {
                if (imageSwitched || lastComputedVersion != snapshot.ImageVersion)
                {
                    view?.ShowStatus("动图播放中，暂停或点击“刷新”提取当前帧主色", canRefresh: true);
                }
                return;
            }

            PaletteExtractionOptions opts = view?.GetCurrentOptions() ?? new PaletteExtractionOptions();
            if (IsAlreadyComputed(snapshot, opts))
            {
                return;
            }

            if (snapshot.IsAnimated)
            {
                ScheduleDebouncedCompute(snapshot);
            }
            else
            {
                StopDebounceTimer();
                StartCompute(snapshot, opts);
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            CancelPendingWork();
            ResetTracking();
            latestSnapshot = null;
        }

        private void OnViewOptionsChanged()
        {
            if (disposed || !isVisible || latestSnapshot?.DisplayBitmap == null)
            {
                return;
            }
            if (latestSnapshot.IsAnimated && latestSnapshot.IsAnimationPlaying)
            {
                return;
            }
            StopDebounceTimer();
            StartCompute(latestSnapshot, view.GetCurrentOptions());
        }

        private void OnViewRefreshRequested()
        {
            if (disposed || !isVisible || latestSnapshot?.DisplayBitmap == null)
            {
                return;
            }
            StopDebounceTimer();
            StartCompute(latestSnapshot, view.GetCurrentOptions());
        }

        private void OnViewCopyRequested(string text, string successNotice)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            try
            {
                Clipboard.SetText(text);
                host?.ShowNotice(string.IsNullOrWhiteSpace(successNotice) ? "已复制到剪贴板" : successNotice, 2200);
            }
            catch (Exception)
            {
                host?.ShowNotice("无法复制，剪贴板正忙", 2800);
            }
        }

        private bool IsAlreadyComputed(ImageContextSnapshot snapshot, PaletteExtractionOptions opts) =>
            lastComputedVersion == snapshot.ImageVersion &&
            lastComputedFrame == snapshot.CurrentFrameIndex &&
            ReferenceEquals(lastComputedBitmap, snapshot.DisplayBitmap) &&
            lastComputedColors == opts.NormalizedMaxColors &&
            lastComputedIgnoreBlack == opts.IgnoreNearBlack &&
            lastComputedIgnoreWhite == opts.IgnoreNearWhite;

        private void ScheduleDebouncedCompute(ImageContextSnapshot snapshot)
        {
            CancelComputeCts();
            pendingDebouncedSnapshot = snapshot;

            Dispatcher dispatcher = view?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            if (debounceTimer == null)
            {
                debounceTimer = new DispatcherTimer(PausedAnimationDebounce, DispatcherPriority.Background, OnDebounceTick, dispatcher);
            }
            else
            {
                debounceTimer.Stop();
                debounceTimer.Interval = PausedAnimationDebounce;
            }
            debounceTimer.Start();
        }

        private void OnDebounceTick(object sender, EventArgs e)
        {
            StopDebounceTimer();
            ImageContextSnapshot snapshot = pendingDebouncedSnapshot;
            pendingDebouncedSnapshot = null;
            if (disposed || !isVisible || snapshot?.DisplayBitmap == null)
            {
                return;
            }
            if (snapshot.IsAnimated && snapshot.IsAnimationPlaying)
            {
                return;
            }
            StartCompute(snapshot, view?.GetCurrentOptions() ?? new PaletteExtractionOptions());
        }

        private void StartCompute(ImageContextSnapshot snapshot, PaletteExtractionOptions options)
        {
            CancelComputeCts();
            BitmapSource source = EnsureThreadSafeBitmap(snapshot.DisplayBitmap);
            if (source == null)
            {
                view?.Clear();
                return;
            }

            lastComputedVersion = snapshot.ImageVersion;
            lastComputedFrame = snapshot.CurrentFrameIndex;
            lastComputedBitmap = snapshot.DisplayBitmap;
            lastComputedColors = options.NormalizedMaxColors;
            lastComputedIgnoreBlack = options.IgnoreNearBlack;
            lastComputedIgnoreWhite = options.IgnoreNearWhite;

            var cts = new CancellationTokenSource();
            computeCts = cts;
            long myGeneration = Interlocked.Increment(ref generation);
            Interlocked.Increment(ref startedComputations);

            CancellationToken token = cts.Token;
            Dispatcher dispatcher = view?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            Task.Run(() =>
            {
                try
                {
                    PaletteExtractionResult result = PaletteExtractor.Extract(source, options, token);
                    if (token.IsCancellationRequested || disposed)
                    {
                        return;
                    }

                    dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        if (disposed || !isVisible || myGeneration != Volatile.Read(ref generation))
                        {
                            return;
                        }
                        view?.UpdateResult(result);
                        Interlocked.Increment(ref completedComputations);
                    }));
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    host?.TraceWarning("主色提取计算失败: " + ex.Message);
                }
            }, token);
        }

        private static BitmapSource EnsureThreadSafeBitmap(BitmapSource source)
        {
            if (source == null)
            {
                return null;
            }
            if (source.IsFrozen)
            {
                return source;
            }

            try
            {
                BitmapSource clone = source.CloneCurrentValue();
                if (clone != null && clone.CanFreeze)
                {
                    clone.Freeze();
                    return clone;
                }
            }
            catch (Exception)
            {
            }

            int width = source.PixelWidth;
            int height = source.PixelHeight;
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = checked(width * 4);
            byte[] pixels = new byte[checked(stride * height)];
            bgra.CopyPixels(pixels, stride, 0);
            BitmapSource copy = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            copy.Freeze();
            return copy;
        }

        private void CancelPendingWork()
        {
            StopDebounceTimer();
            pendingDebouncedSnapshot = null;
            CancelComputeCts();
            Interlocked.Increment(ref generation);
        }

        private void StopDebounceTimer()
        {
            debounceTimer?.Stop();
        }

        private void CancelComputeCts()
        {
            CancellationTokenSource cts = computeCts;
            computeCts = null;
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    cts.Dispose();
                }
            }
        }

        private void ResetTracking()
        {
            lastSeenImageVersion = -1;
            ResetLastComputed();
        }

        private void ResetLastComputed()
        {
            lastComputedVersion = -1;
            lastComputedFrame = -1;
            lastComputedBitmap = null;
            lastComputedColors = -1;
        }
    }
}
