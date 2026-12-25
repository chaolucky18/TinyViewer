using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using TinyViewer.Plugins;

namespace TinyViewer
{
    internal enum FileIdentityStatus
    {
        Unchanged = 0,
        Missing = 1,
        ModifiedOrReplaced = 2,
        Inaccessible = 3
    }

    /// <summary>
    /// 文件身份快照（路径、大小、最后修改时间 + NTFS 卷序列号与文件索引），用于可靠检测同路径替换或原地修改。
    /// </summary>
    internal sealed class FileIdentitySnapshot
    {
        internal string FilePath { get; }
        internal long FileSize { get; }
        internal long LastWriteTimeUtcTicks { get; }
        internal long CreationTimeUtcTicks { get; }
        internal bool HasFileIndex { get; }
        internal uint VolumeSerialNumber { get; }
        internal uint FileIndexHigh { get; }
        internal uint FileIndexLow { get; }

        private FileIdentitySnapshot(
            string filePath,
            long fileSize,
            long lastWriteTimeUtcTicks,
            long creationTimeUtcTicks,
            bool hasFileIndex,
            uint volumeSerialNumber,
            uint fileIndexHigh,
            uint fileIndexLow)
        {
            FilePath = filePath;
            FileSize = fileSize;
            LastWriteTimeUtcTicks = lastWriteTimeUtcTicks;
            CreationTimeUtcTicks = creationTimeUtcTicks;
            HasFileIndex = hasFileIndex;
            VolumeSerialNumber = volumeSerialNumber;
            FileIndexHigh = fileIndexHigh;
            FileIndexLow = fileIndexLow;
        }

        internal static bool TryCapture(string path, out FileIdentitySnapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }
            try
            {
                snapshot = Capture(path);
                return snapshot != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static FileIdentitySnapshot Capture(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("文件路径不能为空。", nameof(path));
            }
            string canonical = ImageFiles.Canonical(path);
            using var fs = new FileStream(ImageFiles.Access(canonical), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return CaptureFromHandle(canonical, fs.SafeFileHandle);
        }

        internal static FileIdentitySnapshot CaptureFromHandle(string canonicalPath, SafeFileHandle handle)
        {
            if (handle == null || handle.IsInvalid)
            {
                throw new ArgumentException("无效的文件句柄。", nameof(handle));
            }

            if (GetFileInformationByHandle(handle, out ByHandleFileInformation info))
            {
                long size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
                long writeTicks = FileTimeToUtcTicks(info.LastWriteTime);
                long createTicks = FileTimeToUtcTicks(info.CreationTime);
                return new FileIdentitySnapshot(
                    canonicalPath,
                    size,
                    writeTicks,
                    createTicks,
                    hasFileIndex: true,
                    info.VolumeSerialNumber,
                    info.FileIndexHigh,
                    info.FileIndexLow);
            }

            var fi = new FileInfo(ImageFiles.Access(canonicalPath));
            return new FileIdentitySnapshot(
                canonicalPath,
                fi.Length,
                fi.LastWriteTimeUtc.Ticks,
                fi.CreationTimeUtc.Ticks,
                hasFileIndex: false,
                0,
                0,
                0);
        }

        internal bool Matches(FileIdentitySnapshot other)
        {
            if (other == null)
            {
                return false;
            }
            if (FileSize != other.FileSize || LastWriteTimeUtcTicks != other.LastWriteTimeUtcTicks)
            {
                return false;
            }
            if (HasFileIndex && other.HasFileIndex)
            {
                return VolumeSerialNumber == other.VolumeSerialNumber &&
                       FileIndexHigh == other.FileIndexHigh &&
                       FileIndexLow == other.FileIndexLow;
            }
            return CreationTimeUtcTicks == other.CreationTimeUtcTicks;
        }

        internal FileIdentityStatus VerifyUnchanged()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(FilePath) || !File.Exists(ImageFiles.Access(FilePath)))
                {
                    return FileIdentityStatus.Missing;
                }
                using var fs = new FileStream(ImageFiles.Access(FilePath), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                return VerifyHandle(fs.SafeFileHandle);
            }
            catch (FileNotFoundException)
            {
                return FileIdentityStatus.Missing;
            }
            catch (DirectoryNotFoundException)
            {
                return FileIdentityStatus.Missing;
            }
            catch (Exception)
            {
                return FileIdentityStatus.Inaccessible;
            }
        }

        internal FileIdentityStatus VerifyHandle(SafeFileHandle handle)
        {
            try
            {
                FileIdentitySnapshot current = CaptureFromHandle(FilePath, handle);
                return Matches(current) ? FileIdentityStatus.Unchanged : FileIdentityStatus.ModifiedOrReplaced;
            }
            catch (Exception)
            {
                return FileIdentityStatus.Inaccessible;
            }
        }

        private static long FileTimeToUtcTicks(FileTime ft)
        {
            long raw = ((long)ft.HighDateTime << 32) | ft.LowDateTime;
            return DateTime.FromFileTimeUtc(raw).Ticks;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime
        {
            public uint LowDateTime;
            public uint HighDateTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public FileTime CreationTime;
            public FileTime LastAccessTime;
            public FileTime LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);
    }

