using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyViewer
{
    internal sealed class FormatConsistencyInfo
    {
        internal string ActualFormat { get; set; } = "不可用";
        internal string FileExtension { get; set; } = "";
        internal bool IsKnownFormat { get; set; }
        internal bool IsMismatch { get; set; }
        internal string DisplayText { get; set; } = "不可用";
        internal string WarningText { get; set; } = "";
    }

    internal sealed class FileHashResult
    {
        internal string Md5 { get; set; }
        internal string Sha256 { get; set; }
        internal FileIdentitySnapshot Identity { get; set; }
        internal bool IsValid { get; set; }
        internal string InvalidReason { get; set; }
    }

    internal sealed class ImageDetails
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal FormatConsistencyInfo FormatInfo { get; private set; } = new();
        internal Dictionary<string, string> OriginalFile { get; } = new();
        internal Dictionary<string, string> PixelEstimates { get; } = new();

        internal Dictionary<string, string> Camera { get; } = new()
        {
            ["拍摄时间"] = "无", ["相机型号"] = "无", ["镜头"] = "无", ["焦距"] = "无",
            ["光圈"] = "无", ["快门"] = "无", ["ISO"] = "无"
        };

        internal Dictionary<string, string> Location { get; } = new() { ["纬度"] = "无", ["经度"] = "无" };

        internal bool HasTrueDpi { get; private set; }
        internal double? TrueDpiX { get; private set; }
        internal double? TrueDpiY { get; private set; }
        internal string IccProfileName { get; private set; } = "不可用";
        internal bool HasAlphaChannel { get; private set; }
        internal bool IsAnimated { get; private set; }
        internal int AnimationFrameCount { get; private set; }
        internal int AnimationTotalDurationMs { get; private set; }

        internal static ImageDetails Read(string path, CancellationToken token) =>
            Read(path, image: null, token);

        internal static ImageDetails Read(string path, StaticImage image, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result = new ImageDetails();
            if (string.IsNullOrWhiteSpace(path))
            {
                return result;
            }

            string displayPath = ImageFiles.Display(path);
            string accessPath = ImageFiles.Access(path);

            long fileSize = -1;
            DateTime? createdTime = null;
            DateTime? modifiedTime = null;
            try
            {
                var fi = new FileInfo(accessPath);
                if (fi.Exists)
                {
                    fileSize = fi.Length;
                    createdTime = fi.CreationTime;
                    modifiedTime = fi.LastWriteTime;
                }
            }
            catch (Exception)
            {
            }

            using var stream = new FileStream(accessPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            FormatConsistencyInfo formatInfo = InspectFileFormat(displayPath, stream);
            result.FormatInfo = formatInfo;

            BitmapDecoder decoder = null;
            BitmapFrame firstFrame = null;
            BitmapMetadata meta = null;
            try
            {
                stream.Position = 0;
                decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation |
                    BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                if (decoder.Frames.Count > 0)
                {
                    firstFrame = decoder.Frames[0];
                    meta = firstFrame.Metadata as BitmapMetadata;
                }
            }
            catch (Exception)
            {
                // Plugin-decoded formats (e.g. HEIC/AVIF/SVG/RAW) may not be decodable by WIC.
            }

            token.ThrowIfCancellationRequested();

            // Populate Camera & Location EXIF/XMP via WIC if available
            if (decoder != null && meta != null)
            {
                ReadCameraAndLocation(decoder, meta, result, token);
            }

            // Dimensions (oriented original dimensions)
            int origWidth = image?.Width ?? 0;
            int origHeight = image?.Height ?? 0;
            if ((origWidth <= 0 || origHeight <= 0) && firstFrame != null)
            {
                int orient = ReadOrientation(decoder, meta);
                origWidth = orient >= 5 ? firstFrame.PixelHeight : firstFrame.PixelWidth;
                origHeight = orient >= 5 ? firstFrame.PixelWidth : firstFrame.PixelHeight;
            }

            // True physical DPI from container / metadata (NEVER use decoder default 96 DPI!)
            bool hasTrueDpi = TryReadTrueContainerDpi(formatInfo.ActualFormat, stream, meta, out double dpiX, out double dpiY);
            result.HasTrueDpi = hasTrueDpi;
            if (hasTrueDpi)
            {
                result.TrueDpiX = dpiX;
                result.TrueDpiY = dpiY;
            }

            // ICC color profile name
            string iccName = ReadIccProfileName(formatInfo.ActualFormat, stream, firstFrame);
            result.IccProfileName = string.IsNullOrWhiteSpace(iccName) ? "不可用" : iccName;

            // Animation metadata
            bool isAnimated = image?.IsAnimated == true;
            int frameCount = image?.Animation?.FrameCount ?? (decoder?.Frames.Count ?? 1);
            int totalDurationMs = image?.Animation?.TotalDurationMs ?? 0;
            if (!isAnimated && formatInfo.ActualFormat is "GIF" or "WebP" && decoder != null && decoder.Frames.Count > 1)
            {
                isAnimated = true;
                totalDurationMs = EstimateDecoderAnimationDurationMs(decoder, formatInfo.ActualFormat == "GIF");
            }
            result.IsAnimated = isAnimated;
            result.AnimationFrameCount = isAnimated ? frameCount : 1;
            result.AnimationTotalDurationMs = isAnimated ? totalDurationMs : 0;

            // Populate "原文件信息"
            var orig = result.OriginalFile;
            orig["文件名"] = Path.GetFileName(displayPath);
            orig["实际格式"] = formatInfo.DisplayText;
            orig["图像尺寸"] = origWidth > 0 && origHeight > 0
                ? $"{origWidth} × {origHeight} px"
                : "不可用";
            orig["约分宽高比"] = origWidth > 0 && origHeight > 0
                ? FormatReducedAspectRatio(origWidth, origHeight)
                : "不可用";
            orig["总像素"] = origWidth > 0 && origHeight > 0
                ? FormatTotalPixels((long)origWidth * origHeight)
                : "不可用";
            orig["文件大小"] = fileSize >= 0 ? FormatFileSize(fileSize) : "不可用";
            orig["水平 / 垂直 DPI"] = hasTrueDpi
                ? $"{FormatDpi(dpiX)} × {FormatDpi(dpiY)} DPI"
                : "不可用";
            orig["ICC 配置"] = result.IccProfileName;
            orig["创建时间"] = createdTime.HasValue
                ? createdTime.Value.ToString("yyyy-MM-dd HH:mm:ss", Invariant)
                : "不可用";
            orig["修改时间"] = modifiedTime.HasValue
                ? modifiedTime.Value.ToString("yyyy-MM-dd HH:mm:ss", Invariant)
                : "不可用";

            if (isAnimated)
            {
                orig["动图帧数"] = $"{frameCount} 帧";
                orig["动图总时长"] = totalDurationMs > 0
                    ? $"{(totalDurationMs / 1000.0).ToString("0.##", Invariant)} 秒 ({totalDurationMs} ms)"
                    : "不可用";
            }

            // Populate "解码像素估算"
            DescribePixelProperties(
                formatInfo.ActualFormat,
                stream,
                firstFrame,
                image,
                origWidth,
                origHeight,
                out string channelsText,
                out string bitDepthText,
                out bool hasAlpha,
                out string alphaText,
                out string uncompressedMemText);

            result.HasAlphaChannel = hasAlpha;
            var est = result.PixelEstimates;
            est["颜色通道"] = channelsText;
            est["每通道位深"] = bitDepthText;
            est["Alpha 通道"] = alphaText;
            est["未压缩内存估算"] = uncompressedMemText;
            est["300 DPI 打印尺寸"] = origWidth > 0 && origHeight > 0
                ? FormatPrintSize300Dpi(origWidth, origHeight)
                : "不可用";

            return result;
        }

        internal static FormatConsistencyInfo InspectFileFormat(string path, Stream stream)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            string actual = DetectActualFormat(stream, ext);
            bool known = !string.IsNullOrEmpty(actual);
            if (!known)
            {
                return new FormatConsistencyInfo
                {
                    ActualFormat = "无法识别",
                    FileExtension = ext,
                    IsKnownFormat = false,
                    IsMismatch = false,
                    DisplayText = string.IsNullOrEmpty(ext) ? "无法识别" : $"无法识别（扩展名 {ext}）",
                    WarningText = ""
                };
            }

            bool matches = IsExtensionCompatible(actual, ext);
            string display = matches
                ? (string.IsNullOrEmpty(ext) ? actual : $"{actual}（与扩展名一致）")
                : $"{actual}（扩展名 {ext} 不匹配）";
            string warning = matches
                ? ""
                : $"格式与扩展名不一致：文件实际为 {actual}，当前扩展名为 {ext}";

            return new FormatConsistencyInfo
            {
                ActualFormat = actual,
                FileExtension = ext,
                IsKnownFormat = true,
                IsMismatch = !matches,
                DisplayText = display,
                WarningText = warning
            };
        }

        internal static string DetectActualFormat(Stream stream, string extensionHint = "")
        {
            if (stream == null || !stream.CanSeek)
            {
                return null;
            }

            long savedPos = stream.Position;
            try
            {
                stream.Position = 0;
                byte[] header = new byte[512];
                int read = stream.Read(header, 0, header.Length);
                if (read < 2)
                {
                    return null;
                }

                // JPEG: FF D8 FF
                if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
                {
                    return "JPEG";
                }

                // PNG: 89 50 4E 47 0D 0A 1A 0A
                if (read >= 8 &&
                    header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                    header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
                {
                    return "PNG";
                }

                // GIF: GIF87a / GIF89a
                if (read >= 6 &&
                    header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38 &&
                    (header[4] == 0x37 || header[4] == 0x39) && header[5] == 0x61)
                {
                    return "GIF";
                }

                // BMP: BM
                if (header[0] == 0x42 && header[1] == 0x4D)
                {
                    return "BMP";
                }

                // WebP: RIFF....WEBP
                if (read >= 12 &&
                    header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                    header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50)
                {
                    return "WebP";
                }

                // TIFF / TIFF-based RAW
                bool isTiffLe = read >= 4 && header[0] == 0x49 && header[1] == 0x49 &&
                                ((header[2] == 0x2A && header[3] == 0x00) || (header[2] == 0x2B && header[3] == 0x00));
                bool isTiffBe = read >= 4 && header[0] == 0x4D && header[1] == 0x4D &&
                                ((header[2] == 0x00 && header[3] == 0x2A) || (header[2] == 0x00 && header[3] == 0x2B));
                bool isOrf = read >= 4 && header[0] == 0x49 && header[1] == 0x49 &&
                             (header[2] == 0x52 && header[3] == 0x4F || header[2] == 0x52 && header[3] == 0x53);
                bool isRw2 = read >= 4 && header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x55 && header[3] == 0x00;

                if (isOrf) return "ORF";
                if (isRw2) return "RW2";

                if (isTiffLe || isTiffBe)
                {
                    // Canon CR2 signature: "CR\x02\x00" at offset 8
                    if (read >= 12 && header[8] == 0x43 && header[9] == 0x52 && header[10] == 0x02)
                    {
                        return "CR2";
                    }
                    // Known TIFF-based camera RAW extensions should not false-alarm as mismatched TIFF.
                    string ext = (extensionHint ?? "").ToLowerInvariant();
                    if (ext is ".dng" or ".nef" or ".arw" or ".pef" or ".srw")
                    {
                        return ext.TrimStart('.').ToUpperInvariant();
                    }
                    return "TIFF";
                }

                // ICO / CUR: 00 00 01 00 or 00 00 02 00
                if (read >= 4 && header[0] == 0x00 && header[1] == 0x00 &&
                    (header[2] == 0x01 || header[2] == 0x02) && header[3] == 0x00)
                {
                    return header[2] == 0x01 ? "ICO" : "CUR";
                }

                // ISO BMFF (HEIC / HEIF / AVIF / CR3): ....ftyp
                if (read >= 12 &&
                    header[4] == 0x66 && header[5] == 0x74 && header[6] == 0x79 && header[7] == 0x70)
                {
                    string major = Encoding.ASCII.GetString(header, 8, 4).ToLowerInvariant();
                    string ftypSlice = Encoding.ASCII.GetString(header, 8, Math.Min(read - 8, 64)).ToLowerInvariant();
                    if (major == "crx ") return "CR3";
                    if (major is "avif" or "avis" || ftypSlice.Contains("avif") || ftypSlice.Contains("avis"))
                    {
                        return "AVIF";
                    }
                    if (major is "heic" or "heix" or "hevc" or "hevx" or "mif1" or "msf1" ||
                        ftypSlice.Contains("heic") || ftypSlice.Contains("heix") || ftypSlice.Contains("mif1"))
                    {
                        return "HEIF";
                    }
                }

                // Fujifilm RAF
                if (read >= 16 && Encoding.ASCII.GetString(header, 0, 16) == "FUJIFILMCCD-RAW ")
                {
                    return "RAF";
                }

                // SVG (UTF-8 / BOM text)
                int textStart = 0;
                if (read >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
                {
                    textStart = 3;
                }
                string prefix = Encoding.UTF8.GetString(header, textStart, read - textStart).TrimStart();
                if (prefix.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                    (prefix.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                     prefix.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return "SVG";
                }

                return null;
            }
            finally
            {
                stream.Position = savedPos;
            }
        }

        internal static bool IsExtensionCompatible(string actualFormat, string extension)
        {
            if (string.IsNullOrWhiteSpace(actualFormat) || string.IsNullOrWhiteSpace(extension))
            {
                return true;
            }

            string ext = extension.Trim().ToLowerInvariant();
            if (!ext.StartsWith(".", StringComparison.Ordinal))
            {
                ext = "." + ext;
            }

            return actualFormat.ToUpperInvariant() switch
            {
                "JPEG" => ext is ".jpg" or ".jpeg" or ".jpe" or ".jfif",
                "PNG" => ext == ".png",
                "GIF" => ext == ".gif",
                "BMP" => ext is ".bmp" or ".dib",
                "WEBP" => ext == ".webp",
                "TIFF" => ext is ".tif" or ".tiff",
                "ICO" => ext == ".ico",
                "CUR" => ext is ".cur" or ".ico",
                "HEIF" => ext is ".heic" or ".heif" or ".hif",
                "AVIF" => ext == ".avif",
                "SVG" => ext == ".svg",
                "CR2" => ext == ".cr2",
                "CR3" => ext == ".cr3",
                "DNG" => ext == ".dng",
                "NEF" => ext == ".nef",
                "ARW" => ext == ".arw",
                "ORF" => ext == ".orf",
                "RW2" => ext == ".rw2",
                "RAF" => ext == ".raf",
                "PEF" => ext == ".pef",
                "SRW" => ext == ".srw",
                _ => true
            };
        }

        internal static string FormatReducedAspectRatio(int width, int height)
        {
            if (width <= 0 || height <= 0) return "不可用";
            int g = Gcd(width, height);
            int rw = width / g;
            int rh = height / g;
            if (rw <= 32 && rh <= 32)
            {
                return $"{rw}:{rh}";
            }
            double dec = (double)width / height;
            return $"{rw}:{rh}（≈ {dec.ToString("0.##", Invariant)}:1）";
        }

        internal static string FormatTotalPixels(long totalPixels)
        {
            if (totalPixels <= 0) return "不可用";
            string formatted = totalPixels.ToString("N0", Invariant);
            if (totalPixels >= 100_000)
            {
                double mp = totalPixels / 1_000_000.0;
                return $"{formatted} px ({mp.ToString("0.##", Invariant)} MP)";
            }
            return $"{formatted} px";
        }

        internal static string FormatFileSize(long bytes)
        {
            if (bytes < 0) return "不可用";
            if (bytes < 1024) return $"{bytes} 字节";
            if (bytes < 1024 * 1024)
            {
                return $"{(bytes / 1024.0).ToString("0.##", Invariant)} KB ({bytes.ToString("N0", Invariant)} 字节)";
            }
            return $"{(bytes / (1024.0 * 1024.0)).ToString("0.##", Invariant)} MB ({bytes.ToString("N0", Invariant)} 字节)";
        }

        internal static string FormatPrintSize300Dpi(int width, int height)
        {
            if (width <= 0 || height <= 0) return "不可用";
            double cmW = width / 300.0 * 2.54;
            double cmH = height / 300.0 * 2.54;
            return $"{cmW.ToString("0.##", Invariant)} × {cmH.ToString("0.##", Invariant)} cm";
        }

        /// <summary>
        /// 按需流式计算原文件的 MD5 与 SHA-256，支持取消与计算前/后 FileIdentitySnapshot 一致性核验。
        /// </summary>
        internal static Task<FileHashResult> ComputeHashesAsync(
            string path,
            FileIdentitySnapshot expectedIdentity,
            IProgress<double> progress,
            CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string canonical = ImageFiles.Canonical(path);
                string accessPath = ImageFiles.Access(canonical);

                using var fs = new FileStream(accessPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536, FileOptions.SequentialScan);

                FileIdentitySnapshot startIdentity = FileIdentitySnapshot.CaptureFromHandle(canonical, fs.SafeFileHandle);
                if (expectedIdentity != null && !expectedIdentity.Matches(startIdentity))
                {
                    return new FileHashResult
                    {
                        Identity = startIdentity,
                        IsValid = false,
                        InvalidReason = "原文件已变化，校验已取消"
                    };
                }

                long totalLength = fs.Length;
                long processed = 0;
                byte[] buffer = new byte[65536];

                using var md5 = MD5.Create();
                using var sha256 = SHA256.Create();

                int bytesRead;
                long lastReportedBytes = -1;
                while ((bytesRead = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    md5.TransformBlock(buffer, 0, bytesRead, null, 0);
                    sha256.TransformBlock(buffer, 0, bytesRead, null, 0);
                    processed += bytesRead;

                    if (progress != null && totalLength > 0 &&
                        (processed - lastReportedBytes >= 262144 || processed >= totalLength))
                    {
                        lastReportedBytes = processed;
                        progress.Report(Math.Min(1.0, (double)processed / totalLength));
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

                // Verify the underlying handle AND the path identity did not change during streaming.
                if (startIdentity.VerifyHandle(fs.SafeFileHandle) != FileIdentityStatus.Unchanged ||
                    startIdentity.VerifyUnchanged() != FileIdentityStatus.Unchanged)
                {
                    return new FileHashResult
                    {
                        Identity = startIdentity,
                        IsValid = false,
                        InvalidReason = "计算期间原文件发生变化，结果已失效"
                    };
                }

                return new FileHashResult
                {
                    Md5 = BytesToHexLower(md5.Hash),
                    Sha256 = BytesToHexLower(sha256.Hash),
                    Identity = startIdentity,
                    IsValid = true
                };
            }, cancellationToken);
        }

        private static string BytesToHexLower(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            char[] chars = new char[bytes.Length * 2];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = hex[bytes[i] >> 4];
                chars[i * 2 + 1] = hex[bytes[i] & 0x0F];
            }
            return new string(chars);
        }

        private static bool TryReadTrueContainerDpi(
            string actualFormat,
            Stream stream,
            BitmapMetadata meta,
            out double dpiX,
            out double dpiY)
        {
            dpiX = 0;
            dpiY = 0;
            if (string.IsNullOrEmpty(actualFormat))
            {
                return false;
            }

            switch (actualFormat)
            {
                case "PNG":
                    return TryReadPngPhysDpi(stream, out dpiX, out dpiY);
                case "BMP":
                    return TryReadBmpDpi(stream, out dpiX, out dpiY);
                case "JPEG":
                    if (TryReadExifDpi(meta, "/app1/ifd", defaultInchWhenUnitMissing: false, out dpiX, out dpiY))
                    {
                        return true;
                    }
                    return TryReadJpegJfifDpi(stream, out dpiX, out dpiY);
                case "TIFF":
                    return TryReadExifDpi(meta, "/ifd", defaultInchWhenUnitMissing: true, out dpiX, out dpiY);
                case "WebP":
                    return TryReadExifDpi(meta, "/ifd", defaultInchWhenUnitMissing: false, out dpiX, out dpiY);
                default:
                    return false;
            }
        }

        private static bool TryReadExifDpi(
            BitmapMetadata meta,
            string root,
            bool defaultInchWhenUnitMissing,
            out double dpiX,
            out double dpiY)
        {
            dpiX = 0;
            dpiY = 0;
            if (meta == null) return false;

            object SafeQuery(string q)
            {
                try { return meta.GetQuery(q); }
                catch (Exception) { return null; }
            }

            double x = Rational(SafeQuery(root + "/{ushort=282}"));
            double y = Rational(SafeQuery(root + "/{ushort=283}"));
            if (double.IsNaN(x) || double.IsNaN(y) || x <= 0 || y <= 0)
            {
                return false;
            }

            object unitRaw = SafeQuery(root + "/{ushort=296}");
            int unit = unitRaw != null ? Convert.ToInt32(unitRaw, Invariant) : (defaultInchWhenUnitMissing ? 2 : 0);
            if (unit == 2) // inches
            {
                dpiX = x;
                dpiY = y;
                return true;
            }
            if (unit == 3) // centimeters
            {
                dpiX = x * 2.54;
                dpiY = y * 2.54;
                return true;
            }
            return false;
        }

        private static bool TryReadJpegJfifDpi(Stream stream, out double dpiX, out double dpiY)
        {
            dpiX = 0;
            dpiY = 0;
            if (stream == null || !stream.CanSeek) return false;

            long saved = stream.Position;
            try
            {
                stream.Position = 0;
                byte[] buf = new byte[2];
                if (stream.Read(buf, 0, 2) != 2 || buf[0] != 0xFF || buf[1] != 0xD8) return false;

                while (stream.Position < stream.Length)
                {
                    int b = stream.ReadByte();
                    if (b < 0) break;
                    if (b != 0xFF) continue;

                    int marker = stream.ReadByte();
                    while (marker == 0xFF) marker = stream.ReadByte();
                    if (marker < 0 || marker == 0xD9 || marker == 0xDA) break;
                    if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;

                    if (stream.Read(buf, 0, 2) != 2) break;
                    int segLen = (buf[0] << 8) | buf[1];
                    if (segLen < 2) break;
                    int payloadLen = segLen - 2;

                    if (marker == 0xE0 && payloadLen >= 12)
                    {
                        byte[] app0 = new byte[12];
                        if (stream.Read(app0, 0, 12) == 12 &&
                            app0[0] == 'J' && app0[1] == 'F' && app0[2] == 'I' && app0[3] == 'F' && app0[4] == 0)
                        {
                            byte units = app0[7];
                            int xDensity = (app0[8] << 8) | app0[9];
                            int yDensity = (app0[10] << 8) | app0[11];
                            if (xDensity > 0 && yDensity > 0)
                            {
                                if (units == 1)
                                {
                                    dpiX = xDensity;
                                    dpiY = yDensity;
                                    return true;
                                }
                                if (units == 2)
                                {
                                    dpiX = xDensity * 2.54;
                                    dpiY = yDensity * 2.54;
                                    return true;
                                }
                            }
                        }
                        if (payloadLen > 12) stream.Seek(payloadLen - 12, SeekOrigin.Current);
                    }
                    else
                    {
                        stream.Seek(payloadLen, SeekOrigin.Current);
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                stream.Position = saved;
            }
            return false;
        }

        private static bool TryReadPngPhysDpi(Stream stream, out double dpiX, out double dpiY)
        {
            dpiX = 0;
            dpiY = 0;
            if (stream == null || !stream.CanSeek) return false;

            long saved = stream.Position;
            try
            {
                stream.Position = 8; // skip PNG signature
                byte[] header = new byte[8];
                while (stream.Position + 8 <= stream.Length)
                {
                    if (stream.Read(header, 0, 8) != 8) break;
                    uint len = ReadUInt32BE(header, 0);
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    if (type == "pHYs" && len == 9)
                    {
                        byte[] data = new byte[9];
                        if (stream.Read(data, 0, 9) == 9)
                        {
                            uint ppuX = ReadUInt32BE(data, 0);
                            uint ppuY = ReadUInt32BE(data, 4);
                            byte unit = data[8];
                            if (unit == 1 && ppuX > 0 && ppuY > 0)
                            {
                                dpiX = ppuX * 0.0254;
                                dpiY = ppuY * 0.0254;
                                return true;
                            }
                        }
                        return false;
                    }
                    if (type is "IDAT" or "IEND")
                    {
                        break;
                    }
                    long skip = (long)len + 4;
                    if (skip < 0 || stream.Position + skip > stream.Length) break;
                    stream.Seek(skip, SeekOrigin.Current);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                stream.Position = saved;
            }
            return false;
        }

        private static bool TryReadBmpDpi(Stream stream, out double dpiX, out double dpiY)
        {
            dpiX = 0;
            dpiY = 0;
            if (stream == null || !stream.CanSeek) return false;

            long saved = stream.Position;
            try
            {
                stream.Position = 0;
                byte[] header = new byte[54];
                if (stream.Read(header, 0, 54) == 54 && header[0] == 'B' && header[1] == 'M')
                {
                    int dibSize = BitConverter.ToInt32(header, 14);
                    if (dibSize >= 40)
                    {
                        int xPels = BitConverter.ToInt32(header, 38);
                        int yPels = BitConverter.ToInt32(header, 42);
                        if (xPels > 0 && yPels > 0)
                        {
                            dpiX = xPels * 0.0254;
                            dpiY = yPels * 0.0254;
                            return true;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                stream.Position = saved;
            }
            return false;
        }

        internal static string ReadIccProfileName(string actualFormat, Stream stream, BitmapFrame frame)
        {
            // 1. Prefer WIC ColorContext profile stream and parse ICC 'desc' tag.
            if (frame?.ColorContexts != null && frame.ColorContexts.Count > 0)
            {
                foreach (ColorContext ctx in frame.ColorContexts)
                {
                    try
                    {
                        using Stream iccStream = ctx.OpenProfileStream();
                        if (iccStream != null)
                        {
                            byte[] iccBytes = ReadAllBytesBounded(iccStream, 4 * 1024 * 1024);
                            string parsed = ParseIccDescription(iccBytes);
                            if (!string.IsNullOrWhiteSpace(parsed))
                            {
                                return parsed;
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }

                    try
                    {
                        if (ctx.ProfileUri != null)
                        {
                            string fileName = Path.GetFileNameWithoutExtension(ctx.ProfileUri.LocalPath);
                            if (!string.IsNullOrWhiteSpace(fileName))
                            {
                                return fileName;
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            // 2. Direct container fallback for PNG iCCP chunk name or JPEG APP2 ICC_PROFILE.
            if (actualFormat == "PNG")
            {
                string pngIccp = TryReadPngIccpName(stream);
                if (!string.IsNullOrWhiteSpace(pngIccp))
                {
                    return pngIccp;
                }
            }
            else if (actualFormat == "JPEG")
            {
                byte[] jpegIcc = TryReadJpegApp2Icc(stream);
                string parsed = ParseIccDescription(jpegIcc);
                if (!string.IsNullOrWhiteSpace(parsed))
                {
                    return parsed;
                }
            }

            return "不可用";
        }

        internal static string ParseIccDescription(byte[] icc)
        {
            if (icc == null || icc.Length < 132)
            {
                return null;
            }
            // ICC signature 'acsp' at bytes 36..39
            if (icc[36] != 'a' || icc[37] != 'c' || icc[38] != 's' || icc[39] != 'p')
            {
                return null;
            }

            uint tagCount = ReadUInt32BE(icc, 128);
            if (tagCount == 0 || tagCount > 512)
            {
                return null;
            }

            for (uint i = 0; i < tagCount; i++)
            {
                int entryPos = 132 + (int)i * 12;
                if (entryPos + 12 > icc.Length) break;

                if (icc[entryPos] == 'd' && icc[entryPos + 1] == 'e' &&
                    icc[entryPos + 2] == 's' && icc[entryPos + 3] == 'c')
                {
                    uint offset = ReadUInt32BE(icc, entryPos + 4);
                    uint size = ReadUInt32BE(icc, entryPos + 8);
                    if (offset > (uint)icc.Length || size < 12 || offset + size > (uint)icc.Length)
                    {
                        return null;
                    }

                    int pos = (int)offset;
                    string tagType = Encoding.ASCII.GetString(icc, pos, 4);
                    if (tagType == "desc" && size >= 12)
                    {
                        uint asciiLen = ReadUInt32BE(icc, pos + 8);
                        if (asciiLen > 0 && pos + 12 + asciiLen <= icc.Length)
                        {
                            string s = Encoding.ASCII.GetString(icc, pos + 12, (int)asciiLen).TrimEnd('\0').Trim();
                            if (!string.IsNullOrWhiteSpace(s)) return s;
                        }
                    }
                    else if (tagType == "mluc" && size >= 28)
                    {
                        uint recCount = ReadUInt32BE(icc, pos + 8);
                        uint recSize = ReadUInt32BE(icc, pos + 12);
                        if (recSize >= 12 && recCount > 0 && recCount <= 64)
                        {
                            string fallback = null;
                            for (uint r = 0; r < recCount; r++)
                            {
                                int rp = pos + 16 + (int)(r * recSize);
                                if (rp + 12 > pos + (int)size) break;
                                string lang = Encoding.ASCII.GetString(icc, rp, 2);
                                uint strLen = ReadUInt32BE(icc, rp + 4);
                                uint strOff = ReadUInt32BE(icc, rp + 8);
                                if (strLen >= 2 && pos + strOff + strLen <= icc.Length)
                                {
                                    string text = Encoding.BigEndianUnicode.GetString(icc, pos + (int)strOff, (int)strLen)
                                        .TrimEnd('\0').Trim();
                                    if (!string.IsNullOrWhiteSpace(text))
                                    {
                                        if (string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase))
                                        {
                                            return text;
                                        }
                                        fallback ??= text;
                                    }
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(fallback)) return fallback;
                        }
                    }
                }
            }

            return null;
        }

        private static string TryReadPngIccpName(Stream stream)
        {
            if (stream == null || !stream.CanSeek) return null;
            long saved = stream.Position;
            try
            {
                stream.Position = 8;
                byte[] header = new byte[8];
                while (stream.Position + 8 <= stream.Length)
                {
                    if (stream.Read(header, 0, 8) != 8) break;
                    uint len = ReadUInt32BE(header, 0);
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    if (type == "iCCP" && len >= 2)
                    {
                        int readLen = (int)Math.Min(len, 96);
                        byte[] data = new byte[readLen];
                        int got = stream.Read(data, 0, readLen);
                        int nul = Array.IndexOf(data, (byte)0, 0, got);
                        if (nul > 0)
                        {
                            string name = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, nul).Trim();
                            if (!string.IsNullOrWhiteSpace(name)) return name;
                        }
                        return "已嵌入 ICC 配置";
                    }
                    if (type is "IDAT" or "IEND") break;
                    long skip = (long)len + 4;
                    if (skip < 0 || stream.Position + skip > stream.Length) break;
                    stream.Seek(skip, SeekOrigin.Current);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                stream.Position = saved;
            }
            return null;
        }

        private static byte[] TryReadJpegApp2Icc(Stream stream)
        {
            if (stream == null || !stream.CanSeek) return null;
            long saved = stream.Position;
            try
            {
                stream.Position = 0;
                byte[] buf = new byte[2];
                if (stream.Read(buf, 0, 2) != 2 || buf[0] != 0xFF || buf[1] != 0xD8) return null;

                var chunks = new SortedDictionary<int, byte[]>();
                int totalChunks = 0;
                while (stream.Position < stream.Length)
                {
                    int b = stream.ReadByte();
                    if (b < 0) break;
                    if (b != 0xFF) continue;
                    int marker = stream.ReadByte();
                    while (marker == 0xFF) marker = stream.ReadByte();
                    if (marker < 0 || marker == 0xD9 || marker == 0xDA) break;
                    if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                    if (stream.Read(buf, 0, 2) != 2) break;
                    int segLen = (buf[0] << 8) | buf[1];
                    if (segLen < 2) break;
                    int payloadLen = segLen - 2;
                    if (marker == 0xE2 && payloadLen > 14 && payloadLen <= 65535)
                    {
                        byte[] payload = new byte[payloadLen];
                        if (stream.Read(payload, 0, payloadLen) == payloadLen &&
                            Encoding.ASCII.GetString(payload, 0, 12) == "ICC_PROFILE\0")
                        {
                            int seq = payload[12];
                            int count = payload[13];
                            if (seq >= 1 && count >= 1 && seq <= count)
                            {
                                totalChunks = count;
                                byte[] slice = new byte[payloadLen - 14];
                                Buffer.BlockCopy(payload, 14, slice, 0, slice.Length);
                                chunks[seq] = slice;
                            }
                        }
                    }
                    else
                    {
                        stream.Seek(payloadLen, SeekOrigin.Current);
                    }
                }

                if (totalChunks > 0 && chunks.Count == totalChunks)
                {
                    int totalLen = chunks.Values.Sum(c => c.Length);
                    if (totalLen > 0 && totalLen <= 4 * 1024 * 1024)
                    {
                        byte[] merged = new byte[totalLen];
                        int offset = 0;
                        foreach (byte[] c in chunks.Values)
                        {
                            Buffer.BlockCopy(c, 0, merged, offset, c.Length);
                            offset += c.Length;
                        }
                        return merged;
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                stream.Position = saved;
            }
            return null;
        }

        private static void DescribePixelProperties(
            string actualFormat,
            Stream stream,
            BitmapFrame firstFrame,
            StaticImage image,
            int origWidth,
            int origHeight,
            out string channelsText,
            out string bitDepthText,
            out bool hasAlpha,
            out string alphaText,
            out string uncompressedMemText)
        {
            // Check PNG IHDR directly for exact original channels / bit depth / alpha when available.
            if (actualFormat == "PNG" && TryReadPngIhdr(stream, out int pngBitDepth, out byte pngColorType, out bool pngHasTrns))
            {
                hasAlpha = pngColorType is 4 or 6 || pngHasTrns || (image?.HasAlpha == true);
                channelsText = pngColorType switch
                {
                    0 => "1 通道（灰度）",
                    2 => "3 通道（RGB）",
                    3 => hasAlpha ? "索引色（含透明调色板）" : "索引色（调色板）",
                    4 => "2 通道（灰度 + Alpha）",
                    6 => "4 通道（RGBA）",
                    _ => "不可用"
                };
                bitDepthText = pngBitDepth > 0 ? $"{pngBitDepth} bit" : "不可用";
                alphaText = hasAlpha ? "有" : "无";

                int decodeBpp = hasAlpha ? 32 : 24;
                if (pngBitDepth == 16) decodeBpp = hasAlpha ? 64 : 48;
                uncompressedMemText = FormatUncompressedEstimate(origWidth, origHeight, decodeBpp);
                return;
            }

            PixelFormat? pf = firstFrame?.Format ?? image?.Bitmap?.Format;
            if (!pf.HasValue || pf.Value == PixelFormats.Default)
            {
                hasAlpha = image?.HasAlpha == true;
                channelsText = "不可用";
                bitDepthText = "不可用";
                alphaText = image != null ? (hasAlpha ? "有" : "无") : "不可用";
                uncompressedMemText = origWidth > 0 && origHeight > 0
                    ? FormatUncompressedEstimate(origWidth, origHeight, 32)
                    : "不可用";
                return;
            }

            PixelFormat format = pf.Value;
            bool formatHasAlpha = format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 ||
                                  format == PixelFormats.Rgba64 || format == PixelFormats.Prgba64 ||
                                  format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float ||
                                  (firstFrame?.Palette?.Colors.AnyTransparent() ?? false);

            // For JPEG, there is never an alpha channel even if decoded into 32bpp surface.
            if (actualFormat == "JPEG")
            {
                hasAlpha = false;
            }
            else if (actualFormat is "WebP" or "GIF")
            {
                hasAlpha = image?.HasAlpha ?? formatHasAlpha;
            }
            else
            {
                hasAlpha = formatHasAlpha || (image?.HasAlpha == true);
            }

            if (actualFormat == "JPEG")
            {
                channelsText = format == PixelFormats.Gray8 ? "1 通道（灰度）" :
                    format == PixelFormats.Cmyk32 ? "4 通道（CMYK）" : "3 通道（RGB）";
                bitDepthText = "8 bit";
            }
            else if (format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32)
            {
                channelsText = hasAlpha ? "4 通道（RGBA）" : "3 通道（RGB / 32bpp）";
                bitDepthText = "8 bit";
            }
            else if (format == PixelFormats.Bgr32)
            {
                channelsText = "3 通道（RGB / 32bpp）";
                bitDepthText = "8 bit";
            }
            else if (format == PixelFormats.Bgr24 || format == PixelFormats.Rgb24)
            {
                channelsText = "3 通道（RGB）";
                bitDepthText = "8 bit";
            }
            else if (format == PixelFormats.Rgba64 || format == PixelFormats.Prgba64)
            {
                channelsText = "4 通道（RGBA）";
                bitDepthText = "16 bit";
            }
            else if (format == PixelFormats.Rgb48)
            {
                channelsText = "3 通道（RGB）";
                bitDepthText = "16 bit";
            }
            else if (format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float)
            {
                channelsText = "4 通道（RGBA 浮点）";
                bitDepthText = "32 bit";
            }
            else if (format == PixelFormats.Rgb128Float)
            {
                channelsText = "3 通道（RGB 浮点）";
                bitDepthText = "32 bit";
            }
            else if (format == PixelFormats.Gray8)
            {
                channelsText = "1 通道（灰度）";
                bitDepthText = "8 bit";
            }
            else if (format == PixelFormats.Gray16)
            {
                channelsText = "1 通道（灰度）";
                bitDepthText = "16 bit";
            }
            else if (format == PixelFormats.Gray32Float)
            {
                channelsText = "1 通道（灰度浮点）";
                bitDepthText = "32 bit";
            }
            else if (format == PixelFormats.Cmyk32)
            {
                channelsText = "4 通道（CMYK）";
                bitDepthText = "8 bit";
            }
            else if (format == PixelFormats.Indexed8)
            {
                channelsText = hasAlpha ? "索引色（含透明）" : "索引色（调色板）";
                bitDepthText = "8 bit（索引）";
            }
            else if (format == PixelFormats.Indexed4)
            {
                channelsText = "索引色（调色板）";
                bitDepthText = "4 bit（索引）";
            }
            else if (format == PixelFormats.Indexed2)
            {
                channelsText = "索引色（调色板）";
                bitDepthText = "2 bit（索引）";
            }
            else if (format == PixelFormats.Indexed1 || format == PixelFormats.BlackWhite)
            {
                channelsText = "1 通道（黑白/索引）";
                bitDepthText = "1 bit";
            }
            else if (format == PixelFormats.Bgr555 || format == PixelFormats.Bgr565)
            {
                channelsText = "3 通道（RGB）";
                bitDepthText = format == PixelFormats.Bgr565 ? "5-6-5 bit" : "5 bit";
            }
            else
            {
                channelsText = format.Masks != null && format.Masks.Count > 0
                    ? $"{format.Masks.Count} 通道"
                    : "不可用";
                bitDepthText = format.BitsPerPixel > 0 ? $"{format.BitsPerPixel} bpp" : "不可用";
            }

            alphaText = hasAlpha ? "有" : "无";
            int bpp = Math.Max(24, format.BitsPerPixel);
            uncompressedMemText = FormatUncompressedEstimate(origWidth, origHeight, bpp);
        }

        private static string FormatUncompressedEstimate(int width, int height, int bitsPerPixel)
        {
            if (width <= 0 || height <= 0 || bitsPerPixel <= 0) return "不可用";
            int bytesPerPixel = Math.Max(1, (bitsPerPixel + 7) / 8);
            long totalBytes = (long)width * height * bytesPerPixel;
            string sizeStr = totalBytes >= 1024 * 1024
                ? $"{(totalBytes / (1024.0 * 1024.0)).ToString("0.##", Invariant)} MB"
                : totalBytes >= 1024
                    ? $"{(totalBytes / 1024.0).ToString("0.##", Invariant)} KB"
                    : $"{totalBytes} B";
            return $"约 {sizeStr}（按 {bitsPerPixel} bpp）";
        }

        private static bool TryReadPngIhdr(Stream stream, out int bitDepth, out byte colorType, out bool hasTrns)
        {
            bitDepth = 0;
            colorType = 0;
            hasTrns = false;
            if (stream == null || !stream.CanSeek) return false;

            long saved = stream.Position;
            try
            {
                stream.Position = 8;
                byte[] header = new byte[8];
                bool foundIhdr = false;
                while (stream.Position + 8 <= stream.Length)
                {
                    if (stream.Read(header, 0, 8) != 8) break;
                    uint len = ReadUInt32BE(header, 0);
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    if (type == "IHDR" && len >= 13)
                    {
                        byte[] data = new byte[13];
                        if (stream.Read(data, 0, 13) == 13)
                        {
                            bitDepth = data[8];
                            colorType = data[9];
                            foundIhdr = true;
                        }
                        long rem = (long)len - 13 + 4;
                        if (rem > 0) stream.Seek(rem, SeekOrigin.Current);
                    }
                    else if (type == "tRNS")
                    {
                        hasTrns = true;
                        long skip = (long)len + 4;
                        if (skip > 0 && stream.Position + skip <= stream.Length) stream.Seek(skip, SeekOrigin.Current);
                        else break;
                    }
                    else if (type is "IDAT" or "IEND")
                    {
                        break;
                    }
                    else
                    {
                        long skip = (long)len + 4;
                        if (skip < 0 || stream.Position + skip > stream.Length) break;
                        stream.Seek(skip, SeekOrigin.Current);
                    }
                }
                return foundIhdr;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                stream.Position = saved;
            }
        }

        private static int EstimateDecoderAnimationDurationMs(BitmapDecoder decoder, bool isGif)
        {
            int total = 0;
            for (int i = 0; i < decoder.Frames.Count; i++)
            {
                try
                {
                    if (decoder.Frames[i].Metadata is BitmapMetadata meta)
                    {
                        object val = meta.GetQuery(isGif ? "/grctlext/Delay" : "/ANMF/FrameDuration");
                        int raw = val != null ? Convert.ToInt32(val, Invariant) : 0;
                        int ms = isGif ? raw * 10 : raw;
                        total += ms <= 10 ? 100 : ms;
                    }
                    else
                    {
                        total += 100;
                    }
                }
                catch (Exception)
                {
                    total += 100;
                }
            }
            return total;
        }

        private static int ReadOrientation(BitmapDecoder decoder, BitmapMetadata meta)
        {
            if (decoder == null || meta == null) return 1;
            string query = decoder is JpegBitmapDecoder ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
            try
            {
                if (meta.GetQuery(query) is ushort value && value is >= 1 and <= 8)
                {
                    return value;
                }
            }
            catch (Exception)
            {
            }
            return 1;
        }

        private static void ReadCameraAndLocation(
            BitmapDecoder decoder,
            BitmapMetadata meta,
            ImageDetails result,
            CancellationToken token)
        {
            string root = decoder is JpegBitmapDecoder ? "/app1/ifd" : "/ifd";

            object Query(string query)
            {
                token.ThrowIfCancellationRequested();
                try { return meta.GetQuery(query); }
                catch (Exception) { return null; }
            }

            object Tag(string sub, int id) => Query(root + sub + "/{ushort=" + id + "}");
            object Exif(int id, string name) => Tag("/exif", id) ?? Tag("", id) ?? Query("/xmp/exif:" + name);
            string CameraTag(int id, string name) => Clean(Tag("", id) ?? Query("/xmp/tiff:" + name));

            var camera = result.Camera;
            string make = CameraTag(271, "Make"), model = CameraTag(272, "Model");
            camera["相机型号"] = CameraName(make, model);
            camera["镜头"] = Clean(Exif(42036, "LensModel")) ?? "无";
            string date = Clean(Exif(36867, "DateTimeOriginal") ?? Query("/xmp/xmp:CreateDate"));
            if (DateTimeOffset.TryParseExact(date, ["yyyy:MM:dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ssK",
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"], Invariant, DateTimeStyles.AssumeUniversal, out var taken))
                camera["拍摄时间"] = taken.ToString("yyyy-MM-dd HH:mm:ss", Invariant);
            double focal = Rational(Exif(37386, "FocalLength"));
            double aperture = Rational(Exif(33437, "FNumber"));
            double seconds = Rational(Exif(33434, "ExposureTime"));
            if (focal > 0) camera["焦距"] = focal.ToString("0.##", Invariant) + " mm";
            if (aperture > 0) camera["光圈"] = "f/" + aperture.ToString("0.##", Invariant);
            if (seconds > 0) camera["快门"] = (seconds <= .5 && Math.Abs(1 / seconds - Math.Round(1 / seconds)) < .001
                ? "1/" + (1 / seconds).ToString("0", Invariant) : seconds.ToString("0.##########", Invariant)) + " s";
            object iso = Exif(34855, "ISOSpeedRatings") ?? Exif(34867, "ISOSpeed");
            if (iso is BitmapMetadata) iso = Query("/xmp/exif:ISOSpeedRatings/{ulong=0}");
            if (iso is ushort[] { Length: > 0 } values) iso = values[0];
            if (uint.TryParse(iso?.ToString(), NumberStyles.None, Invariant, out uint speed) && speed > 0)
                camera["ISO"] = "ISO " + speed.ToString(Invariant);

            string Gps(int id, string name, bool latitude)
            {
                object raw = Tag("/gps", id);
                return raw == null ? XmpCoordinate(Clean(Query("/xmp/exif:" + name)), latitude)
                    : Coordinate(raw, Clean(Tag("/gps", id - 1)), latitude);
            }
            result.Location["纬度"] = Gps(2, "GPSLatitude", true);
            result.Location["经度"] = Gps(4, "GPSLongitude", false);
        }

        private static string FormatDpi(double value) =>
            Math.Round(value, 2).ToString("0.##", Invariant);

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }
            return Math.Max(1, a);
        }

        internal static uint ReadUInt32BE(byte[] buf, int offset) =>
            ((uint)buf[offset] << 24) | ((uint)buf[offset + 1] << 16) | ((uint)buf[offset + 2] << 8) | buf[offset + 3];

        private static byte[] ReadAllBytesBounded(Stream stream, int maxBytes)
        {
            using var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            int total = 0;
            int read;
            while ((read = stream.Read(buf, 0, buf.Length)) > 0)
            {
                if (total + read > maxBytes)
                {
                    return null;
                }
                ms.Write(buf, 0, read);
                total += read;
            }
            return ms.ToArray();
        }

        private static string CameraName(string make, string model)
        {
            if (model == null) return make ?? "无";
            if (make == null || model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(make.Split(' ')[0], model.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                return model;
            return make + " " + model;
        }

        private static string Clean(object raw)
        {
            if (raw is not string text || text.Length > 1024) return null;
            text = text.TrimEnd('\0').Trim();
            return text.Length == 0 || text.Contains("\uFFFD") || text.Any(char.IsControl) ? null : text;
        }

        private static double Rational(object raw)
        {
            if (raw is ulong v) return Ratio((uint)v, (uint)(v >> 32));
            if (raw is uint[] { Length: 2 } pair) return Ratio(pair[0], pair[1]);
            if (Clean(raw) is string text)
            {
                string[] parts = text.Split('/');
                if (parts.Length == 2 && uint.TryParse(parts[0], out uint n) && uint.TryParse(parts[1], out uint d))
                    return Ratio(n, d);
                if (double.TryParse(text, NumberStyles.AllowDecimalPoint, Invariant, out double number)) return number;
            }
            return double.NaN;
        }

        private static double Ratio(uint n, uint d) => d == 0 ? double.NaN : (double)n / d;

        private static string XmpCoordinate(string text, bool latitude)
        {
            if (text == null || text.Length < 2) return "无";
            string[] parts = text.Substring(0, text.Length - 1).Split(',');
            if (parts.Length is not (2 or 3)) return "无";
            double Part(int i) => double.TryParse(parts[i].Trim(), NumberStyles.AllowDecimalPoint,
                Invariant, out double value) ? value : double.NaN;
            return FormatCoordinate(Part(0), Part(1), parts.Length == 3 ? Part(2) : 0,
                text.Substring(text.Length - 1), latitude);
        }

        private static string Coordinate(object raw, string reference, bool latitude)
        {
            double Part(int i) => raw switch
            {
                ulong[] { Length: 3 } packed => i > 0 && packed[i] == 0 ? 0 : Rational(packed[i]),
                uint[] { Length: 6 } pairs => i > 0 && pairs[2 * i] == 0 && pairs[2 * i + 1] == 0
                    ? 0 : Ratio(pairs[2 * i], pairs[2 * i + 1]),
                _ => double.NaN
            };
            return FormatCoordinate(Part(0), Part(1), Part(2), reference, latitude);
        }

        private static string FormatCoordinate(double degrees, double minutes, double seconds, string reference, bool latitude)
        {
            string direction = (latitude, reference?.ToUpperInvariant()) switch
            {
                (true, "N") => "北纬", (true, "S") => "南纬",
                (false, "E") => "东经", (false, "W") => "西经", _ => null
            };
            if (direction == null) return "无";
            double value = degrees + minutes / 60 + seconds / 3600;
            return minutes is >= 0 and < 60 && seconds is >= 0 and < 60 && degrees >= 0 && value <= (latitude ? 90 : 180)
                ? direction + " " + value.ToString("F6", Invariant) + "°" : "无";
        }
    }
}
