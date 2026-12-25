using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer;

internal enum ExportMode { Save, Frame, Batch }

public partial class OutputDialog : Window
{
    private readonly ImageOutputSnapshot source;
    private readonly BitmapSource preview;
    private readonly PixelSelectionRect? cropRect;
    private readonly string stem;
    private readonly bool batch;
    private bool updating;
    internal readonly OutputOptions Options = new();
    internal readonly FrameExport Frames = new();
    public double BodyLimit => Math.Max(180, SystemParameters.WorkArea.Height - 225);

    internal OutputDialog(ImageOutputSnapshot snapshot, BitmapSource bitmap, ExportMode mode, string fallback, PixelSelectionRect? cropRect = null)
    {
        InitializeComponent();
        source = snapshot;
        preview = bitmap;
        this.cropRect = cropRect.HasValue && cropRect.Value.IsValid ? cropRect : null;
        Options.CropRect = this.cropRect;
        batch = mode == ExportMode.Batch;
        stem = Path.GetFileNameWithoutExtension(source.FilePath);
        bool isCrop = !batch && this.cropRect.HasValue;
        Title = batch ? "批量导出帧" : isCrop ? "另存选区" : mode == ExportMode.Frame ? "保存当前帧为 PNG" : "图片另存与转换";
        Caption.Text = (batch ? $"共 {source.FrameCount} 帧" :
            isCrop
                ? (source.IsAnimated
                    ? $"选区 {this.cropRect.Value.Width} × {this.cropRect.Value.Height} px · 第 {source.FrameIndex + 1} 帧 / 共 {source.FrameCount} 帧"
                    : $"选区 {this.cropRect.Value.Width} × {this.cropRect.Value.Height} px")
                : source.IsAnimated ? $"仅保存第 {source.FrameIndex + 1} 帧 / 共 {source.FrameCount} 帧" : "另存副本")
            + "   ·   " + Path.GetFileName(source.FilePath);
        Submit.Content = batch ? "导出帧" : "另存为";
        Last.Text = source.FrameCount.ToString();
        string folder = Path.GetDirectoryName(source.FilePath);
        string defaultSuffix = isCrop
            ? (source.IsAnimated ? $"_{source.FrameIndex + 1:D4}_选区" : "_选区")
            : (source.IsAnimated ? $"_{source.FrameIndex + 1:D4}" : "_副本");
        Target.Text = batch ? folder : Path.Combine(folder, stem + defaultSuffix + ".png");
        if (batch) TargetLabel.Text = "选择父目录（自动创建同名子目录）";
        Single.Visibility = VisibleWhen(!batch);
        Batch.Visibility = VisibleWhen(batch);
        Formats.IsEnabled = mode != ExportMode.Frame;
        if (isCrop)
        {
            Apply.IsChecked = true;
            Apply.IsEnabled = false;
            Apply.ToolTip = "选区基于当前视图方向截取，已自动应用当前旋转与翻转。";
        }
        if (!batch && bitmap != null && (long)source.OriginalWidth * source.OriginalHeight > OutputOptions.PixelLimit)
            fallback = "原图超过 6400 万像素，无法全尺寸解码。";
        if (fallback != null)
        {
            Preview.Visibility = Visibility.Visible;
            Preview.ToolTip = fallback;
        }
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) => Refresh(e.OriginalSource)));
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => Refresh(e.OriginalSource)));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => Refresh(e.OriginalSource)));
        Quality.ValueChanged += (_, _) => Refresh(null);
        Refresh(null);
    }

    private static Visibility VisibleWhen(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
    private static int Positive(TextBox box) => int.TryParse(box.Text, out int n) && n > 0
        ? n : throw new ArgumentException("请输入有效的正整数。");

    private void Refresh(object sender)
    {
        if (updating) return;
        updating = true;
        Submit.IsEnabled = false;
        try
        {
            string path = Target.Text.Trim();
            if (batch)
            {
                First.IsEnabled = Last.IsEnabled = Range.IsChecked == true;
                Frames.First = First.IsEnabled ? Positive(First) : 1;
                Frames.Last = Last.IsEnabled ? Positive(Last) : source.FrameCount;
                Frames.Step = Positive(Step);
                if (Frames.Last < Frames.First || Frames.Last > source.FrameCount)
                    throw new ArgumentException($"帧范围应在 1 到 {source.FrameCount} 之间，结束帧不能小于起始帧。");
                ValidatePath(path);
                Frames.DirectoryPath = Path.Combine(path, stem);
                Summary.Text = $"第 {Frames.First}–{Frames.Last} 帧 · 步长 {Frames.Step} · 预计 {Frames.Count} 张 PNG\n{Frames.DirectoryPath}";
            }
            else
            {
                Options.Format = Jpeg.IsChecked == true ? OutputFormat.JPEG : Bmp.IsChecked == true ?
                    OutputFormat.BMP : Tiff.IsChecked == true ? OutputFormat.TIFF : OutputFormat.PNG;
                Lossy.Visibility = VisibleWhen(Jpeg.IsChecked == true);
                Matte.Visibility = VisibleWhen(Jpeg.IsChecked == true || Bmp.IsChecked == true);
                Keep.Visibility = Warning.Visibility = VisibleWhen(Jpeg.IsChecked == true || Tiff.IsChecked == true);
                Options.KeepMetadata = Keep.Visibility == Visibility.Visible && Keep.IsChecked == true;
                Options.Quality = (int)Quality.Value;
                Options.ApplyView = Apply.IsChecked == true;
                Options.Preview = Preview.IsChecked == true;
                if (sender is RadioButton format && format.Parent == Formats && format.IsChecked == true && path.Length > 0)
                    Target.Text = path = Path.ChangeExtension(path, Options.Extension);
                if (Preview.Visibility == Visibility.Visible && !Options.Preview)
                    throw new ArgumentException(Preview.ToolTip + " 请勾选按预览尺寸导出或取消。");
                CalculateSize(sender);
                if (Matte.Visibility == Visibility.Visible)
                {
                    if (!AppSettings.TryParseHexColor(Hex.Text, out string hex)) throw new ArgumentException("请填写 #RRGGBB 底色。");
                    Options.Background = AppSettings.ParseHexColor(hex, Colors.White);
                    Swatch.Background = new SolidColorBrush(Options.Background);
                }
                ValidatePath(path);
                if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
                    throw new ArgumentException("请填写目标文件名。");
                Options.Path = Path.ChangeExtension(path, Options.Extension);
                Summary.Text = $"{Options.Format}   ·   {Options.Width} × {Options.Height} px\n{Options.Path}";

            }
            Summary.Foreground = new SolidColorBrush(Color.FromRgb(117, 202, 255));
            Submit.IsEnabled = true;
        }
        catch (Exception ex)
        {
            Summary.Foreground = new SolidColorBrush(Color.FromRgb(255, 171, 163));
            Summary.Text = ex.Message;
        }
        finally { updating = false; }
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请填写完整目标路径。");
    }

    private void CalculateSize(object sender)
    {
        int w, h;
        if (cropRect.HasValue)
        {
            PixelSelectionRect crop = cropRect.Value;
            if (Options.Preview && preview != null)
            {
                OrientationTransformMath.GetDisplayDimensions(
                    preview.PixelWidth, preview.PixelHeight, source.Orientation,
                    Options.ApplyView ? source.ViewTransform : default, out int pw, out int ph);
                double sx = source.DisplayWidth > 0 ? (double)pw / source.DisplayWidth : 1.0;
                double sy = source.DisplayHeight > 0 ? (double)ph / source.DisplayHeight : 1.0;
                PixelSelectionRect mapped = SelectionRectHelper.NormalizeFromPoints(
                    new Point(crop.X * sx, crop.Y * sy),
                    new Point(crop.Right * sx, crop.Bottom * sy),
                    pw, ph);
                w = mapped.IsValid ? mapped.Width : Math.Max(1, OutputOptions.Scale(crop.Width, sx));
                h = mapped.IsValid ? mapped.Height : Math.Max(1, OutputOptions.Scale(crop.Height, sy));
            }
            else
            {
                w = crop.Width;
                h = crop.Height;
            }
        }
        else
        {
            w = source.OriginalWidth;
            h = source.OriginalHeight;
            if (Options.Preview)
            {
                w = preview.PixelWidth;
                h = preview.PixelHeight;
                if (source.Orientation >= 5) (w, h) = (h, w);
            }
            if (Options.ApplyView && (source.ViewTransform.QuarterTurns & 1) != 0) (w, h) = (h, w);
        }
        bool exact = Exact.IsChecked == true;
        Sizing.Visibility = VisibleWhen(Original.IsChecked != true);
        Ratio.Visibility = YSize.Visibility = VisibleWhen(exact);
        Units.Text = exact ? "×" : Percent.IsChecked == true ? "%" : "px";
        if (sender == Exact || sender == Percent || sender == Longest)
        {
            XSize.Text = exact ? w.ToString() : Percent.IsChecked == true ? "100" : "1600";
            YSize.Text = h.ToString();
        }
        if (exact)
        {
            if (Ratio.IsChecked == true)
            {
                if (sender == YSize) XSize.Text = OutputOptions.Scale(w, (double)Positive(YSize) / h).ToString();
                else YSize.Text = OutputOptions.Scale(h, (double)Positive(XSize) / w).ToString();
            }
            w = Positive(XSize);
            h = Positive(YSize);
        }
        else if (Original.IsChecked != true)
        {
            double k = Percent.IsChecked == true ? Positive(XSize) / 100d : Math.Min(1, (double)Positive(XSize) / Math.Max(w, h));
            w = OutputOptions.Scale(w, k);
            h = OutputOptions.Scale(h, k);
        }
        OutputOptions.CheckSize(w, h);
        Options.Width = w;
        Options.Height = h;
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        if (batch)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = Target.Text };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Target.Text = dialog.SelectedPath;
        }
        else
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = Target.Text, OverwritePrompt = false,
                Filter = $"{Options.Format}|*{Options.Extension}", DefaultExt = Options.Extension
            };
            if (dialog.ShowDialog(this) == true) Target.Text = dialog.FileName;
        }
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        Refresh(null);
        if (!Submit.IsEnabled) return;
        try
        {
            if (!batch)
            {
                if (SafeFileWriter.PathsReferToSameFile(Options.Path, source.FilePath))
                    throw new IOException("不能覆盖原图，请另选位置。");
                if (File.Exists(ImageFiles.Access(Options.Path)))
                {
                    var choice = MessageBox.Show(this, "文件已存在。选“是”自动编号，选“否”另选位置。", Title,
                        MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                    if (choice == MessageBoxResult.Cancel) return;
                    if (choice == MessageBoxResult.No) { Browse(sender, e); return; }
                    Options.Path = SafeFileWriter.GenerateUniquePath(Options.Path);
                }
            }
            DialogResult = true;
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, Title); }
    }
}