    internal sealed class SourceFileChangedException : IOException
    {
        internal string FilePath { get; }
        internal FileIdentityStatus Status { get; }

        internal SourceFileChangedException(string filePath, FileIdentityStatus status)
            : base(status == FileIdentityStatus.Missing
                ? "源文件已不存在或已被移动。"
                : "源文件已被修改或替换，已中止操作以防止输出不一致内容。")
        {
            FilePath = filePath;
            Status = status;
        }
    }

    internal sealed class FullResolutionUnavailableException : InvalidOperationException
    {
        internal int OriginalWidth { get; }
        internal int OriginalHeight { get; }
        internal int AvailableWidth { get; }
        internal int AvailableHeight { get; }

        internal FullResolutionUnavailableException(
            string message,
            int originalWidth,
            int originalHeight,
            int availableWidth,
            int availableHeight)
            : base(message)
        {
            OriginalWidth = originalWidth;
            OriginalHeight = originalHeight;
            AvailableWidth = availableWidth;
            AvailableHeight = availableHeight;
        }
    }

    /// <summary>
    /// 绑定操作触发瞬间的不可变输入快照（不持有主窗口可变播放状态或预览对象，切图后仍安全有效）。
    /// </summary>
    internal sealed class ImageOutputSnapshot
    {
        internal string FilePath { get; }
        internal FileIdentitySnapshot FileIdentity { get; }
        internal int OriginalWidth { get; }
        internal int OriginalHeight { get; }
        internal int Orientation { get; }
        internal string Format { get; }
        internal bool IsAnimated { get; }
        internal int FrameIndex { get; }
        internal int FrameCount { get; }
        internal ViewTransformState ViewTransform { get; }
        internal long ImageVersion { get; }

        internal int DisplayWidth => (ViewTransform.QuarterTurns & 1) == 1 ? OriginalHeight : OriginalWidth;
        internal int DisplayHeight => (ViewTransform.QuarterTurns & 1) == 1 ? OriginalWidth : OriginalHeight;

        internal ImageOutputSnapshot(
            string filePath,
            FileIdentitySnapshot fileIdentity,
            int originalWidth,
            int originalHeight,
            int orientation,
            string format,
            bool isAnimated,
            int frameIndex,
            int frameCount,
            ViewTransformState viewTransform,
            long imageVersion)
        {
            FilePath = filePath;
            FileIdentity = fileIdentity;
            OriginalWidth = originalWidth;
            OriginalHeight = originalHeight;
            Orientation = OrientationTransformMath.NormalizeExifOrientation(orientation);
            Format = format ?? "";
            IsAnimated = isAnimated;
            FrameIndex = Math.Max(0, frameIndex);
            FrameCount = Math.Max(1, frameCount);
            ViewTransform = viewTransform;
            ImageVersion = imageVersion;
        }

        internal static ImageOutputSnapshot Capture(
            string filePath,
            StaticImage image,
            int frameIndex,
            ViewTransformState viewTransform,
            long imageVersion)
        {
            if (string.IsNullOrWhiteSpace(filePath) || image == null)
            {
                return null;
            }
            string canonical = ImageFiles.Canonical(filePath);
            FileIdentitySnapshot.TryCapture(canonical, out FileIdentitySnapshot identity);
            int frameCount = image.Animation?.FrameCount ?? 1;
            int clampedFrame = image.IsAnimated ? Math.Max(0, Math.Min(frameCount - 1, frameIndex)) : 0;
            return new ImageOutputSnapshot(
                canonical,
                identity,
                image.Width,
                image.Height,
                image.Orientation,
                image.Format,
                image.IsAnimated,
                clampedFrame,
                frameCount,
                viewTransform,
                imageVersion);
        }
    }

    internal sealed class OutputDecodeOptions
    {
        internal bool ApplyExifOrientation { get; set; } = true;
        internal bool ApplyViewTransform { get; set; } = true;
        internal bool VerifySourceIdentity { get; set; } = true;
        internal PixelSelectionRect? CropRect { get; set; }
        /// <summary>安全输出像素上限，防止超大图单次解码触发内存耗尽；默认 200M 像素（~800 MB BGRA）。</summary>
        internal long MaxOutputPixels { get; set; } = 200_000_000L;
        /// <summary>仅当用户明确选择“按预览尺寸导出”时设为 true。</summary>
        internal bool AllowPreviewFallback { get; set; }
        internal BitmapSource PreviewFallbackBitmap { get; set; }
    }

    internal sealed class OutputImageResult
    {
        internal BitmapSource Bitmap { get; set; }
        internal int Width => Bitmap?.PixelWidth ?? 0;
        internal int Height => Bitmap?.PixelHeight ?? 0;
        internal int OriginalWidth { get; set; }
        internal int OriginalHeight { get; set; }
        internal bool HasAlpha { get; set; }
        internal bool UsedPreviewFallback { get; set; }
        internal int FrameIndex { get; set; }
        internal int FrameCount { get; set; }
        internal string SourceFormat { get; set; }
    }

