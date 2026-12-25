using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer;

public partial class MainWindow
{
    private OutputProgress outputJob;
    private bool copying;

    private void RegisterOutputActions()
    {
        var actions = new List<HostMenuAction>();
        for (int i = (int)ShortcutAction.CopyImage; i <= (int)ShortcutAction.CopyBase64; i++)
        {
            var action = (ShortcutAction)i;
            actions.Add(new HostMenuAction
            {
                Group = ContextMenuGroup.Copy, ActionId = action.ToString(), Order = i,
                Label = action switch
                {
                    ShortcutAction.CopyImage => "复制图片（粘贴到微信等）",
                    ShortcutAction.CopyFile => "复制文件（粘贴到文件夹）",
                    _ => ShortcutCatalog.Labels[i]
                },
                Execute = () => CopyOutput(action)
            });
        }
        void Add(string id, string label, Action run, bool animated = true) =>
            actions.Add(new HostMenuAction
            {
                Group = ContextMenuGroup.SaveAndExport, ActionId = id, Order = actions.Count,
                Label = label, AnimatedOnly = animated, Execute = run
            });
        Add("Save", "图片另存与转换…", () => Export(ExportMode.Save), false);
        Add("CopyFrame", "复制当前帧", () => CopyOutput(ShortcutAction.CopyImage));
        Add("SaveFrame", "保存当前帧为 PNG…", () => Export(ExportMode.Frame));
        Add("Frames", "批量导出帧…", () => Export(ExportMode.Batch));
        RegisterHostMenuActions("host.output", actions);
    }

    private async void CopyOutput(ShortcutAction action)
    {
        if (copying || currentImage == null || closing) return;
        copying = true;
        try
        {
            var source = CreateCurrentOutputSnapshot();
            var formats = await Task.Run(async () =>
            {
                OutputEncoder.Verify(source);
                if (action == ShortcutAction.CopyFile) return OutputClipboard.FileDrop(source.FilePath);
                if (action == ShortcutAction.CopyImage)
                {
                    var result = await ImageOutputService.DecodeFullResolutionAsync(source,
                        new OutputDecodeOptions { MaxOutputPixels = OutputOptions.PixelLimit });
                    return OutputClipboard.Pixels(result.Bitmap);
                }
                string text = OutputClipboard.Text(action, source);
                return new Dictionary<uint, byte[]> { [13] = Encoding.Unicode.GetBytes(text + "\0") };
            });
            if (closing) return;
            await OutputClipboard.WriteAsync(new WindowInteropHelper(this).Handle, formats);
            ShowTransientNotice(action == ShortcutAction.CopyImage && source.IsAnimated
                ? $"已复制第 {source.FrameIndex + 1} 帧" : "已" + ShortcutCatalog.Labels[(int)action]);
        }
        catch (Exception ex) { if (!closing) ShowPluginNotice("复制失败：" + ex.Message, 4000); }
        finally { copying = false; }
    }

    private async void Export(ExportMode mode) =>
        await ExportCoreAsync(mode, cropRect: null);

