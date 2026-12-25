using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;
using ZXing;
using ZXing.Common;
using ZXing.Multi.QrCode;
using ZXing.QrCode;

namespace TinyViewer.Plugin.QrScanner
{
    /// <summary>
    /// 本地离线二维码识别可选插件（基于 ZXing.Net，Apache-2.0）。
    /// 安全约定：严禁联网、严禁自动打开网址或执行命令、严禁将识别出的二维码正文写入日志。
    /// </summary>
    public sealed class QrScannerPlugin : IDetailPanelPlugin, IQrDecoderPlugin
    {
        private const string SectionIconPath = "M3 3h7v7H3ZM5 5v3h3V5ZM14 3h7v7h-7ZM16 5v3h3V5ZM3 14h7v7H3ZM5 16v3h3v-3ZM14 14h3v3h-3ZM18 14h3v2h-3ZM14 18h2v3h-2ZM18 18h3v3h-3Z";
        private const int PrimaryMaxDimension = 2000;
        private const int MaxWorkingDimension = 4096;

        private bool disposed;

        public QrScannerPlugin()
        {
        }

        public string Id => "tinyviewer.qr-scanner";

        public void Initialize(IPluginHostContext host)
        {
        }

        public DetailPanelSection CreateSection()
        {
            var note = new TextBlock
            {
                Text = "二维码识别由主窗口详细信息面板按需调用，离线纯文本展示，不会自动打开链接。",
                Foreground = new SolidColorBrush(Color.FromRgb(0xAA, 0xB2, 0xBF)),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            return new DetailPanelSection
            {
                SectionId = Id,
                Title = "二维码识别",
                IconPathData = SectionIconPath,
                Content = note,
                Order = 96
            };
        }

        public void OnImageContextChanged(ImageContextSnapshot snapshot, bool isPanelVisible)
        {
            // Pure on-demand scanning; never auto-decode on image navigation.
        }

        public QrDecodeResult Decode(BitmapSource bitmap, CancellationToken cancellationToken = default)
        {
            if (disposed)
            {
                return new QrDecodeResult
                {
                    Succeeded = false,
                    ErrorMessage = "二维码识别插件已释放。"
                };
            }
            if (bitmap == null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                return new QrDecodeResult
                {
                    Succeeded = false,
                    ErrorMessage = "当前没有可供识别的有效图像。"
                };
            }

            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                byte[] baseBgra = ExtractWhiteFlattenedBgra(bitmap, out int baseW, out int baseH, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                var hints = CreateDecodeHints();
                var results = new List<QrCodeItem>();
                var seenTexts = new HashSet<string>(StringComparer.Ordinal);

                // Prepare working buffer (downscaled if huge, keeping full-res fallback).
                byte[] workBgra = baseBgra;
                int workW = baseW;
                int workH = baseH;
                bool wasDownscaled = false;
                if (Math.Max(baseW, baseH) > PrimaryMaxDimension)
                {
                    double scale = (double)PrimaryMaxDimension / Math.Max(baseW, baseH);
                    workBgra = ResizeBilinear(baseBgra, baseW, baseH,
                        Math.Max(1, (int)Math.Round(baseW * scale)),
                        Math.Max(1, (int)Math.Round(baseH * scale)),
                        out workW, out workH, cancellationToken);
                    wasDownscaled = true;
                }

                // Add generous white quiet-zone padding so cropped selections / borderless QR codes decode reliably.
                int pad = Math.Max(20, Math.Min(48, Math.Min(workW, workH) / 8));
                byte[] padded = AddWhitePadding(workBgra, workW, workH, pad, out int padW, out int padH, cancellationToken);

                // Pass 1: Multi-reader on upright padded image (both Hybrid and GlobalHistogram).
                TryDecodeBuffer(padded, padW, padH, 0.0, hints, results, seenTexts, tryInverted: false, trySingleFallback: false, cancellationToken);

                // Pass 2: If downscaled and found nothing (or dense multi-codes), try full-resolution (up to MaxWorkingDimension).
                if (wasDownscaled && results.Count == 0)
                {
                    byte[] hiBgra = baseBgra;
                    int hiW = baseW;
                    int hiH = baseH;
                    if (Math.Max(baseW, baseH) > MaxWorkingDimension)
                    {
                        double scale = (double)MaxWorkingDimension / Math.Max(baseW, baseH);
                        hiBgra = ResizeBilinear(baseBgra, baseW, baseH,
                            Math.Max(1, (int)Math.Round(baseW * scale)),
                            Math.Max(1, (int)Math.Round(baseH * scale)),
                            out hiW, out hiH, cancellationToken);
                    }
                    int hiPad = Math.Max(20, Math.Min(48, Math.Min(hiW, hiH) / 8));
                    byte[] hiPadded = AddWhitePadding(hiBgra, hiW, hiH, hiPad, out int hpW, out int hpH, cancellationToken);
                    TryDecodeBuffer(hiPadded, hpW, hpH, 0.0, hints, results, seenTexts, tryInverted: false, trySingleFallback: true, cancellationToken);
                }

                // Pass 3: Single-reader fallback & inverted luminance (white-on-dark QR codes).
                if (results.Count == 0)
                {
                    TryDecodeBuffer(padded, padW, padH, 0.0, hints, results, seenTexts, tryInverted: true, trySingleFallback: true, cancellationToken);
                }

                // Pass 4: Exact 90° / 180° / 270° rotations (fast pixel transpose).
                if (results.Count == 0)
                {
                    foreach (int quarterTurns in new[] { 1, 2, 3 })
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        byte[] rotated = RotateQuarterTurns(padded, padW, padH, quarterTurns, out int rw, out int rh);
                        TryDecodeBuffer(rotated, rw, rh, quarterTurns * 90.0, hints, results, seenTexts, tryInverted: true, trySingleFallback: true, cancellationToken);
                        if (results.Count > 0)
                        {
                            break;
                        }
                    }
                }

                // Pass 5: Arbitrary angle rotations (handles tilted / skewed QR codes such as 15°/30°/45°).
                if (results.Count == 0)
                {
                    double[] angles = { 15, -15, 30, -30, 45, -45, 60, -60 };
                    foreach (double angle in angles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        byte[] rotated = RotateArbitraryAngle(workBgra, workW, workH, angle, out int rw, out int rh, cancellationToken);
                        TryDecodeBuffer(rotated, rw, rh, angle, hints, results, seenTexts, tryInverted: false, trySingleFallback: true, cancellationToken);
                        if (results.Count > 0)
                        {
                            break;
                        }
                    }
                }

                // Pass 6: Upscale small images (e.g., low-res cropped selections) 2x and retry.
                if (results.Count == 0 && Math.Min(workW, workH) < 320 && Math.Max(workW, workH) <= 1200)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    byte[] up = ResizeNearest(workBgra, workW, workH, workW * 2, workH * 2, out int uw, out int uh, cancellationToken);
                    byte[] upPad = AddWhitePadding(up, uw, uh, 32, out int upw, out int uph, cancellationToken);
                    TryDecodeBuffer(upPad, upw, uph, 0.0, hints, results, seenTexts, tryInverted: true, trySingleFallback: true, cancellationToken);
                }

                // Pass 7: Mild downscale for oversized/blurry photos that were between 900 and 2000 px.
                if (results.Count == 0 && Math.Max(workW, workH) >= 900)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int halfW = Math.Max(1, workW / 2);
                    int halfH = Math.Max(1, workH / 2);
                    byte[] half = ResizeBilinear(workBgra, workW, workH, halfW, halfH, out int hw, out int hh, cancellationToken);
                    byte[] halfPad = AddWhitePadding(half, hw, hh, 24, out int hpw, out int hph, cancellationToken);
                    TryDecodeBuffer(halfPad, hpw, hph, 0.0, hints, results, seenTexts, tryInverted: true, trySingleFallback: true, cancellationToken);
                }