    /// <summary>
    /// 无损像素级方向摆正、视图变换与单次局部裁剪工具（与 ImageCanvas 渲染矩阵严格一致）。
    /// 输出为已冻结的纯图像像素，不含画布背景、棋盘格、选区框或辅助线。
    /// </summary>
    internal static class PixelTransformUtility
    {
        internal static BitmapSource TransformAndCrop(
            BitmapSource rawSource,
            int exifOrientation,
            ViewTransformState viewTransform,
            PixelSelectionRect? displayCropRect = null,
            CancellationToken cancellationToken = default)
        {
            if (rawSource == null)
            {
                throw new ArgumentNullException(nameof(rawSource));
            }
            cancellationToken.ThrowIfCancellationRequested();

            int rawW = rawSource.PixelWidth;
            int rawH = rawSource.PixelHeight;
            if (rawW <= 0 || rawH <= 0)
            {
                throw new InvalidDataException("源位图尺寸无效。");
            }

            int orient = OrientationTransformMath.NormalizeExifOrientation(exifOrientation);
            OrientationTransformMath.GetDisplayDimensions(rawW, rawH, orient, viewTransform,
                out int displayW, out int displayH);

            PixelSelectionRect effectiveCrop;
            if (displayCropRect.HasValue)
            {
                effectiveCrop = displayCropRect.Value;
                if (!effectiveCrop.IsValid ||
                    effectiveCrop.X < 0 || effectiveCrop.Y < 0 ||
                    effectiveCrop.Right > displayW || effectiveCrop.Bottom > displayH)
                {
                    throw new ArgumentOutOfRangeException(nameof(displayCropRect), "裁剪选区无效或超出图像范围。");
                }
            }
            else
            {
                effectiveCrop = new PixelSelectionRect(0, 0, displayW, displayH);
            }

            bool isIdentity = orient == 1 && viewTransform.IsIdentity;
            if (isIdentity &&
                effectiveCrop.X == 0 && effectiveCrop.Y == 0 &&
                effectiveCrop.Width == rawW && effectiveCrop.Height == rawH &&
                rawSource.Format == PixelFormats.Bgra32 &&
                rawSource.IsFrozen)
            {
                return rawSource;
            }

            if (!OrientationTransformMath.TryMapDisplayRectToRawRect(
                    effectiveCrop, rawW, rawH, orient, viewTransform, out Int32Rect rawSubRect))
            {
                throw new InvalidOperationException("无法将裁剪区域映射到源图像坐标。");
            }

            BitmapSource subSource = rawSubRect.X == 0 && rawSubRect.Y == 0 &&
                                     rawSubRect.Width == rawW && rawSubRect.Height == rawH
                ? rawSource
                : new CroppedBitmap(rawSource, rawSubRect);

            BitmapSource bgra = subSource.Format == PixelFormats.Bgra32
                ? subSource
                : new FormatConvertedBitmap(subSource, PixelFormats.Bgra32, null, 0);

            int subW = rawSubRect.Width;
            int subH = rawSubRect.Height;
            int srcStride = checked(subW * 4);
            byte[] srcBytes = new byte[checked(srcStride * subH)];
            cancellationToken.ThrowIfCancellationRequested();
            bgra.CopyPixels(srcBytes, srcStride, 0);

            if (isIdentity)
            {
                BitmapSource direct = BitmapSource.Create(
                    subW, subH, 96, 96, PixelFormats.Bgra32, null, srcBytes, srcStride);
                direct.Freeze();
                return direct;
            }

            Matrix combined = OrientationTransformMath.CombinedOrientationMatrix(orient, viewTransform);
            if (!combined.HasInverse)
            {
                throw new InvalidOperationException("无效的方向变换矩阵。");
            }
            combined.Invert();

            int a11 = (int)Math.Round(combined.M11);
            int a21 = (int)Math.Round(combined.M21);
            int a12 = (int)Math.Round(combined.M12);
            int a22 = (int)Math.Round(combined.M22);
            int ox = (a11 < 0 || a21 < 0) ? (rawW - 1) : 0;
            int oy = (a12 < 0 || a22 < 0) ? (rawH - 1) : 0;

            int dstW = effectiveCrop.Width;
            int dstH = effectiveCrop.Height;
            int dstStride = checked(dstW * 4);
            byte[] dstBytes = new byte[checked(dstStride * dstH)];

            int cropX = effectiveCrop.X;
            int cropY = effectiveCrop.Y;
            int subX = rawSubRect.X;
            int subY = rawSubRect.Y;

            for (int row = 0; row < dstH; row++)
            {
                if ((row & 63) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int dy = cropY + row;
                int dstRowOffset = row * dstStride;
                int baseRawX = a21 * dy + ox - subX;
                int baseRawY = a22 * dy + oy - subY;

                for (int col = 0; col < dstW; col++)
                {
                    int dx = cropX + col;
                    int sx = a11 * dx + baseRawX;
                    int sy = a12 * dx + baseRawY;

                    int srcIdx = (sy * subW + sx) * 4;
                    int dstIdx = dstRowOffset + col * 4;
                    dstBytes[dstIdx] = srcBytes[srcIdx];
                    dstBytes[dstIdx + 1] = srcBytes[srcIdx + 1];
                    dstBytes[dstIdx + 2] = srcBytes[srcIdx + 2];
                    dstBytes[dstIdx + 3] = srcBytes[srcIdx + 3];
                }
            }

            BitmapSource result = BitmapSource.Create(
                dstW, dstH, 96, 96, PixelFormats.Bgra32, null, dstBytes, dstStride);
            result.Freeze();
            return result;
        }
    }

