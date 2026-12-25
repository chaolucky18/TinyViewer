using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyViewer.Plugin.Palette
{
    public sealed class PaletteView : StackPanel
    {
        private static readonly Brush CardBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x29)));
        private static readonly Brush CardBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush SurfaceBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)));
        private static readonly Brush SurfaceHoverBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x31, 0x3D)));
        private static readonly Brush ButtonBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x26, 0x2C, 0x36)));
        private static readonly Brush ButtonBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFA)));
        private static readonly Brush MutedTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xAA, 0xB2, 0xBF)));
        private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush SwatchBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)));
        private static readonly FontFamily MonoFont = new("Consolas, Microsoft YaHei UI");

        private readonly Button minusButton;
        private readonly Button plusButton;
        private readonly TextBlock countText;
        private readonly Button refreshButton;
        private readonly Button copyAllButton;
        private readonly CheckBox ignoreNearBlackCheck;
        private readonly CheckBox ignoreNearWhiteCheck;
        private readonly TextBlock noteText;
        private readonly TextBlock statusText;
        private readonly StackPanel swatchesHost;

        private int colorCount = PaletteExtractionOptions.DefaultColors;
        private PaletteExtractionResult currentResult = PaletteExtractionResult.Empty;
        private bool isAnimatedImage;

        public event Action OptionsChanged;
        public event Action RefreshRequested;
        public event Action<string, string> CopyRequested;

        public int ColorCount
        {
            get => colorCount;
            set
            {
                int clamped = Math.Max(PaletteExtractionOptions.MinColors, Math.Min(PaletteExtractionOptions.MaxColorsLimit, value));
                if (colorCount == clamped)
                {
                    return;
                }
                colorCount = clamped;
                UpdateCountControls();
                OptionsChanged?.Invoke();
            }
        }

        public bool IgnoreNearBlack
        {
            get => ignoreNearBlackCheck.IsChecked == true;
            set => ignoreNearBlackCheck.IsChecked = value;
        }

        public bool IgnoreNearWhite
        {
            get => ignoreNearWhiteCheck.IsChecked == true;
            set => ignoreNearWhiteCheck.IsChecked = value;
        }

        public PaletteExtractionResult CurrentResult => currentResult;
        public string StatusMessage => statusText.Text;
        public bool IsAnimatedImage => isAnimatedImage;

        public PaletteView()
        {
            Margin = new Thickness(0, 4, 0, 8);

            var card = new Border
            {
                Background = CardBgBrush,
                BorderBrush = CardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10)
            };

            var body = new StackPanel();

            // Top toolbar: color count stepper + Refresh + Copy All
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

            var actionButtons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actionButtons, Dock.Right);

            refreshButton = CreateCompactButton("刷新", "重新计算当前图像或动图当前帧主色");
            refreshButton.Margin = new Thickness(0, 0, 4, 0);
            refreshButton.Click += (_, _) => RefreshRequested?.Invoke();

            copyAllButton = CreateCompactButton("复制全部", "复制整组调色板（HEX / RGB / 占比）");
            copyAllButton.IsEnabled = false;
            copyAllButton.Click += (_, _) => CopyWholePalette();

            actionButtons.Children.Add(refreshButton);
            actionButtons.Children.Add(copyAllButton);
            topBar.Children.Add(actionButtons);

            var stepperPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            stepperPanel.Children.Add(new TextBlock
            {
                Text = "数量",
                FontSize = 11.5,
                Foreground = MutedTextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            });

            minusButton = CreateCompactButton("−", "减少代表色数量（3–10）", width: 22);
            minusButton.Click += (_, _) => ColorCount--;

            countText = new TextBlock
            {
                Text = colorCount.ToString(CultureInfo.InvariantCulture),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentBrush,
                Width = 22,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            plusButton = CreateCompactButton("+", "增加代表色数量（3–10）", width: 22);
            plusButton.Click += (_, _) => ColorCount++;

            stepperPanel.Children.Add(minusButton);
            stepperPanel.Children.Add(countText);
            stepperPanel.Children.Add(plusButton);
            topBar.Children.Add(stepperPanel);
            body.Children.Add(topBar);

            // Temporary filter checkboxes
            var filterPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            ignoreNearBlackCheck = CreateFilterCheckBox("忽略近黑");
            ignoreNearBlackCheck.Margin = new Thickness(0, 0, 12, 2);
            ignoreNearBlackCheck.Checked += (_, _) => OptionsChanged?.Invoke();
            ignoreNearBlackCheck.Unchecked += (_, _) => OptionsChanged?.Invoke();

            ignoreNearWhiteCheck = CreateFilterCheckBox("忽略近白");
            ignoreNearWhiteCheck.Margin = new Thickness(0, 0, 0, 2);
            ignoreNearWhiteCheck.Checked += (_, _) => OptionsChanged?.Invoke();
            ignoreNearWhiteCheck.Unchecked += (_, _) => OptionsChanged?.Invoke();

            filterPanel.Children.Add(ignoreNearBlackCheck);
            filterPanel.Children.Add(ignoreNearWhiteCheck);
            body.Children.Add(filterPanel);

            // Estimation hint
            noteText = new TextBlock
            {
                Text = "基于约 128×128 采样估算 · 占比按有效像素计",
                FontSize = 11,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 7)
            };
            body.Children.Add(noteText);

            // Status / Empty text
            statusText = new TextBlock
            {
                Text = "暂无图像数据",
                FontSize = 12,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(4, 8, 4, 8)
            };
            body.Children.Add(statusText);

            // Swatches container
            swatchesHost = new StackPanel { Visibility = Visibility.Collapsed };
            body.Children.Add(swatchesHost);

            card.Child = body;
            Children.Add(card);

            UpdateCountControls();
            Clear();
        }

        public PaletteExtractionOptions GetCurrentOptions() => new()
        {
            MaxColors = colorCount,
            IgnoreNearBlack = IgnoreNearBlack,
            IgnoreNearWhite = IgnoreNearWhite,
            IgnoreFullyTransparent = true
        };

        public void SetAnimationMode(bool animated)
        {
            isAnimatedImage = animated;
            noteText.Text = animated
                ? "基于约 128×128 采样估算 · 动图仅暂停或点击刷新时计算"
                : "基于约 128×128 采样估算 · 占比按有效像素计";
        }

        public void ShowStatus(string message, bool canRefresh = true)
        {
            currentResult = PaletteExtractionResult.Empty;
            swatchesHost.Children.Clear();
            swatchesHost.Visibility = Visibility.Collapsed;
            statusText.Text = string.IsNullOrWhiteSpace(message) ? "暂无图像数据" : message;
            statusText.Visibility = Visibility.Visible;
            copyAllButton.IsEnabled = false;
            refreshButton.IsEnabled = canRefresh;
        }

        public void UpdateResult(PaletteExtractionResult result)
        {
            currentResult = result ?? PaletteExtractionResult.Empty;
            swatchesHost.Children.Clear();

            if (currentResult.Colors.Count == 0)
            {
                string emptyMessage = currentResult.EmptyReason switch
                {
                    PaletteEmptyReason.AllTransparent => "全透明图像，无有效像素可提取主色",
                    PaletteEmptyReason.AllFiltered => "所有有效像素均被近黑/近白选项过滤",
                    _ => "暂无图像数据"
                };
                statusText.Text = emptyMessage;
                statusText.Visibility = Visibility.Visible;
                swatchesHost.Visibility = Visibility.Collapsed;
                copyAllButton.IsEnabled = false;
                refreshButton.IsEnabled = currentResult.EmptyReason != PaletteEmptyReason.NoImage;
                return;
            }

            foreach (PaletteColorItem item in currentResult.Colors)
            {
                swatchesHost.Children.Add(CreateSwatchRow(item));
            }

            statusText.Text = string.Empty;
            statusText.Visibility = Visibility.Collapsed;
            swatchesHost.Visibility = Visibility.Visible;
            copyAllButton.IsEnabled = true;
            refreshButton.IsEnabled = true;
        }

        public void Clear()
        {
            SetAnimationMode(false);
            ShowStatus("暂无图像数据", canRefresh: false);
        }

        public string BuildWholePaletteText() => PaletteExtractor.FormatPaletteText(currentResult?.Colors);

        private void CopyWholePalette()
        {
            string text = BuildWholePaletteText();
            if (!string.IsNullOrEmpty(text))
            {
                CopyRequested?.Invoke(text, $"已复制全部 {currentResult.Colors.Count} 种主色");
            }
        }

        private Border CreateSwatchRow(PaletteColorItem item)
        {
            var rowBorder = new Border
            {
                Background = SurfaceBgBrush,
                BorderBrush = CardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(0, 0, 0, 5)
            };

            var dock = new DockPanel { LastChildFill = true };

            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(4),
                Background = Freeze(new SolidColorBrush(item.Color)),
                BorderBrush = SwatchBorderBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };
            DockPanel.SetDock(swatch, Dock.Left);
            dock.Children.Add(swatch);

            var copyPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            DockPanel.SetDock(copyPanel, Dock.Right);

            Button hexBtn = CreateCompactButton("HEX", $"复制 {item.Hex}", fontSize: 10.5);
            hexBtn.Margin = new Thickness(0, 0, 3, 0);
            hexBtn.Click += (_, _) => CopyRequested?.Invoke(item.Hex, $"已复制 {item.Hex}");

            Button rgbBtn = CreateCompactButton("RGB", $"复制 {item.Rgb}", fontSize: 10.5);
            rgbBtn.Click += (_, _) => CopyRequested?.Invoke(item.Rgb, $"已复制 {item.Rgb}");

            copyPanel.Children.Add(hexBtn);
            copyPanel.Children.Add(rgbBtn);
            dock.Children.Add(copyPanel);

            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            var topLine = new DockPanel();
            var pctText = new TextBlock
            {
                Text = item.Percent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                FontSize = 11.5,
                FontFamily = MonoFont,
                Foreground = AccentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            DockPanel.SetDock(pctText, Dock.Right);
            topLine.Children.Add(pctText);

            topLine.Children.Add(new TextBlock
            {
                Text = item.Hex,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                FontFamily = MonoFont,
                Foreground = TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            infoStack.Children.Add(topLine);

            infoStack.Children.Add(new TextBlock
            {
                Text = item.Rgb,
                FontSize = 10.5,
                FontFamily = MonoFont,
                Foreground = MutedTextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            dock.Children.Add(infoStack);
            rowBorder.Child = dock;
            return rowBorder;
        }

        private void UpdateCountControls()
        {
            countText.Text = colorCount.ToString(CultureInfo.InvariantCulture);
            minusButton.IsEnabled = colorCount > PaletteExtractionOptions.MinColors;
            plusButton.IsEnabled = colorCount < PaletteExtractionOptions.MaxColorsLimit;
        }

        private static CheckBox CreateFilterCheckBox(string label)
        {
            var cb = new CheckBox
            {
                Content = label,
                Foreground = TextBrush,
                FontSize = 11.5,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Focusable = false
            };
            return cb;
        }

        private static Button CreateCompactButton(string text, string toolTip, double? width = null, double fontSize = 11)
        {
            var btn = new Button
            {
                Content = text,
                ToolTip = toolTip,
                FontSize = fontSize,
                Foreground = TextBrush,
                Background = ButtonBgBrush,
                BorderBrush = ButtonBorderBrush,
                BorderThickness = new Thickness(1),
                Height = 22,
                Padding = width.HasValue ? new Thickness(0) : new Thickness(6, 0, 6, 0),
                Cursor = Cursors.Hand,
                Focusable = false
            };
            if (width.HasValue)
            {
                btn.Width = width.Value;
            }
            AutomationProperties.SetName(btn, toolTip);

            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border), "Face");
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            borderFactory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            borderFactory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            borderFactory.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });

            var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(presenterFactory);
            template.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, SurfaceHoverBrush, "Face"));
            template.Triggers.Add(hoverTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4, "Face"));
            template.Triggers.Add(disabledTrigger);

            btn.Template = template;
            return btn;
        }

        private static Brush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }
    }
}