                return new QrDecodeResult
                {
                    Succeeded = true,
                    Items = results.ToArray()
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Never log decoded content; only return generic error text.
                return new QrDecodeResult
                {
                    Succeeded = false,
                    ErrorMessage = $"二维码解码失败：{ex.GetType().Name}"
                };
            }
        }

        public void Dispose()
        {
            disposed = true;
        }

        private static Dictionary<DecodeHintType, object> CreateDecodeHints() => new()
        {
            [DecodeHintType.TRY_HARDER] = true,
            [DecodeHintType.CHARACTER_SET] = "UTF-8",
            [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { BarcodeFormat.QR_CODE }
        };

        private static void TryDecodeBuffer(
            byte[] bgra,
            int width,
            int height,
            double rotationDegrees,
            Dictionary<DecodeHintType, object> hints,
            List<QrCodeItem> accumulator,
            HashSet<string> seenTexts,
            bool tryInverted,
            bool trySingleFallback,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var luminance = new RGBLuminanceSource(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
            RunReadersOnLuminance(luminance, rotationDegrees, hints, accumulator, seenTexts, trySingleFallback, cancellationToken);

            if (tryInverted && accumulator.Count == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LuminanceSource inverted = luminance.invert();
                RunReadersOnLuminance(inverted, rotationDegrees, hints, accumulator, seenTexts, trySingleFallback, cancellationToken);
            }
        }

        private static void RunReadersOnLuminance(
            LuminanceSource luminance,
            double rotationDegrees,
            Dictionary<DecodeHintType, object> hints,
            List<QrCodeItem> accumulator,
            HashSet<string> seenTexts,
            bool trySingleFallback,
            CancellationToken cancellationToken)
        {
            var multiReader = new QRCodeMultiReader();

            // 1) HybridBinarizer
            cancellationToken.ThrowIfCancellationRequested();
            TryMultiDecode(multiReader, new BinaryBitmap(new HybridBinarizer(luminance)), rotationDegrees, hints, accumulator, seenTexts);

            // 2) GlobalHistogramBinarizer
            cancellationToken.ThrowIfCancellationRequested();
            TryMultiDecode(multiReader, new BinaryBitmap(new GlobalHistogramBinarizer(luminance)), rotationDegrees, hints, accumulator, seenTexts);

            if (!trySingleFallback || accumulator.Count > 0)
            {
                return;
            }

            // 3) Single QRCodeReader fallback
            var singleReader = new QRCodeReader();
            cancellationToken.ThrowIfCancellationRequested();
            TrySingleDecode(singleReader, new BinaryBitmap(new HybridBinarizer(luminance)), rotationDegrees, hints, accumulator, seenTexts);
            if (accumulator.Count == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TrySingleDecode(singleReader, new BinaryBitmap(new GlobalHistogramBinarizer(luminance)), rotationDegrees, hints, accumulator, seenTexts);
            }
        }

        private static void TryMultiDecode(
            QRCodeMultiReader reader,
            BinaryBitmap binary,
            double rotationDegrees,
            Dictionary<DecodeHintType, object> hints,
            List<QrCodeItem> accumulator,
            HashSet<string> seenTexts)
        {
            Result[] decoded;
            try
            {
                decoded = reader.decodeMultiple(binary, hints);
            }
            catch (ReaderException)
            {
                return;
            }
            catch (Exception)
            {
                return;
            }

            if (decoded == null || decoded.Length == 0)
            {
                return;
            }

            bool initialPass = accumulator.Count == 0;
            foreach (Result item in decoded)
            {
                if (item == null || item.Text == null)
                {
                    continue;
                }
                if (initialPass)
                {
                    seenTexts.Add(item.Text);
                    accumulator.Add(ToQrItem(item, rotationDegrees));
                }
                else if (seenTexts.Add(item.Text))
                {
                    accumulator.Add(ToQrItem(item, rotationDegrees));
                }
            }
        }

        private static void TrySingleDecode(
            QRCodeReader reader,
            BinaryBitmap binary,
            double rotationDegrees,
            Dictionary<DecodeHintType, object> hints,
            List<QrCodeItem> accumulator,
            HashSet<string> seenTexts)
        {
            Result decoded;
            try
            {
                decoded = reader.decode(binary, hints);
            }
            catch (ReaderException)
            {
                return;
            }
            catch (Exception)
            {
                return;
            }

            if (decoded != null && decoded.Text != null && seenTexts.Add(decoded.Text))
            {
                accumulator.Add(ToQrItem(decoded, rotationDegrees));
            }
        }

        private static QrCodeItem ToQrItem(Result result, double rotationDegrees) => new()
        {
            Text = result.Text,
            Format = result.BarcodeFormat.ToString(),
            RotationDegrees = rotationDegrees
        };

        private static byte[] ExtractWhiteFlattenedBgra(
            BitmapSource source,
            out int width,
            out int height,
            CancellationToken cancellationToken)
        {
            width = source.PixelWidth;
            height = source.PixelHeight;
            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = checked(width * 4);
            byte[] pixels = new byte[checked(stride * height)];
            bgra.CopyPixels(pixels, stride, 0);

            // Composite any transparent pixels over pure white so alpha QR codes decode cleanly.
            for (int y = 0; y < height; y++)
            {
                if ((y & 127) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                int row = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int idx = row + x * 4;
                    byte a = pixels[idx + 3];
                    if (a == 255) continue;
                    int inv = 255 - a;
                    pixels[idx] = (byte)((pixels[idx] * a + 255 * inv + 127) / 255);
                    pixels[idx + 1] = (byte)((pixels[idx + 1] * a + 255 * inv + 127) / 255);
                    pixels[idx + 2] = (byte)((pixels[idx + 2] * a + 255 * inv + 127) / 255);
                    pixels[idx + 3] = 255;
                }
            }

            return pixels;
        }

        private static byte[] AddWhitePadding(
            byte[] src,
            int srcW,
            int srcH,
            int pad,
            out int dstW,
            out int dstH,
            CancellationToken cancellationToken)
        {
            dstW = checked(srcW + pad * 2);
            dstH = checked(srcH + pad * 2);
            byte[] dst = new byte[checked(dstW * dstH * 4)];
            for (int i = 0; i < dst.Length; i++)
            {
                dst[i] = 255;
            }

            int srcStride = srcW * 4;
            int dstStride = dstW * 4;
            for (int y = 0; y < srcH; y++)
            {
                if ((y & 127) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                Buffer.BlockCopy(src, y * srcStride, dst, (y + pad) * dstStride + pad * 4, srcStride);
            }
            return dst;
        }

        private static byte[] RotateQuarterTurns(
            byte[] src,
            int srcW,
            int srcH,
            int quarterTurns,
            out int dstW,
            out int dstH)
        {
            int turns = ((quarterTurns % 4) + 4) % 4;
            if (turns == 0)
            {
                dstW = srcW;
                dstH = srcH;
                return src;
            }
            dstW = (turns & 1) == 1 ? srcH : srcW;
            dstH = (turns & 1) == 1 ? srcW : srcH;
            byte[] dst = new byte[checked(dstW * dstH * 4)];

            for (int y = 0; y < srcH; y++)
            {
                for (int x = 0; x < srcW; x++)
                {
                    int dx, dy;
                    switch (turns)
                    {
                        case 1:
                            dx = srcH - 1 - y;
                            dy = x;
                            break;
                        case 2:
                            dx = srcW - 1 - x;
                            dy = srcH - 1 - y;
                            break;
                        default:
                            dx = y;
                            dy = srcW - 1 - x;
                            break;
                    }
                    int s = (y * srcW + x) * 4;
                    int d = (dy * dstW + dx) * 4;
                    dst[d] = src[s];
                    dst[d + 1] = src[s + 1];
                    dst[d + 2] = src[s + 2];
                    dst[d + 3] = 255;
                }
            }
            return dst;
        }

        private static byte[] RotateArbitraryAngle(
            byte[] src,
            int srcW,
            int srcH,
            double degrees,
            out int dstW,
            out int dstH,
            CancellationToken cancellationToken)
        {
            double rad = degrees * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double absCos = Math.Abs(cos);
            double absSin = Math.Abs(sin);

            int pad = 20;
            dstW = Math.Max(1, (int)Math.Ceiling(srcW * absCos + srcH * absSin) + pad * 2);
            dstH = Math.Max(1, (int)Math.Ceiling(srcW * absSin + srcH * absCos) + pad * 2);
            byte[] dst = new byte[checked(dstW * dstH * 4)];
            for (int i = 0; i < dst.Length; i++)
            {
                dst[i] = 255;
            }

            double srcCx = (srcW - 1) * 0.5;
            double srcCy = (srcH - 1) * 0.5;
            double dstCx = (dstW - 1) * 0.5;
            double dstCy = (dstH - 1) * 0.5;

            for (int y = 0; y < dstH; y++)
            {
                if ((y & 63) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                double dy = y - dstCy;
                int row = y * dstW * 4;
                for (int x = 0; x < dstW; x++)
                {
                    double dx = x - dstCx;
                    double sx = dx * cos + dy * sin + srcCx;
                    double sy = -dx * sin + dy * cos + srcCy;
                    int ix = (int)Math.Floor(sx);
                    int iy = (int)Math.Floor(sy);
                    if (ix < 0 || iy < 0 || ix >= srcW - 1 || iy >= srcH - 1)
                    {
                        if (ix >= 0 && iy >= 0 && ix < srcW && iy < srcH)
                        {
                            int s = (iy * srcW + ix) * 4;
                            int d = row + x * 4;
                            dst[d] = src[s];
                            dst[d + 1] = src[s + 1];
                            dst[d + 2] = src[s + 2];
                            dst[d + 3] = 255;
                        }
                        continue;
                    }

                    double fx = sx - ix;
                    double fy = sy - iy;
                    double w00 = (1 - fx) * (1 - fy);
                    double w10 = fx * (1 - fy);
                    double w01 = (1 - fx) * fy;
                    double w11 = fx * fy;

                    int s00 = (iy * srcW + ix) * 4;
                    int s10 = s00 + 4;
                    int s01 = s00 + srcW * 4;
                    int s11 = s01 + 4;

                    int dIdx = row + x * 4;
                    dst[dIdx] = (byte)(src[s00] * w00 + src[s10] * w10 + src[s01] * w01 + src[s11] * w11 + 0.5);
                    dst[dIdx + 1] = (byte)(src[s00 + 1] * w00 + src[s10 + 1] * w10 + src[s01 + 1] * w01 + src[s11 + 1] * w11 + 0.5);
                    dst[dIdx + 2] = (byte)(src[s00 + 2] * w00 + src[s10 + 2] * w10 + src[s01 + 2] * w01 + src[s11 + 2] * w11 + 0.5);
                    dst[dIdx + 3] = 255;
                }
            }

            return dst;
        }

        private static byte[] ResizeBilinear(
            byte[] src,
            int srcW,
            int srcH,
            int targetW,
            int targetH,
            out int dstW,
            out int dstH,
            CancellationToken cancellationToken)
        {
            dstW = Math.Max(1, targetW);
            dstH = Math.Max(1, targetH);
            byte[] dst = new byte[checked(dstW * dstH * 4)];
            double scaleX = (double)srcW / dstW;
            double scaleY = (double)srcH / dstH;

            for (int y = 0; y < dstH; y++)
            {
                if ((y & 63) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                double sy = (y + 0.5) * scaleY - 0.5;
                int y0 = Math.Max(0, Math.Min(srcH - 1, (int)Math.Floor(sy)));
                int y1 = Math.Min(srcH - 1, y0 + 1);
                double fy = Math.Max(0.0, sy - y0);

                int row = y * dstW * 4;
                for (int x = 0; x < dstW; x++)
                {
                    double sx = (x + 0.5) * scaleX - 0.5;
                    int x0 = Math.Max(0, Math.Min(srcW - 1, (int)Math.Floor(sx)));
                    int x1 = Math.Min(srcW - 1, x0 + 1);
                    double fx = Math.Max(0.0, sx - x0);

                    double w00 = (1 - fx) * (1 - fy);
                    double w10 = fx * (1 - fy);
                    double w01 = (1 - fx) * fy;
                    double w11 = fx * fy;

                    int s00 = (y0 * srcW + x0) * 4;
                    int s10 = (y0 * srcW + x1) * 4;
                    int s01 = (y1 * srcW + x0) * 4;
                    int s11 = (y1 * srcW + x1) * 4;

                    int d = row + x * 4;
                    dst[d] = (byte)(src[s00] * w00 + src[s10] * w10 + src[s01] * w01 + src[s11] * w11 + 0.5);
                    dst[d + 1] = (byte)(src[s00 + 1] * w00 + src[s10 + 1] * w10 + src[s01 + 1] * w01 + src[s11 + 1] * w11 + 0.5);
                    dst[d + 2] = (byte)(src[s00 + 2] * w00 + src[s10 + 2] * w10 + src[s01 + 2] * w01 + src[s11 + 2] * w11 + 0.5);
                    dst[d + 3] = 255;
                }
            }
            return dst;
        }

        private static byte[] ResizeNearest(
            byte[] src,
            int srcW,
            int srcH,
            int targetW,
            int targetH,
            out int dstW,
            out int dstH,
            CancellationToken cancellationToken)
        {
            dstW = Math.Max(1, targetW);
            dstH = Math.Max(1, targetH);
            byte[] dst = new byte[checked(dstW * dstH * 4)];

            for (int y = 0; y < dstH; y++)
            {
                if ((y & 63) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                int sy = Math.Min(srcH - 1, (int)((long)y * srcH / dstH));
                int dstRow = y * dstW * 4;
                int srcRow = sy * srcW * 4;
                for (int x = 0; x < dstW; x++)
                {
                    int sx = Math.Min(srcW - 1, (int)((long)x * srcW / dstW));
                    int s = srcRow + sx * 4;
                    int d = dstRow + x * 4;
                    dst[d] = src[s];
                    dst[d + 1] = src[s + 1];
                    dst[d + 2] = src[s + 2];
                    dst[d + 3] = 255;
                }
            }
            return dst;
        }
    }
}