    /// <summary>
    /// 独立、可取消的全分辨率动图帧读取器（独立 FileStream 与 BitmapDecoder，绝不抢占播放器 AnimatedImage.FrameLane 或 Seek 状态）。
    /// </summary>
    internal sealed class IndependentAnimationFrameReader : IDisposable
    {
        private readonly FileStream stream;
        private readonly ReadOnlyCollection<BitmapFrame> frames;
        private readonly bool isGif;
        private readonly byte[] canvas;
        private byte[] scratch = Array.Empty<byte>();
        private byte[] backup = Array.Empty<byte>();
        private bool canvasDirty;
        private int cursor = -1;
        private Int32Rect previousRect;
        private int previousDisposal;
        private bool disposed;

        internal int FrameCount => frames.Count;
        internal int CanvasWidth { get; }
        internal int CanvasHeight { get; }
        internal string SourceFormat { get; }

        private IndependentAnimationFrameReader(
            FileStream stream,
            BitmapDecoder decoder,
            bool isGif,
            int canvasWidth,
            int canvasHeight,
            string sourceFormat)
        {
            this.stream = stream;
            frames = decoder.Frames;
            this.isGif = isGif;
            CanvasWidth = canvasWidth;
            CanvasHeight = canvasHeight;
            SourceFormat = sourceFormat;
            canvas = new byte[checked(canvasWidth * canvasHeight * 4)];
        }

        internal static IndependentAnimationFrameReader Open(
            string filePath,
            FileIdentitySnapshot expectedIdentity = null,
            long maxCanvasPixels = 200_000_000L,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("动图路径不能为空。", nameof(filePath));
            }

