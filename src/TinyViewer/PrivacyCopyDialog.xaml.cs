using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TinyViewer
{
    public partial class PrivacyCopyDialog : Window
    {
        private readonly ImageOutputSnapshot source;
        private readonly string sourceActualFormat;
        private readonly string stem;
        private bool updating;
        private bool userEditedPath;

        internal PrivacyCleanOptions Options { get; } = new();
        public double BodyLimit => Math.Max(220, SystemParameters.WorkArea.Height - 230);

        internal PrivacyCopyDialog(
            ImageOutputSnapshot snapshot,
            PrivacyInspectionReport currentReport,
            string actualFormatHint = null)
        {
            InitializeComponent();
            SourceInitialized += (_, _) =>
                WindowChromeHelper.ApplyTitleBar(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            source = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            sourceActualFormat = !string.IsNullOrWhiteSpace(actualFormatHint)
                ? actualFormatHint
                : (!string.IsNullOrWhiteSpace(currentReport?.ActualFormat) ? currentReport.ActualFormat : source.Format);

            stem = Path.GetFileNameWithoutExtension(source.FilePath);
            string fileName = Path.GetFileName(source.FilePath);

            string statusNote = currentReport == null
                ? "将按所选模式生成独立副本并在写出后进行独立重读验证。"
                : currentReport.Status switch
                {
                    PrivacyInspectionStatus.Detected => $"{currentReport.StatusTitle}：{currentReport.StatusDetail}",
                    PrivacyInspectionStatus.CleanChecked => $"{currentReport.StatusTitle}（{currentReport.CheckedScope}）",
                    _ => $"{currentReport.StatusTitle}：{currentReport.StatusDetail}"
                };

            SourceSubtitle.Text = $"源文件：{fileName}  ·  {statusNote}";

            OutputFormat defaultFormat = PrivacyStripper.SuggestDefaultOutputFormat(sourceActualFormat);
            switch (defaultFormat)
            {
                case OutputFormat.JPEG: JpegRadio.IsChecked = true; break;
                case OutputFormat.TIFF: TiffRadio.IsChecked = true; break;
                case OutputFormat.BMP: BmpRadio.IsChecked = true; break;
                default: PngRadio.IsChecked = true; break;
            }

            if (source.IsAnimated)
            {
                AnimatedWarningBorder.Visibility = Visibility.Visible;
                AnimatedWarningText.Text = $"当前图片为动图（共 {source.FrameCount} 帧），当前停留在第 {source.FrameIndex + 1} 帧。隐私副本输出无法保留动画。";
                ConfirmAnimatedCheck.Content = $"我已确认：仅导出第 {source.FrameIndex + 1} 帧为静态无隐私副本（不保留动画）";
            }

            string dir = Path.GetDirectoryName(source.FilePath) ?? "";
            TargetPathBox.Text = BuildDefaultPath(dir, PrivacyCleanMode.StripAllPrivacy, defaultFormat);

            AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) =>
            {
                if (!updating && e.OriginalSource == TargetPathBox)
                {
                    userEditedPath = true;
                }
                RefreshState(e.OriginalSource);
            }));
            AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => RefreshState(e.OriginalSource)));
            AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => RefreshState(e.OriginalSource)));
            QualitySlider.ValueChanged += (_, _) =>
            {
                QualityValueText.Text = ((int)QualitySlider.Value).ToString();
                RefreshState(QualitySlider);
            };

            RefreshState(null);
        }

        private string BuildDefaultPath(string dir, PrivacyCleanMode mode, OutputFormat format)
        {
            string suffix = mode == PrivacyCleanMode.StripLocationOnly ? "_无定位" : "_无隐私";
            string frameTag = source.IsAnimated ? $"_F{source.FrameIndex + 1:D4}" : "";
            string ext = format switch
            {
                OutputFormat.JPEG => ".jpg",
                OutputFormat.TIFF => ".tif",
                OutputFormat.BMP => ".bmp",
                _ => ".png"
            };
            return Path.Combine(dir, stem + frameTag + suffix + ext);
        }

        private void RefreshState(object sender)
        {
            if (updating) return;
            updating = true;
            SubmitButton.IsEnabled = false;
            try
            {
                PrivacyCleanMode mode = StripLocationRadio.IsChecked == true
                    ? PrivacyCleanMode.StripLocationOnly
                    : PrivacyCleanMode.StripAllPrivacy;

                OutputFormat format = JpegRadio.IsChecked == true ? OutputFormat.JPEG
                    : TiffRadio.IsChecked == true ? OutputFormat.TIFF
                    : BmpRadio.IsChecked == true ? OutputFormat.BMP
                    : OutputFormat.PNG;

                Options.Mode = mode;
                Options.OutputFormat = format;
                Options.Quality = (int)QualitySlider.Value;
                Options.PreserveColorProfile = PreserveIccCheck.IsChecked == true;
                Options.ConfirmAnimatedSingleFrame = !source.IsAnimated || ConfirmAnimatedCheck.IsChecked == true;

                QualityPanel.Visibility = format == OutputFormat.JPEG ? Visibility.Visible : Visibility.Collapsed;
                MattePanel.Visibility = format is OutputFormat.JPEG or OutputFormat.BMP ? Visibility.Visible : Visibility.Collapsed;
                PreserveIccCheck.IsEnabled = format != OutputFormat.BMP;

                if (!userEditedPath && (sender == StripAllRadio || sender == StripLocationRadio ||
                                        (sender is RadioButton rb && rb.Parent == FormatRadios)))
                {
                    string dir = Path.GetDirectoryName(source.FilePath) ?? "";
                    TargetPathBox.Text = BuildDefaultPath(dir, mode, format);
                }
                else if (sender is RadioButton rb2 && rb2.Parent == FormatRadios && !string.IsNullOrWhiteSpace(TargetPathBox.Text))
                {
                    TargetPathBox.Text = Path.ChangeExtension(TargetPathBox.Text.Trim(), Options.Extension);
                }

                // Coverage and re-encode explanation
                if (mode == PrivacyCleanMode.StripAllPrivacy)
                {
                    CoverageExplainText.Text = "清理范围：清除全部可识别的 EXIF（含 GPS 与嵌入缩略图）、XMP、IPTC、文件注释及方向标签。";
                }
                else if (format is OutputFormat.JPEG or OutputFormat.TIFF)
                {
                    CoverageExplainText.Text = "清理范围：清除 EXIF GPS、XMP/IPTC 位置信息、嵌入缩略图与方向标签；尽量保留目标格式支持的非定位拍摄参数（品牌/型号/曝光/拍摄时间等）。";
                }
                else
                {
                    CoverageExplainText.Text = $"清理范围：{format} 不保留 EXIF 拍摄块，重编码将一并清除定位及全部可识别元数据块。";
                }

                bool sourceIsDirectFormat = sourceActualFormat.ToUpperInvariant() is "JPEG" or "JPG" or "PNG" or "TIFF" or "TIF" or "BMP";
                string reencode = PrivacyStripper.BuildReencodeDescription(sourceActualFormat, format, Options.Quality);
                if (!sourceIsDirectFormat)
                {
                    reencode = $"原格式（{sourceActualFormat}）不支持原地无损写回，将转为受支持且可独立验证的 {format} 副本。" + reencode;
                }
                ReencodeExplainText.Text = reencode;

                if (MattePanel.Visibility == Visibility.Visible)
                {
                    if (!AppSettings.TryParseHexColor(MatteHexBox.Text, out string hex))
                    {
                        throw new ArgumentException("请填写有效的 #RRGGBB 透明底色。");
                    }
                    Options.MatteBackground = AppSettings.ParseHexColor(hex, Colors.White);
                    MatteSwatch.Background = new SolidColorBrush(Options.MatteBackground);
                }

                if (source.IsAnimated && !Options.ConfirmAnimatedSingleFrame)
                {
                    throw new ArgumentException("当前图片为动图：请先勾选确认“仅导出当前静态帧”，或取消操作。");
                }

                string path = TargetPathBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ||
                    !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("请填写完整的新副本保存路径。");
                }
                if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
                {
                    throw new ArgumentException("请填写有效的文件名。");
                }

                Options.TargetPath = Path.ChangeExtension(path, Options.Extension);
                if (SafeFileWriter.PathsReferToSameFile(Options.TargetPath, source.FilePath))
                {
                    throw new ArgumentException("为保护原图，目标路径不能与源文件相同。");
                }

                SummaryText.Foreground = new SolidColorBrush(Color.FromRgb(117, 202, 255));
                SummaryText.Text = $"{(mode == PrivacyCleanMode.StripAllPrivacy ? "清除全部隐私" : "仅清理定位")}  ·  {format}  ·  {source.OriginalWidth} × {source.OriginalHeight} px\n{Options.TargetPath}";
                SubmitButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                SummaryText.Foreground = new SolidColorBrush(Color.FromRgb(255, 171, 163));
                SummaryText.Text = ex.Message;
            }
            finally
            {
                updating = false;
            }
        }

        private void BrowseClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "选择隐私副本保存位置",
                FileName = TargetPathBox.Text.Trim(),
                OverwritePrompt = false,
                Filter = $"{Options.OutputFormat}|*{Options.Extension}",
                DefaultExt = Options.Extension
            };
            if (dialog.ShowDialog(this) == true)
            {
                userEditedPath = true;
                TargetPathBox.Text = dialog.FileName;
            }
        }

        private void ConfirmClicked(object sender, RoutedEventArgs e)
        {
            RefreshState(null);
            if (!SubmitButton.IsEnabled) return;

            try
            {
                if (SafeFileWriter.PathsReferToSameFile(Options.TargetPath, source.FilePath))
                {
                    throw new IOException("不能覆盖原图，请另选位置。");
                }

                if (File.Exists(ImageFiles.Access(Options.TargetPath)))
                {
                    MessageBoxResult choice = MessageBox.Show(
                        this,
                        "目标文件已存在。选“是”自动编号保存，选“否”另选位置，选“取消”中止。",
                        Title,
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question,
                        MessageBoxResult.Cancel);
                    if (choice == MessageBoxResult.Cancel) return;
                    if (choice == MessageBoxResult.No)
                    {
                        BrowseClicked(sender, e);
                        return;
                    }
                    Options.TargetPath = SafeFileWriter.GenerateUniquePath(Options.TargetPath);
                }

                DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
