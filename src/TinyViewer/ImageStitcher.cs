using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer
{
    internal enum StitchLayoutMode
    {
        Horizontal = 0,
        Vertical = 1,
        Grid = 2
    }

    internal enum StitchAlignment
    {
        Start = 0,
        Center = 1,
        End = 2
    }

    internal sealed class StitchInputItem
    {
        internal string FilePath { get; set; }
        internal string FileName => string.IsNullOrEmpty(FilePath) ? "" : Path.GetFileName(FilePath);
        internal int OriginalWidth { get; set; }
        internal int OriginalHeight { get; set; }
        internal int Orientation { get; set; } = 1;
        internal int DisplayWidth { get; set; }
        internal int DisplayHeight { get; set; }
        internal string Format { get; set; } = "";
        internal bool IsAnimated { get; set; }
        internal int FrameCount { get; set; } = 1;
        /// <summary>1-based frame number for animated inputs (defaults to 1).</summary>
        internal int SelectedFrameNumber { get; set; } = 1;
        internal bool IsValid { get; set; }
        internal string ValidationError { get; set; }
        internal FileIdentitySnapshot FileIdentity { get; set; }

        internal static StitchInputItem Inspect(string filePath)
        {
            var item = new StitchInputItem
            {
                FilePath = string.IsNullOrWhiteSpace(filePath) ? "" : ImageFiles.Canonical(filePath)
            };

            if (string.IsNullOrWhiteSpace(item.FilePath))
            {
                item.IsValid = false;
                item.ValidationError = "文件路径为空。";
                return item;
            }

            string access = ImageFiles.Access(item.FilePath);
            if (!File.Exists(access))
            {
                item.IsValid = false;
                item.ValidationError = "文件不存在或已被移除。";
                return item;
            }

            if (!FileIdentitySnapshot.TryCapture(item.FilePath, out FileIdentitySnapshot identity))
            {
                item.IsValid = false;
                item.ValidationError = "无法访问文件。";
                return item;
            }
            item.FileIdentity = identity;

            try
            {
                if (ImageFiles.IsCoreExtension(item.FilePath))
                {
                    InspectCoreWic(access, item);
                }
                else
                {
                    InspectViaStaticDecode(item.FilePath, item);
                }
            }
            catch (MissingDecoderPluginException ex)
            {
                item.IsValid = false;
                item.ValidationError = ex.Message;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                item.IsValid = false;
                item.ValidationError = $"文件已损坏或不受支持（{ex.Message}）";
            }

            return item;
        }

        private static void InspectCoreWic(string accessPath, StitchInputItem item)
        {
            using var stream = new FileStream(accessPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);

            if (decoder.Frames.Count == 0)
            {
                throw new InvalidDataException("图片不包含任何有效帧。");
            }

            BitmapFrame first = decoder.Frames[0];
            bool isGif = decoder is GifBitmapDecoder;
            bool isWebp = !isGif && decoder.CodecInfo != null &&
                          (decoder.CodecInfo.ContainerFormat == StaticImage.WebpContainerFormat ||
                           (decoder.CodecInfo.MimeTypes?.IndexOf("image/webp", StringComparison.OrdinalIgnoreCase) ?? -1) >= 0);

            if ((isGif || isWebp) && decoder.Frames.Count > 1)
            {
                int cw = isGif
                    ? ReadMetadataInt(decoder.Metadata, "/logscrdesc/Width", first.PixelWidth)
                    : first.PixelWidth;
                int ch = isGif
                    ? ReadMetadataInt(decoder.Metadata, "/logscrdesc/Height", first.PixelHeight)
                    : first.PixelHeight;
                if (cw <= 0 || ch <= 0)
                {
                    throw new InvalidDataException("动图尺寸无效。");
                }
                // Force decode probe on first frame to catch corrupt streams early.
                var probe = new byte[Math.Max(16, (first.Format.BitsPerPixel + 7) / 8)];
                first.CopyPixels(new Int32Rect(0, 0, 1, 1), probe, probe.Length, 0);

                item.OriginalWidth = cw;
                item.OriginalHeight = ch;
                item.Orientation = 1;
                item.DisplayWidth = cw;
                item.DisplayHeight = ch;
                item.Format = isGif ? "GIF" : "WebP";
                item.IsAnimated = true;
                item.FrameCount = decoder.Frames.Count;
                item.SelectedFrameNumber = 1;
                item.IsValid = true;
                return;
            }

            int rawW = first.PixelWidth;
            int rawH = first.PixelHeight;
            if (rawW <= 0 || rawH <= 0)
            {
                throw new InvalidDataException("图片尺寸无效。");
            }

            // Probe one pixel so truncated/corrupt files are rejected before stitch.
            var pixelProbe = new byte[Math.Max(16, (first.Format.BitsPerPixel + 7) / 8)];
            first.CopyPixels(new Int32Rect(0, 0, 1, 1), pixelProbe, pixelProbe.Length, 0);

            string fmt = decoder switch
            {
                JpegBitmapDecoder => "JPG",
                PngBitmapDecoder => "PNG",
                BmpBitmapDecoder => "BMP",
                GifBitmapDecoder => "GIF",
                _ => isWebp ? "WebP" : "图片"
            };
            int orient = fmt switch
            {
                "JPG" => ReadExifOrientation(first, "/app1/ifd/{ushort=274}"),
                "WebP" => ReadExifOrientation(first, "/ifd/{ushort=274}"),
                _ => 1
            };

            OrientationTransformMath.GetDisplayDimensions(rawW, rawH, orient, default, out int dw, out int dh);
            item.OriginalWidth = dw;
            item.OriginalHeight = dh;
            item.Orientation = orient;
            item.DisplayWidth = dw;
            item.DisplayHeight = dh;
            item.Format = fmt;
            item.IsAnimated = false;
            item.FrameCount = 1;
            item.SelectedFrameNumber = 1;
            item.IsValid = true;
        }

        private static void InspectViaStaticDecode(string canonicalPath, StitchInputItem item)
        {
            using StaticImage img = StaticImage.Decode(canonicalPath, 256, 256, CancellationToken.None, allowAnimation: true);
            if (img == null || img.Width <= 0 || img.Height <= 0)
            {
                throw new InvalidDataException("无法解码该图片。");
            }
            item.OriginalWidth = img.Width;
            item.OriginalHeight = img.Height;
            item.Orientation = OrientationTransformMath.NormalizeExifOrientation(img.Orientation);
            item.DisplayWidth = img.Width;
            item.DisplayHeight = img.Height;
            item.Format = img.Format ?? "";
            item.IsAnimated = img.IsAnimated;
            item.FrameCount = img.Animation?.FrameCount ?? 1;
            item.SelectedFrameNumber = 1;
            item.IsValid = true;
        }

        private static int ReadExifOrientation(BitmapFrame frame, string query)
        {
            try
            {
                if (frame.Metadata is BitmapMetadata meta && meta.GetQuery(query) is ushort value && value is >= 1 and <= 8)
                {
                    return value;
                }
            }
            catch (Exception)
            {
            }
            return 1;
        }

        private static int ReadMetadataInt(ImageMetadata metadata, string query, int fallback)
        {
            try
            {
                if (metadata is BitmapMetadata bmp && bmp.GetQuery(query) is object value)
                {
                    return Convert.ToInt32(value);
                }
            }
            catch (Exception)
            {
            }
            return fallback;
        }
    }

    internal sealed class StitchOptions
    {
        internal StitchLayoutMode LayoutMode { get; set; } = StitchLayoutMode.Horizontal;
        internal int GridColumns { get; set; } = 2;
        internal int Spacing { get; set; }
        internal StitchAlignment Alignment { get; set; } = StitchAlignment.Center;
        internal bool UniformSizing { get; set; }
        internal bool TransparentBackground { get; set; } = true;
        internal Color BackgroundColor { get; set; } = Colors.White;
        internal OutputFormat OutputFormat { get; set; } = OutputFormat.PNG;
        internal int JpegQuality { get; set; } = 90;
        internal string OutputPath { get; set; } = "";
        internal bool ScaleDownToSafeLimit { get; set; }
    }

    internal sealed class StitchPlacement
    {
        internal int InputIndex { get; set; }
        internal int DestX { get; set; }
        internal int DestY { get; set; }
        internal int DestWidth { get; set; }
        internal int DestHeight { get; set; }
    }

    internal sealed class StitchLayoutPlan
    {
        internal const int MaxSingleEdge = 65535;
        internal const long MaxSafePixels = OutputOptions.PixelLimit;

        internal bool IsValid => string.IsNullOrEmpty(ErrorMessage) && (!ExceedsSafeLimit || AppliedScaleDown);
        internal string ErrorMessage { get; set; }
        internal long RawTotalWidth { get; set; }
        internal long RawTotalHeight { get; set; }
        internal bool HasOverflow { get; set; }
        internal bool ExceedsSafeLimit { get; set; }
        internal bool AppliedScaleDown { get; set; }
        internal double ScaleFactor { get; set; } = 1.0;
        internal int SafeScaledWidth { get; set; }
        internal int SafeScaledHeight { get; set; }
        internal int OutputWidth { get; set; }
        internal int OutputHeight { get; set; }
        internal IReadOnlyList<StitchPlacement> Placements { get; set; } = Array.Empty<StitchPlacement>();

        internal static StitchLayoutPlan Compute(IReadOnlyList<StitchInputItem> inputs, StitchOptions options)
        {
            var plan = new StitchLayoutPlan();
            if (options == null)
            {
                plan.ErrorMessage = "拼接参数无效。";
                return plan;
            }
            if (inputs == null || inputs.Count < 2)
            {
                plan.ErrorMessage = "请至少添加 2 张图片进行拼接。";
                return plan;
            }
            if (options.Spacing < 0)
            {
                plan.ErrorMessage = "间距不能为负数。";
                return plan;
            }
            if (options.LayoutMode == StitchLayoutMode.Grid && options.GridColumns < 1)
            {
                plan.ErrorMessage = "网格列数必须为大于等于 1 的整数。";
                return plan;
            }

            // Strict validation: never implicitly skip invalid/corrupt/missing inputs.
            for (int i = 0; i < inputs.Count; i++)
            {
                StitchInputItem item = inputs[i];
                if (item == null || !item.IsValid || item.DisplayWidth <= 0 || item.DisplayHeight <= 0)
                {
                    string name = item?.FileName ?? $"#{i + 1}";
                    string err = item?.ValidationError ?? "文件无效";
                    plan.ErrorMessage = $"输入图片「{name}」不可用：{err}（已阻止拼接，不会自动跳过）。";
                    return plan;
                }
                if (item.IsAnimated && (item.SelectedFrameNumber < 1 || item.SelectedFrameNumber > item.FrameCount))
                {
                    plan.ErrorMessage = $"动图「{item.FileName}」帧号无效（应在 1–{item.FrameCount} 之间）。";
                    return plan;
                }
            }

            int count = inputs.Count;
            long spacing = options.Spacing;

            var rawX = new long[count];
            var rawY = new long[count];
            var rawW = new long[count];
            var rawH = new long[count];
            long totalW = 0;
            long totalH = 0;

            try
            {
                checked
                {
                    if (options.LayoutMode == StitchLayoutMode.Horizontal)
                    {
                        long targetH = 0;
                        for (int i = 0; i < count; i++)
                        {
                            if (inputs[i].DisplayHeight > targetH) targetH = inputs[i].DisplayHeight;
                        }

                        long cursorX = 0;
                        for (int i = 0; i < count; i++)
                        {
                            long iw = inputs[i].DisplayWidth;
                            long ih = inputs[i].DisplayHeight;
                            if (options.UniformSizing && ih != targetH)
                            {
                                iw = Math.Max(1L, (long)Math.Round(iw * ((double)targetH / ih), MidpointRounding.AwayFromZero));
                                ih = targetH;
                            }
                            rawW[i] = iw;
                            rawH[i] = ih;
                            rawX[i] = cursorX;
                            rawY[i] = AlignOffset(targetH, ih, options.Alignment);
                            cursorX += iw;
                            if (i < count - 1) cursorX += spacing;
                        }
                        totalW = cursorX;
                        totalH = targetH;
                    }
                    else if (options.LayoutMode == StitchLayoutMode.Vertical)
                    {
                        long targetW = 0;
                        for (int i = 0; i < count; i++)
                        {
                            if (inputs[i].DisplayWidth > targetW) targetW = inputs[i].DisplayWidth;
                        }

                        long cursorY = 0;
                        for (int i = 0; i < count; i++)
                        {
                            long iw = inputs[i].DisplayWidth;
                            long ih = inputs[i].DisplayHeight;
                            if (options.UniformSizing && iw != targetW)
                            {
                                ih = Math.Max(1L, (long)Math.Round(ih * ((double)targetW / iw), MidpointRounding.AwayFromZero));
                                iw = targetW;
                            }
                            rawW[i] = iw;
                            rawH[i] = ih;
                            rawX[i] = AlignOffset(targetW, iw, options.Alignment);
                            rawY[i] = cursorY;
                            cursorY += ih;
                            if (i < count - 1) cursorY += spacing;
                        }
                        totalW = targetW;
                        totalH = cursorY;
                    }
                    else // Grid
                    {
                        int cols = Math.Min(options.GridColumns, count);
                        int rows = (count + cols - 1) / cols;
                        var colWidths = new long[cols];
                        var rowHeights = new long[rows];

                        if (options.UniformSizing)
                        {
                            long maxW = 0, maxH = 0;
                            for (int i = 0; i < count; i++)
                            {
                                if (inputs[i].DisplayWidth > maxW) maxW = inputs[i].DisplayWidth;
                                if (inputs[i].DisplayHeight > maxH) maxH = inputs[i].DisplayHeight;
                            }
                            for (int c = 0; c < cols; c++) colWidths[c] = maxW;
                            for (int r = 0; r < rows; r++) rowHeights[r] = maxH;

                            for (int i = 0; i < count; i++)
                            {
                                double s = Math.Min((double)maxW / inputs[i].DisplayWidth, (double)maxH / inputs[i].DisplayHeight);
                                rawW[i] = Math.Max(1L, Math.Min(maxW, (long)Math.Round(inputs[i].DisplayWidth * s, MidpointRounding.AwayFromZero)));
                                rawH[i] = Math.Max(1L, Math.Min(maxH, (long)Math.Round(inputs[i].DisplayHeight * s, MidpointRounding.AwayFromZero)));
                            }
                        }
                        else
                        {
                            for (int i = 0; i < count; i++)
                            {
                                int r = i / cols;
                                int c = i % cols;
                                rawW[i] = inputs[i].DisplayWidth;
                                rawH[i] = inputs[i].DisplayHeight;
                                if (rawW[i] > colWidths[c]) colWidths[c] = rawW[i];
                                if (rawH[i] > rowHeights[r]) rowHeights[r] = rawH[i];
                            }
                        }

                        var colX = new long[cols];
                        long cx = 0;
                        for (int c = 0; c < cols; c++)
                        {
                            colX[c] = cx;
                            cx += colWidths[c];
                            if (c < cols - 1) cx += spacing;
                        }
                        totalW = cx;

                        var rowY = new long[rows];
                        long cy = 0;
                        for (int r = 0; r < rows; r++)
                        {
                            rowY[r] = cy;
                            cy += rowHeights[r];
                            if (r < rows - 1) cy += spacing;
                        }
                        totalH = cy;

                        for (int i = 0; i < count; i++)
                        {
                            int r = i / cols;
                            int c = i % cols;
                            rawX[i] = colX[c] + AlignOffset(colWidths[c], rawW[i], options.Alignment);
                            rawY[i] = rowY[r] + AlignOffset(rowHeights[r], rawH[i], options.Alignment);
                        }
                    }
                }
            }
            catch (OverflowException)
            {
                plan.HasOverflow = true;
                plan.ExceedsSafeLimit = true;
                plan.ErrorMessage = "预计拼接尺寸发生算术溢出，请减少图片数量、缩小间距或改用其他布局。";
                return plan;
            }

            plan.RawTotalWidth = totalW;
            plan.RawTotalHeight = totalH;

            bool exceedsEdge = totalW > MaxSingleEdge || totalH > MaxSingleEdge;
            bool exceedsPixels = totalW > 0 && totalH > MaxSafePixels / totalW;
            plan.ExceedsSafeLimit = exceedsEdge || exceedsPixels;

            if (plan.ExceedsSafeLimit)
            {
                ComputeSafeScaledDimensions(totalW, totalH, out int sw, out int sh, out double scale);
                plan.SafeScaledWidth = sw;
                plan.SafeScaledHeight = sh;
                plan.ScaleFactor = scale;

                if (!options.ScaleDownToSafeLimit)
                {
                    plan.OutputWidth = 0;
                    plan.OutputHeight = 0;
                    return plan;
                }

                plan.AppliedScaleDown = true;
                plan.OutputWidth = sw;
                plan.OutputHeight = sh;

                double sx = (double)sw / totalW;
                double sy = (double)sh / totalH;
                var scaledPlacements = new StitchPlacement[count];
                for (int i = 0; i < count; i++)
                {
                    int dx = Math.Max(0, Math.Min(sw - 1, (int)Math.Round(rawX[i] * sx, MidpointRounding.AwayFromZero)));
                    int dy = Math.Max(0, Math.Min(sh - 1, (int)Math.Round(rawY[i] * sy, MidpointRounding.AwayFromZero)));
                    int dw = Math.Max(1, (int)Math.Round(rawW[i] * sx, MidpointRounding.AwayFromZero));
                    int dh = Math.Max(1, (int)Math.Round(rawH[i] * sy, MidpointRounding.AwayFromZero));
                    if (dx + dw > sw) dw = Math.Max(1, sw - dx);
                    if (dy + dh > sh) dh = Math.Max(1, sh - dy);
                    scaledPlacements[i] = new StitchPlacement
                    {
                        InputIndex = i,
                        DestX = dx,
                        DestY = dy,
                        DestWidth = dw,
                        DestHeight = dh
                    };
                }
                plan.Placements = scaledPlacements;
                return plan;
            }

            plan.OutputWidth = (int)totalW;
            plan.OutputHeight = (int)totalH;
            plan.SafeScaledWidth = plan.OutputWidth;
            plan.SafeScaledHeight = plan.OutputHeight;
            plan.ScaleFactor = 1.0;

            var placements = new StitchPlacement[count];
            for (int i = 0; i < count; i++)
            {
                placements[i] = new StitchPlacement
                {
                    InputIndex = i,
                    DestX = (int)rawX[i],
                    DestY = (int)rawY[i],
                    DestWidth = (int)rawW[i],
                    DestHeight = (int)rawH[i]
                };
            }
            plan.Placements = placements;
            return plan;
        }

        private static long AlignOffset(long containerSpan, long itemSpan, StitchAlignment alignment)
        {
            long diff = Math.Max(0L, containerSpan - itemSpan);
            return alignment switch
            {
                StitchAlignment.Start => 0L,
                StitchAlignment.End => diff,
                _ => diff / 2L
            };
        }

        private static void ComputeSafeScaledDimensions(long rawW, long rawH, out int safeW, out int safeH, out double scale)
        {
            scale = 1.0;
            if (rawW > MaxSingleEdge) scale = Math.Min(scale, (double)MaxSingleEdge / rawW);
            if (rawH > MaxSingleEdge) scale = Math.Min(scale, (double)MaxSingleEdge / rawH);

            double w = rawW * scale;
            double h = rawH * scale;
            if (w * h > MaxSafePixels)
            {
                scale *= Math.Sqrt(MaxSafePixels / (w * h));
            }

            safeW = Math.Max(1, Math.Min(MaxSingleEdge, (int)Math.Floor(rawW * scale)));
            safeH = Math.Max(1, Math.Min(MaxSingleEdge, (int)Math.Floor(rawH * scale)));
            while ((long)safeW * safeH > MaxSafePixels)
            {
                if (safeW >= safeH && safeW > 1) safeW--;
                else if (safeH > 1) safeH--;
                else break;
            }
        }
    }

    internal static class StitchEngine
    {
        internal static StitchLayoutPlan Execute(
            IReadOnlyList<StitchInputItem> inputs,
            StitchOptions options,
            CancellationToken cancellationToken,
            IProgress<int> progress = null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (inputs == null || inputs.Count < 2)
            {
                throw new InvalidOperationException("请至少选择 2 张图片进行拼接。");
            }

            // Re-inspect and verify every input strictly before decoding/allocating; never implicitly skip.
            var verifiedInputs = new StitchInputItem[inputs.Count];
            for (int i = 0; i < inputs.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StitchInputItem original = inputs[i] ?? throw new InvalidOperationException($"第 {i + 1} 项输入为空。");
                StitchInputItem fresh = StitchInputItem.Inspect(original.FilePath);
                if (!fresh.IsValid)
                {
                    throw new IOException($"输入图片「{original.FileName}」无法读取或已损坏：{fresh.ValidationError}（已中止拼接，未跳过输入）。");
                }
                if (fresh.IsAnimated)
                {
                    if (original.SelectedFrameNumber < 1 || original.SelectedFrameNumber > fresh.FrameCount)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(inputs),
                            $"动图「{fresh.FileName}」所选帧号 {original.SelectedFrameNumber} 超出范围（1–{fresh.FrameCount}）。");
                    }
                    fresh.SelectedFrameNumber = original.SelectedFrameNumber;
                }
                verifiedInputs[i] = fresh;
            }

            StitchLayoutPlan plan = StitchLayoutPlan.Compute(verifiedInputs, options);
            if (!plan.IsValid)
            {
                if (plan.ExceedsSafeLimit && !options.ScaleDownToSafeLimit)
                {
                    throw new InvalidOperationException(
                        $"预计拼接尺寸（{plan.RawTotalWidth} × {plan.RawTotalHeight} px）超出安全上限（单边 65535 / 6400 万像素）。请勾选等比缩小至 {plan.SafeScaledWidth} × {plan.SafeScaledHeight} px 或取消。");
                }
                throw new InvalidOperationException(plan.ErrorMessage ?? "拼接参数无效。");
            }

            int outW = plan.OutputWidth;
            int outH = plan.OutputHeight;
            OutputOptions.CheckSize(outW, outH);

            bool transparentBg = options.TransparentBackground &&
                                 options.OutputFormat is OutputFormat.PNG or OutputFormat.TIFF;

            int outStride = checked(outW * 4);
            byte[] canvas = new byte[checked(outStride * outH)];

            if (!transparentBg)
            {
                Color bg = options.BackgroundColor;
                for (int i = 0; i < canvas.Length; i += 4)
                {
                    canvas[i] = bg.B;
                    canvas[i + 1] = bg.G;
                    canvas[i + 2] = bg.R;
                    canvas[i + 3] = 255;
                }
            }

            // Decode and composite strictly one input at a time to keep memory footprint bounded.
            for (int pIdx = 0; pIdx < plan.Placements.Count; pIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StitchPlacement placement = plan.Placements[pIdx];
                StitchInputItem item = verifiedInputs[placement.InputIndex];

                BitmapSource decoded;
                try
                {
                    decoded = DecodeInputAtFullResolution(item, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    throw new IOException($"解码输入图片「{item.FileName}」失败：{ex.Message}（已中止拼接，未跳过输入）。", ex);
                }

                if (decoded == null)
                {
                    throw new IOException($"解码输入图片「{item.FileName}」返回空图像（已中止拼接）。");
                }

                BitmapSource scaled = decoded;
                if (decoded.PixelWidth != placement.DestWidth || decoded.PixelHeight != placement.DestHeight)
                {
                    var transform = new ScaleTransform(
                        (double)placement.DestWidth / decoded.PixelWidth,
                        (double)placement.DestHeight / decoded.PixelHeight);
                    var transformed = new TransformedBitmap(decoded, transform);
                    transformed.Freeze();
                    scaled = transformed;
                }

                CompositeIntoCanvas(
                    canvas,
                    outW,
                    outH,
                    scaled,
                    placement.DestX,
                    placement.DestY,
                    placement.DestWidth,
                    placement.DestHeight,
                    transparentBg,
                    options.BackgroundColor,
                    cancellationToken);

                progress?.Report(pIdx + 1);
            }

            cancellationToken.ThrowIfCancellationRequested();
            BitmapSource stitched = BitmapSource.Create(
                outW, outH, 96, 96, PixelFormats.Bgra32, null, canvas, outStride);
            stitched.Freeze();
            progress?.Report(verifiedInputs.Length + 1);

            string[] protectedPaths = verifiedInputs
                .Select(i => i.FilePath)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var outputOptions = new OutputOptions
            {
                Format = options.OutputFormat,
                Width = outW,
                Height = outH,
                Quality = Math.Max(10, Math.Min(100, options.JpegQuality)),
                ApplyView = false,
                KeepMetadata = false,
                Background = options.BackgroundColor,
                Path = options.OutputPath
            };

            OutputEncoder.Save(stitched, outputOptions, source: null, token: cancellationToken, protectedPaths: protectedPaths);
            progress?.Report(verifiedInputs.Length + 2);
            return plan;
        }

        private static BitmapSource DecodeInputAtFullResolution(StitchInputItem item, CancellationToken token)
        {
            if (item.IsAnimated)
            {
                using var reader = IndependentAnimationFrameReader.Open(
                    item.FilePath,
                    expectedIdentity: item.FileIdentity,
                    maxCanvasPixels: OutputOptions.PixelLimit,
                    cancellationToken: token);
                int frameIdx = Math.Max(0, Math.Min(reader.FrameCount - 1, item.SelectedFrameNumber - 1));
                return reader.ReadFrame(frameIdx, default, null, token);
            }

            var snapshot = new ImageOutputSnapshot(
                item.FilePath,
                item.FileIdentity,
                item.OriginalWidth,
                item.OriginalHeight,
                item.Orientation,
                item.Format,
                isAnimated: false,
                frameIndex: 0,
                frameCount: 1,
                viewTransform: default,
                imageVersion: 0);

            OutputImageResult result = ImageOutputService.DecodeFullResolutionAsync(
                snapshot,
                new OutputDecodeOptions
                {
                    ApplyExifOrientation = true,
                    ApplyViewTransform = false,
                    VerifySourceIdentity = true,
                    MaxOutputPixels = OutputOptions.PixelLimit,
                    AllowPreviewFallback = false
                },
                token).GetAwaiter().GetResult();

            return result?.Bitmap;
        }

        private static void CompositeIntoCanvas(
            byte[] canvas,
            int canvasW,
            int canvasH,
            BitmapSource source,
            int destX,
            int destY,
            int destW,
            int destH,
            bool transparentBackground,
            Color backgroundColor,
            CancellationToken token)
        {
            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int copyW = Math.Min(destW, Math.Min(bgra.PixelWidth, canvasW - destX));
            int copyH = Math.Min(destH, Math.Min(bgra.PixelHeight, canvasH - destY));
            if (copyW <= 0 || copyH <= 0)
            {
                return;
            }

            int srcStride = checked(copyW * 4);
            int chunkRows = Math.Min(copyH, Math.Max(1, 262144 / Math.Max(4, srcStride)));
            byte[] buffer = new byte[checked(srcStride * chunkRows)];
            int dstStride = canvasW * 4;

            for (int y = 0; y < copyH; y += chunkRows)
            {
                token.ThrowIfCancellationRequested();
                int rows = Math.Min(chunkRows, copyH - y);
                bgra.CopyPixels(new Int32Rect(0, y, copyW, rows), buffer, srcStride, 0);

                for (int r = 0; r < rows; r++)
                {
                    int srcRow = r * srcStride;
                    int dstRow = (destY + y + r) * dstStride + destX * 4;

                    if (transparentBackground)
                    {
                        Buffer.BlockCopy(buffer, srcRow, canvas, dstRow, copyW * 4);
                    }
                    else
                    {
                        for (int x = 0; x < copyW; x++)
                        {
                            int s = srcRow + x * 4;
                            int d = dstRow + x * 4;
                            byte a = buffer[s + 3];
                            if (a == 255)
                            {
                                canvas[d] = buffer[s];
                                canvas[d + 1] = buffer[s + 1];
                                canvas[d + 2] = buffer[s + 2];
                                canvas[d + 3] = 255;
                            }
                            else if (a > 0)
                            {
                                int inv = 255 - a;
                                canvas[d] = (byte)((buffer[s] * a + backgroundColor.B * inv + 127) / 255);
                                canvas[d + 1] = (byte)((buffer[s + 1] * a + backgroundColor.G * inv + 127) / 255);
                                canvas[d + 2] = (byte)((buffer[s + 2] * a + backgroundColor.R * inv + 127) / 255);
                                canvas[d + 3] = 255;
                            }
                        }
                    }
                }
            }
        }
    }
}