            string canonical = ImageFiles.Canonical(filePath);
            FileStream stream;
            try
            {
                stream = new FileStream(ImageFiles.Access(canonical), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (expectedIdentity != null && (ex is FileNotFoundException || ex is DirectoryNotFoundException))
            {
                throw new SourceFileChangedException(canonical, FileIdentityStatus.Missing);
            }
            bool transferred = false;
            try
            {
                if (expectedIdentity != null)
                {
                    FileIdentityStatus status = expectedIdentity.VerifyHandle(stream.SafeFileHandle);
                    if (status != FileIdentityStatus.Unchanged)
                    {
                        throw new SourceFileChangedException(canonical, status);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                var decoder = BitmapDecoder.Create(
                    stream,
                    BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.None);

                bool isGif = decoder is GifBitmapDecoder;
                bool isWebp = !isGif && decoder.CodecInfo != null &&
                              (decoder.CodecInfo.ContainerFormat == StaticImage.WebpContainerFormat ||
                               (decoder.CodecInfo.MimeTypes?.IndexOf("image/webp", StringComparison.OrdinalIgnoreCase) ?? -1) >= 0);
                if (!isGif && !isWebp)
                {
                    throw new NotSupportedException("当前文件不是受支持的 GIF 或动态 WebP 动图。");
                }
                if (decoder.Frames.Count == 0)
                {
                    throw new InvalidDataException("动图不包含任何有效帧。");
                }

                BitmapFrame first = decoder.Frames[0];
                int canvasWidth = isGif
                    ? ReadMetadataInt(decoder.Metadata, "/logscrdesc/Width", first.PixelWidth)
                    : first.PixelWidth;
                int canvasHeight = isGif
                    ? ReadMetadataInt(decoder.Metadata, "/logscrdesc/Height", first.PixelHeight)
                    : first.PixelHeight;
                if (canvasWidth <= 0 || canvasHeight <= 0)
                {
                    throw new InvalidDataException("动图画布尺寸无效。");
                }
                if ((long)canvasWidth * canvasHeight > maxCanvasPixels)
                {
                    throw new FullResolutionUnavailableException(
                        $"动图画布尺寸（{canvasWidth} × {canvasHeight}）超出安全处理上限。",
                        canvasWidth, canvasHeight, 0, 0);
                }

                if (isWebp && decoder.Frames.Count > 1)
                {
                    VerifyWebpCompositedFrames(decoder, stream, canvasWidth, canvasHeight, cancellationToken);
                }

                var reader = new IndependentAnimationFrameReader(
                    stream, decoder, isGif, canvasWidth, canvasHeight, isGif ? "GIF" : "WebP");
                transferred = true;
                return reader;
            }
            finally
            {
                if (!transferred)
                {
                    stream.Dispose();
                }
            }
        }

        internal BitmapSource ReadFrame(
            int frameIndex,
            ViewTransformState viewTransform = default,
            PixelSelectionRect? cropRect = null,
            CancellationToken cancellationToken = default)
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(IndependentAnimationFrameReader));
            }
            if (frameIndex < 0 || frameIndex >= FrameCount)
            {
                throw new ArgumentOutOfRangeException(nameof(frameIndex));
            }

            cancellationToken.ThrowIfCancellationRequested();

            int stride = checked(CanvasWidth * 4);
            if (!isGif)
            {
                BitmapSource frame = frames[frameIndex];
                BitmapSource bgra = frame.Format == PixelFormats.Bgra32
                    ? frame
                    : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                bgra.CopyPixels(canvas, stride, 0);
            }
            else
            {
                if (canvasDirty || frameIndex < cursor || cursor < 0)
                {
                    cursor = -1;
                    previousDisposal = 0;
                    Array.Clear(canvas, 0, canvas.Length);
                    canvasDirty = false;
                }
                while (cursor < frameIndex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    canvasDirty = true;
                    DisposePrevious();
                    CompositeGifFrame(cursor + 1, cancellationToken);
                    cursor++;
                    canvasDirty = false;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            BitmapSource rawFrame = BitmapSource.Create(
                CanvasWidth, CanvasHeight, 96, 96, PixelFormats.Bgra32, null, canvas, stride);
            rawFrame.Freeze();

            if (viewTransform.IsIdentity && !cropRect.HasValue)
            {
                return rawFrame;
            }
            return PixelTransformUtility.TransformAndCrop(rawFrame, 1, viewTransform, cropRect, cancellationToken);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            stream.Dispose();
        }

        private void CompositeGifFrame(int index, CancellationToken token)
        {
            BitmapFrame frame = frames[index];
            ImageMetadata meta = frame.Metadata;
            int left = ReadMetadataInt(meta, "/imgdesc/Left");
            int top = ReadMetadataInt(meta, "/imgdesc/Top");
            int disposal = ReadMetadataInt(meta, "/grctlext/Disposal");
            bool transparent = ReadMetadataInt(meta, "/grctlext/TransparencyFlag") != 0;

            int x0 = Math.Max(0, Math.Min(CanvasWidth, left));
            int y0 = Math.Max(0, Math.Min(CanvasHeight, top));
            int x1 = Math.Max(0, Math.Min(CanvasWidth, left + frame.PixelWidth));
            int y1 = Math.Max(0, Math.Min(CanvasHeight, top + frame.PixelHeight));
            int w = x1 - x0;
            int h = y1 - y0;
            if (w <= 0 || h <= 0)
            {
                previousRect = Int32Rect.Empty;
                previousDisposal = 0;
                return;
            }

            if (disposal == 3)
            {
                int needed = checked(w * h * 4);
                if (backup.Length < needed)
                {
                    backup = new byte[needed];
                }
                for (int y = 0; y < h; y++)
                {
                    Buffer.BlockCopy(canvas, ((y0 + y) * CanvasWidth + x0) * 4, backup, y * w * 4, w * 4);
                }
            }

            BitmapSource bgra = frame.Format == PixelFormats.Bgra32
                ? frame
                : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

            int stride = checked(frame.PixelWidth * 4);
            int rows = Math.Min(frame.PixelHeight, Math.Max(1, 1048576 / stride));
            if (scratch.Length < stride * rows)
            {
                scratch = new byte[stride * rows];
            }

            int srcOffsetX = x0 - left;
            int firstLoadedRow = -rows;
            for (int y = 0; y < h; y++)
            {
                int sy = (y0 + y) - top;
                if (sy >= firstLoadedRow + rows)
                {
                    token.ThrowIfCancellationRequested();
                    firstLoadedRow = sy;
                    bgra.CopyPixels(
                        new Int32Rect(0, firstLoadedRow, frame.PixelWidth, Math.Min(rows, frame.PixelHeight - firstLoadedRow)),
                        scratch,
                        stride,
                        0);
                }

                int srcRow = (sy - firstLoadedRow) * stride + srcOffsetX * 4;
                int dstRow = ((y0 + y) * CanvasWidth + x0) * 4;
                if (!transparent)
                {
                    Buffer.BlockCopy(scratch, srcRow, canvas, dstRow, w * 4);
                }
                else
                {
                    for (int x = 0; x < w; x++)
                    {
                        int s = srcRow + x * 4;
                        int d = dstRow + x * 4;
                        if (scratch[s + 3] != 0)
                        {
                            canvas[d] = scratch[s];
                            canvas[d + 1] = scratch[s + 1];
                            canvas[d + 2] = scratch[s + 2];
                            canvas[d + 3] = 255;
                        }
                    }
                }
            }

            previousRect = new Int32Rect(x0, y0, w, h);
            previousDisposal = disposal;
        }

        private void DisposePrevious()
        {
            int disposal = previousDisposal;
            previousDisposal = 0;
            int x0 = previousRect.X;
            int y0 = previousRect.Y;
            int w = previousRect.Width;
            int h = previousRect.Height;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            if (disposal == 2)
            {
                for (int row = y0; row < y0 + h; row++)
                {
                    Array.Clear(canvas, (row * CanvasWidth + x0) * 4, w * 4);
                }
            }
            else if (disposal == 3)
            {
                for (int y = 0; y < h; y++)
                {
                    Buffer.BlockCopy(backup, y * w * 4, canvas, ((y0 + y) * CanvasWidth + x0) * 4, w * 4);
                }
            }
        }

        private static void VerifyWebpCompositedFrames(
            BitmapDecoder decoder,
            FileStream stream,
            int width,
            int height,
            CancellationToken token)
        {
            int logicalW = width;
            int logicalH = height;
            long saved = stream.Position;
            try
            {
                stream.Position = 0;
                byte[] header = new byte[30];
                if (stream.Read(header, 0, header.Length) == header.Length &&
                    BitConverter.ToUInt32(header, 12) == 0x58385056)
                {
                    logicalW = 1 + (BitConverter.ToInt32(header, 24) & 0xffffff);
                    logicalH = 1 + header[27] + (header[28] << 8) + (header[29] << 16);
                }
            }
            finally
            {
                stream.Position = saved;
            }

            foreach (BitmapFrame frame in decoder.Frames)
            {
                token.ThrowIfCancellationRequested();
                if (!StaticImage.MatchesCanvas(frame, logicalW, logicalH))
                {
                    throw new NotSupportedException("当前系统 WebP 解码器未返回合成后的完整帧，无法安全导出动图帧。");
                }
            }
        }

        private static int ReadMetadataInt(ImageMetadata metadata, string query, int fallback = 0)
        {
            try
            {
                if (metadata is BitmapMetadata meta && meta.GetQuery(query) is object value)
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

    /// <summary>
    /// 统一的原图输出解码服务（M4.0 共用能力，供 A01/A02/A03/A06/B01/B02/B06/B09 复用）。
    /// 绝不把降采样预览位图直接冒充原图输出；独立运行且可取消，不阻塞看图与动图播放。
    /// </summary>
    internal static class ImageOutputService
    {
        internal static Task<OutputImageResult> DecodeFullResolutionAsync(
            ImageOutputSnapshot snapshot,
            OutputDecodeOptions options = null,
            CancellationToken cancellationToken = default)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }
            OutputDecodeOptions effective = options ?? new OutputDecodeOptions();
            return Task.Run(() => DecodeFullResolutionCore(snapshot, effective, cancellationToken), cancellationToken);
        }

        internal static IndependentAnimationFrameReader OpenAnimationReader(
            ImageOutputSnapshot snapshot,
            bool verifySourceIdentity = true,
            long maxCanvasPixels = 200_000_000L,
            CancellationToken cancellationToken = default)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }
            return IndependentAnimationFrameReader.Open(
                snapshot.FilePath,
                verifySourceIdentity ? snapshot.FileIdentity : null,
                maxCanvasPixels,
                cancellationToken);
        }

        private static OutputImageResult DecodeFullResolutionCore(
            ImageOutputSnapshot snapshot,
            OutputDecodeOptions options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(snapshot.FilePath))
            {
                throw new FileNotFoundException("未指定有效的源图片路径。");
            }

            ViewTransformState viewTransform = options.ApplyViewTransform
                ? snapshot.ViewTransform
                : ViewTransformState.Identity;

            if (snapshot.IsAnimated)
            {
                using IndependentAnimationFrameReader reader = IndependentAnimationFrameReader.Open(
                    snapshot.FilePath,
                    options.VerifySourceIdentity ? snapshot.FileIdentity : null,
                    options.MaxOutputPixels,
                    cancellationToken);

                int targetFrame = Math.Max(0, Math.Min(reader.FrameCount - 1, snapshot.FrameIndex));
                BitmapSource frameBitmap = reader.ReadFrame(targetFrame, viewTransform, options.CropRect, cancellationToken);
                return new OutputImageResult
                {
                    Bitmap = frameBitmap,
                    OriginalWidth = reader.CanvasWidth,
                    OriginalHeight = reader.CanvasHeight,
                    HasAlpha = CheckBitmapHasAlpha(frameBitmap, cancellationToken),
                    UsedPreviewFallback = false,
                    FrameIndex = targetFrame,
                    FrameCount = reader.FrameCount,
                    SourceFormat = reader.SourceFormat
                };
            }

            if (ImageFiles.IsCoreExtension(snapshot.FilePath))
            {
                return DecodeCoreStatic(snapshot, options, viewTransform, cancellationToken);
            }

            return DecodePluginStatic(snapshot, options, viewTransform, cancellationToken);
        }