    private async Task<bool> ExportCoreAsync(ExportMode mode, PixelSelectionRect? cropRect)
    {
        if (outputJob != null) { outputJob.Activate(); return false; }
        if (currentImage == null || closing || dialogOpen) return false;
        try
        {
            var source = CreateCurrentOutputSnapshot();
            BitmapSource bitmap = Canvas.ActiveFrame;
            if (mode != ExportMode.Batch && bitmap != null && !bitmap.IsFrozen)
                bitmap = (BitmapSource)bitmap.GetAsFrozen();
            string fallback = null;
            while (!closing)
            {
                var dialog = new OutputDialog(source, bitmap, mode, fallback, cropRect) { Owner = this };
                dialogOpen = true;
                try { if (dialog.ShowDialog() != true) return false; }
                finally { EndDialog(); }
                var options = dialog.Options;
                bool batch = mode == ExportMode.Batch;
                using var cancel = new CancellationTokenSource();
                outputJob = new OutputProgress(cancel, batch ? dialog.Frames.Count : 3) { Owner = this };
                string report = null;
                try
                {
                    outputJob.Show();
                    var progress = outputJob.Progress;
                    if (batch)
                        report = await Task.Run(() => dialog.Frames.Run(source, cancel.Token, progress));
                    else
                        await Task.Run(() => SaveSnapshot(source, bitmap, options, cancel.Token, progress));
                }
                catch (Exception ex) when (!batch && !options.Preview && bitmap != null &&
                    ex is FullResolutionUnavailableException or MissingDecoderPluginException)
                {
                    fallback = ex.Message;
                    MessageBox.Show(this, fallback + "\n可取消，或勾选按预览尺寸导出。", "原分辨率不可用");
                    continue;
                }
                finally
                {
                    outputJob.Finish();
                    outputJob = null;
                }
                if (batch) MessageBox.Show(this, report + "\n" + dialog.Frames.DirectoryPath, "帧导出结果");
                else ShowTransientNotice("已保存 " + Path.GetFileName(options.Path));
                return true;
            }
            return false;
        }
        catch (OperationCanceledException) { ShowTransientNotice("已取消导出"); return false; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
    }

    internal async Task<bool> CopySelectionToClipboardAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default)
    {
        if (copying || currentImage == null || closing || !selection.IsValid) return false;
        copying = true;
        try
        {
            var source = CreateCurrentOutputSnapshot();
            var formats = await Task.Run(async () =>
            {
                OutputEncoder.Verify(source);
                var result = await ImageOutputService.DecodeFullResolutionAsync(source,
                    new OutputDecodeOptions
                    {
                        ApplyViewTransform = true,
                        CropRect = selection,
                        MaxOutputPixels = OutputOptions.PixelLimit
                    }, cancellationToken).ConfigureAwait(false);
                return OutputClipboard.Pixels(result.Bitmap);
            }, cancellationToken);
            if (closing) return false;
            await OutputClipboard.WriteAsync(new WindowInteropHelper(this).Handle, formats);
            ShowTransientNotice(source.IsAnimated
                ? $"已复制选区（{selection.Width} × {selection.Height}，第 {source.FrameIndex + 1} 帧）"
                : $"已复制选区（{selection.Width} × {selection.Height}）");
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            if (!closing) ShowPluginNotice("复制选区失败：" + ex.Message, 4000);
            return false;
        }
        finally { copying = false; }
    }

