using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace TinyViewer
{
    internal enum PrivacyInspectionStatus
    {
        Detected = 0,
        CleanChecked = 1,
        UnavailableOrLimited = 2
    }

    internal enum PrivacyCategory
    {
        GpsLocation = 0,
        CaptureTime = 1,
        DeviceInfo = 2,
        DeviceSerial = 3,
        AuthorAndSoftware = 4,
        EmbeddedThumbnailAndOther = 5
    }

    internal sealed class PrivacyFieldItem
    {
        internal PrivacyCategory Category { get; set; }
        internal string Source { get; set; } // EXIF / XMP / IPTC / PNG / JPEG / GIF
        internal string Label { get; set; }
        internal string RawValue { get; set; }
        internal string MaskedValue { get; set; }
        internal bool IsSensitive { get; set; }
        internal bool IsLocationRelated { get; set; }

        internal string GetDisplayValue(bool revealSensitive) =>
            IsSensitive && !revealSensitive ? MaskedValue : RawValue;
    }

    internal sealed class PrivacyInspectionReport
    {
        internal PrivacyInspectionStatus Status { get; set; } = PrivacyInspectionStatus.UnavailableOrLimited;
        internal string StatusTitle { get; set; } = "";
        internal string StatusDetail { get; set; } = "";
        internal string CheckedScope { get; set; } = "";
        internal string ActualFormat { get; set; } = "";
        internal bool HasEmbeddedThumbnail { get; set; }
        internal int ExifOrientation { get; set; } = 1;
        internal IReadOnlyList<PrivacyFieldItem> Items { get; set; } = Array.Empty<PrivacyFieldItem>();

        internal bool HasAnyItems => Items.Count > 0;
        internal bool HasLocationItems => Items.Any(i => i.Category == PrivacyCategory.GpsLocation || i.IsLocationRelated);
        internal bool HasSensitiveItems => Items.Any(i => i.IsSensitive);

        internal static string GetCategoryDisplayName(PrivacyCategory category) => category switch
        {
            PrivacyCategory.GpsLocation => "GPS 定位",
            PrivacyCategory.CaptureTime => "拍摄时间",
            PrivacyCategory.DeviceInfo => "设备品牌与型号",
            PrivacyCategory.DeviceSerial => "设备序列号 / 标识",
            PrivacyCategory.AuthorAndSoftware => "作者 / 版权 / 软件",
            PrivacyCategory.EmbeddedThumbnailAndOther => "嵌入缩略图 / 其他",
            _ => "其他元数据"
        };
    }

    /// <summary>
    /// B05 本地离线隐私信息检查器（纯只读、绝不修改原文件、绝不将 GPS/路径/敏感值写入日志）。
    /// 严格区分「检测到」「已检查字段未检出」「格式或字段无法检查」三种状态。
    /// </summary>
    internal static class PrivacyInspector
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private const int MaxMetadataChunkBytes = 8 * 1024 * 1024;

        internal static PrivacyInspectionReport Inspect(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path))
            {
                return BuildUnavailable("无法检查", "未提供有效文件路径。", "");
            }

            string accessPath = ImageFiles.Access(path);
            if (!File.Exists(accessPath))
            {
                return BuildUnavailable("无法检查", "目标文件已不存在或无法访问。", "");
            }

            try
            {
                using var stream = new FileStream(accessPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
                string actualFormat = ImageDetails.DetectActualFormat(stream, ext);
                if (string.IsNullOrEmpty(actualFormat))
                {
                    return BuildUnavailable(
                        "格式或字段无法检查",
                        "无法识别文件容器格式，离线隐私检查器无法判断是否存在隐藏元数据，请勿默认视为安全。",
                        "未知");
                }

                var collector = new ItemCollector();
                var metaState = new ContainerParseState();

                switch (actualFormat)
                {
                    case "JPEG":
                        if (!InspectJpeg(stream, collector, metaState, cancellationToken))
                        {
                            return BuildUnavailable("格式或字段无法检查", "JPEG 结构不完整或受限，无法完成全部隐私块检查。", actualFormat);
                        }
                        return FinalizeReport(actualFormat, "已检查：EXIF（含 GPS 与嵌入缩略图）、XMP、IPTC、JPEG 注释", collector, metaState);

                    case "PNG":
                        if (!InspectPng(stream, collector, metaState, cancellationToken))
                        {
                            return BuildUnavailable("格式或字段无法检查", "PNG 块结构不完整或受限，无法完成全部元数据检查。", actualFormat);
                        }
                        return FinalizeReport(actualFormat, "已检查：PNG eXIf、XMP（iTXt）、文本块（tEXt / zTXt / iTXt）与时间戳（tIME）", collector, metaState);

                    case "TIFF":
                        if (!InspectTiff(stream, collector, metaState, cancellationToken))
                        {
                            return BuildUnavailable("格式或字段无法检查", "TIFF 结构受限或为非标准变体，无法完整检查全部 IFD/XMP/IPTC 字段。", actualFormat);
                        }
                        return FinalizeReport(actualFormat, "已检查：TIFF IFD / EXIF（含 GPS 与缩略图）、XMP（Tag 700）、IPTC（Tag 33723）", collector, metaState);

                    case "WebP":
                        if (!InspectWebp(stream, collector, metaState, cancellationToken))
                        {
                            return BuildUnavailable("格式或字段无法检查", "WebP RIFF 容器结构不完整或受限，无法完成检查。", actualFormat);
                        }
                        return FinalizeReport(actualFormat, "已检查：WebP EXIF 块（含 GPS 与缩略图）与 XMP 块", collector, metaState);

                    case "GIF":
                        if (!InspectGif(stream, collector, metaState, cancellationToken))
                        {
                            return BuildUnavailable("格式或字段无法检查", "GIF 容器结构不完整，无法完成扩展块检查。", actualFormat);
                        }
                        return FinalizeReport(actualFormat, "已检查：GIF 注释扩展块（Comment）与 XMP 应用扩展块", collector, metaState);

                    case "BMP":
                        if (!InspectBmp(stream, cancellationToken))
                        {
                            return BuildUnavailable("格式或字段无法检查", "BMP 头部结构无效，无法确认容器内容。", actualFormat);
                        }
                        return FinalizeReport(actualFormat, "已检查：BMP 文件头（标准 BMP 容器不含 EXIF / GPS / XMP / IPTC 元数据块）", collector, metaState);

                    default:
                        // HEIF/HEIC, AVIF, SVG, ICO, RAW (DNG/CR2/CR3/NEF/ARW/...) cannot be exhaustively verified offline here.
                        return BuildUnavailable(
                            "格式或字段无法检查",
                            $"当前格式（{actualFormat}）的私有/容器元数据暂不受本机离线检查器完整覆盖，无法确认是否包含隐藏隐私信息。",
                            actualFormat);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                return BuildUnavailable("格式或字段无法检查", "读取或解析文件元数据时发生异常，无法确认是否包含隐私信息。", "");
            }
        }

        internal static string MaskSensitiveValue(PrivacyCategory category, string rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue)) return "••••••";
            string trimmed = rawValue.Trim();

            if (category == PrivacyCategory.GpsLocation)
            {
                // Preserve hemisphere prefix + integer degree if present, mask fractional precision.
                int dot = trimmed.IndexOf('.');
                if (dot > 0)
                {
                    bool hasDeg = trimmed.EndsWith("°", StringComparison.Ordinal);
                    return trimmed.Substring(0, dot + 1) + "****" + (hasDeg ? "°" : "");
                }
                int comma = trimmed.IndexOf(',');
                if (comma > 0)
                {
                    return trimmed.Substring(0, comma) + ",****";
                }
                return "已遮盖（点击显示）";
            }

            if (trimmed.Length <= 4)
            {
                return new string('•', Math.Max(4, trimmed.Length));
            }
            if (trimmed.Length <= 8)
            {
                return trimmed.Substring(0, 1) + "****" + trimmed.Substring(trimmed.Length - 1);
            }
            return trimmed.Substring(0, 2) + "****" + trimmed.Substring(trimmed.Length - 2);
        }

        private static PrivacyInspectionReport BuildUnavailable(string title, string detail, string format) => new()
        {
            Status = PrivacyInspectionStatus.UnavailableOrLimited,
            StatusTitle = title,
            StatusDetail = detail,
            CheckedScope = "无法完整检查",
            ActualFormat = format ?? "",
            Items = Array.Empty<PrivacyFieldItem>()
        };

        private static PrivacyInspectionReport FinalizeReport(
            string actualFormat,
            string checkedScope,
            ItemCollector collector,
            ContainerParseState state)
        {
            List<PrivacyFieldItem> items = collector.ToSortedList();
            if (state.HasLimitedFieldWarning && items.Count == 0)
            {
                return new PrivacyInspectionReport
                {
                    Status = PrivacyInspectionStatus.UnavailableOrLimited,
                    StatusTitle = "格式或字段无法检查",
                    StatusDetail = state.LimitedWarningMessage,
                    CheckedScope = checkedScope,
                    ActualFormat = actualFormat,
                    HasEmbeddedThumbnail = state.HasEmbeddedThumbnail,
                    ExifOrientation = state.ExifOrientation,
                    Items = items
                };
            }

            if (items.Count > 0)
            {
                int catCount = items.Select(i => i.Category).Distinct().Count();
                string detail = $"检出 {items.Count} 项（涉及 {catCount} 类信息）";
                if (state.HasLimitedFieldWarning)
                {
                    detail += "；" + state.LimitedWarningMessage;
                }
                return new PrivacyInspectionReport
                {
                    Status = PrivacyInspectionStatus.Detected,
                    StatusTitle = "检测到隐私信息",
                    StatusDetail = detail,
                    CheckedScope = checkedScope,
                    ActualFormat = actualFormat,
                    HasEmbeddedThumbnail = state.HasEmbeddedThumbnail,
                    ExifOrientation = state.ExifOrientation,
                    Items = items
                };
            }

            return new PrivacyInspectionReport
            {
                Status = PrivacyInspectionStatus.CleanChecked,
                StatusTitle = "已检查字段未检出",
                StatusDetail = checkedScope,
                CheckedScope = checkedScope,
                ActualFormat = actualFormat,
                HasEmbeddedThumbnail = state.HasEmbeddedThumbnail,
                ExifOrientation = state.ExifOrientation,
                Items = items
            };
        }

        private sealed class ContainerParseState
        {
            public bool HasEmbeddedThumbnail;
            public int ExifOrientation = 1;
            public bool HasLimitedFieldWarning;
            public string LimitedWarningMessage;

            public void MarkLimited(string message)
            {
                HasLimitedFieldWarning = true;
                if (string.IsNullOrEmpty(LimitedWarningMessage))
                {
                    LimitedWarningMessage = message;
                }
            }
        }

        private sealed class ItemCollector
        {
            private readonly List<PrivacyFieldItem> items = new();
            private readonly HashSet<string> dedupe = new(StringComparer.OrdinalIgnoreCase);

            public void Add(
                PrivacyCategory category,
                string source,
                string label,
                string rawValue,
                bool isSensitive = false,
                bool isLocationRelated = false)
            {
                string cleaned = SanitizeValue(rawValue);
                if (string.IsNullOrEmpty(cleaned))
                {
                    return;
                }
                string key = $"{(int)category}|{source}|{label}|{cleaned}";
                if (!dedupe.Add(key))
                {
                    return;
                }
                bool sensitive = isSensitive || category is PrivacyCategory.GpsLocation or PrivacyCategory.DeviceSerial;
                bool location = isLocationRelated || category == PrivacyCategory.GpsLocation;
                items.Add(new PrivacyFieldItem
                {
                    Category = category,
                    Source = source,
                    Label = label,
                    RawValue = cleaned,
                    MaskedValue = sensitive ? MaskSensitiveValue(category, cleaned) : cleaned,
                    IsSensitive = sensitive,
                    IsLocationRelated = location
                });
            }

            public List<PrivacyFieldItem> ToSortedList() =>
                items.OrderBy(i => (int)i.Category)
                     .ThenBy(i => i.Source, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
                     .ToList();
        }

        // ==================== Container Parsers ====================

        private static bool InspectJpeg(Stream stream, ItemCollector collector, ContainerParseState state, CancellationToken token)
        {
            stream.Position = 0;
            byte[] buf = new byte[2];
            if (stream.Read(buf, 0, 2) != 2 || buf[0] != 0xFF || buf[1] != 0xD8) return false;

            while (stream.Position < stream.Length)
            {
                token.ThrowIfCancellationRequested();
                int b = stream.ReadByte();
                if (b < 0) break;
                if (b != 0xFF) continue;

                int marker = stream.ReadByte();
                while (marker == 0xFF) marker = stream.ReadByte();
                if (marker < 0) return false;
                if (marker == 0xD9 || marker == 0xDA) return true; // EOI or SOS (image scan reached)
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;

                if (stream.Read(buf, 0, 2) != 2) return false;
                int segLen = (buf[0] << 8) | buf[1];
                if (segLen < 2) return false;
                int payloadLen = segLen - 2;
                if (stream.Position + payloadLen > stream.Length) return false;

                if (marker == 0xE1 && payloadLen > 6) // APP1: EXIF or XMP
                {
                    byte[] payload = ReadExact(stream, payloadLen);
                    if (payload == null) return false;

                    if (StartsWithAscii(payload, "Exif\0\0"))
                    {
                        byte[] tiffBytes = new byte[payload.Length - 6];
                        Buffer.BlockCopy(payload, 6, tiffBytes, 0, tiffBytes.Length);
                        ParseTiffExifBlock(tiffBytes, collector, state, token);
                    }
                    else if (StartsWithAscii(payload, "http://ns.adobe.com/xap/1.0/\0"))
                    {
                        string xml = Encoding.UTF8.GetString(payload, 29, payload.Length - 29);
                        ParseXmpXml(xml, collector, state, token);
                    }
                    else if (StartsWithAscii(payload, "http://ns.adobe.com/xmp/extension/\0"))
                    {
                        state.MarkLimited("存在扩展 XMP 分片（ExtendedXMP），部分扩展字段可能未完全解析。");
                    }
                }
                else if (marker == 0xED && payloadLen > 14) // APP13: Photoshop IPTC
                {
                    byte[] payload = ReadExact(stream, payloadLen);
                    if (payload == null) return false;
                    if (StartsWithAscii(payload, "Photoshop 3.0\0"))
                    {
                        ParsePhotoshop8Bim(payload, 14, collector, token);
                    }
                }
                else if (marker == 0xFE && payloadLen > 0) // COM: JPEG Comment
                {
                    byte[] payload = ReadExact(stream, Math.Min(payloadLen, 4096));
                    if (payload != null)
                    {
                        string comment = Encoding.UTF8.GetString(payload).Trim('\0', ' ', '\r', '\n');
                        if (!string.IsNullOrWhiteSpace(comment))
                        {
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "JPEG", "文件注释 (COM)", comment);
                        }
                    }
                    if (payloadLen > 4096) stream.Seek(payloadLen - 4096, SeekOrigin.Current);
                }
                else
                {
                    stream.Seek(payloadLen, SeekOrigin.Current);
                }
            }

            return true;
        }

        private static bool InspectPng(Stream stream, ItemCollector collector, ContainerParseState state, CancellationToken token)
        {
            stream.Position = 8; // skip PNG signature
            byte[] header = new byte[8];
            bool sawIhdr = false;
            bool sawIend = false;

            while (stream.Position + 8 <= stream.Length)
            {
                token.ThrowIfCancellationRequested();
                if (stream.Read(header, 0, 8) != 8) return false;
                uint len = ImageDetails.ReadUInt32BE(header, 0);
                string type = Encoding.ASCII.GetString(header, 4, 4);
                if (len > (uint)stream.Length || stream.Position + len + 4 > stream.Length)
                {
                    return false;
                }

                if (type == "IHDR")
                {
                    sawIhdr = true;
                    stream.Seek(len + 4, SeekOrigin.Current);
                }
                else if (type == "IEND")
                {
                    sawIend = true;
                    break;
                }
                else if (type == "eXIf" && len > 0 && len <= MaxMetadataChunkBytes)
                {
                    byte[] data = ReadExact(stream, (int)len);
                    stream.Seek(4, SeekOrigin.Current); // CRC
                    if (data != null)
                    {
                        ParseTiffExifBlock(data, collector, state, token);
                    }
                }
                else if (type == "tEXt" && len > 0 && len <= MaxMetadataChunkBytes)
                {
                    byte[] data = ReadExact(stream, (int)len);
                    stream.Seek(4, SeekOrigin.Current);
                    if (data != null) ParsePngTextChunk(data, compressed: false, international: false, collector, state, token);
                }
                else if (type == "zTXt" && len > 0 && len <= MaxMetadataChunkBytes)
                {
                    byte[] data = ReadExact(stream, (int)len);
                    stream.Seek(4, SeekOrigin.Current);
                    if (data != null) ParsePngTextChunk(data, compressed: true, international: false, collector, state, token);
                }
                else if (type == "iTXt" && len > 0 && len <= MaxMetadataChunkBytes)
                {
                    byte[] data = ReadExact(stream, (int)len);
                    stream.Seek(4, SeekOrigin.Current);
                    if (data != null) ParsePngTextChunk(data, compressed: false, international: true, collector, state, token);
                }
                else if (type == "tIME" && len == 7)
                {
                    byte[] data = ReadExact(stream, 7);
                    stream.Seek(4, SeekOrigin.Current);
                    if (data != null)
                    {
                        int year = (data[0] << 8) | data[1];
                        int month = data[2];
                        int day = data[3];
                        int hour = data[4];
                        int min = data[5];
                        int sec = data[6];
                        if (year > 0 && month is >= 1 and <= 12 && day is >= 1 and <= 31)
                        {
                            collector.Add(PrivacyCategory.CaptureTime, "PNG", "修改时间戳 (tIME)",
                                $"{year:D4}-{month:D2}-{day:D2} {hour:D2}:{min:D2}:{sec:D2}");
                        }
                    }
                }
                else
                {
                    stream.Seek(len + 4, SeekOrigin.Current);
                }
            }

            return sawIhdr && sawIend;
        }

        private static bool InspectTiff(Stream stream, ItemCollector collector, ContainerParseState state, CancellationToken token)
        {
            stream.Position = 0;
            byte[] prefix = new byte[4];
            if (stream.Read(prefix, 0, 4) != 4) return false;
            bool isBigTiff = (prefix[0] == 'I' && prefix[1] == 'I' && prefix[2] == 0x2B && prefix[3] == 0x00) ||
                             (prefix[0] == 'M' && prefix[1] == 'M' && prefix[2] == 0x00 && prefix[3] == 0x2B);
            if (isBigTiff)
            {
                state.MarkLimited("BigTIFF 结构暂不受完整解析。");
                return false;
            }

            // Read TIFF IFDs directly from stream using bounded random access (never loads full raster pixels).
            stream.Position = 0;
            return ParseTiffStream(stream, 0, stream.Length, collector, state, token);
        }

        private static bool InspectWebp(Stream stream, ItemCollector collector, ContainerParseState state, CancellationToken token)
        {
            stream.Position = 0;
            byte[] riff = new byte[12];
            if (stream.Read(riff, 0, 12) != 12) return false;
            if (Encoding.ASCII.GetString(riff, 0, 4) != "RIFF" || Encoding.ASCII.GetString(riff, 8, 4) != "WEBP")
            {
                return false;
            }

            byte[] chunkHeader = new byte[8];
            while (stream.Position + 8 <= stream.Length)
            {
                token.ThrowIfCancellationRequested();
                if (stream.Read(chunkHeader, 0, 8) != 8) break;
                string fourCc = Encoding.ASCII.GetString(chunkHeader, 0, 4);
                uint size = BitConverter.ToUInt32(chunkHeader, 4);
                long paddedSize = size + (size & 1u);
                if (stream.Position + size > stream.Length) return false;

                if (fourCc == "EXIF" && size > 0 && size <= MaxMetadataChunkBytes)
                {
                    byte[] data = ReadExact(stream, (int)size);
                    if ((size & 1u) != 0 && stream.Position < stream.Length) stream.Seek(1, SeekOrigin.Current);
                    if (data != null)
                    {
                        if (StartsWithAscii(data, "Exif\0\0"))
                        {
                            byte[] trimmed = new byte[data.Length - 6];
                            Buffer.BlockCopy(data, 6, trimmed, 0, trimmed.Length);
                            ParseTiffExifBlock(trimmed, collector, state, token);
                        }
                        else
                        {
                            ParseTiffExifBlock(data, collector, state, token);
                        }
                    }
                }
                else if (fourCc == "XMP " && size > 0 && size <= MaxMetadataChunkBytes)
                {
                    byte[] data = ReadExact(stream, (int)size);
                    if ((size & 1u) != 0 && stream.Position < stream.Length) stream.Seek(1, SeekOrigin.Current);
                    if (data != null)
                    {
                        ParseXmpXml(Encoding.UTF8.GetString(data), collector, state, token);
                    }
                }
                else
                {
                    if (stream.Position + paddedSize > stream.Length) break;
                    stream.Seek(paddedSize, SeekOrigin.Current);
                }
            }

            return true;
        }

        private static bool InspectGif(Stream stream, ItemCollector collector, ContainerParseState state, CancellationToken token)
        {
            stream.Position = 0;
            byte[] header = new byte[13];
            if (stream.Read(header, 0, 13) != 13) return false;
            string sig = Encoding.ASCII.GetString(header, 0, 6);
            if (sig is not ("GIF87a" or "GIF89a")) return false;

            byte packed = header[10];
            if ((packed & 0x80) != 0)
            {
                int gctSize = 3 * (1 << ((packed & 0x07) + 1));
                if (stream.Position + gctSize > stream.Length) return false;
                stream.Seek(gctSize, SeekOrigin.Current);
            }

            while (stream.Position < stream.Length)
            {
                token.ThrowIfCancellationRequested();
                int block = stream.ReadByte();
                if (block < 0 || block == 0x3B) return true; // Trailer
                if (block == 0x2C) // Image Descriptor
                {
                    byte[] imgDesc = new byte[9];
                    if (stream.Read(imgDesc, 0, 9) != 9) return false;
                    if ((imgDesc[8] & 0x80) != 0)
                    {
                        int lctSize = 3 * (1 << ((imgDesc[8] & 0x07) + 1));
                        stream.Seek(lctSize, SeekOrigin.Current);
                    }
                    if (stream.ReadByte() < 0) return false; // LZW min code size
                    if (!SkipGifSubBlocks(stream)) return false;
                }
                else if (block == 0x21) // Extension
                {
                    int label = stream.ReadByte();
                    if (label < 0) return false;
                    if (label == 0xFE) // Comment Extension
                    {
                        byte[] commentBytes = ReadGifSubBlocks(stream, 65536);
                        if (commentBytes != null && commentBytes.Length > 0)
                        {
                            string comment = Encoding.UTF8.GetString(commentBytes).Trim('\0', ' ', '\r', '\n');
                            if (!string.IsNullOrWhiteSpace(comment))
                            {
                                collector.Add(PrivacyCategory.AuthorAndSoftware, "GIF", "文件注释", comment);
                            }
                        }
                    }
                    else if (label == 0xFF) // Application Extension
                    {
                        int appSize = stream.ReadByte();
                        if (appSize < 0) return false;
                        byte[] appId = ReadExact(stream, appSize);
                        if (appId != null && appSize == 11 && Encoding.ASCII.GetString(appId) == "XMP DataXMP")
                        {
                            byte[] xmpBytes = ReadGifSubBlocks(stream, MaxMetadataChunkBytes);
                            if (xmpBytes != null && xmpBytes.Length > 0)
                            {
                                ParseXmpXml(Encoding.UTF8.GetString(xmpBytes), collector, state, token);
                            }
                        }
                        else
                        {
                            if (!SkipGifSubBlocks(stream)) return false;
                        }
                    }
                    else
                    {
                        if (!SkipGifSubBlocks(stream)) return false;
                    }
                }
                else
                {
                    return false;
                }
            }

            return true;
        }

        private static bool InspectBmp(Stream stream, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            stream.Position = 0;
            byte[] header = new byte[18];
            if (stream.Read(header, 0, 18) != 18) return false;
            return header[0] == 'B' && header[1] == 'M';
        }

        // ==================== PNG Text Helper ====================

        private static void ParsePngTextChunk(
            byte[] data,
            bool compressed,
            bool international,
            ItemCollector collector,
            ContainerParseState state,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int nul = Array.IndexOf(data, (byte)0);
            if (nul <= 0 || nul >= data.Length - 1) return;

            string keyword = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, nul).Trim();
            string text = null;

            if (!international)
            {
                if (!compressed)
                {
                    text = Encoding.GetEncoding("ISO-8859-1").GetString(data, nul + 1, data.Length - nul - 1);
                }
                else if (nul + 2 < data.Length && data[nul + 1] == 0)
                {
                    text = TryDecompressZlibText(data, nul + 2, data.Length - (nul + 2), Encoding.GetEncoding("ISO-8859-1"));
                }
            }
            else
            {
                if (nul + 3 >= data.Length) return;
                byte compFlag = data[nul + 1];
                byte compMethod = data[nul + 2];
                int langEnd = Array.IndexOf(data, (byte)0, nul + 3);
                if (langEnd < 0 || langEnd + 1 >= data.Length) return;
                int transEnd = Array.IndexOf(data, (byte)0, langEnd + 1);
                if (transEnd < 0 || transEnd + 1 > data.Length) return;
                int textStart = transEnd + 1;
                int textLen = data.Length - textStart;
                if (textLen > 0)
                {
                    if (compFlag == 0)
                    {
                        text = Encoding.UTF8.GetString(data, textStart, textLen);
                    }
                    else if (compFlag == 1 && compMethod == 0)
                    {
                        text = TryDecompressZlibText(data, textStart, textLen, Encoding.UTF8);
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(text)) return;

            if (string.Equals(keyword, "XML:com.adobe.xmp", StringComparison.OrdinalIgnoreCase))
            {
                ParseXmpXml(text, collector, state, token);
                return;
            }

            if (string.Equals(keyword, "Creation Time", StringComparison.OrdinalIgnoreCase))
            {
                collector.Add(PrivacyCategory.CaptureTime, "PNG", "创建时间 (文本块)", text);
                return;
            }

            string lower = keyword.ToLowerInvariant();
            if (lower.Contains("gps") || lower.Contains("location") || lower.Contains("latitude") || lower.Contains("longitude"))
            {
                collector.Add(PrivacyCategory.GpsLocation, "PNG", $"文本块 ({keyword})", text, isSensitive: true, isLocationRelated: true);
            }
            else if (lower.Contains("serial"))
            {
                collector.Add(PrivacyCategory.DeviceSerial, "PNG", $"文本块 ({keyword})", text, isSensitive: true);
            }
            else if (lower is "author" or "copyright" or "software" or "comment" or "description" or "source" or "title" or "disclaimer" or "warning")
            {
                collector.Add(PrivacyCategory.AuthorAndSoftware, "PNG", $"文本块 ({keyword})", text);
            }
            else
            {
                collector.Add(PrivacyCategory.EmbeddedThumbnailAndOther, "PNG", $"文本块 ({keyword})", text);
            }
        }

        private static string TryDecompressZlibText(byte[] data, int offset, int length, Encoding encoding)
        {
            if (length <= 2) return null;
            try
            {
                // Skip 2-byte zlib header (CMF + FLG)
                using var src = new MemoryStream(data, offset + 2, length - 2);
                using var deflate = new DeflateStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                byte[] buf = new byte[4096];
                int read;
                int total = 0;
                while ((read = deflate.Read(buf, 0, buf.Length)) > 0)
                {
                    if (total + read > 2 * 1024 * 1024) break;
                    dst.Write(buf, 0, read);
                    total += read;
                }
                return encoding.GetString(dst.ToArray());
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ==================== Binary TIFF / EXIF Parser ====================

        private static void ParseTiffExifBlock(byte[] bytes, ItemCollector collector, ContainerParseState state, CancellationToken token)
        {
            if (bytes == null || bytes.Length < 8) return;
            using var ms = new MemoryStream(bytes, writable: false);
            ParseTiffStream(ms, 0, bytes.Length, collector, state, token);
        }

        private static bool ParseTiffStream(
            Stream stream,
            long baseOffset,
            long length,
            ItemCollector collector,
            ContainerParseState state,
            CancellationToken token)
        {
            if (length < 8) return false;
            stream.Position = baseOffset;
            byte[] header = new byte[8];
            if (stream.Read(header, 0, 8) != 8) return false;

            bool littleEndian;
            if (header[0] == 'I' && header[1] == 'I') littleEndian = true;
            else if (header[0] == 'M' && header[1] == 'M') littleEndian = false;
            else return false;

            ushort magic = ReadUInt16(header, 2, littleEndian);
            if (magic != 42) return false;

            uint ifd0Offset = ReadUInt32(header, 4, littleEndian);
            if (ifd0Offset < 8 || ifd0Offset >= length) return false;

            var visited = new HashSet<uint>();
            uint exifIfdOffset = 0;
            uint gpsIfdOffset = 0;
            uint ifd1Offset = ParseIfd(stream, baseOffset, length, ifd0Offset, littleEndian, IfdRole.Ifd0,
                collector, state, visited, ref exifIfdOffset, ref gpsIfdOffset, token);

            if (exifIfdOffset > 0 && exifIfdOffset < length)
            {
                uint dummy1 = 0, dummy2 = 0;
                ParseIfd(stream, baseOffset, length, exifIfdOffset, littleEndian, IfdRole.ExifIfd,
                    collector, state, visited, ref dummy1, ref dummy2, token);
            }

            if (gpsIfdOffset > 0 && gpsIfdOffset < length)
            {
                uint dummy1 = 0, dummy2 = 0;
                ParseIfd(stream, baseOffset, length, gpsIfdOffset, littleEndian, IfdRole.GpsIfd,
                    collector, state, visited, ref dummy1, ref dummy2, token);
            }

            if (ifd1Offset > 0 && ifd1Offset < length)
            {
                uint dummy1 = 0, dummy2 = 0;
                ParseIfd(stream, baseOffset, length, ifd1Offset, littleEndian, IfdRole.Ifd1Thumbnail,
                    collector, state, visited, ref dummy1, ref dummy2, token);
            }

            return true;
        }

        private enum IfdRole { Ifd0, ExifIfd, GpsIfd, Ifd1Thumbnail }

        private static uint ParseIfd(
            Stream stream,
            long baseOffset,
            long length,
            uint ifdOffset,
            bool le,
            IfdRole role,
            ItemCollector collector,
            ContainerParseState state,
            HashSet<uint> visited,
            ref uint exifIfdOffset,
            ref uint gpsIfdOffset,
            CancellationToken token)
        {
            if (!visited.Add(ifdOffset) || ifdOffset + 2 > length) return 0;

            stream.Position = baseOffset + ifdOffset;
            byte[] countBuf = new byte[2];
            if (stream.Read(countBuf, 0, 2) != 2) return 0;
            ushort entryCount = ReadUInt16(countBuf, 0, le);
            if (entryCount > 2048 || ifdOffset + 2 + entryCount * 12L > length) return 0;

            byte[] table = ReadExact(stream, entryCount * 12);
            if (table == null) return 0;

            uint nextIfd = 0;
            if (stream.Position + 4 <= baseOffset + length)
            {
                byte[] nextBuf = new byte[4];
                if (stream.Read(nextBuf, 0, 4) == 4)
                {
                    nextIfd = ReadUInt32(nextBuf, 0, le);
                }
            }

            string gpsLatRef = null, gpsLonRef = null, gpsDestLatRef = null, gpsDestLonRef = null;
            double[] gpsLat = null, gpsLon = null, gpsDestLat = null, gpsDestLon = null;
            int gpsAltRef = 0;
            double? gpsAlt = null;
            bool ifd1HasThumbBytes = false;

            for (int i = 0; i < entryCount; i++)
            {
                token.ThrowIfCancellationRequested();
                int p = i * 12;
                ushort tag = ReadUInt16(table, p, le);
                ushort type = ReadUInt16(table, p + 2, le);
                uint count = ReadUInt32(table, p + 4, le);
                uint valueOrOffset = ReadUInt32(table, p + 8, le);

                byte[] rawData = ReadTiffTagBytes(stream, baseOffset, length, table, p + 8, type, count, le);

                if (role == IfdRole.Ifd0)
                {
                    switch (tag)
                    {
                        case 274: // Orientation
                            int orient = ReadTiffScalarInt(rawData, type, le);
                            if (orient is >= 1 and <= 8) state.ExifOrientation = orient;
                            break;
                        case 34665: // ExifIFD
                            exifIfdOffset = valueOrOffset;
                            break;
                        case 34853: // GPSInfoIFD
                            gpsIfdOffset = valueOrOffset;
                            break;
                        case 271:
                            collector.Add(PrivacyCategory.DeviceInfo, "EXIF", "设备品牌", ReadTiffAscii(rawData));
                            break;
                        case 272:
                            collector.Add(PrivacyCategory.DeviceInfo, "EXIF", "设备型号", ReadTiffAscii(rawData));
                            break;
                        case 305:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "处理软件", ReadTiffAscii(rawData));
                            break;
                        case 306:
                            collector.Add(PrivacyCategory.CaptureTime, "EXIF", "修改时间 (DateTime)", ReadTiffAscii(rawData));
                            break;
                        case 315:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "作者 (Artist)", ReadTiffAscii(rawData));
                            break;
                        case 316:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "主机设备 (HostComputer)", ReadTiffAscii(rawData));
                            break;
                        case 270:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "图像描述", ReadTiffAscii(rawData));
                            break;
                        case 33432:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "版权信息", ReadTiffAscii(rawData));
                            break;
                        case 40091:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "标题 (XPTitle)", ReadTiffUtf16Le(rawData));
                            break;
                        case 40092:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "注释 (XPComment)", ReadTiffUtf16Le(rawData));
                            break;
                        case 40093:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "作者 (XPAuthor)", ReadTiffUtf16Le(rawData));
                            break;
                        case 40094:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "关键字 (XPKeywords)", ReadTiffUtf16Le(rawData));
                            break;
                        case 700: // XMP packet in TIFF
                            if (rawData != null && rawData.Length > 0)
                            {
                                ParseXmpXml(Encoding.UTF8.GetString(rawData), collector, state, token);
                            }
                            break;
                        case 33723: // IPTC in TIFF
                            if (rawData != null && rawData.Length > 0)
                            {
                                ParseIptcIimBlock(rawData, 0, rawData.Length, collector, token);
                            }
                            break;
                    }
                }
                else if (role == IfdRole.ExifIfd)
                {
                    switch (tag)
                    {
                        case 36867:
                            collector.Add(PrivacyCategory.CaptureTime, "EXIF", "拍摄时间 (Original)", ReadTiffAscii(rawData));
                            break;
                        case 36868:
                            collector.Add(PrivacyCategory.CaptureTime, "EXIF", "数字化时间", ReadTiffAscii(rawData));
                            break;
                        case 36881:
                            collector.Add(PrivacyCategory.CaptureTime, "EXIF", "拍摄时区偏移", ReadTiffAscii(rawData));
                            break;
                        case 37510:
                            collector.Add(PrivacyCategory.AuthorAndSoftware, "EXIF", "用户注释 (UserComment)", ReadExifUserComment(rawData));
                            break;
                        case 42016:
                            collector.Add(PrivacyCategory.DeviceSerial, "EXIF", "图像唯一编号 (ImageUniqueID)", ReadTiffAscii(rawData), isSensitive: true);
                            break;
                        case 42032:
                            collector.Add(PrivacyCategory.DeviceSerial, "EXIF", "相机持有人 (OwnerName)", ReadTiffAscii(rawData), isSensitive: true);
                            break;
                        case 42033:
                            collector.Add(PrivacyCategory.DeviceSerial, "EXIF", "机身序列号 (BodySerialNumber)", ReadTiffAscii(rawData), isSensitive: true);
                            break;
                        case 42035:
                            collector.Add(PrivacyCategory.DeviceInfo, "EXIF", "镜头品牌", ReadTiffAscii(rawData));
                            break;
                        case 42036:
                            collector.Add(PrivacyCategory.DeviceInfo, "EXIF", "镜头型号", ReadTiffAscii(rawData));
                            break;
                        case 42037:
                            collector.Add(PrivacyCategory.DeviceSerial, "EXIF", "镜头序列号 (LensSerialNumber)", ReadTiffAscii(rawData), isSensitive: true);
                            break;
                    }
                }
                else if (role == IfdRole.GpsIfd)
                {
                    switch (tag)
                    {
                        case 1: gpsLatRef = ReadTiffAscii(rawData); break;
                        case 2: gpsLat = ReadTiffRationals(rawData, 3, le); break;
                        case 3: gpsLonRef = ReadTiffAscii(rawData); break;
                        case 4: gpsLon = ReadTiffRationals(rawData, 3, le); break;
                        case 5: gpsAltRef = ReadTiffScalarInt(rawData, type, le); break;
                        case 6:
                            double[] altArr = ReadTiffRationals(rawData, 1, le);
                            if (altArr != null && altArr.Length > 0 && !double.IsNaN(altArr[0])) gpsAlt = altArr[0];
                            break;
                        case 7:
                            double[] ts = ReadTiffRationals(rawData, 3, le);
                            if (ts != null && ts.Length == 3 && !double.IsNaN(ts[0]))
                            {
                                collector.Add(PrivacyCategory.GpsLocation, "EXIF", "GPS 时间 (UTC)",
                                    $"{(int)ts[0]:D2}:{(int)ts[1]:D2}:{ts[2].ToString("0.##", Invariant)}", isSensitive: true, isLocationRelated: true);
                            }
                            break;
                        case 17:
                            double[] dir = ReadTiffRationals(rawData, 1, le);
                            if (dir != null && dir.Length > 0 && !double.IsNaN(dir[0]))
                            {
                                collector.Add(PrivacyCategory.GpsLocation, "EXIF", "拍摄方位角",
                                    $"{dir[0].ToString("0.##", Invariant)}°", isSensitive: true, isLocationRelated: true);
                            }
                            break;
                        case 19: gpsDestLatRef = ReadTiffAscii(rawData); break;
                        case 20: gpsDestLat = ReadTiffRationals(rawData, 3, le); break;
                        case 21: gpsDestLonRef = ReadTiffAscii(rawData); break;
                        case 22: gpsDestLon = ReadTiffRationals(rawData, 3, le); break;
                        case 27:
                            collector.Add(PrivacyCategory.GpsLocation, "EXIF", "GPS 定位方式", ReadExifUserComment(rawData), isSensitive: true, isLocationRelated: true);
                            break;
                        case 28:
                            collector.Add(PrivacyCategory.GpsLocation, "EXIF", "GPS 区域信息", ReadExifUserComment(rawData), isSensitive: true, isLocationRelated: true);
                            break;
                        case 29:
                            collector.Add(PrivacyCategory.GpsLocation, "EXIF", "GPS 日期", ReadTiffAscii(rawData), isSensitive: true, isLocationRelated: true);
                            break;
                    }
                }
                else if (role == IfdRole.Ifd1Thumbnail)
                {
                    if ((tag == 514 || tag == 279) && ReadTiffScalarInt(rawData, type, le) > 0)
                    {
                        ifd1HasThumbBytes = true;
                    }
                }
            }

            if (role == IfdRole.GpsIfd)
            {
                string latStr = FormatDmsCoordinate(gpsLat, gpsLatRef, isLat: true);
                if (latStr != null) collector.Add(PrivacyCategory.GpsLocation, "EXIF", "纬度", latStr, isSensitive: true, isLocationRelated: true);
                string lonStr = FormatDmsCoordinate(gpsLon, gpsLonRef, isLat: false);
                if (lonStr != null) collector.Add(PrivacyCategory.GpsLocation, "EXIF", "经度", lonStr, isSensitive: true, isLocationRelated: true);
                if (gpsAlt.HasValue)
                {
                    double signedAlt = gpsAltRef == 1 ? -gpsAlt.Value : gpsAlt.Value;
                    collector.Add(PrivacyCategory.GpsLocation, "EXIF", "海拔高度",
                        $"{signedAlt.ToString("0.#", Invariant)} m", isSensitive: true, isLocationRelated: true);
                }
                string dLatStr = FormatDmsCoordinate(gpsDestLat, gpsDestLatRef, isLat: true);
                if (dLatStr != null) collector.Add(PrivacyCategory.GpsLocation, "EXIF", "目标纬度", dLatStr, isSensitive: true, isLocationRelated: true);
                string dLonStr = FormatDmsCoordinate(gpsDestLon, gpsDestLonRef, isLat: false);
                if (dLonStr != null) collector.Add(PrivacyCategory.GpsLocation, "EXIF", "目标经度", dLonStr, isSensitive: true, isLocationRelated: true);
            }

            if (role == IfdRole.Ifd1Thumbnail && ifd1HasThumbBytes)
            {
                state.HasEmbeddedThumbnail = true;
                collector.Add(PrivacyCategory.EmbeddedThumbnailAndOther, "EXIF", "嵌入缩略图 (IFD1)", "存在（可能包含未裁剪原图内容）");
            }

            return nextIfd;
        }

        // Clean endianness-aware tag byte reader
        private static byte[] ReadTiffTagBytes(
            Stream stream,
            long baseOffset,
            long length,
            byte[] entryTable,
            int valueFieldOffset,
            ushort type,
            uint count,
            bool le)
        {
            int unitSize = type switch
            {
                1 or 2 or 6 or 7 => 1,
                3 or 8 => 2,
                4 or 9 or 11 => 4,
                5 or 10 or 12 => 8,
                _ => 0
            };
            if (unitSize == 0 || count == 0) return null;
            long byteLen = (long)unitSize * count;
            if (byteLen <= 0 || byteLen > 2 * 1024 * 1024) return null;

            if (byteLen <= 4)
            {
                byte[] inline = new byte[byteLen];
                Buffer.BlockCopy(entryTable, valueFieldOffset, inline, 0, (int)byteLen);
                return inline;
            }

            uint offset = ReadUInt32(entryTable, valueFieldOffset, le);
            if ((long)offset + byteLen > length) return null;

            long saved = stream.Position;
            try
            {
                stream.Position = baseOffset + offset;
                return ReadExact(stream, (int)byteLen);
            }
            finally
            {
                stream.Position = saved;
            }
        }

        // ==================== XMP XML Parser ====================

        private static void ParseXmpXml(string xmlText, ItemCollector collector, ContainerParseState state, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(xmlText)) return;

            int start = xmlText.IndexOf('<');
            int end = xmlText.LastIndexOf('>');
            if (start < 0 || end <= start) return;
            string trimmed = xmlText.Substring(start, end - start + 1);

            // Strip <?xpacket ...?> processing instructions that can wrap non-root XML or trailing whitespace
            int xmpMetaStart = trimmed.IndexOf("<x:xmpmeta", StringComparison.OrdinalIgnoreCase);
            int rdfStart = trimmed.IndexOf("<rdf:RDF", StringComparison.OrdinalIgnoreCase);
            if (xmpMetaStart >= 0)
            {
                int xmpMetaEnd = trimmed.LastIndexOf("</x:xmpmeta>", StringComparison.OrdinalIgnoreCase);
                if (xmpMetaEnd > xmpMetaStart)
                {
                    trimmed = trimmed.Substring(xmpMetaStart, xmpMetaEnd + 12 - xmpMetaStart);
                }
            }
            else if (rdfStart >= 0)
            {
                int rdfEnd = trimmed.LastIndexOf("</rdf:RDF>", StringComparison.OrdinalIgnoreCase);
                if (rdfEnd > rdfStart)
                {
                    trimmed = trimmed.Substring(rdfStart, rdfEnd + 10 - rdfStart);
                }
            }

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreProcessingInstructions = true,
                    MaxCharactersInDocument = 4 * 1024 * 1024
                };

                var doc = new XmlDocument { XmlResolver = null };
                using var sr = new StringReader(trimmed);
                using var xr = XmlReader.Create(sr, settings);
                doc.Load(xr);

                WalkXmpNode(doc.DocumentElement, collector, token);
            }
            catch (Exception)
            {
                state.MarkLimited("XMP 数据块存在非标准 XML 结构，部分 XMP 字段可能未能完整解析。");
            }
        }

        private static void WalkXmpNode(XmlNode node, ItemCollector collector, CancellationToken token)
        {
            if (node == null) return;
            token.ThrowIfCancellationRequested();

            if (node is XmlElement el)
            {
                if (el.Attributes != null)
                {
                    foreach (XmlAttribute attr in el.Attributes)
                    {
                        if (attr.Prefix == "xmlns" || attr.Name == "xmlns") continue;
                        ClassifyXmpField(attr.LocalName, attr.Value, collector);
                    }
                }

                // Leaf element or RDF container (Seq/Bag/Alt -> li)
                if (!HasNonRdfChildElements(el))
                {
                    string value = ExtractRdfValue(el);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        ClassifyXmpField(el.LocalName, value, collector);
                    }
                }
            }

            foreach (XmlNode child in node.ChildNodes)
            {
                WalkXmpNode(child, collector, token);
            }
        }

        private static bool HasNonRdfChildElements(XmlElement el)
        {
            foreach (XmlNode child in el.ChildNodes)
            {
                if (child is XmlElement childEl)
                {
                    string name = childEl.LocalName;
                    if (name is not ("Seq" or "Bag" or "Alt" or "li"))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static string ExtractRdfValue(XmlElement el)
        {
            var items = new List<string>();
            foreach (XmlNode child in el.ChildNodes)
            {
                if (child is XmlElement childEl && childEl.LocalName is "Seq" or "Bag" or "Alt")
                {
                    foreach (XmlNode li in childEl.ChildNodes)
                    {
                        if (li is XmlElement liEl && liEl.LocalName == "li")
                        {
                            string t = liEl.InnerText?.Trim();
                            if (!string.IsNullOrWhiteSpace(t)) items.Add(t);
                        }
                    }
                }
            }
            if (items.Count > 0) return string.Join(" / ", items);
            return el.ChildNodes.OfType<XmlElement>().Any() ? null : el.InnerText?.Trim();
        }

        private static void ClassifyXmpField(string localName, string value, ItemCollector collector)
        {
            if (string.IsNullOrWhiteSpace(localName) || string.IsNullOrWhiteSpace(value)) return;

            switch (localName)
            {
                case "GPSLatitude":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", "XMP 纬度", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "GPSLongitude":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", "XMP 经度", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "GPSAltitude":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", "XMP 海拔", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "GPSDateStamp":
                case "GPSTimeStamp":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", $"XMP {localName}", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "GPSDestLatitude":
                case "GPSDestLongitude":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", $"XMP {localName}", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "City":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", "位置 · 城市", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "State":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", "位置 · 省/州", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "Country":
                case "CountryCode":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", "位置 · 国家/地区", value, isSensitive: true, isLocationRelated: true);
                    break;
                case "Location":
                case "Sublocation":
                    collector.Add(PrivacyCategory.GpsLocation, "XMP", "位置 · 地点", value, isSensitive: true, isLocationRelated: true);
                    break;

                case "DateTimeOriginal":
                    collector.Add(PrivacyCategory.CaptureTime, "XMP", "拍摄时间 (XMP)", value);
                    break;
                case "DateTimeDigitized":
                case "CreateDate":
                case "DateCreated":
                    collector.Add(PrivacyCategory.CaptureTime, "XMP", "创建时间 (XMP)", value);
                    break;
                case "ModifyDate":
                case "MetadataDate":
                    collector.Add(PrivacyCategory.CaptureTime, "XMP", "修改时间 (XMP)", value);
                    break;

                case "Make":
                    collector.Add(PrivacyCategory.DeviceInfo, "XMP", "设备品牌 (XMP)", value);
                    break;
                case "Model":
                    collector.Add(PrivacyCategory.DeviceInfo, "XMP", "设备型号 (XMP)", value);
                    break;
                case "Lens":
                case "LensModel":
                    collector.Add(PrivacyCategory.DeviceInfo, "XMP", "镜头型号 (XMP)", value);
                    break;

                case "SerialNumber":
                case "BodySerialNumber":
                    collector.Add(PrivacyCategory.DeviceSerial, "XMP", "机身序列号 (XMP)", value, isSensitive: true);
                    break;
                case "LensSerialNumber":
                    collector.Add(PrivacyCategory.DeviceSerial, "XMP", "镜头序列号 (XMP)", value, isSensitive: true);
                    break;
                case "ImageUniqueID":
                case "DocumentID":
                case "InstanceID":
                case "OriginalDocumentID":
                    collector.Add(PrivacyCategory.DeviceSerial, "XMP", $"文档/图像标识 ({localName})", value, isSensitive: true);
                    break;
                case "OwnerName":
                    collector.Add(PrivacyCategory.DeviceSerial, "XMP", "相机持有人 (XMP)", value, isSensitive: true);
                    break;

                case "creator":
                    collector.Add(PrivacyCategory.AuthorAndSoftware, "XMP", "作者 (dc:creator)", value);
                    break;
                case "rights":
                    collector.Add(PrivacyCategory.AuthorAndSoftware, "XMP", "版权 (dc:rights)", value);
                    break;
                case "description":
                    collector.Add(PrivacyCategory.AuthorAndSoftware, "XMP", "描述 (dc:description)", value);
                    break;
                case "title":
                    collector.Add(PrivacyCategory.AuthorAndSoftware, "XMP", "标题 (dc:title)", value);
                    break;
                case "CreatorTool":
                case "Software":
                    collector.Add(PrivacyCategory.AuthorAndSoftware, "XMP", "处理软件 (XMP)", value);
                    break;
                case "Credit":
                case "Source":
                case "AuthorsPosition":
                case "CaptionWriter":
                    collector.Add(PrivacyCategory.AuthorAndSoftware, "XMP", $"来源/署名 ({localName})", value);
                    break;
            }
        }

        // ==================== Photoshop 8BIM / IPTC Parser ====================

        private static void ParsePhotoshop8Bim(byte[] data, int offset, ItemCollector collector, CancellationToken token)
        {
            int pos = offset;
            while (pos + 12 <= data.Length)
            {
                token.ThrowIfCancellationRequested();
                if (data[pos] != '8' || data[pos + 1] != 'B' || data[pos + 2] != 'I' || data[pos + 3] != 'M')
                {
                    break;
                }
                ushort resourceId = (ushort)((data[pos + 4] << 8) | data[pos + 5]);
                pos += 6;
                int nameLen = data[pos++];
                pos += nameLen;
                if (((nameLen + 1) & 1) != 0) pos++;
                if (pos + 4 > data.Length) break;
                uint resSize = ImageDetails.ReadUInt32BE(data, pos);
                pos += 4;
                if (pos + resSize > data.Length) break;

                if (resourceId == 0x0404 && resSize > 0)
                {
                    ParseIptcIimBlock(data, pos, (int)resSize, collector, token);
                }

                pos += (int)resSize;
                if ((resSize & 1) != 0) pos++;
            }
        }

        private static void ParseIptcIimBlock(byte[] data, int start, int length, ItemCollector collector, CancellationToken token)
        {
            int pos = start;
            int end = Math.Min(data.Length, start + length);
            while (pos + 5 <= end)
            {
                token.ThrowIfCancellationRequested();
                if (data[pos] != 0x1C) { pos++; continue; }
                byte record = data[pos + 1];
                byte dataset = data[pos + 2];
                int size = (data[pos + 3] << 8) | data[pos + 4];
                pos += 5;
                if (pos + size > end) break;

                if (record == 2 && size > 0)
                {
                    string value = Encoding.UTF8.GetString(data, pos, size).Trim('\0', ' ');
                    switch (dataset)
                    {
                        case 90: collector.Add(PrivacyCategory.GpsLocation, "IPTC", "位置 · 城市", value, isSensitive: true, isLocationRelated: true); break;
                        case 92: collector.Add(PrivacyCategory.GpsLocation, "IPTC", "位置 · 地点", value, isSensitive: true, isLocationRelated: true); break;
                        case 95: collector.Add(PrivacyCategory.GpsLocation, "IPTC", "位置 · 省/州", value, isSensitive: true, isLocationRelated: true); break;
                        case 101: collector.Add(PrivacyCategory.GpsLocation, "IPTC", "位置 · 国家/地区", value, isSensitive: true, isLocationRelated: true); break;
                        case 55: collector.Add(PrivacyCategory.CaptureTime, "IPTC", "创建日期", value); break;
                        case 60: collector.Add(PrivacyCategory.CaptureTime, "IPTC", "创建时间", value); break;
                        case 65: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "生成软件", value); break;
                        case 80: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "作者 (By-line)", value); break;
                        case 85: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "作者头衔", value); break;
                        case 110: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "署名 (Credit)", value); break;
                        case 115: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "来源 (Source)", value); break;
                        case 116: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "版权声明", value); break;
                        case 120: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "说明 (Caption)", value); break;
                        case 122: collector.Add(PrivacyCategory.AuthorAndSoftware, "IPTC", "撰稿人", value); break;
                    }
                }
                pos += size;
            }
        }

        // ==================== Low-level Binary Helpers ====================

        private static byte[] ReadExact(Stream stream, int count)
        {
            if (count <= 0) return Array.Empty<byte>();
            byte[] buf = new byte[count];
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buf, total, count - total);
                if (n <= 0) return null;
                total += n;
            }
            return buf;
        }

        private static bool SkipGifSubBlocks(Stream stream)
        {
            while (stream.Position < stream.Length)
            {
                int len = stream.ReadByte();
                if (len < 0) return false;
                if (len == 0) return true;
                if (stream.Position + len > stream.Length) return false;
                stream.Seek(len, SeekOrigin.Current);
            }
            return false;
        }

        private static byte[] ReadGifSubBlocks(Stream stream, int maxBytes)
        {
            using var ms = new MemoryStream();
            while (stream.Position < stream.Length)
            {
                int len = stream.ReadByte();
                if (len <= 0) break;
                byte[] chunk = ReadExact(stream, len);
                if (chunk == null) break;
                if (ms.Length + chunk.Length <= maxBytes)
                {
                    ms.Write(chunk, 0, chunk.Length);
                }
            }
            return ms.ToArray();
        }

        private static bool StartsWithAscii(byte[] data, string ascii)
        {
            if (data == null || data.Length < ascii.Length) return false;
            for (int i = 0; i < ascii.Length; i++)
            {
                if (data[i] != (byte)ascii[i]) return false;
            }
            return true;
        }

        private static ushort ReadUInt16(byte[] buf, int offset, bool le) =>
            le ? (ushort)(buf[offset] | (buf[offset + 1] << 8))
               : (ushort)((buf[offset] << 8) | buf[offset + 1]);

        private static uint ReadUInt32(byte[] buf, int offset, bool le) =>
            le ? (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24))
               : (uint)((buf[offset] << 24) | (buf[offset + 1] << 16) | (buf[offset + 2] << 8) | buf[offset + 3]);

        private static int ReadTiffScalarInt(byte[] raw, ushort type, bool le)
        {
            if (raw == null || raw.Length == 0) return 0;
            if (type == 1) return raw[0];
            if (type == 3 && raw.Length >= 2) return ReadUInt16(raw, 0, le);
            if (type == 4 && raw.Length >= 4) return (int)ReadUInt32(raw, 0, le);
            return 0;
        }

        private static string ReadTiffAscii(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return null;
            int len = raw.Length;
            while (len > 0 && raw[len - 1] == 0) len--;
            if (len <= 0) return null;
            return Encoding.UTF8.GetString(raw, 0, len).Trim();
        }

        private static string ReadTiffUtf16Le(byte[] raw)
        {
            if (raw == null || raw.Length < 2) return null;
            return Encoding.Unicode.GetString(raw).TrimEnd('\0').Trim();
        }

        private static string ReadExifUserComment(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return null;
            if (raw.Length > 8)
            {
                string prefix = Encoding.ASCII.GetString(raw, 0, 8);
                if (prefix.StartsWith("ASCII", StringComparison.Ordinal))
                {
                    return Encoding.ASCII.GetString(raw, 8, raw.Length - 8).TrimEnd('\0').Trim();
                }
                if (prefix.StartsWith("UNICODE", StringComparison.Ordinal))
                {
                    return Encoding.Unicode.GetString(raw, 8, raw.Length - 8).TrimEnd('\0').Trim();
                }
            }
            return ReadTiffAscii(raw);
        }

        private static double[] ReadTiffRationals(byte[] raw, int expectedCount, bool le)
        {
            if (raw == null || raw.Length < expectedCount * 8) return null;
            double[] result = new double[expectedCount];
            for (int i = 0; i < expectedCount; i++)
            {
                uint num = ReadUInt32(raw, i * 8, le);
                uint den = ReadUInt32(raw, i * 8 + 4, le);
                result[i] = den == 0 ? double.NaN : (double)num / den;
            }
            return result;
        }

        private static string FormatDmsCoordinate(double[] dms, string reference, bool isLat)
        {
            if (dms == null || dms.Length < 3 || double.IsNaN(dms[0])) return null;
            double deg = dms[0];
            double min = double.IsNaN(dms[1]) ? 0 : dms[1];
            double sec = double.IsNaN(dms[2]) ? 0 : dms[2];
            string dir = (isLat, reference?.Trim().ToUpperInvariant()) switch
            {
                (true, "N") => "北纬",
                (true, "S") => "南纬",
                (false, "E") => "东经",
                (false, "W") => "西经",
                _ => null
            };
            double val = deg + min / 60.0 + sec / 3600.0;
            if (dir == null || val < 0 || val > (isLat ? 90 : 180)) return null;
            return $"{dir} {val.ToString("F6", Invariant)}°";
        }

        private static string SanitizeValue(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string cleaned = raw.Replace("\0", "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (cleaned.Length == 0) return null;
            if (cleaned.Length > 240)
            {
                cleaned = cleaned.Substring(0, 237) + "...";
            }
            return cleaned;
        }
    }
}