        private static OutputImageResult DecodeCoreStatic(
            ImageOutputSnapshot snapshot,
            OutputDecodeOptions options,
            ViewTransformState viewTransform,
            CancellationToken cancellationToken)
        {
            FileStream stream;
            try
            {
                stream = new FileStream(ImageFiles.Access(snapshot.FilePath), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (options.VerifySourceIdentity && snapshot.FileIdentity != null &&
                                       (ex is FileNotFoundException || ex is DirectoryNotFoundException))
            {
                throw new SourceFileChangedException(snapshot.FilePath, FileIdentityStatus.Missing);
            }
            using (stream)
            {

            if (options.VerifySourceIdentity && snapshot.FileIdentity != null)
            {
                FileIdentityStatus status = snapshot.FileIdentity.VerifyHandle(stream.SafeFileHandle);
                if (status != FileIdentityStatus.Unchanged)
                {
                    throw new SourceFileChangedException(snapshot.FilePath, status);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            const BitmapCreateOptions createOptions = BitmapCreateOptions.IgnoreColorProfile;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | createOptions, BitmapCacheOption.None);
            BitmapFrame frame = decoder.Frames[0];
            int rawW = frame.PixelWidth;
            int rawH = frame.PixelHeight;
            if (rawW <= 0 || rawH <= 0)
            {
                throw new InvalidDataException("源图片尺寸无效。");
            }

            if ((long)rawW * rawH > options.MaxOutputPixels)
            {
                return TryBuildPreviewFallbackOrThrow(
                    snapshot,
                    options,
                    viewTransform,
                    $"源图片尺寸（{rawW} × {rawH}）超出单次原分辨率处理上限。",
                    rawW,
                    rawH,
                    cancellationToken);
            }

            int exifOrientation = 1;
            if (options.ApplyExifOrientation)
            {
                if (decoder is JpegBitmapDecoder)
                {
                    exifOrientation = ReadOrientation(frame, "/app1/ifd/{ushort=274}");
                }
                else if (decoder.CodecInfo != null &&
                         (decoder.CodecInfo.ContainerFormat == StaticImage.WebpContainerFormat ||
                          (decoder.CodecInfo.MimeTypes?.IndexOf("image/webp", StringComparison.OrdinalIgnoreCase) ?? -1) >= 0))
                {
                    exifOrientation = ReadOrientation(frame, "/ifd/{ushort=274}");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = 0;
            var fullBitmap = new BitmapImage();
            fullBitmap.BeginInit();
            fullBitmap.CreateOptions = createOptions;
            fullBitmap.CacheOption = BitmapCacheOption.OnLoad;
            fullBitmap.StreamSource = stream;
            fullBitmap.EndInit();
            fullBitmap.Freeze();

            BitmapSource output = PixelTransformUtility.TransformAndCrop(
                fullBitmap, exifOrientation, viewTransform, options.CropRect, cancellationToken);

            OrientationTransformMath.GetExifUprightDimensions(rawW, rawH, exifOrientation, out int uprightW, out int uprightH);
            return new OutputImageResult
            {
                Bitmap = output,
                OriginalWidth = uprightW,
                OriginalHeight = uprightH,
                HasAlpha = CheckBitmapHasAlpha(output, cancellationToken),
                UsedPreviewFallback = false,
                FrameIndex = 0,
                FrameCount = 1,
                SourceFormat = snapshot.Format
            };
            }
        }

        private static OutputImageResult DecodePluginStatic(
            ImageOutputSnapshot snapshot,
            OutputDecodeOptions options,
            ViewTransformState viewTransform,
            CancellationToken cancellationToken)
        {
            if (options.VerifySourceIdentity && snapshot.FileIdentity != null)
            {
                FileIdentityStatus status = snapshot.FileIdentity.VerifyUnchanged();
                if (status != FileIdentityStatus.Unchanged)
                {
                    throw new SourceFileChangedException(snapshot.FilePath, status);
                }
            }
            else if (!File.Exists(ImageFiles.Access(snapshot.FilePath)))
            {
                throw new FileNotFoundException("源图片不存在。", snapshot.FilePath);
            }

            cancellationToken.ThrowIfCancellationRequested();
            string ext = (Path.GetExtension(snapshot.FilePath) ?? "").ToLowerInvariant();
            int targetMax = Math.Max(32768, Math.Max(snapshot.OriginalWidth, snapshot.OriginalHeight));
            long budget = options.MaxOutputPixels > 0
                ? Math.Min(long.MaxValue / 4, options.MaxOutputPixels) * 4L
                : long.MaxValue;

            bool ok = PluginManager.Current.TryDecode(
                snapshot.FilePath,
                ext,
                targetMax,
                targetMax,
                budget,
                cancellationToken,
                out DecodedImageResult decoded,
                out bool pluginDisabled,
                out bool pluginFaulted);

            if (!ok || decoded?.Bitmap == null)
            {
                if (pluginDisabled || PluginManager.IsKnownHeavyExtension(ext))
                {
                    throw new MissingDecoderPluginException(ext, pluginDisabled);
                }
                if (pluginFaulted)
                {
                    throw new NotSupportedException("解码插件运行异常，无法读取原分辨率图像。");
                }
                return TryBuildPreviewFallbackOrThrow(
                    snapshot,
                    options,
                    viewTransform,
                    "无法通过解码插件获取原分辨率图像。",
                    snapshot.OriginalWidth,
                    snapshot.OriginalHeight,
                    cancellationToken);
            }

            BitmapSource rawBitmap = decoded.Bitmap;
            if (!rawBitmap.IsFrozen && rawBitmap.CanFreeze)
            {
                rawBitmap.Freeze();
            }

            int orientation = options.ApplyExifOrientation
                ? OrientationTransformMath.NormalizeExifOrientation(decoded.Orientation)
                : 1;
            int origRawW = decoded.OriginalWidth > 0 ? decoded.OriginalWidth : rawBitmap.PixelWidth;
            int origRawH = decoded.OriginalHeight > 0 ? decoded.OriginalHeight : rawBitmap.PixelHeight;
            bool isDownsampled = rawBitmap.PixelWidth < origRawW || rawBitmap.PixelHeight < origRawH;

            if (isDownsampled && !options.AllowPreviewFallback)
            {
                throw new FullResolutionUnavailableException(
                    $"解码器仅返回降采样位图（{rawBitmap.PixelWidth} × {rawBitmap.PixelHeight}，原图 {origRawW} × {origRawH}），已禁止将预览图冒充原图输出。",
                    origRawW,
                    origRawH,
                    rawBitmap.PixelWidth,
                    rawBitmap.PixelHeight);
            }

            PixelSelectionRect? scaledCrop = ScaleCropForFallback(
                options.CropRect, snapshot.DisplayWidth, snapshot.DisplayHeight,
                rawBitmap.PixelWidth, rawBitmap.PixelHeight, orientation, viewTransform);

            BitmapSource output = PixelTransformUtility.TransformAndCrop(
                rawBitmap, orientation, viewTransform, scaledCrop, cancellationToken);

            OrientationTransformMath.GetExifUprightDimensions(origRawW, origRawH, orientation, out int uprightW, out int uprightH);
            return new OutputImageResult
            {
                Bitmap = output,
                OriginalWidth = uprightW,
                OriginalHeight = uprightH,
                HasAlpha = decoded.HasAlpha || CheckBitmapHasAlpha(output, cancellationToken),
                UsedPreviewFallback = isDownsampled,
                FrameIndex = 0,
                FrameCount = 1,
                SourceFormat = string.IsNullOrWhiteSpace(decoded.FormatDisplayName) ? snapshot.Format : decoded.FormatDisplayName
            };
        }

        private static OutputImageResult TryBuildPreviewFallbackOrThrow(
            ImageOutputSnapshot snapshot,
            OutputDecodeOptions options,
            ViewTransformState viewTransform,
            string reason,
            int originalWidth,
            int originalHeight,
            CancellationToken cancellationToken)
        {
            if (!options.AllowPreviewFallback || options.PreviewFallbackBitmap == null)
            {
                throw new FullResolutionUnavailableException(
                    reason,
                    originalWidth,
                    originalHeight,
                    options.PreviewFallbackBitmap?.PixelWidth ?? 0,
                    options.PreviewFallbackBitmap?.PixelHeight ?? 0);
            }

            BitmapSource preview = options.PreviewFallbackBitmap;
            int orient = options.ApplyExifOrientation ? snapshot.Orientation : 1;
            PixelSelectionRect? scaledCrop = ScaleCropForFallback(
                options.CropRect, snapshot.DisplayWidth, snapshot.DisplayHeight,
                preview.PixelWidth, preview.PixelHeight, orient, viewTransform);

            BitmapSource output = PixelTransformUtility.TransformAndCrop(
                preview, orient, viewTransform, scaledCrop, cancellationToken);

            return new OutputImageResult
            {
                Bitmap = output,
                OriginalWidth = snapshot.OriginalWidth,
                OriginalHeight = snapshot.OriginalHeight,
                HasAlpha = CheckBitmapHasAlpha(output, cancellationToken),
                UsedPreviewFallback = true,
                FrameIndex = snapshot.FrameIndex,
                FrameCount = snapshot.FrameCount,
                SourceFormat = snapshot.Format
            };
        }

        private static PixelSelectionRect? ScaleCropForFallback(
            PixelSelectionRect? originalCrop,
            int originalDisplayW,
            int originalDisplayH,
            int availableRawW,
            int availableRawH,
            int orientation,
            ViewTransformState viewTransform)
        {
            if (!originalCrop.HasValue)
            {
                return null;
            }
            OrientationTransformMath.GetDisplayDimensions(availableRawW, availableRawH, orientation, viewTransform,
                out int availDisplayW, out int availDisplayH);
            if (availDisplayW == originalDisplayW && availDisplayH == originalDisplayH)
            {
                return originalCrop;
            }
            if (originalDisplayW <= 0 || originalDisplayH <= 0)
            {
                return null;
            }

            PixelSelectionRect c = originalCrop.Value;
            double sx = (double)availDisplayW / originalDisplayW;
            double sy = (double)availDisplayH / originalDisplayH;
            PixelSelectionRect mapped = SelectionRectHelper.NormalizeFromPoints(
                new Point(c.X * sx, c.Y * sy),
                new Point(c.Right * sx, c.Bottom * sy),
                availDisplayW,
                availDisplayH);
            return mapped.IsValid ? mapped : null;
        }

        private static int ReadOrientation(BitmapFrame frame, string query)
        {
            try
            {
                if (frame.Metadata is BitmapMetadata meta &&
                    meta.GetQuery(query) is ushort value && value is >= 1 and <= 8)
                {
                    return value;
                }
            }
            catch (Exception)
            {
            }
            return 1;
        }

        private static bool CheckBitmapHasAlpha(BitmapSource bitmap, CancellationToken token)
        {
            if (bitmap == null || bitmap.Format == PixelFormats.Bgr32 || bitmap.Format == PixelFormats.Bgr24)
            {
                return false;
            }
            BitmapSource bgra = bitmap.Format == PixelFormats.Bgra32
                ? bitmap
                : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int stride = checked(bgra.PixelWidth * 4);
            int rows = Math.Min(bgra.PixelHeight, Math.Max(1, 262144 / stride));
            byte[] block = new byte[stride * rows];
            for (int y = 0; y < bgra.PixelHeight; y += rows)
            {
                token.ThrowIfCancellationRequested();
                bgra.CopyPixels(
                    new Int32Rect(0, y, bgra.PixelWidth, Math.Min(rows, bgra.PixelHeight - y)),
                    block,
                    stride,
                    0);
                if (StaticImage.ContainsTransparency(block))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
