using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace TinyViewer
{
    /// <summary>
    /// B09 图片拼接弹窗（支持当前图预加入与空窗口独立打开）。
    /// 复用 M4.2 OutputEncoder 输出格式与 SafeFileWriter 安全原子写入（全部输入路径受保护禁止覆盖）。
    /// </summary>
    public partial class StitchDialog : Window
    {
        private readonly List<StitchInputItem> inputs = new();
        private bool updating;
        private StitchLayoutPlan latestPlan;

        internal IReadOnlyList<StitchInputItem> Inputs => inputs;
        internal StitchOptions ResultOptions { get; private set; }
        internal StitchLayoutPlan LatestPlan => latestPlan;

        internal StitchDialog(string initialImagePath = null)
        {
            InitializeComponent();
            MaxHeight = Math.Max(540, SystemParameters.WorkArea.Height - 40);
            MaxWidth = Math.Max(760, SystemParameters.WorkArea.Width - 40);

            AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) => OnParameterChanged(e.OriginalSource)));
            AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => OnParameterChanged(e.OriginalSource)));
            AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => OnParameterChanged(e.OriginalSource)));
            JpegQualitySlider.ValueChanged += (_, _) =>
            {
                if (JpegQualityValueText != null)
                {
                    JpegQualityValueText.Text = ((int)JpegQualitySlider.Value).ToString();
                }
                RefreshPlan(null);
            };

            if (!string.IsNullOrWhiteSpace(initialImagePath) && File.Exists(ImageFiles.Access(initialImagePath)))
            {
                AddInputPaths(new[] { initialImagePath });
            }
            else
            {
                OutputPathBox.Text = BuildDefaultOutputPath(null, OutputFormat.PNG);
            }

            RebuildListUi();
            RefreshPlan(null);
        }

        internal void AddInputPaths(IEnumerable<string> paths)
        {
            if (paths == null) return;
            bool addedAny = false;
            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                StitchInputItem item = StitchInputItem.Inspect(path);
                inputs.Add(item);
                addedAny = true;
            }

            if (addedAny)
            {
                if (string.IsNullOrWhiteSpace(OutputPathBox.Text) || inputs.Count == 1)
                {
                    OutputPathBox.Text = BuildDefaultOutputPath(inputs[0].FilePath, GetSelectedFormat());
                }
                RebuildListUi();
                RefreshPlan(null);
            }
        }

        internal void SetFrameNumber(int inputIndex, int frameNumber)
        {
            if (inputIndex < 0 || inputIndex >= inputs.Count) return;
            inputs[inputIndex].SelectedFrameNumber = frameNumber;
            RebuildListUi(keepSelection: inputIndex);
            RefreshPlan(null);
        }

        private void AddImagesClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要拼接的图片（可多选）",
                Filter = ImageFiles.Filter,
                Multiselect = true,
                CheckFileExists = true
            };
            if (inputs.Count > 0)
            {
                string dir = Path.GetDirectoryName(inputs[inputs.Count - 1].FilePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(ImageFiles.Access(dir)))
                {
                    dialog.InitialDirectory = dir;
                }
            }

            if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
            {
                AddInputPaths(dialog.FileNames);
            }
        }

        private void MoveUpClicked(object sender, RoutedEventArgs e)
        {
            int idx = InputListBox.SelectedIndex;
            if (idx <= 0 || idx >= inputs.Count) return;
            (inputs[idx - 1], inputs[idx]) = (inputs[idx], inputs[idx - 1]);
            RebuildListUi(keepSelection: idx - 1);
            RefreshPlan(null);
        }

        private void MoveDownClicked(object sender, RoutedEventArgs e)
        {
            int idx = InputListBox.SelectedIndex;
            if (idx < 0 || idx >= inputs.Count - 1) return;
            (inputs[idx + 1], inputs[idx]) = (inputs[idx], inputs[idx + 1]);
            RebuildListUi(keepSelection: idx + 1);
            RefreshPlan(null);
        }

        private void RemoveClicked(object sender, RoutedEventArgs e)
        {
            int idx = InputListBox.SelectedIndex;
            if (idx < 0 || idx >= inputs.Count) return;
            inputs.RemoveAt(idx);
            RebuildListUi(keepSelection: Math.Min(idx, inputs.Count - 1));
            RefreshPlan(null);
        }

        private void ClearClicked(object sender, RoutedEventArgs e)
        {
            inputs.Clear();
            RebuildListUi();
            RefreshPlan(null);
        }

        private void InputSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateListButtons();

        private void BgPresetClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string hex)
            {
                SolidBgRadio.IsChecked = true;
                BgColorBox.Text = hex;
                RefreshPlan(null);
            }
        }

        private void BrowseOutputClicked(object sender, RoutedEventArgs e)
        {
            OutputFormat fmt = GetSelectedFormat();
            string ext = ExtensionForFormat(fmt);
            var dialog = new SaveFileDialog
            {
                Title = "选择拼接图片保存位置",
                FileName = OutputPathBox.Text,
                OverwritePrompt = false,
                Filter = $"{fmt}|*{ext}",
                DefaultExt = ext
            };
            if (dialog.ShowDialog(this) == true)
            {
                OutputPathBox.Text = dialog.FileName;
                RefreshPlan(null);
            }
        }

        private void OnParameterChanged(object source)
        {
            // Ignore frame TextBox edits handled directly in RebuildListUi.
            if (source is TextBox tb && tb.Tag is StitchInputItem)
            {
                return;
            }
            RefreshPlan(source);
        }

        private void RebuildListUi(int keepSelection = -1)
        {
            InputListBox.Items.Clear();
            for (int i = 0; i < inputs.Count; i++)
            {
                InputListBox.Items.Add(BuildInputRow(i, inputs[i]));
            }

            ListCountText.Text = $"{inputs.Count} 张";
            EmptyListHint.Visibility = inputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (keepSelection >= 0 && keepSelection < inputs.Count)
            {
                InputListBox.SelectedIndex = keepSelection;
            }
            else if (inputs.Count > 0 && InputListBox.SelectedIndex < 0)
            {
                InputListBox.SelectedIndex = 0;
            }

            UpdateListButtons();
        }

        private UIElement BuildInputRow(int index, StitchInputItem item)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var numText = new TextBlock
            {
                Text = $"#{index + 1}",
                Foreground = new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(numText, 0);
            grid.Children.Add(numText);

            var infoStack = new StackPanel { Margin = new Thickness(2, 0, 8, 0) };
            infoStack.Children.Add(new TextBlock
            {
                Text = item.FileName,
                ToolTip = item.FilePath,
                Foreground = item.IsValid
                    ? new SolidColorBrush(Color.FromRgb(0xED, 0xF3, 0xFA))
                    : new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0xA3)),
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string meta;
            if (!item.IsValid)
            {
                meta = $"错误：{item.ValidationError}";
            }
            else
            {
                string orientTag = item.Orientation > 1 ? $" · EXIF-{item.Orientation} 已摆正" : "";
                string animTag = item.IsAnimated ? $" · 动图（共 {item.FrameCount} 帧）" : "";
                meta = $"{item.DisplayWidth} × {item.DisplayHeight} px · {item.Format}{orientTag}{animTag}";
            }

            infoStack.Children.Add(new TextBlock
            {
                Text = meta,
                Foreground = item.IsValid
                    ? new SolidColorBrush(Color.FromRgb(0x9A, 0xA5, 0xB4))
                    : new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0xA3)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(infoStack, 1);
            grid.Children.Add(infoStack);

            if (item.IsValid && item.IsAnimated)
            {
                var framePanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                framePanel.Children.Add(new TextBlock
                {
                    Text = "帧",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)),
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                });
                var frameBox = new TextBox
                {
                    Text = item.SelectedFrameNumber.ToString(),
                    Width = 44,
                    FontSize = 12,
                    Padding = new Thickness(4, 2, 4, 2),
                    Tag = item,
                    ToolTip = $"选择用于拼接的静态帧号（1–{item.FrameCount}）"
                };
                StitchInputItem captured = item;
                frameBox.TextChanged += (_, _) =>
                {
                    captured.SelectedFrameNumber = int.TryParse(frameBox.Text.Trim(), out int f) ? f : 0;
                    RefreshPlan(null);
                };
                framePanel.Children.Add(frameBox);
                framePanel.Children.Add(new TextBlock
                {
                    Text = $"/{item.FrameCount}",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA5, 0xB4)),
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 0, 0)
                });
                Grid.SetColumn(framePanel, 2);
                grid.Children.Add(framePanel);
            }

            return grid;
        }

        private void UpdateListButtons()
        {
            int idx = InputListBox.SelectedIndex;
            MoveUpButton.IsEnabled = idx > 0;
            MoveDownButton.IsEnabled = idx >= 0 && idx < inputs.Count - 1;
            RemoveButton.IsEnabled = idx >= 0 && idx < inputs.Count;
            ClearButton.IsEnabled = inputs.Count > 0;
        }

        private OutputFormat GetSelectedFormat() =>
            JpegRadio.IsChecked == true ? OutputFormat.JPEG :
            BmpRadio.IsChecked == true ? OutputFormat.BMP :
            TiffRadio.IsChecked == true ? OutputFormat.TIFF :
            OutputFormat.PNG;

        private static string ExtensionForFormat(OutputFormat fmt) => fmt switch
        {
            OutputFormat.JPEG => ".jpg",
            OutputFormat.BMP => ".bmp",
            OutputFormat.TIFF => ".tif",
            _ => ".png"
        };

        private static string BuildDefaultOutputPath(string firstInputPath, OutputFormat fmt)
        {
            string ext = ExtensionForFormat(fmt);
            if (!string.IsNullOrWhiteSpace(firstInputPath))
            {
                string dir = Path.GetDirectoryName(firstInputPath);
                string stem = Path.GetFileNameWithoutExtension(firstInputPath);
                if (!string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(stem))
                {
                    return Path.Combine(dir, stem + "_拼接" + ext);
                }
            }
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrWhiteSpace(pictures))
            {
                pictures = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }
            return Path.Combine(pictures, "拼接图片" + ext);
        }

        internal StitchOptions BuildCurrentOptions()
        {
            OutputFormat fmt = GetSelectedFormat();
            Color bgColor = AppSettings.ParseHexColor(BgColorBox.Text, Colors.White);

            return new StitchOptions
            {
                LayoutMode = VerticalRadio.IsChecked == true ? StitchLayoutMode.Vertical :
                             GridRadio.IsChecked == true ? StitchLayoutMode.Grid :
                             StitchLayoutMode.Horizontal,
                GridColumns = int.TryParse(GridColumnsBox.Text.Trim(), out int cols) ? cols : 0,
                Spacing = int.TryParse(SpacingBox.Text.Trim(), out int sp) ? sp : -1,
                Alignment = AlignStartRadio.IsChecked == true ? StitchAlignment.Start :
                            AlignEndRadio.IsChecked == true ? StitchAlignment.End :
                            StitchAlignment.Center,
                UniformSizing = UniformSizingCheck.IsChecked == true,
                TransparentBackground = TransparentBgRadio.IsChecked == true,
                BackgroundColor = bgColor,
                OutputFormat = fmt,
                JpegQuality = (int)Math.Round(JpegQualitySlider.Value),
                OutputPath = OutputPathBox.Text.Trim(),
                ScaleDownToSafeLimit = ScaleDownCheck.IsChecked == true
            };
        }

        private void RefreshPlan(object sender)
        {
            if (updating) return;
            updating = true;
            SubmitButton.IsEnabled = false;
            try
            {
                OutputFormat fmt = GetSelectedFormat();
                GridColumnsPanel.Visibility = GridRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                JpegQualityPanel.Visibility = fmt == OutputFormat.JPEG ? Visibility.Visible : Visibility.Collapsed;
                bool opaqueOnly = fmt is OutputFormat.JPEG or OutputFormat.BMP;
                BgFormatHint.Visibility = opaqueOnly && TransparentBgRadio.IsChecked == true
                    ? Visibility.Visible : Visibility.Collapsed;

                if (sender is RadioButton rb && rb.Parent == FormatPanel && rb.IsChecked == true)
                {
                    string curPath = OutputPathBox.Text.Trim();
                    if (!string.IsNullOrEmpty(curPath))
                    {
                        OutputPathBox.Text = Path.ChangeExtension(curPath, ExtensionForFormat(fmt));
                    }
                }

                if (!AppSettings.TryParseHexColor(BgColorBox.Text, out string validHex))
                {
                    if (SolidBgRadio.IsChecked == true || opaqueOnly)
                    {
                        throw new ArgumentException("请填写有效的 #RRGGBB 背景色。");
                    }
                    BgSwatch.Background = new SolidColorBrush(Colors.White);
                }
                else
                {
                    BgSwatch.Background = new SolidColorBrush(AppSettings.ParseHexColor(validHex, Colors.White));
                }

                StitchOptions opts = BuildCurrentOptions();
                StitchLayoutPlan plan = StitchLayoutPlan.Compute(inputs, opts);
                latestPlan = plan;

                if (!string.IsNullOrEmpty(plan.ErrorMessage))
                {
                    ScaleDownCheck.Visibility = Visibility.Collapsed;
                    throw new ArgumentException(plan.ErrorMessage);
                }

                if (plan.ExceedsSafeLimit)
                {
                    ScaleDownCheck.Visibility = Visibility.Visible;
                    ScaleDownCheck.Content = $"超出安全上限，允许等比缩小至 {plan.SafeScaledWidth} × {plan.SafeScaledHeight} px 输出";
                    if (!opts.ScaleDownToSafeLimit)
                    {
                        SummaryText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0xA3));
                        SummaryText.Text =
                            $"预计尺寸 {plan.RawTotalWidth} × {plan.RawTotalHeight} px 超出安全上限（单边 65535 / 6400 万像素）。请勾选下方等比缩小选项或取消。";
                        return;
                    }
                }
                else
                {
                    ScaleDownCheck.Visibility = Visibility.Collapsed;
                    ScaleDownCheck.IsChecked = false;
                }

                string path = opts.OutputPath;
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ||
                    !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
                {
                    throw new ArgumentException("请填写完整的保存路径与文件名。");
                }

                opts.OutputPath = Path.ChangeExtension(path, ExtensionForFormat(fmt));
                string scaleTag = plan.AppliedScaleDown
                    ? $"（已等比缩小自 {plan.RawTotalWidth} × {plan.RawTotalHeight}）"
                    : "";
                string bgTag = opts.TransparentBackground && !opaqueOnly ? "透明底" : $"纯色 {validHex}";
                SummaryText.Foreground = new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF));
                SummaryText.Text = $"预计输出：{plan.OutputWidth} × {plan.OutputHeight} px{scaleTag} · {inputs.Count} 张图片 · {fmt} · {bgTag}";
                SubmitButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                SummaryText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0xA3));
                SummaryText.Text = ex.Message;
            }
            finally
            {
                updating = false;
            }
        }

        private void ConfirmClicked(object sender, RoutedEventArgs e)
        {
            RefreshPlan(null);
            if (!SubmitButton.IsEnabled)
            {
                return;
            }

            try
            {
                StitchOptions opts = BuildCurrentOptions();
                opts.OutputPath = Path.ChangeExtension(opts.OutputPath, ExtensionForFormat(opts.OutputFormat));

                // Protect EVERY input file from being overwritten.
                foreach (StitchInputItem item in inputs)
                {
                    if (SafeFileWriter.PathsReferToSameFile(opts.OutputPath, item.FilePath))
                    {
                        throw new IOException($"输出路径不能覆盖输入原图（{item.FileName}），请另选位置。");
                    }
                }

                if (File.Exists(ImageFiles.Access(opts.OutputPath)))
                {
                    MessageBoxResult choice = MessageBox.Show(
                        this,
                        "目标文件已存在。选“是”自动编号保存，选“否”另选位置。",
                        Title,
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question,
                        MessageBoxResult.Cancel);
                    if (choice == MessageBoxResult.Cancel) return;
                    if (choice == MessageBoxResult.No)
                    {
                        BrowseOutputClicked(sender, e);
                        return;
                    }
                    opts.OutputPath = SafeFileWriter.GenerateUniquePath(opts.OutputPath);
                }

                ResultOptions = opts;
                DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
