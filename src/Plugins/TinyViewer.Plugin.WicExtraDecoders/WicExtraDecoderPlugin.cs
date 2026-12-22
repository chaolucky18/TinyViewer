using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.WicExtraDecoders
{
    public sealed class WicExtraDecoderPlugin : IImageDecoderPlugin
    {
        private const long DefaultMemoryBudgetBytes = 60L * 1024 * 1024;
        private static readonly IReadOnlyList<string> Extensions = Array.AsReadOnly(new[] { ".ico", ".tif", ".tiff" });

        private IPluginHostContext host;

        public WicExtraDecoderPlugin()
        {
        }

        public string Id => "tinyviewer.wic-extra-decoders";

        public IReadOnlyList<string> SupportedExtensions => Extensions;

        public void Initialize(IPluginHostContext hostContext)
        {
            host = hostContext;
        }

        public DecodedImageResult Decode(ImageDecodeRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.FilePath))
            {
                return null;
            }

            CancellationToken token = request.CancellationToken;
            token.ThrowIfCancellationRequested();

            string ext = string.IsNullOrWhiteSpace(request.Extension)
                ? Path.GetExtension(request.FilePath)
                : request.Extension;
            ext = (ext ?? string.Empty).Trim().ToLowerInvariant();

            if (ext == ".ico")
            {
                return DecodeIco(request, token);
            }
            if (ext == ".tif" || ext == ".tiff")
            {
                return DecodeTiff(request, token);
            }

            return null;
        }

        public void Dispose()
        {
        }

        private DecodedImageResult DecodeIco(ImageDecodeRequest request, CancellationToken token)
        {
            using var stream = new FileStream(
                AccessPath(request.FilePath),
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            token.ThrowIfCancellationRequested();
            var decoder = new IconBitmapDecoder(
                stream,
                BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);

            BitmapFrame bestFrame = SelectBestIconFrame(decoder.Frames, token);
            if (bestFrame == null)
            {
                return null;
            }

            int origWidth = bestFrame.PixelWidth;
            int origHeight = bestFrame.PixelHeight;
            long budget = request.MemoryBudgetBytes > 0 ? request.MemoryBudgetBytes : DefaultMemoryBudgetBytes;

            ComputeTargetSize(
                origWidth, origHeight,
                request.TargetMaxWidth, request.TargetMaxHeight,
                budget,
                out int targetW, out int targetH);

            BitmapSource working = bestFrame;
            if (targetW < origWidth || targetH < origHeight)
            {
                working = CreateScaledSource(working, targetW, targetH);
            }

            BitmapSource bitmap = MaterializeFrozenBitmap(
                working,
                orientation: 1,
                expectAlpha: true,
                token,
                out bool hasAlpha);

            return new DecodedImageResult
            {
                Bitmap = bitmap,
                OriginalWidth = origWidth,
                OriginalHeight = origHeight,
                Orientation = 1,
                FormatDisplayName = "ICO",
                HasAlpha = hasAlpha
            };
        }

        private DecodedImageResult DecodeTiff(ImageDecodeRequest request, CancellationToken token)
        {
            using var stream = new FileStream(
                AccessPath(request.FilePath),
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            token.ThrowIfCancellationRequested();
            var decoder = new TiffBitmapDecoder(
                stream,
                BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);

            if (decoder.Frames == null || decoder.Frames.Count == 0)
            {
                return null;
            }

            BitmapFrame frame = decoder.Frames[0];
            int rawWidth = frame.PixelWidth;
            int rawHeight = frame.PixelHeight;
            if (rawWidth <= 0 || rawHeight <= 0)
            {
                return null;
            }

            int orientation = ReadTiffOrientation(frame);
            bool swap = orientation >= 5;
            int orientedOriginalWidth = swap ? rawHeight : rawWidth;
            int orientedOriginalHeight = swap ? rawWidth : rawHeight;
            long budget = request.MemoryBudgetBytes > 0 ? request.MemoryBudgetBytes : DefaultMemoryBudgetBytes;

            ComputeTargetSize(
                orientedOriginalWidth, orientedOriginalHeight,
                request.TargetMaxWidth, request.TargetMaxHeight,
                budget,
                out int orientedTargetW, out int orientedTargetH);

            int scaledRawW = swap ? orientedTargetH : orientedTargetW;
            int scaledRawH = swap ? orientedTargetW : orientedTargetH;

            BitmapSource working = frame;
            if (scaledRawW < rawWidth || scaledRawH < rawHeight)
            {
                working = CreateScaledSource(working, scaledRawW, scaledRawH);
            }

            bool mayHaveAlpha = MayHaveAlpha(frame);
            BitmapSource bitmap = MaterializeFrozenBitmap(
                working,
                orientation,
                mayHaveAlpha,
                token,
                out bool hasAlpha);

            return new DecodedImageResult
            {
                Bitmap = bitmap,
                OriginalWidth = orientedOriginalWidth,
                OriginalHeight = orientedOriginalHeight,
                Orientation = 1,
                FormatDisplayName = "TIFF",
                HasAlpha = hasAlpha
            };
        }

        private static BitmapFrame SelectBestIconFrame(IList<BitmapFrame> frames, CancellationToken token)
        {
            if (frames == null || frames.Count == 0)
            {
                return null;
            }

            BitmapFrame best = null;
            long bestArea = -1;
            int bestBpp = -1;
            int bestAlphaScore = -1;

            for (int i = 0; i < frames.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                BitmapFrame candidate = frames[i];
                if (candidate == null || candidate.PixelWidth <= 0 || candidate.PixelHeight <= 0)
                {
                    continue;
                }

                long area = (long)candidate.PixelWidth * candidate.PixelHeight;
                int bpp = candidate.Format.BitsPerPixel;
                int alphaScore = HasAlphaPixelFormat(candidate.Format) ? 1 : 0;

                if (area > bestArea ||
                    (area == bestArea && bpp > bestBpp) ||
                    (area == bestArea && bpp == bestBpp && alphaScore > bestAlphaScore))
                {
                    best = candidate;
                    bestArea = area;
                    bestBpp = bpp;
                    bestAlphaScore = alphaScore;
                }
            }

            return best;
        }

        private int ReadTiffOrientation(BitmapFrame frame)
        {
            try
            {
                if (frame.Metadata is BitmapMetadata metadata)
                {
                    int value = TryReadOrientationQuery(metadata, "/ifd/{ushort=274}");
                    if (value >= 1 && value <= 8)
                    {
                        return value;
                    }

                    value = TryReadOrientationQuery(metadata, "System.Photo.Orientation");
                    if (value >= 1 && value <= 8)
                    {
                        return value;
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                host?.TraceInfo("无法读取 TIFF EXIF 方向，按正常方向处理: " + ex.GetType().Name);
            }
            return 1;
        }

        private static int TryReadOrientationQuery(BitmapMetadata metadata, string query)
        {
            try
            {
                if (!metadata.ContainsQuery(query))
                {
                    return 0;
                }
                object raw = metadata.GetQuery(query);
                return raw switch
                {
                    ushort u => u,
                    short s when s > 0 => s,
                    int i => i,
                    uint u => (int)u,
                    byte b => b,
                    _ => 0
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return 0;
            }
        }

        private static void ComputeTargetSize(
            int orientedWidth,
            int orientedHeight,
            int targetMaxWidth,
            int targetMaxHeight,
            long memoryBudgetBytes,
            out int targetWidth,
            out int targetHeight)
        {
            double ratio = 1.0;

            if (targetMaxWidth > 0 && orientedWidth > targetMaxWidth)
            {
                ratio = Math.Min(ratio, (double)targetMaxWidth / orientedWidth);
            }
            if (targetMaxHeight > 0 && orientedHeight > targetMaxHeight)
            {
                ratio = Math.Min(ratio, (double)targetMaxHeight / orientedHeight);
            }

            long maxPixels = Math.Max(1, memoryBudgetBytes / 4);
            if ((long)orientedWidth * orientedHeight > maxPixels)
            {
                double budgetRatio = Math.Sqrt(maxPixels / ((double)orientedWidth * orientedHeight));
                ratio = Math.Min(ratio, budgetRatio);
            }

            if (ratio >= 1.0)
            {
                targetWidth = orientedWidth;
                targetHeight = orientedHeight;
                return;
            }

            targetWidth = Math.Max(1, (int)Math.Floor(orientedWidth * ratio + 1e-6));
            targetHeight = Math.Max(1, (int)Math.Floor(orientedHeight * ratio + 1e-6));

            if (targetMaxWidth > 0 && targetWidth > targetMaxWidth)
            {
                targetWidth = targetMaxWidth;
            }
            if (targetMaxHeight > 0 && targetHeight > targetMaxHeight)
            {
                targetHeight = targetMaxHeight;
            }

            while ((long)targetWidth * targetHeight > maxPixels && (targetWidth > 1 || targetHeight > 1))
            {
                if (targetWidth >= targetHeight && targetWidth > 1)
                {
                    targetWidth--;
                }
                else if (targetHeight > 1)
                {
                    targetHeight--;
                }
            }
        }

        private static BitmapSource CreateScaledSource(BitmapSource source, int targetWidth, int targetHeight)
        {
            double sx = (double)targetWidth / source.PixelWidth;
            double sy = (double)targetHeight / source.PixelHeight;
            var transformed = new TransformedBitmap();
            transformed.BeginInit();
            transformed.Source = source;
            transformed.Transform = new ScaleTransform(sx, sy);
            transformed.EndInit();
            return transformed;
        }

        private static BitmapSource MaterializeFrozenBitmap(
            BitmapSource source,
            int orientation,
            bool expectAlpha,
            CancellationToken token,
            out bool hasAlpha)
        {
            token.ThrowIfCancellationRequested();

            PixelFormat targetFormat = expectAlpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32;
            BitmapSource converted = source.Format == targetFormat
                ? source
                : CreateFormatConverted(source, targetFormat);

            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = checked(width * 4);
            byte[] srcPixels = new byte[checked(stride * height)];

            // Copy in scanline chunks so cancellation responds promptly on large TIFFs.
            int chunkRows = Math.Min(height, Math.Max(1, 262_144 / stride));
            for (int y = 0; y < height; y += chunkRows)
            {
                token.ThrowIfCancellationRequested();
                int rows = Math.Min(chunkRows, height - y);
                converted.CopyPixels(new Int32Rect(0, y, width, rows), srcPixels, stride, y * stride);
            }

            token.ThrowIfCancellationRequested();

            byte[] finalPixels;
            int outWidth;
            int outHeight;

            if (orientation >= 2 && orientation <= 8)
            {
                bool swap = orientation >= 5;
                outWidth = swap ? height : width;
                outHeight = swap ? width : height;
                int outStride = checked(outWidth * 4);
                finalPixels = new byte[checked(outStride * outHeight)];

                ApplyExifOrientation(srcPixels, width, height, finalPixels, outWidth, outHeight, orientation, token);
            }
            else
            {
                outWidth = width;
                outHeight = height;
                finalPixels = srcPixels;
            }

            hasAlpha = expectAlpha && ContainsTransparency(finalPixels, token);

            BitmapSource result = BitmapSource.Create(
                outWidth,
                outHeight,
                96,
                96,
                targetFormat,
                null,
                finalPixels,
                checked(outWidth * 4));
            result.Freeze();
            return result;
        }

        private static BitmapSource CreateFormatConverted(BitmapSource source, PixelFormat format)
        {
            var converted = new FormatConvertedBitmap();
            converted.BeginInit();
            converted.Source = source;
            converted.DestinationFormat = format;
            converted.EndInit();
            return converted;
        }

        private static void ApplyExifOrientation(
            byte[] src,
            int srcW,
            int srcH,
            byte[] dst,
            int dstW,
            int dstH,
            int orientation,
            CancellationToken token)
        {
            int srcStride = srcW * 4;
            int dstStride = dstW * 4;

            for (int y = 0; y < srcH; y++)
            {
                if ((y & 63) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                int srcRow = y * srcStride;
                for (int x = 0; x < srcW; x++)
                {
                    int dx;
                    int dy;
                    switch (orientation)
                    {
                        case 2: // Flip Horizontal
                            dx = srcW - 1 - x;
                            dy = y;
                            break;
                        case 3: // Rotate 180
                            dx = srcW - 1 - x;
                            dy = srcH - 1 - y;
                            break;
                        case 4: // Flip Vertical
                            dx = x;
                            dy = srcH - 1 - y;
                            break;
                        case 5: // Transpose
                            dx = y;
                            dy = x;
                            break;
                        case 6: // Rotate 90 CW
                            dx = srcH - 1 - y;
                            dy = x;
                            break;
                        case 7: // Transverse
                            dx = srcH - 1 - y;
                            dy = srcW - 1 - x;
                            break;
                        case 8: // Rotate 270 CW (90 CCW)
                            dx = y;
                            dy = srcW - 1 - x;
                            break;
                        default:
                            dx = x;
                            dy = y;
                            break;
                    }

                    int s = srcRow + x * 4;
                    int d = dy * dstStride + dx * 4;
                    dst[d] = src[s];
                    dst[d + 1] = src[s + 1];
                    dst[d + 2] = src[s + 2];
                    dst[d + 3] = src[s + 3];
                }
            }
        }

        private static bool MayHaveAlpha(BitmapSource frame)
        {
            if (HasAlphaPixelFormat(frame.Format))
            {
                return true;
            }
            if (frame.Palette != null)
            {
                IList<Color> colors = frame.Palette.Colors;
                for (int i = 0; i < colors.Count; i++)
                {
                    if (colors[i].A < 255)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool HasAlphaPixelFormat(PixelFormat format) =>
            format == PixelFormats.Bgra32 ||
            format == PixelFormats.Pbgra32 ||
            format == PixelFormats.Rgba64 ||
            format == PixelFormats.Prgba64 ||
            format == PixelFormats.Rgba128Float ||
            format == PixelFormats.Prgba128Float;

        private static bool ContainsTransparency(byte[] bgraPixels, CancellationToken token)
        {
            for (int i = 3; i < bgraPixels.Length; i += 4)
            {
                if ((i & 0xFFFF) == 3)
                {
                    token.ThrowIfCancellationRequested();
                }
                if (bgraPixels[i] < 255)
                {
                    return true;
                }
            }
            return false;
        }

        private static string AccessPath(string path) =>
            path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path :
            path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
    }
}
