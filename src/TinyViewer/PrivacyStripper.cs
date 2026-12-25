using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyViewer
{
    internal enum PrivacyCleanMode
    {
        StripAllPrivacy = 0,
        StripLocationOnly = 1
    }

    internal enum PrivacyVerificationStatus
    {
        VerifiedClean = 0,
        ResidualDetected = 1,
        Unverifiable = 2,
        UnsupportedFormat = 3
    }

    internal sealed class PrivacyCleanOptions
    {
        internal PrivacyCleanMode Mode { get; set; } = PrivacyCleanMode.StripAllPrivacy;
        internal OutputFormat OutputFormat { get; set; } = OutputFormat.PNG;
        /// <summary>可选：若显式指定不受支持的扩展名/格式，后端将明确拒绝，绝不虚假声称清理成功。</summary>
        internal string RequestedFormatOverride { get; set; }
        internal int Quality { get; set; } = 92;
        internal Color MatteBackground { get; set; } = Colors.White;
        internal string TargetPath { get; set; }
        internal bool ConfirmAnimatedSingleFrame { get; set; }
        internal bool PreserveColorProfile { get; set; } = true;

        internal string Extension => OutputFormat switch
        {
            OutputFormat.JPEG => ".jpg",
            OutputFormat.TIFF => ".tif",
            OutputFormat.BMP => ".bmp",
            _ => ".png"
        };
    }

    internal sealed class PrivacyCleanResult
    {
        internal bool Success => VerificationStatus == PrivacyVerificationStatus.VerifiedClean;
        internal string TargetPath { get; set; }
        internal PrivacyVerificationStatus VerificationStatus { get; set; }
        internal string VerificationTitle { get; set; }
        internal string VerificationSummary { get; set; }
        internal bool ColorProfilePreserved { get; set; }
        internal string ColorProfileNote { get; set; }
        internal string ReencodeNote { get; set; }
        internal IReadOnlyList<PrivacyFieldItem> RemainingTargetItems { get; set; } = Array.Empty<PrivacyFieldItem>();
        internal IReadOnlyList<PrivacyFieldItem> PreservedNonLocationItems { get; set; } = Array.Empty<PrivacyFieldItem>();
        internal PrivacyInspectionReport PostWriteReport { get; set; }
    }

    /// <summary>
    /// B06 EXIF 清除与隐私副本生成器：
    /// 1) 默认生成新副本（经 SafeFileWriter 严禁覆盖原文件）；
    /// 2) 像素先按 EXIF 方向摆正并移除方向标签，避免二次旋转；
    /// 3) 支持「清除全部可识别隐私」与「仅清理定位信息」两种模式；
    /// 4) 写出后强制使用独立 PrivacyInspector 重读验证，存在残留或无法验证绝不声称全部清理成功。
    /// </summary>
    internal static class PrivacyStripper
    {
        // Whitelisted non-location shooting metadata tags (strictly excludes GPS, Orientation 274, Thumbnail, XMP, IPTC, Serials).
        private static readonly int[] NonLocationExifTags =
        {
            271,   // Make
            272,   // Model
            305,   // Software
            306,   // DateTime
            315,   // Artist
            33432, // Copyright
            33434, // ExposureTime
            33437, // FNumber
            34850, // ExposureProgram
            34855, // ISOSpeedRatings
            36867, // DateTimeOriginal
            36868, // DateTimeDigitized
            37377, // ShutterSpeedValue
            37378, // ApertureValue
            37380, // ExposureBiasValue
            37383, // MeteringMode
            37385, // Flash
            37386, // FocalLength
            40961, // ColorSpace
            41987, // WhiteBalance
            41989, // FocalLengthIn35mmFilm
            42035, // LensMake
            42036  // LensModel
        };

        internal static bool IsSupportedOutputExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension)) return false;
            string ext = extension.Trim().ToLowerInvariant();
            if (!ext.StartsWith(".", StringComparison.Ordinal)) ext = "." + ext;
            return ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".tif" or ".tiff";
        }

        internal static OutputFormat SuggestDefaultOutputFormat(string actualFormat) =>
            (actualFormat ?? "").ToUpperInvariant() switch
            {
                "JPEG" or "JPG" => OutputFormat.JPEG,
                "TIFF" or "TIF" => OutputFormat.TIFF,
                "BMP" => OutputFormat.BMP,
                _ => OutputFormat.PNG
            };

        internal static string BuildReencodeDescription(string sourceActualFormat, OutputFormat targetFormat, int jpegQuality) =>
            targetFormat switch
            {
                OutputFormat.JPEG => $"输出为 JPEG（质量 {jpegQuality}）：将发生有损重编码，画质可能略有变化。",
                OutputFormat.PNG => string.Equals(sourceActualFormat, "PNG", StringComparison.OrdinalIgnoreCase)
                    ? "输出为 PNG：无损重编码，像素无画质损失。"
                    : $"由 {sourceActualFormat} 转为 PNG：无损编码像素，无二次有损压缩。",
                OutputFormat.TIFF => "输出为 TIFF（ZIP 压缩）：无损重编码，像素无画质损失。",
                OutputFormat.BMP => "输出为 BMP：无损未压缩像素，文件体积可能增大。",
                _ => "不支持的输出格式。"
            };

        internal static PrivacyCleanResult CreatePrivacyCopy(
            ImageOutputSnapshot source,
            PrivacyCleanOptions options,
            CancellationToken cancellationToken = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (options == null) throw new ArgumentNullException(nameof(options));
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Refuse unsupported format overrides or mismatched unsupported target extensions.
            if (!string.IsNullOrWhiteSpace(options.RequestedFormatOverride) &&
                !IsSupportedOutputExtension(options.RequestedFormatOverride))
            {
                return new PrivacyCleanResult
                {
                    TargetPath = options.TargetPath,
                    VerificationStatus = PrivacyVerificationStatus.UnsupportedFormat,
                    VerificationTitle = "不支持的输出格式",
                    VerificationSummary = $"不支持写入或独立验证格式“{options.RequestedFormatOverride}”，已拒绝输出，未生成副本。"
                };
            }

            if (string.IsNullOrWhiteSpace(options.TargetPath))
            {
                throw new ArgumentException("目标路径不能为空。", nameof(options));
            }

            string targetExt = Path.GetExtension(options.TargetPath);
            if (!IsSupportedOutputExtension(targetExt))
            {
                return new PrivacyCleanResult
                {
                    TargetPath = options.TargetPath,
                    VerificationStatus = PrivacyVerificationStatus.UnsupportedFormat,
                    VerificationTitle = "不支持的输出格式",
                    VerificationSummary = $"目标扩展名“{targetExt}”不支持隐私清理写回与独立验证，仅支持 JPEG / PNG / TIFF / BMP。"
                };
            }

            // 2. Animated image explicit confirmation gate.
            if (source.IsAnimated && !options.ConfirmAnimatedSingleFrame)
            {
                throw new InvalidOperationException("当前图片为动图，隐私副本输出无法保留动画；请先明确确认“仅另存当前静态帧”。");
            }

            // 3. Verify original file has not changed.
            OutputEncoder.Verify(source);
            cancellationToken.ThrowIfCancellationRequested();

            // 4. Decode full-resolution pixels with EXIF orientation baked into pixels (never apply temp view rotation unless desired; orientation tag will be removed).
            OutputImageResult decoded = ImageOutputService.DecodeFullResolutionAsync(
                source,
                new OutputDecodeOptions
                {
                    ApplyExifOrientation = true,
                    ApplyViewTransform = false,
                    VerifySourceIdentity = true,
                    MaxOutputPixels = OutputOptions.PixelLimit
                },
                cancellationToken).GetAwaiter().GetResult();

            BitmapSource pixels = decoded.Bitmap;
            int expectedW = pixels.PixelWidth;
            int expectedH = pixels.PixelHeight;
            OutputOptions.CheckSize(expectedW, expectedH);

            cancellationToken.ThrowIfCancellationRequested();

            if (options.OutputFormat is OutputFormat.JPEG or OutputFormat.BMP)
            {
                pixels = OutputEncoder.Flatten(pixels, options.MatteBackground, cancellationToken);
            }

            // 5. Prepare RGB-compatible ICC color contexts (if requested and format supports it).
            ReadOnlyCollection<ColorContext> colorContexts = null;
            string iccName = null;
            bool colorProfileRequested = options.PreserveColorProfile && options.OutputFormat != OutputFormat.BMP;
            if (colorProfileRequested)
            {
                colorContexts = TryExtractRgbColorContexts(source.FilePath, out iccName);
            }

            // 6. Prepare clean metadata according to mode.
            BitmapMetadata outputMetadata = null;
            if (options.Mode == PrivacyCleanMode.StripLocationOnly &&
                options.OutputFormat is OutputFormat.JPEG or OutputFormat.TIFF)
            {
                outputMetadata = BuildNonLocationMetadata(source.FilePath, options.OutputFormat);
            }

            // 7. Write atomically via SafeFileWriter (strictly protecting original source file).
            bool iccPreserved = false;
            SafeFileWriter.WriteAtomic(
                options.TargetPath,
                stream =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (colorContexts != null && colorContexts.Count > 0)
                    {
                        try
                        {
                            EncodeFrame(stream, pixels, options, outputMetadata, colorContexts);
                            iccPreserved = true;
                            return;
                        }
                        catch (Exception)
                        {
                            // Fallback without ICC if WIC rejects the profile for this pixel format.
                            stream.SetLength(0);
                            stream.Position = 0;
                            iccPreserved = false;
                        }
                    }

                    EncodeFrame(stream, pixels, options, outputMetadata, colorContexts: null);
                },
                tempPath =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var verifyStream = File.OpenRead(ImageFiles.Access(tempPath));
                    var frame = BitmapDecoder.Create(verifyStream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                    if (frame.PixelWidth != expectedW || frame.PixelHeight != expectedH) return false;
                    frame.CopyPixels(new Int32Rect(0, expectedH - 1, 1, 1), new byte[16], 16, 0);
                    OutputEncoder.Verify(source);
                    return true;
                },
                protectedSourcePaths: new[] { source.FilePath },
                allowOverwriteExisting: false,
                cancellationToken: cancellationToken);

            // 8. Mandatory independent post-write re-read verification!
            PrivacyCleanResult verification = VerifyCleanedFile(options.TargetPath, options.Mode, cancellationToken);
            verification.ColorProfilePreserved = iccPreserved;
            verification.ColorProfileNote = iccPreserved
                ? $"已保留非隐私颜色配置（{iccName ?? "ICC"}）"
                : colorContexts != null && colorContexts.Count > 0
                    ? "原图 ICC 配置与目标编码不兼容，已按标准 sRGB 像素保存"
                    : "原图无嵌入 ICC 配置（或目标格式不支持），按标准 RGB 像素保存";
            verification.ReencodeNote = BuildReencodeDescription(source.Format, options.OutputFormat, options.Quality);
            return verification;
        }

        /// <summary>
        /// 独立重读目标文件验证清理结果。
        /// 严格红线：若目标字段仍有残留或容器/字段无法验证，绝不可返回 VerifiedClean！
        /// </summary>
        internal static PrivacyCleanResult VerifyCleanedFile(
            string targetPath,
            PrivacyCleanMode mode,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(ImageFiles.Access(targetPath)))
            {
                return new PrivacyCleanResult
                {
                    TargetPath = targetPath,
                    VerificationStatus = PrivacyVerificationStatus.Unverifiable,
                    VerificationTitle = "无法验证清理结果",
                    VerificationSummary = "目标文件不存在或无法重新读取，无法确认清理状态。"
                };
            }

            PrivacyInspectionReport report = PrivacyInspector.Inspect(targetPath, cancellationToken);
            if (report.Status == PrivacyInspectionStatus.UnavailableOrLimited)
            {
                return new PrivacyCleanResult
                {
                    TargetPath = targetPath,
                    VerificationStatus = PrivacyVerificationStatus.Unverifiable,
                    VerificationTitle = "无法验证清理结果",
                    VerificationSummary = $"独立重读检查受限（{report.StatusDetail}），不能判定为已全部清理。",
                    PostWriteReport = report
                };
            }

            var remainingTargets = new List<PrivacyFieldItem>();
            var preservedNonLocation = new List<PrivacyFieldItem>();

            if (report.ExifOrientation > 1)
            {
                remainingTargets.Add(new PrivacyFieldItem
                {
                    Category = PrivacyCategory.EmbeddedThumbnailAndOther,
                    Source = "EXIF",
                    Label = "方向标签未重置",
                    RawValue = $"Orientation={report.ExifOrientation}",
                    MaskedValue = $"Orientation={report.ExifOrientation}"
                });
            }

            if (mode == PrivacyCleanMode.StripAllPrivacy)
            {
                remainingTargets.AddRange(report.Items);
            }
            else
            {
                foreach (PrivacyFieldItem item in report.Items)
                {
                    bool isTargetToRemove =
                        item.Category == PrivacyCategory.GpsLocation ||
                        item.IsLocationRelated ||
                        (item.Category == PrivacyCategory.EmbeddedThumbnailAndOther && item.Label.Contains("缩略图"));

                    if (isTargetToRemove)
                    {
                        remainingTargets.Add(item);
                    }
                    else
                    {
                        preservedNonLocation.Add(item);
                    }
                }
            }

            if (remainingTargets.Count > 0)
            {
                string residualNames = string.Join("、", remainingTargets.Select(i => $"{i.Source}:{i.Label}").Distinct().Take(6));
                return new PrivacyCleanResult
                {
                    TargetPath = targetPath,
                    VerificationStatus = PrivacyVerificationStatus.ResidualDetected,
                    VerificationTitle = "验证发现残留字段",
                    VerificationSummary = $"独立重读检测到 {remainingTargets.Count} 项未清除的目标字段：{residualNames}。请勿将其视为已完全清理。",
                    RemainingTargetItems = remainingTargets,
                    PreservedNonLocationItems = preservedNonLocation,
                    PostWriteReport = report
                };
            }

            string cleanSummary = mode == PrivacyCleanMode.StripAllPrivacy
                ? $"独立重读验证通过：已清除全部可识别隐私元数据与方向标签（{report.CheckedScope}）。"
                : preservedNonLocation.Count > 0
                    ? $"独立重读验证通过：定位信息、嵌入缩略图与方向标签已全部清除，保留了 {preservedNonLocation.Count} 项非定位拍摄信息。"
                    : "独立重读验证通过：定位信息、嵌入缩略图与方向标签已全部清除。";

            return new PrivacyCleanResult
            {
                TargetPath = targetPath,
                VerificationStatus = PrivacyVerificationStatus.VerifiedClean,
                VerificationTitle = "已通过独立重读验证",
                VerificationSummary = cleanSummary,
                RemainingTargetItems = Array.Empty<PrivacyFieldItem>(),
                PreservedNonLocationItems = preservedNonLocation,
                PostWriteReport = report
            };
        }

        private static void EncodeFrame(
            Stream stream,
            BitmapSource pixels,
            PrivacyCleanOptions options,
            BitmapMetadata metadata,
            ReadOnlyCollection<ColorContext> colorContexts)
        {
            BitmapEncoder encoder = options.OutputFormat switch
            {
                OutputFormat.JPEG => new JpegBitmapEncoder { QualityLevel = Math.Max(10, Math.Min(100, options.Quality)) },
                OutputFormat.BMP => new BmpBitmapEncoder(),
                OutputFormat.TIFF => new TiffBitmapEncoder { Compression = TiffCompressOption.Zip },
                _ => new PngBitmapEncoder()
            };

            encoder.Frames.Add(BitmapFrame.Create(pixels, thumbnail: null, metadata: metadata, colorContexts: colorContexts));
            encoder.Save(stream);
        }

        private static ReadOnlyCollection<ColorContext> TryExtractRgbColorContexts(string path, out string iccName)
        {
            iccName = null;
            try
            {
                using var stream = new FileStream(ImageFiles.Access(path), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0) return null;
                BitmapFrame frame = decoder.Frames[0];
                if (frame.ColorContexts == null || frame.ColorContexts.Count == 0) return null;

                var valid = new List<ColorContext>();
                foreach (ColorContext ctx in frame.ColorContexts)
                {
                    try
                    {
                        using Stream s = ctx.OpenProfileStream();
                        if (s == null) continue;
                        byte[] header = new byte[128];
                        if (s.Read(header, 0, 128) < 128) continue;
                        // Only attach RGB-compatible ICC profiles to RGB/BGRA output pixels.
                        if (header[36] == 'a' && header[37] == 'c' && header[38] == 's' && header[39] == 'p' &&
                            header[16] == 'R' && header[17] == 'G' && header[18] == 'B' && header[19] == ' ')
                        {
                            s.Position = 0;
                            using var ms = new MemoryStream();
                            s.CopyTo(ms);
                            iccName ??= ImageDetails.ParseIccDescription(ms.ToArray());
                            valid.Add(ctx);
                        }
                    }
                    catch (Exception)
                    {
                    }
                }

                return valid.Count > 0 ? new ReadOnlyCollection<ColorContext>(valid) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static BitmapMetadata BuildNonLocationMetadata(string sourcePath, OutputFormat targetFormat)
        {
            try
            {
                using var stream = new FileStream(ImageFiles.Access(sourcePath), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.None);
                if (decoder.Frames.Count == 0 || decoder.Frames[0].Metadata is not BitmapMetadata input)
                {
                    return null;
                }

                bool targetJpeg = targetFormat == OutputFormat.JPEG;
                var output = new BitmapMetadata(targetJpeg ? "jpg" : "tiff");
                string fromRoot = decoder is JpegBitmapDecoder ? "/app1/ifd" : "/ifd";
                string toRoot = targetJpeg ? "/app1/ifd" : "/ifd";
                bool copiedAny = false;

                foreach (int tag in NonLocationExifTags)
                {
                    string sub = tag < 350 || tag == 33432 ? "" : "/exif";
                    string key = sub + "/{ushort=" + tag + "}";
                    object value = null;
                    try
                    {
                        value = input.GetQuery(fromRoot + key);
                    }
                    catch (Exception)
                    {
                    }
                    if (value == null) continue;
                    try
                    {
                        output.SetQuery(toRoot + key, value);
                        copiedAny = true;
                    }
                    catch (Exception)
                    {
                    }
                }

                return copiedAny ? output : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
