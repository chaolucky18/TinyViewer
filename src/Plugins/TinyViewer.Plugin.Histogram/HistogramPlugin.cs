using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.Histogram
{
    public sealed class HistogramData
    {
        public static readonly HistogramData Empty = new(
            new int[256], new int[256], new int[256], new int[256], 0, 0, 0, 0, 0);

        public int[] Red { get; }
        public int[] Green { get; }
        public int[] Blue { get; }
        public int[] Luminance { get; }
        public long SampledPixels { get; }
        public double MeanLuminance { get; }
        public double ShadowPercent { get; }
        public double HighlightPercent { get; }
        public double ElapsedMs { get; }

        public HistogramData(
            int[] red,
            int[] green,
            int[] blue,
            int[] luminance,
            long sampledPixels,
            double meanLuminance,
            double shadowPercent,
            double highlightPercent,
            double elapsedMs)
        {
            Red = red;
            Green = green;
            Blue = blue;
            Luminance = luminance;
            SampledPixels = sampledPixels;
            MeanLuminance = meanLuminance;
            ShadowPercent = shadowPercent;
            HighlightPercent = highlightPercent;
            ElapsedMs = elapsedMs;
        }
    }

    public static class HistogramCalculator
    {
        private const long MaxSampleTarget = 500_000;
        private const int MaxChunkBytes = 262_144;

        public static HistogramData Compute(BitmapSource bitmap, CancellationToken token)
        {
            if (bitmap == null)
            {
                return HistogramData.Empty;
            }

            token.ThrowIfCancellationRequested();
            int width = bitmap.PixelWidth;
            int height = bitmap.PixelHeight;
            if (width <= 0 || height <= 0)
            {
                return HistogramData.Empty;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();

            PixelFormat format = bitmap.Format;
            BitmapSource source = bitmap;
            int bytesPerPixel;
            bool hasAlphaByte;

            if (format == PixelFormats.Bgra32)
            {
                bytesPerPixel = 4;
                hasAlphaByte = true;
            }
            else if (format == PixelFormats.Bgr32)
            {
                bytesPerPixel = 4;
                hasAlphaByte = false;
            }
            else if (format == PixelFormats.Bgr24)
            {
                bytesPerPixel = 3;
                hasAlphaByte = false;
            }
            else
            {
                var converted = new FormatConvertedBitmap();
                converted.BeginInit();
                converted.Source = bitmap;
                converted.DestinationFormat = PixelFormats.Bgra32;
                converted.EndInit();
                if (converted.CanFreeze)
                {
                    converted.Freeze();
                }
                source = converted;
                bytesPerPixel = 4;
                hasAlphaByte = true;
            }

            int[] rBins = new int[256];
            int[] gBins = new int[256];
            int[] bBins = new int[256];
            int[] yBins = new int[256];

            long totalPixels = (long)width * height;
            int step = totalPixels > MaxSampleTarget
                ? (int)Math.Ceiling(Math.Sqrt(totalPixels / (double)MaxSampleTarget))
                : 1;
            if (step < 1)
            {
                step = 1;
            }

            int stride = checked(width * bytesPerPixel);
            int stepBytes = checked(step * bytesPerPixel);
            long sampled = 0;
            long lumaSum = 0;

            if (step > 1)
            {
                // Copy only the sampled scanlines to minimize memory bandwidth on 4K+ images.
                byte[] rowBuffer = new byte[stride];
                int rowCheck = 0;
                for (int y = 0; y < height; y += step)
                {
                    if ((rowCheck++ & 15) == 0)
                    {
                        token.ThrowIfCancellationRequested();
                    }

                    source.CopyPixels(new Int32Rect(0, y, width, 1), rowBuffer, stride, 0);
                    AccumulateRow(
                        rowBuffer, 0, stride, stepBytes, hasAlphaByte,
                        rBins, gBins, bBins, yBins, ref sampled, ref lumaSum);
                }
            }
            else
            {
                int rowsPerChunk = Math.Min(height, Math.Max(1, MaxChunkBytes / stride));
                byte[] block = new byte[checked(stride * rowsPerChunk)];
                for (int y = 0; y < height; y += rowsPerChunk)
                {
                    token.ThrowIfCancellationRequested();
                    int rows = Math.Min(rowsPerChunk, height - y);
                    source.CopyPixels(new Int32Rect(0, y, width, rows), block, stride, 0);

                    int rowStart = 0;
                    for (int row = 0; row < rows; row++)
                    {
                        AccumulateRow(
                            block, rowStart, stride, bytesPerPixel, hasAlphaByte,
                            rBins, gBins, bBins, yBins, ref sampled, ref lumaSum);
                        rowStart += stride;
                    }
                }
            }

            token.ThrowIfCancellationRequested();

            long shadowCount = 0;
            for (int i = 0; i <= 32; i++)
            {
                shadowCount += yBins[i];
            }

            long highlightCount = 0;
            for (int i = 224; i < 256; i++)
            {
                highlightCount += yBins[i];
            }

            double mean = sampled > 0 ? (double)lumaSum / sampled : 0.0;
            double shadowPct = sampled > 0 ? shadowCount * 100.0 / sampled : 0.0;
            double highlightPct = sampled > 0 ? highlightCount * 100.0 / sampled : 0.0;

            stopwatch.Stop();
            return new HistogramData(
                rBins, gBins, bBins, yBins,
                sampled, mean, shadowPct, highlightPct,
                stopwatch.Elapsed.TotalMilliseconds);
        }

        private static void AccumulateRow(
            byte[] buffer,
            int rowStart,
            int rowBytes,
            int stepBytes,
            bool hasAlphaByte,
            int[] rBins,
            int[] gBins,
            int[] bBins,
            int[] yBins,
            ref long sampled,
            ref long lumaSum)
        {
            int end = rowStart + rowBytes;
            if (hasAlphaByte)
            {
                for (int i = rowStart; i < end; i += stepBytes)
                {
                    if (buffer[i + 3] == 0)
                    {
                        continue;
                    }
                    int b = buffer[i];
                    int g = buffer[i + 1];
                    int r = buffer[i + 2];
                    int luma = (54 * r + 183 * g + 19 * b) >> 8;
                    bBins[b]++;
                    gBins[g]++;
                    rBins[r]++;
                    yBins[luma]++;
                    lumaSum += luma;
                    sampled++;
                }
            }
            else
            {
                for (int i = rowStart; i < end; i += stepBytes)
                {
                    int b = buffer[i];
                    int g = buffer[i + 1];
                    int r = buffer[i + 2];
                    int luma = (54 * r + 183 * g + 19 * b) >> 8;
                    bBins[b]++;
                    gBins[g]++;
                    rBins[r]++;
                    yBins[luma]++;
                    lumaSum += luma;
                    sampled++;
                }
            }
        }
    }

    public sealed class HistogramPlugin : IDetailPanelPlugin
    {
        private const string SectionIconPath = "M3 20h18M5 20V13h3v7M10.5 20V7h3v13M16 20V10h3v10";
        private static readonly TimeSpan PausedAnimationDebounce = TimeSpan.FromMilliseconds(150);

        private IPluginHostContext host;
        private HistogramView view;
        private DispatcherTimer debounceTimer;
        private ImageContextSnapshot pendingDebouncedSnapshot;
        private CancellationTokenSource computeCts;
        private bool isVisible;
        private bool disposed;
        private long generation;
        private long lastScheduledVersion = -1;
        private int lastScheduledFrame = -1;
        private BitmapSource lastScheduledBitmap;
        private int startedComputations;
        private int completedComputations;

        public HistogramPlugin()
        {
        }

        public string Id => "tinyviewer.histogram";

        public int StartedComputations => Volatile.Read(ref startedComputations);
        public int CompletedComputations => Volatile.Read(ref completedComputations);
        public HistogramView View => view;

        public void Initialize(IPluginHostContext hostContext)
        {
            host = hostContext;
        }

        public DetailPanelSection CreateSection()
        {
            if (view == null)
            {
                view = new HistogramView();
            }

            return new DetailPanelSection
            {
                SectionId = Id,
                Title = "色彩直方图",
                IconPathData = SectionIconPath,
                Content = view,
                Order = 100
            };
        }

        public void OnImageContextChanged(ImageContextSnapshot snapshot, bool isPanelVisible)
        {
            if (disposed)
            {
                return;
            }

            isVisible = isPanelVisible;
            if (!isPanelVisible)
            {
                CancelPendingWork();
                return;
            }

            if (snapshot == null || snapshot.DisplayBitmap == null)
            {
                CancelPendingWork();
                ResetLastScheduled();
                view?.Clear();
                return;
            }

            // Do not waste CPU recomputing every frame while an animated image is playing.
            // Compute only on the initial frame (frame 0 for a new ImageVersion), or when paused/stopped.
            if (snapshot.IsAnimated && snapshot.IsAnimationPlaying)
            {
                bool isInitialFirstFrame = snapshot.CurrentFrameIndex == 0 && lastScheduledVersion != snapshot.ImageVersion;
                if (!isInitialFirstFrame)
                {
                    return;
                }
            }

            if (lastScheduledVersion == snapshot.ImageVersion &&
                lastScheduledFrame == snapshot.CurrentFrameIndex &&
                ReferenceEquals(lastScheduledBitmap, snapshot.DisplayBitmap))
            {
                return;
            }

            if (snapshot.IsAnimated && !snapshot.IsAnimationPlaying)
            {
                ScheduleDebouncedCompute(snapshot);
            }
            else
            {
                StopDebounceTimer();
                StartCompute(snapshot);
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
            ResetLastScheduled();
        }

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
            if (disposed || !isVisible || snapshot == null || snapshot.DisplayBitmap == null)
            {
                return;
            }
            if (snapshot.IsAnimated && snapshot.IsAnimationPlaying)
            {
                return;
            }
            StartCompute(snapshot);
        }

        private void StartCompute(ImageContextSnapshot snapshot)
        {
            CancelComputeCts();
            BitmapSource source = EnsureThreadSafeBitmap(snapshot.DisplayBitmap);
            if (source == null)
            {
                view?.Clear();
                return;
            }

            lastScheduledVersion = snapshot.ImageVersion;
            lastScheduledFrame = snapshot.CurrentFrameIndex;
            lastScheduledBitmap = snapshot.DisplayBitmap;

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
                    HistogramData data = HistogramCalculator.Compute(source, token);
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
                        view?.UpdateData(data);
                        Interlocked.Increment(ref completedComputations);
                    }));
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    host?.TraceWarning("直方图计算失败: " + ex.Message);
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

            // Fallback: copy pixel buffer on the UI thread into an immutable frozen BitmapSource.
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
            if (debounceTimer != null)
            {
                debounceTimer.Stop();
            }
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

        private void ResetLastScheduled()
        {
            lastScheduledVersion = -1;
            lastScheduledFrame = -1;
            lastScheduledBitmap = null;
        }
    }
}
