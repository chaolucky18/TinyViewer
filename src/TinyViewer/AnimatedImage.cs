using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyViewer
{
    internal sealed class AnimatedImage : IDisposable
    {
        internal const long CacheBudgetBytes = 60L * 1024 * 1024;
        private static readonly DecodeLane FrameLane = new(background: false, dedicated: true);
        private readonly CancellationTokenSource lifetime = new();
        private TaskCompletionSource<bool> changed;
        private Exception fillError;
        private readonly WriteableBitmap[] surfaces = new WriteableBitmap[2];
        private int surfaceIndex;
        private volatile bool hasAlpha;
        private readonly object gate = new();
        private readonly int[] delays;
        private readonly int[] frameStartMs;
        internal int TotalDurationMs => frameStartMs[FrameCount];
        internal int GetFrameStartMs(int index) => frameStartMs[index];
        private CachedFrame[] cache;
        private byte[] firstPixels;
        private int[] expanded;
        private FrameSource source;
        private bool decoding;
        private bool leased;
        private bool disposed;
        private TaskCompletionSource<bool> streamClosed;

        internal int FrameCount => delays.Length;
        internal int LoopCount { get; }
        internal int CanvasWidth { get; }
        internal int CanvasHeight { get; }
        internal int DecodeWidth { get; }
        internal int DecodeHeight { get; }
        internal bool HasAlpha => hasAlpha;
        internal bool IsCached { get; }
        internal long EstimatedMemoryBytes { get; }
        internal int GetDelayMs(int index) => delays[index];

        private AnimatedImage(BitmapDecoder decoder, FileStream stream, bool gif, int width, int height,
            int outputWidth, int outputHeight, bool cacheAll, CancellationToken token)
        {
            CanvasWidth = width;
            CanvasHeight = height;
            DecodeWidth = outputWidth;
            DecodeHeight = outputHeight;
            int count = decoder.Frames.Count;
            delays = new int[count];
            frameStartMs = new int[count + 1];
            LoopCount = gif ? GifPlays(decoder.Metadata) : Number(decoder.Metadata, "/ANIM/LoopCount");
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                // Complete delayed creation on the decoder's dispatcher. With CacheOption.None
                // this reads frame geometry, leaving the pixels on demand.
                var frame = decoder.Frames[i];
                if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || !frame.IsFrozen)
                {
                    throw new InvalidDataException();
                }
                var meta = frame.Metadata;
                int delay = Number(meta, gif ? "/grctlext/Delay" : "/ANMF/FrameDuration");
                int ms = gif ? delay * 10 : delay;
                delays[i] = ms <= 10 ? 100 : ms;
                frameStartMs[i + 1] = checked(frameStartMs[i] + delays[i]);
            }

            source = new FrameSource(this, decoder, stream, gif);
            firstPixels = source.Read(0, token);
            IsCached = cacheAll;
            long bytes = (long)outputWidth * outputHeight * 4;
            if (cacheAll)
            {
                cache = new CachedFrame[count];
                // The compositor reuses its canvas while the cache fills.
                firstPixels = (byte[])firstPixels.Clone();
                cache[0] = new CachedFrame(firstPixels);
                // Reserve the finished cache before the first prefetch can start.
                EstimatedMemoryBytes = bytes * count;
            }
            else
            {
                // Conservative reserve for first frame, canvas and double-buffered surfaces.
                // Allow for GIF restore/scratch or two full-resolution WIC canvases.
                EstimatedMemoryBytes = 6 * bytes + (gif ? bytes + 1048576 : 8L * width * height);
            }
        }

        // The load lane hands off raw pixels. Only the UI creates render resources.
        internal BitmapSource ShowFirstFrame()
        {
            lock (gate)
            {
                if (disposed) throw new OperationCanceledException();
                if (firstPixels == null) return surfaces[surfaceIndex ^ 1];
                var bitmap = Present(firstPixels);
                firstPixels = null;
                return bitmap;
            }
        }

        private WriteableBitmap Present(Array pixels)
        {
            var bitmap = surfaces[surfaceIndex] ??= new WriteableBitmap(
                DecodeWidth, DecodeHeight, 96, 96, PixelFormats.Bgra32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, DecodeWidth, DecodeHeight), pixels, DecodeWidth * 4, 0);
            surfaceIndex ^= 1;
            return bitmap;
        }

        private sealed class CachedFrame(byte[] pixels, int[] palette = null)
        {
            internal readonly byte[] Pixels = pixels;
            internal readonly int[] Palette = palette;
        }

        // Exact indexing only. Preserve all four channels, including partial alpha.
        private sealed class PaletteEncoder(int width, int height)
        {
            private readonly byte[] indices = new byte[width * height];
            private readonly Dictionary<int, byte> lookup = new(256);
            private readonly List<int> colors = new(256);

            internal CachedFrame TryEncode(byte[] pixels, CancellationToken token)
            {
                lookup.Clear();
                colors.Clear();
                for (int i = 0; i < indices.Length; i++)
                {
                    if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                    int key = BitConverter.ToInt32(pixels, i * 4);
                    if (!lookup.TryGetValue(key, out byte index))
                    {
                        if (colors.Count == 256) return null;
                        index = (byte)colors.Count;
                        lookup.Add(key, index);
                        colors.Add(key);
                    }
                    indices[i] = index;
                }
                return new CachedFrame((byte[])indices.Clone(), colors.ToArray());
            }
        }

        internal static AnimatedImage Create(BitmapDecoder decoder, FileStream stream, bool gif,
            double availableWidth, double availableHeight, CancellationToken token, long budget)
        {
            var first = decoder.Frames[0];
            int width = gif ? Number(decoder.Metadata, "/logscrdesc/Width", first.PixelWidth) : first.PixelWidth;
            int height = gif ? Number(decoder.Metadata, "/logscrdesc/Height", first.PixelHeight) : first.PixelHeight;
            if (width <= 0 || height <= 0)
            {
                throw new InvalidDataException();
            }
            long pixels = (long)width * height;
            int count = decoder.Frames.Count;
            if (budget != long.MaxValue && pixels > Math.Min(budget, CacheBudgetBytes) / 4 / count)
            {
                return null;
            }
            bool cacheAll = pixels <= CacheBudgetBytes / 4 / count;
            // Limit both scratch storage and WPF surfaces, even for a huge logical GIF screen.
            double scale = cacheAll ? 1 : Math.Min(1, Math.Min(Math.Sqrt(CacheBudgetBytes / 32d / pixels),
                Math.Min(availableWidth / width, availableHeight / height)));
            // Source width/height are bounded by the GIF and WebP container formats.
            int w = Math.Max(1, (int)Math.Round(width * scale));
            int h = Math.Max(1, (int)Math.Round(height * scale));
            return new AnimatedImage(decoder, stream, gif, width, height, w, h, cacheAll, token);
        }

        // Only start filling once the UI has accepted frame zero. A prefetched
        // animation never competes with the current animation for the frame lane.
        internal void StartFilling()
        {
            lock (gate)
            {
                if (!IsCached || disposed || changed != null || source == null)
                {
                    return;
                }
                changed = NewSignal();
                _ = FillAsync(lifetime.Token);
            }
        }

        private static TaskCompletionSource<bool> NewSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async Task FillAsync(CancellationToken token)
        {
            try
            {
                await FrameLane.Run(() =>
                {
                    lock (gate)
                    {
                        token.ThrowIfCancellationRequested();
                        decoding = true;
                    }
                    var palette = EstimatedMemoryBytes >= 24L * 1024 * 1024
                        ? new PaletteEncoder(DecodeWidth, DecodeHeight) : null;
                    for (int i = 1; i < FrameCount; i++)
                    {
                        byte[] pixels = source.Read(i, token);
                        var frame = palette?.TryEncode(pixels, token) ?? new CachedFrame((byte[])pixels.Clone());
                        lock (gate)
                        {
                            token.ThrowIfCancellationRequested();
                            cache[i] = frame;
                            changed.TrySetResult(true);
                            changed = NewSignal();
                        }
                    }
                    return true;
                }, token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                lock (gate)
                {
                    fillError = e;
                }
            }
            finally
            {
                lock (gate)
                {
                    decoding = false;
                    ReleaseStream();
                    changed.TrySetResult(true);
                }
            }
        }

        private async Task<Array> CachedPixels(int index, CancellationToken token)
        {
            StartFilling();
            CachedFrame frame;
            while (true)
            {
                Task ready;
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (disposed) throw new OperationCanceledException();
                    frame = cache[index];
                    if (frame != null) break;
                    if (fillError != null) throw fillError;
                    ready = changed.Task;
                }
                await ready.ConfigureAwait(false);
            }
            // BGRA is immutable and needs no intermediate copy. Expansion must
            // not queue behind the rest of the fill on FrameLane.
            if (frame.Palette == null) return frame.Pixels;
            return await Task.Run(() =>
            {
                var buffer = expanded ??= new int[frame.Pixels.Length];
                for (int i = 0; i < buffer.Length; i++)
                {
                    if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                    buffer[i] = frame.Palette[frame.Pixels[i]];
                }
                return buffer;
            }, token).ConfigureAwait(false);
        }

        private byte[] StreamPixels(int index, CancellationToken token)
        {
            lock (gate)
            {
                if (disposed) throw new OperationCanceledException();
                decoding = true;
            }
            try
            {
                return source.Read(index, token);
            }
            finally
            {
                lock (gate)
                {
                    decoding = false;
                    if (disposed) ReleaseStream();
                }
            }
        }

        internal async Task<BitmapSource> GetFrameAsync(int index, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // Lease the stream canvas or expansion buffer through the UI copy.
            lock (gate)
            {
                if (disposed) throw new OperationCanceledException();
                if (leased) throw new InvalidOperationException("Frame already in progress.");
                leased = true;
            }
            try
            {
                Array pixels = IsCached ? await CachedPixels(index, token)
                    : await FrameLane.Run(() => StreamPixels(index, token), token);
                token.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (disposed) throw new OperationCanceledException();
                    return Present(pixels);
                }
            }
            finally
            {
                lock (gate)
                {
                    leased = false;
                    if (disposed) expanded = null;
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                lifetime.Cancel();
                lifetime.Dispose();
                changed?.TrySetResult(true);
                cache = null;
                firstPixels = null;
                if (!leased) expanded = null;
                Array.Clear(surfaces, 0, surfaces.Length);
                if (!decoding) ReleaseStream();
            }
        }

        internal Task CloseAsync()
        {
            Dispose();
            lock (gate)
            {
                return source == null ? Task.CompletedTask : (streamClosed ??= NewSignal()).Task;
            }
        }

        private void ReleaseStream()
        {
            source?.Stream.Dispose();
            source = null;
            streamClosed?.TrySetResult(true);
        }

        private static int Number(ImageMetadata metadata, string query, int fallback = 0)
        {
            if (metadata is BitmapMetadata meta && meta.GetQuery(query) is object value)
            {
                return Convert.ToInt32(value);
            }
            return fallback;
        }

        private static int GifPlays(BitmapMetadata metadata)
        {
            if (metadata?.GetQuery("/appext/Application") is byte[] app &&
                Encoding.ASCII.GetString(app) == "NETSCAPE2.0" &&
                metadata.GetQuery("/appext/Data") is byte[] data &&
                data.Length >= 4 && data[0] == 3 && data[1] == 1)
            {
                int repeats = data[2] | (data[3] << 8);
                return repeats == 0 ? 0 : repeats + 1;
            }
            return 1;
        }

        // Only frozen frame sources cross thread boundaries. The dispatcher receives
        // independent pixel copies, never a deferred WIC decode tied to the file.
        private sealed class FrameSource
        {
            private readonly AnimatedImage owner;
            private readonly ReadOnlyCollection<BitmapFrame> frames;
            private readonly bool gif;
            private readonly byte[] canvas;
            private readonly int width;
            private readonly int height;
            private bool initialRead = true;
            private byte[] scratch = [];
            private byte[] backup = [];
            private bool canvasDirty;
            private int cursor = -1;
            private Int32Rect previousRect;
            private int previousDisposal;
            private readonly BitmapSource[] converted;
            internal FileStream Stream { get; }

            internal FrameSource(AnimatedImage owner, BitmapDecoder decoder, FileStream stream, bool gif)
            {
                this.owner = owner;
                this.gif = gif;
                Stream = stream;
                frames = decoder.Frames;
                converted = new BitmapSource[frames.Count];
                width = owner.DecodeWidth;
                height = owner.DecodeHeight;
                canvas = new byte[checked(width * height * 4)];
            }

            internal byte[] Read(int target, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!gif)
                {
                    Pixels(target).CopyPixels(canvas, width * 4, 0);
                }
                else
                {
                    if (canvasDirty || target <= cursor || cursor < 0)
                    {
                        cursor = -1;
                        previousDisposal = 0;
                        Array.Clear(canvas, 0, canvas.Length);
                        canvasDirty = false;
                    }
                    while (cursor < target)
                    {
                        token.ThrowIfCancellationRequested();
                        // Cancellation can interrupt disposal/compositing before cursor advances.
                        canvasDirty = true;
                        DisposePrevious();
                        Composite(cursor + 1, token);
                        cursor++;
                        canvasDirty = false;
                    }
                }
                token.ThrowIfCancellationRequested();
                if (!owner.hasAlpha && StaticImage.ContainsTransparency(canvas))
                {
                    owner.hasAlpha = true;
                }
                initialRead = false;
                return canvas;
            }

            // Frame zero starts on the load lane. Only cache wrappers built on
            // the dedicated animation thread, never freeze a foreign decoder.
            private BitmapSource Pixels(int index)
            {
                if (converted[index] != null) return converted[index];
                BitmapSource pixels = frames[index];
                if (!gif && (pixels.PixelWidth != width || pixels.PixelHeight != height))
                {
                    pixels = new TransformedBitmap(pixels, new ScaleTransform(
                        (double)width / pixels.PixelWidth, (double)height / pixels.PixelHeight));
                }
                if (pixels.Format != PixelFormats.Bgra32)
                {
                    pixels = new FormatConvertedBitmap(pixels, PixelFormats.Bgra32, null, 0);
                }
                if (!initialRead && !owner.IsCached)
                {
                    converted[index] = pixels;
                }
                return pixels;
            }

            private void Composite(int index, CancellationToken token)
            {
                BitmapFrame frame = frames[index];
                var meta = frame.Metadata;
                int left = Number(meta, "/imgdesc/Left");
                int top = Number(meta, "/imgdesc/Top");
                int disposal = Number(meta, "/grctlext/Disposal");
                bool transparent = Number(meta, "/grctlext/TransparencyFlag") != 0;
                // Map both edges in logical screen coordinates so neighboring patches share boundaries.
                int X(int x) => (int)Math.Round((double)Math.Min(owner.CanvasWidth, x) * width / owner.CanvasWidth);
                int Y(int y) => (int)Math.Round((double)Math.Min(owner.CanvasHeight, y) * height / owner.CanvasHeight);
                int x0 = X(left), y0 = Y(top);
                int w = X(left + frame.PixelWidth) - x0;
                int h = Y(top + frame.PixelHeight) - y0;
                if (w <= 0 || h <= 0)
                {
                    return;
                }

                if (disposal == 3)
                {
                    if (backup.Length < w * h * 4)
                    {
                        backup = new byte[w * h * 4];
                    }
                    for (int y = 0; y < h; y++)
                    {
                        Buffer.BlockCopy(canvas, ((y0 + y) * width + x0) * 4, backup, y * w * 4, w * 4);
                    }
                }

                BitmapSource pixels = Pixels(index);
                int stride = frame.PixelWidth * 4;
                int rows = Math.Min(frame.PixelHeight, Math.Max(1, 1048576 / stride));
                if (scratch.Length < stride * rows)
                {
                    scratch = new byte[stride * rows];
                }
                int first = -rows;
                for (int y = 0; y < h; y++)
                {
                    int sy = Math.Max(0, (int)((y0 + y + .5) * owner.CanvasHeight / height) - top);
                    sy = Math.Min(sy, frame.PixelHeight - 1);
                    if (sy >= first + rows)
                    {
                        token.ThrowIfCancellationRequested();
                        first = sy;
                        pixels.CopyPixels(new Int32Rect(0, first, frame.PixelWidth, Math.Min(rows, frame.PixelHeight - first)),
                            scratch, stride, 0);
                    }
                    int src = (sy - first) * stride;
                    int dst = ((y0 + y) * width + x0) * 4;
                    if (!transparent && width == owner.CanvasWidth)
                    {
                        Buffer.BlockCopy(scratch, src, canvas, dst, w * 4);
                        continue;
                    }
                    for (int x = 0; x < w; x++, dst += 4)
                    {
                        int sx = width == owner.CanvasWidth ? x :
                            Math.Max(0, Math.Min(frame.PixelWidth - 1, (int)((x0 + x + .5) * owner.CanvasWidth / width) - left));
                        int i = src + sx * 4;
                        if (!transparent || scratch[i + 3] != 0)
                        {
                            canvas[dst] = scratch[i];
                            canvas[dst + 1] = scratch[i + 1];
                            canvas[dst + 2] = scratch[i + 2];
                            canvas[dst + 3] = 255;
                        }
                    }
                }

                previousRect = new Int32Rect(x0, y0, w, h);
                previousDisposal = disposal;
            }

            // Delay disposal until the next read, after the consumer has copied the frame.
            private void DisposePrevious()
            {
                int disposal = previousDisposal;
                previousDisposal = 0;
                int x0 = previousRect.X, y0 = previousRect.Y;
                int w = previousRect.Width, h = previousRect.Height;
                if (disposal == 2)
                {
                    for (int row = y0; row < y0 + h; row++)
                        Array.Clear(canvas, (row * width + x0) * 4, w * 4);
                }
                else if (disposal == 3)
                {
                    for (int y = 0; y < h; y++)
                    {
                        Buffer.BlockCopy(backup, y * w * 4, canvas, ((y0 + y) * width + x0) * 4, w * 4);
                    }
                }
            }
        }
    }
}
