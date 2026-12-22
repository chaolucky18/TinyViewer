using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using ImageMagick.Formats;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.ExtraDecoders
{
    public sealed class ExtraDecodersPlugin : IImageDecoderPlugin
    {
        private const long MaxBytes = 60L * 1024 * 1024;
        private static readonly IReadOnlyList<string> Extensions = Array.AsReadOnly(new[]
        {
            ".heic", ".heif", ".avif", ".svg", ".dng", ".cr2", ".cr3", ".nef",
            ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw"
        });

        public string Id => "tinyviewer.extra-decoders";
        public IReadOnlyList<string> SupportedExtensions => Extensions;
        public void Initialize(IPluginHostContext host) { }
        public void Dispose() { }

        public DecodedImageResult Decode(ImageDecodeRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var token = request.CancellationToken;
            token.ThrowIfCancellationRequested();
            string ext = (request.Extension ?? Path.GetExtension(request.FilePath))?.ToLowerInvariant();
            if (!Extensions.Contains(ext)) return null;
            var settings = new MagickReadSettings { FrameCount = 1 };
            string label = ext.Substring(1).ToUpperInvariant();
            switch (ext)
            {
                case ".svg":
                    settings.Format = MagickFormat.Svg;
                    settings.BackgroundColor = MagickColors.Transparent;
                    settings.Density = new Density(96);
                    break;
                case ".avif":
                    settings.Format = MagickFormat.Avif;
                    break;
                case ".heic":
                case ".heif":
                    settings.Format = MagickFormat.Heic;
                    break;
                default:
                    settings.Format = MagickFormat.Dng;
                    settings.Defines = new DngReadDefines { UseAutoWhiteBalance = true };
                    label = "RAW (" + label + ")";
                    break;
            }

            long pixels = Math.Min(MaxBytes, request.MemoryBudgetBytes == 0
                ? MaxBytes : request.MemoryBudgetBytes) / 4;
            if (pixels < 1) throw new ArgumentOutOfRangeException(nameof(request.MemoryBudgetBytes));

            try
            {
                return Read(request, settings, pixels, label);
            }
            catch (MagickException) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
        }

        private static DecodedImageResult Read(ImageDecodeRequest request, MagickReadSettings settings,
            long pixels, string label)
        {
            var token = request.CancellationToken;
            bool svg = settings.Format == MagickFormat.Svg;
            using (var stream = File.OpenRead(request.FilePath))
            {
                int originalWidth = 0, originalHeight = 0;
                if (settings.Format != MagickFormat.Dng)
                {
                    var info = new MagickImageInfo(stream, settings);
                    originalWidth = checked((int)info.Width);
                    originalHeight = checked((int)info.Height);
                    if (originalWidth <= 0 || originalHeight <= 0)
                        throw new InvalidDataException("图片头尺寸无效。");
                    if (svg)
                    {
                        double scale = Fit(request, originalWidth, originalHeight, pixels, true);
                        settings.Density = new Density(96 * scale);
                    }
                    stream.Position = 0;
                    token.ThrowIfCancellationRequested();
                }

                using (var image = new MagickImage())
                {
                    if (token.CanBeCanceled)
                        image.Progress += (sender, e) => e.Cancel = token.IsCancellationRequested;
                    image.Read(stream, settings);
                    token.ThrowIfCancellationRequested();
                    image.AutoOrient();
                    int w = checked((int)image.Width), h = checked((int)image.Height);
                    // LibRaw and HEIF transforms can change the display axes before export.
                    if (!svg)
                    {
                        originalWidth = w;
                        originalHeight = h;
                    }

                    token.ThrowIfCancellationRequested();
                    double scale = Fit(request, w, h, pixels, false);
                    if (scale < 1)
                    {
                        int width = Math.Max(1, (int)(w * scale));
                        int height = Math.Max(1, (int)(h * scale));
                        image.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true });
                    }
                    token.ThrowIfCancellationRequested();
                    if ((long)image.Width * image.Height > pixels) throw new InvalidDataException("图片超出像素预算。");
                    using (var view = image.GetPixelsUnsafe())
                    {
                        byte[] bytes = view.ToByteArray(PixelMapping.BGRA);
                        token.ThrowIfCancellationRequested();
                        var bitmap = BitmapSource.Create((int)image.Width, (int)image.Height,
                            96, 96, PixelFormats.Bgra32, null, bytes, checked((int)image.Width * 4));
                        bitmap.Freeze();
                        token.ThrowIfCancellationRequested();
                        return new DecodedImageResult
                        {
                            OriginalWidth = originalWidth, OriginalHeight = originalHeight,
                            Bitmap = bitmap, Orientation = 1, FormatDisplayName = label,
                            HasAlpha = svg || image.HasAlpha
                        };
                    }
                }
            }
        }

        private static double Fit(ImageDecodeRequest request, int w, int h, long pixels, bool vector)
        {
            if (w <= 0 || h <= 0) throw new InvalidDataException("图片尺寸无效。");
            double scale = vector && (request.TargetMaxWidth > 0 || request.TargetMaxHeight > 0)
                ? double.PositiveInfinity : 1;
            if (request.TargetMaxWidth > 0) scale = Math.Min(scale, (double)request.TargetMaxWidth / w);
            if (request.TargetMaxHeight > 0) scale = Math.Min(scale, (double)request.TargetMaxHeight / h);
            // Even at extreme aspect ratios, the short axis needs at least one pixel.
            scale = Math.Min(scale, (double)pixels / Math.Max(w, h));
            return Math.Min(scale, Math.Sqrt((double)pixels / w / h));
        }
    }
}
