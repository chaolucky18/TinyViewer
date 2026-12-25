using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer;

internal enum OutputFormat { JPEG, PNG, BMP, TIFF }

internal sealed class OutputOptions
{
    internal const long PixelLimit = 64000000;
    internal OutputFormat Format = OutputFormat.PNG;
    internal int Width, Height, Quality = 90;
    internal bool ApplyView = true, KeepMetadata, Preview;
    internal Color Background = Colors.White;
    internal string Path;
    internal PixelSelectionRect? CropRect;
    internal string Extension => Format switch
    {
        OutputFormat.JPEG => ".jpg", OutputFormat.TIFF => ".tif",
        OutputFormat.BMP => ".bmp", _ => ".png"
    };

    internal static int Scale(int value, double factor) =>
        Math.Max(1, checked((int)Math.Round(value * factor, MidpointRounding.AwayFromZero)));

    internal static void CheckSize(int width, int height)
    {
        if (width < 1 || height < 1 || width > 65535 || height > 65535 || (long)width * height > PixelLimit)
            throw new ArgumentException("请缩小尺寸，单边最多 65535，最多 6400 万像素。");
    }
}

internal static class OutputEncoder
{
    internal static void Verify(ImageOutputSnapshot source)
    {
        var status = source.FileIdentity?.VerifyUnchanged() ?? FileIdentityStatus.ModifiedOrReplaced;
        if (status != FileIdentityStatus.Unchanged)
            throw new SourceFileChangedException(source.FilePath, status);
    }

    internal static BitmapSource Flatten(BitmapSource source, Color color, CancellationToken token)
    {
        BitmapSource pixels = source.Format == PixelFormats.Pbgra32 ? source :
            new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        int w = pixels.PixelWidth, h = pixels.PixelHeight;
        var result = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        var buffer = new byte[checked(w * 4 * Math.Min(32, h))];
        for (int y = 0; y < h; y += 32)
        {
            token.ThrowIfCancellationRequested();
            var rect = new Int32Rect(0, y, w, Math.Min(32, h - y));
            pixels.CopyPixels(rect, buffer, w * 4, 0);
            for (int i = 0; i < rect.Height * w * 4; i += 4)
            {
                int alpha = 255 - buffer[i + 3];
                buffer[i] += (byte)((color.B * alpha + 127) / 255);
                buffer[i + 1] += (byte)((color.G * alpha + 127) / 255);
                buffer[i + 2] += (byte)((color.R * alpha + 127) / 255);
                buffer[i + 3] = 255;
            }
            result.WritePixels(rect, buffer, w * 4, 0);
        }
        result.Freeze();
        return result;
    }

    // Copy selected camera fields only. Never carry an old orientation, thumbnail or GPS block.
    private static BitmapMetadata CameraFields(string path, OutputFormat format)
    {
        using var file = File.OpenRead(ImageFiles.Access(path));
        var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder.Frames[0].Metadata is not BitmapMetadata input) return null;
        bool jpeg = format == OutputFormat.JPEG;
        var output = new BitmapMetadata(jpeg ? "jpg" : "tiff");
        string from = input.Format == "jpg" ? "/app1/ifd" : "/ifd";
        string to = jpeg ? "/app1/ifd" : "/ifd";
        bool copied = false;
        foreach (int tag in new[] { 271, 272, 33434, 33437, 34855, 36867, 36868, 37380, 37385, 37386, 42036 })
        {
            string key = (tag < 300 ? "" : "/exif") + "/{ushort=" + tag + "}";
            object value = input.GetQuery(from + key);
            if (value == null) continue;
            output.SetQuery(to + key, value);
            copied = true;
        }
        return copied ? output : null;
    }

    internal static void Save(BitmapSource pixels, OutputOptions options, ImageOutputSnapshot source,
        CancellationToken token, string[] protectedPaths = null)
    {
        int w = options.Width, h = options.Height;
        OutputOptions.CheckSize(w, h);
        token.ThrowIfCancellationRequested();
        if (pixels.PixelWidth != w || pixels.PixelHeight != h)
            pixels = new TransformedBitmap(pixels, new ScaleTransform((double)w / pixels.PixelWidth, (double)h / pixels.PixelHeight));
        if (options.Format is OutputFormat.JPEG or OutputFormat.BMP)
            pixels = Flatten(pixels, options.Background, token);
        BitmapEncoder encoder = options.Format switch
        {
            OutputFormat.JPEG => new JpegBitmapEncoder { QualityLevel = options.Quality },
            OutputFormat.BMP => new BmpBitmapEncoder(),
            OutputFormat.TIFF => new TiffBitmapEncoder { Compression = TiffCompressOption.Zip },
            _ => new PngBitmapEncoder()
        };
        var metadata = options.KeepMetadata && options.Format is OutputFormat.JPEG or OutputFormat.TIFF
            ? CameraFields(source.FilePath, options.Format) : null;
        encoder.Frames.Add(BitmapFrame.Create(pixels, null, metadata, null));
        SafeFileWriter.WriteAtomic(options.Path, encoder.Save, temp =>
        {
            token.ThrowIfCancellationRequested();
            using var file = File.OpenRead(ImageFiles.Access(temp));
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth != w || frame.PixelHeight != h) return false;
            frame.CopyPixels(new Int32Rect(0, h - 1, 1, 1), new byte[16], 16, 0);
            if (source != null) Verify(source);
            return true;
        }, protectedPaths ?? (source == null ? null : new[] { source.FilePath }), cancellationToken: token);
    }
}

internal sealed class FrameExport
{
    internal int First = 1, Last, Step = 1;
    internal string DirectoryPath;
    internal int Count => (Last - First) / Step + 1;

    internal string Run(ImageOutputSnapshot source, CancellationToken token, IProgress<int> progress)
    {
        if (First < 1 || Last < First || Last > source.FrameCount || Step < 1)
            throw new ArgumentException("帧范围或步长无效。");
        int saved = 0, failed = 0, skipped = 0;
        string reason = "";
        try
        {
            OutputEncoder.Verify(source);
            OutputOptions.CheckSize(source.DisplayWidth, source.DisplayHeight);
            Directory.CreateDirectory(ImageFiles.Access(DirectoryPath));
            using var reader = ImageOutputService.OpenAnimationReader(source, cancellationToken: token);
            string stem = Path.GetFileNameWithoutExtension(source.FilePath);
            for (int n = 0; n < Count; n++)
            {
                token.ThrowIfCancellationRequested();
                int number = First + n * Step;
                string path = Path.Combine(DirectoryPath, $"{stem}_{number:D4}.png");
                if (File.Exists(ImageFiles.Access(path))) skipped++;
                else
                {
                    var frame = reader.ReadFrame(number - 1, source.ViewTransform, cancellationToken: token);
                    try
                    {
                        OutputEncoder.Save(frame, new OutputOptions
                        {
                            Path = path, Width = frame.PixelWidth, Height = frame.PixelHeight
                        }, source, token);
                        saved++;
                    }
                    catch (TargetFileExistsException) { skipped++; }
                    catch (SourceFileChangedException) { throw; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failed++;
                        reason = ex.Message;
                        break;
                    }
                }
                progress?.Report(n + 1);
            }
        }
        catch (OperationCanceledException) { reason = "已取消"; }
        catch (Exception ex) { reason = ex.Message; }
        return $"成功 {saved}　失败 {failed}　跳过 {skipped}　未处理 {Count - saved - failed - skipped}\n{reason}";
    }

}
