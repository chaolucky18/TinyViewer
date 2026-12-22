using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer
{
    internal sealed class MissingDecoderPluginException : NotSupportedException
    {
        internal string Extension { get; }
        internal bool PluginDisabled { get; }

        internal MissingDecoderPluginException(string extension, bool pluginDisabled)
            : base(pluginDisabled
                ? "无法打开：扩展解码插件已禁用，请在「设置 → 插件管理」中启用后重试。"
                : $"无法打开：当前未安装 {(extension ?? "").ToUpperInvariant()} 解码插件。请下载官方扩展解码包（TinyViewer-ExtraDecoders）并放入 plugins 目录后重试。")
        {
            Extension = extension ?? "";
            PluginDisabled = pluginDisabled;
        }
    }

    internal sealed class StaticImage(
        BitmapSource bitmap,
        int width,
        int height,
        int orientation,
        string format,
        bool hasAlpha,
        AnimatedImage animation = null,
        IDictionary<string, string> extraCameraMetadata = null) : IDisposable
    {
        internal static readonly Guid WebpContainerFormat = new("e094b0e2-67f2-45b3-b0ea-115337ca7cf3");

        public BitmapSource Bitmap { get; } = bitmap;
        public int Orientation { get; } = orientation;
        public int Width { get; } = orientation >= 5 ? height : width;
        public int Height { get; } = orientation >= 5 ? width : height;
        public string Format { get; } = format;
        public bool HasAlpha => Animation?.HasAlpha ?? hasAlpha;
        public AnimatedImage Animation { get; } = animation;
        public bool IsAnimated => Animation != null;
        public IDictionary<string, string> ExtraCameraMetadata { get; } = extraCameraMetadata;
        public int DecodedWidth => Animation?.DecodeWidth ?? (Orientation >= 5 ? Bitmap.PixelHeight : Bitmap.PixelWidth);
        public int DecodedHeight => Animation?.DecodeHeight ?? (Orientation >= 5 ? Bitmap.PixelWidth : Bitmap.PixelHeight);
        public long MemoryBytes => Animation?.EstimatedMemoryBytes
            ?? (long)DecodedWidth * DecodedHeight * Math.Max(4, (Bitmap.Format.BitsPerPixel + 7) / 8);

        public void Dispose() => Animation?.Dispose();

        public static StaticImage Decode(
            string path,
            double availableWidth,
            double availableHeight,
            CancellationToken cancellation,
            long budget = long.MaxValue,
            bool allowAnimation = true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!ImageFiles.IsCoreExtension(path))
            {
                return DecodeWithPlugin(path, availableWidth, availableHeight, cancellation, budget);
            }
            var stream = new FileStream(ImageFiles.Access(path), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            bool ownershipTransferred = false;
            try
            {
                const BitmapCreateOptions options = BitmapCreateOptions.IgnoreColorProfile;
                cancellation.ThrowIfCancellationRequested();
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | options, BitmapCacheOption.None);
                string format = IdentifyFormat(decoder);

                BitmapFrame frame = decoder.Frames[0];
                if (format is "GIF" or "WebP" && decoder.Frames.Count > 1 &&
                    (format == "GIF" || HasCompositedFrames(decoder, stream, cancellation)))
                {
                    if (!allowAnimation)
                    {
                        throw new InvalidDataException("File changed while upgrading preview.");
                    }
                    AnimatedImage anim = AnimatedImage.Create(
                        decoder, stream, format == "GIF", availableWidth, availableHeight, cancellation, budget);
                    if (anim == null)
                    {
                        return null;
                    }
                    // The finally block owns the stream until return. The UI
                    // registers cancellation only while awaiting the lane result.
                    cancellation.ThrowIfCancellationRequested();
                    var result = new StaticImage(null, anim.CanvasWidth, anim.CanvasHeight,
                        1, format + "（动图）", anim.HasAlpha, anim);
                    ownershipTransferred = true;
                    return result;
                }

                int width = frame.PixelWidth;
                int height = frame.PixelHeight;
                if (width <= 0 || height <= 0)
                {
                    throw new InvalidDataException("The image dimensions are invalid.");
                }
                int orientation = format switch
                {
                    "JPG" => GetOrientation(frame, "/app1/ifd/{ushort=274}"),
                    "WebP" => GetOrientation(frame, "/ifd/{ushort=274}"),
                    _ => 1
                };
                bool swap = orientation >= 5;
                double ratio = Math.Min(1, Math.Min(
                    availableWidth / (swap ? height : width), availableHeight / (swap ? width : height)));

                cancellation.ThrowIfCancellationRequested();
                int targetWidth = Math.Max(1, (int)Math.Round(width * ratio));
                int targetHeight = Math.Max(1, (int)Math.Round(height * ratio));
                if ((long)targetWidth * targetHeight > budget / 4 ||
                    (budget != long.MaxValue && format != "JPG" && (long)width * height > budget / 4))
                {
                    return null;
                }

                cancellation.ThrowIfCancellationRequested();
                stream.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CreateOptions = options;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                if (ratio < 1)
                {
                    bitmap.DecodePixelWidth = targetWidth;
                    bitmap.DecodePixelHeight = targetHeight;
                }
                bitmap.EndInit();
                bitmap.Freeze();
                cancellation.ThrowIfCancellationRequested();

                PixelFormat pixels = bitmap.Format;
                bool hasAlpha = format is "WebP" or "GIF" ? CheckAlpha(bitmap, cancellation)
                    : format != "JPG" && (pixels == PixelFormats.Bgra32 || pixels == PixelFormats.Pbgra32
                    || pixels == PixelFormats.Rgba64 || pixels == PixelFormats.Prgba64
                    || pixels == PixelFormats.Rgba128Float || pixels == PixelFormats.Prgba128Float
                    || (bitmap.Palette?.Colors.AnyTransparent() ?? false));
                return new StaticImage(bitmap, width, height, orientation, format, hasAlpha);
            }
            finally
            {
                if (!ownershipTransferred)
                {
                    stream.Dispose();
                }
            }
        }

        private static StaticImage DecodeWithPlugin(
            string path,
            double availableWidth,
            double availableHeight,
            CancellationToken cancellation,
            long budget)
        {
            // Verify file readability before attributing failure to missing/faulted plugins.
            using (new FileStream(ImageFiles.Access(path), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
            }

            cancellation.ThrowIfCancellationRequested();
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            int maxWidth = ClampTargetDimension(availableWidth);
            int maxHeight = ClampTargetDimension(availableHeight);
            long effectiveBudget = budget == long.MaxValue
                ? AnimatedImage.CacheBudgetBytes
                : Math.Min(budget, AnimatedImage.CacheBudgetBytes);

            bool ok = PluginManager.Current.TryDecode(
                path, ext, maxWidth, maxHeight, effectiveBudget, cancellation,
                out DecodedImageResult decoded, out bool pluginDisabled, out bool pluginFaulted);

            cancellation.ThrowIfCancellationRequested();
            if (!ok || decoded?.Bitmap == null)
            {
                if (pluginDisabled || PluginManager.IsKnownHeavyExtension(ext))
                {
                    throw new MissingDecoderPluginException(ext, pluginDisabled);
                }
                if (pluginFaulted)
                {
                    throw new NotSupportedException("解码插件运行异常，已安全隔离。");
                }
                throw new NotSupportedException();
            }

            BitmapSource bitmap = decoded.Bitmap;
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                throw new InvalidDataException("The decoded image dimensions are invalid.");
            }
            if (!bitmap.IsFrozen && bitmap.CanFreeze)
            {
                bitmap.Freeze();
            }

            long bytesPerPixel = Math.Max(4, (bitmap.Format.BitsPerPixel + 7) / 8);
            long pixelBytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * bytesPerPixel;
            if (budget != long.MaxValue && pixelBytes > budget)
            {
                return null;
            }
            if (pixelBytes > AnimatedImage.CacheBudgetBytes)
            {
                bitmap = DownscaleToMemoryBudget(bitmap, AnimatedImage.CacheBudgetBytes, cancellation);
            }

            int orientation = decoded.Orientation is >= 1 and <= 8 ? decoded.Orientation : 1;
            int origW = decoded.OriginalWidth > 0 ? decoded.OriginalWidth : bitmap.PixelWidth;
            int origH = decoded.OriginalHeight > 0 ? decoded.OriginalHeight : bitmap.PixelHeight;
            string formatName = !string.IsNullOrWhiteSpace(decoded.FormatDisplayName)
                ? decoded.FormatDisplayName.Trim()
                : ext.TrimStart('.').ToUpperInvariant();
            if (string.IsNullOrEmpty(formatName))
            {
                formatName = "IMAGE";
            }

            return new StaticImage(
                bitmap,
                origW,
                origH,
                orientation,
                formatName,
                decoded.HasAlpha,
                animation: null,
                extraCameraMetadata: decoded.ExtraCameraMetadata);
        }

        private static int ClampTargetDimension(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 1)
            {
                return 1;
            }
            return value > 32768 ? 32768 : (int)Math.Ceiling(value);
        }

        private static BitmapSource DownscaleToMemoryBudget(
            BitmapSource source,
            long budgetBytes,
            CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            long maxPixels = Math.Max(1, budgetBytes / 4);
            double currentPixels = (double)source.PixelWidth * source.PixelHeight;
            double scale = Math.Sqrt(maxPixels / currentPixels) * 0.98;
            if (scale >= 1.0)
            {
                scale = 0.98;
            }

            var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            BitmapSource bgra = scaled.Format == PixelFormats.Bgra32
                ? (BitmapSource)scaled
                : new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);

            int w = Math.Max(1, bgra.PixelWidth);
            int h = Math.Max(1, bgra.PixelHeight);
            int stride = checked(w * 4);
            byte[] pixels = new byte[checked(stride * h)];
            cancellation.ThrowIfCancellationRequested();
            bgra.CopyPixels(pixels, stride, 0);

            BitmapSource materialized = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            materialized.Freeze();
            return materialized;
        }

        // Older WIC extensions can return patches, including a partial frame zero.
        // VP8X contains the logical canvas (two little-endian 24-bit sizes minus one).
        private static bool HasCompositedFrames(BitmapDecoder decoder, FileStream stream, CancellationToken token)
        {
            int width = decoder.Frames[0].PixelWidth, height = decoder.Frames[0].PixelHeight;
            long saved = stream.Position;
            try
            {
                stream.Position = 0;
                byte[] header = new byte[30];
                if (stream.Read(header, 0, header.Length) == header.Length &&
                    BitConverter.ToUInt32(header, 12) == 0x58385056)
                {
                    width = 1 + (BitConverter.ToInt32(header, 24) & 0xffffff);
                    height = 1 + header[27] + (header[28] << 8) + (header[29] << 16);
                }
            }
            finally
            {
                stream.Position = saved;
            }
            foreach (var frame in decoder.Frames)
            {
                token.ThrowIfCancellationRequested();
                if (!MatchesCanvas(frame, width, height))
                {
                    Trace.TraceWarning("WebP decoder returned uncomposited frames. Showing frame zero only.");
                    return false;
                }
            }
            return true;
        }

        internal static bool MatchesCanvas(BitmapSource frame, int width, int height) =>
            frame.PixelWidth == width && frame.PixelHeight == height;

        private static string IdentifyFormat(BitmapDecoder decoder)
        {
            switch (decoder)
            {
                case JpegBitmapDecoder:
                    return "JPG";
                case PngBitmapDecoder:
                    return "PNG";
                case BmpBitmapDecoder:
                    return "BMP";
                case GifBitmapDecoder:
                    return "GIF";
            }

            if (decoder.CodecInfo != null &&
                (decoder.CodecInfo.ContainerFormat == WebpContainerFormat ||
                 (decoder.CodecInfo.MimeTypes?.IndexOf("image/webp", StringComparison.OrdinalIgnoreCase) ?? -1) >= 0))
            {
                return "WebP";
            }
            throw new NotSupportedException();
        }

        private static int GetOrientation(BitmapFrame frame, string query)
        {
            try
            {
                if (frame.Metadata is BitmapMetadata metadata &&
                    metadata.GetQuery(query) is ushort value && value is >= 1 and <= 8)
                {
                    return value;
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Metadata may be unavailable even when the pixels can be decoded.
                Trace.TraceInformation("Image orientation unavailable: {0}.", exception.GetType().Name);
            }
            return 1;
        }

        internal static bool ContainsTransparency(byte[] pixels)
        {
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 255)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool CheckAlpha(BitmapSource bitmap, CancellationToken token)
        {
            if (bitmap.Format == PixelFormats.Bgr32 || bitmap.Format == PixelFormats.Bgr24)
            {
                return false;
            }
            BitmapSource pixels = bitmap.Format == PixelFormats.Bgra32
                ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int stride = checked(bitmap.PixelWidth * 4);
            int rows = Math.Min(bitmap.PixelHeight, Math.Max(1, 262144 / stride));
            byte[] block = new byte[stride * rows];
            for (int y = 0; y < bitmap.PixelHeight; y += rows)
            {
                token.ThrowIfCancellationRequested();
                pixels.CopyPixels(new System.Windows.Int32Rect(0, y, bitmap.PixelWidth,
                    Math.Min(rows, bitmap.PixelHeight - y)), block, stride, 0);
                if (ContainsTransparency(block))
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal static class PaletteColors
    {
        public static bool AnyTransparent(this System.Collections.Generic.IList<Color> colors)
        {
            foreach (Color color in colors)
            {
                if (color.A < 255)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