    internal Task<bool> SaveSelectionAsAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default)
    {
        if (!selection.IsValid || cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }
        return ExportCoreAsync(ExportMode.Save, selection);
    }

    internal async Task<SelectionPaletteResult> ExtractSelectionPaletteAsync(
        PixelSelectionRect selection,
        int maxColors = 6,
        bool ignoreNearBlack = false,
        bool ignoreNearWhite = false,
        CancellationToken cancellationToken = default)
    {
        if (!selection.IsValid || currentImage == null || closing)
        {
            return new SelectionPaletteResult { IsAvailable = true, EmptyReason = "NoImage" };
        }
        if (!PalettePluginService.IsPalettePluginEnabled(pluginManager))
        {
            return new SelectionPaletteResult
            {
                IsAvailable = false,
                UnavailableReason = "主色提取插件已禁用或未安装，请在「设置 → 插件管理」中启用“图片主色提取”后重试。"
            };
        }

        ImageOutputSnapshot source = CreateCurrentOutputSnapshot();
        BitmapSource preview = Canvas.ActiveFrame;
        if (preview != null && !preview.IsFrozen)
        {
            preview = (BitmapSource)preview.GetAsFrozen();
        }

        return await Task.Run(async () =>
        {
            OutputImageResult decoded = await ImageOutputService.DecodeFullResolutionAsync(
                source,
                new OutputDecodeOptions
                {
                    ApplyViewTransform = true,
                    CropRect = selection,
                    MaxOutputPixels = OutputOptions.PixelLimit,
                    AllowPreviewFallback = preview != null,
                    PreviewFallbackBitmap = preview
                },
                cancellationToken).ConfigureAwait(false);

            PaletteServiceResult serviceResult = PalettePluginService.ExtractFromBitmap(
                decoded.Bitmap,
                maxColors,
                ignoreNearBlack,
                ignoreNearWhite,
                cancellationToken,
                pluginManager);

            var colors = new List<PaletteColorInfo>(serviceResult.Colors?.Count ?? 0);
            if (serviceResult.Colors != null)
            {
                foreach (PaletteColorSummary item in serviceResult.Colors)
                {
                    colors.Add(new PaletteColorInfo
                    {
                        R = item.R,
                        G = item.G,
                        B = item.B,
                        Hex = item.Hex,
                        Rgb = item.Rgb,
                        Ratio = item.Ratio,
                        Percent = item.Percent,
                        PixelCount = item.PixelCount
                    });
                }
            }

            return new SelectionPaletteResult
            {
                IsAvailable = serviceResult.IsAvailable,
                UnavailableReason = serviceResult.UnavailableReason,
                Colors = colors,
                EmptyReason = serviceResult.EmptyReason,
                ValidSampledPixels = serviceResult.ValidSampledPixels
            };
        }, cancellationToken);
    }

    internal static async Task SaveSnapshot(ImageOutputSnapshot source, BitmapSource preview,
        OutputOptions options, CancellationToken token, IProgress<int> progress)
    {
        OutputEncoder.Verify(source);
        progress?.Report(1);
        BitmapSource pixels;
        if (options.Preview)
        {
            PixelSelectionRect? previewCrop = ScaleSelectionForPreview(
                options.CropRect, source, preview, options.ApplyView);
            pixels = PixelTransformUtility.TransformAndCrop(preview, source.Orientation,
                options.ApplyView ? source.ViewTransform : default, previewCrop, cancellationToken: token);
        }
        else
        {
            pixels = (await ImageOutputService.DecodeFullResolutionAsync(source, new OutputDecodeOptions
            {
                ApplyViewTransform = options.ApplyView,
                CropRect = options.CropRect,
                MaxOutputPixels = OutputOptions.PixelLimit
            }, token).ConfigureAwait(false)).Bitmap;
        }
        progress?.Report(2);
        OutputEncoder.Save(pixels, options, source, token);
        progress?.Report(3);
    }

    private static PixelSelectionRect? ScaleSelectionForPreview(
        PixelSelectionRect? crop,
        ImageOutputSnapshot source,
        BitmapSource preview,
        bool applyView)
    {
        if (!crop.HasValue || !crop.Value.IsValid || preview == null)
        {
            return null;
        }
        OrientationTransformMath.GetDisplayDimensions(
            preview.PixelWidth, preview.PixelHeight, source.Orientation,
            applyView ? source.ViewTransform : default, out int pw, out int ph);
        if (pw == source.DisplayWidth && ph == source.DisplayHeight)
        {
            return crop;
        }
        if (source.DisplayWidth <= 0 || source.DisplayHeight <= 0)
        {
            return null;
        }
        PixelSelectionRect c = crop.Value;
        double sx = (double)pw / source.DisplayWidth;
        double sy = (double)ph / source.DisplayHeight;
        PixelSelectionRect mapped = SelectionRectHelper.NormalizeFromPoints(
            new Point(c.X * sx, c.Y * sy),
            new Point(c.Right * sx, c.Bottom * sy),
            pw, ph);
        return mapped.IsValid ? mapped : null;
    }
}

internal sealed class OutputProgress : Window
{
    private readonly CancellationTokenSource cancel;
    private readonly Button stop = new() { Content = "取消导出", Padding = new Thickness(14, 5, 14, 5), HorizontalAlignment = HorizontalAlignment.Right };
    private bool finished;
    internal IProgress<int> Progress { get; }

    internal OutputProgress(CancellationTokenSource cancellation, int count)
    {
        cancel = cancellation;
        Title = "正在导出";
        Background = new SolidColorBrush(Color.FromRgb(39, 43, 50));
        FontFamily = new FontFamily("Microsoft YaHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Width = 390;
        SizeToContent = SizeToContent.Height;
        var bar = new ProgressBar { Maximum = count, Height = 8, Margin = new Thickness(0, 0, 0, 16),
            Foreground = new SolidColorBrush(Color.FromRgb(117, 202, 255)) };
        Progress = new Progress<int>(n => { bar.Value = n; Title = $"正在导出　{n} / {count}"; });
        Content = new StackPanel { Margin = new Thickness(20), Children = { bar, stop } };
        stop.Click += (_, _) => RequestStop();
        Closing += (_, e) => { if (!finished) { e.Cancel = true; RequestStop(); } };
    }

    internal void RequestStop()
    {
        cancel.Cancel();
        stop.Content = "正在取消，请等待清理…";
        stop.IsEnabled = false;
    }

    internal void Finish() { finished = true; Close(); }
}
