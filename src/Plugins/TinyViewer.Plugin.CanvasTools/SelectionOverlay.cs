using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.CanvasTools
{
    /// <summary>A06 选区截图非交互视觉覆盖层（绘制选区外暗化蒙版、选区边框、四角标记与实时尺寸标签）。</summary>
    public sealed class SelectionOverlay : FrameworkElement
    {
        private static readonly Brush DimMaskBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x78, 0x0A, 0x0C, 0x10)));
        private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush InnerBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush PillBackground = Freeze(new SolidColorBrush(Color.FromArgb(0xEC, 0x1D, 0x20, 0x26)));
        private static readonly Brush PillBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0x75, 0xCA, 0xFF)));
        private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0xF5, 0xFA)));
        private static readonly Typeface MonoTypeface = new(new FontFamily("Consolas, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Typeface UiTypeface = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private static readonly Pen OuterPen = FreezePen(new Pen(AccentBrush, 1.6));
        private static readonly Pen InnerPen = FreezePen(new Pen(InnerBorderBrush, 1.0) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) });
        private static readonly Pen CornerTickPen = FreezePen(new Pen(AccentBrush, 2.4) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square });
        private static readonly Pen PillBorderPen = FreezePen(new Pen(PillBorderBrush, 1.0));

        private IImageViewportHost2 viewport;
        private PixelSelectionRect selection = PixelSelectionRect.Empty;
        private Rect lastSelectionViewportRect = Rect.Empty;
        private bool showInstructionHint;

        public PixelSelectionRect Selection => selection;
        public Rect LastSelectionViewportRect => lastSelectionViewportRect;

        public SelectionOverlay()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            SnapsToDevicePixels = true;
        }

        public void Update(IImageViewportHost2 viewportHost, PixelSelectionRect rect, bool showHint)
        {
            viewport = viewportHost;
            selection = rect;
            showInstructionHint = showHint;
            lastSelectionViewportRect = ComputeSelectionViewportRect();
            InvalidateVisual();
        }

        public Rect ComputeSelectionViewportRect()
        {
            if (viewport == null || !viewport.HasImage || !selection.IsValid)
            {
                return Rect.Empty;
            }
            if (!viewport.TryMapDisplayPixelToViewport(new Point(selection.X, selection.Y), out Point topLeft) ||
                !viewport.TryMapDisplayPixelToViewport(new Point(selection.Right, selection.Bottom), out Point bottomRight))
            {
                return Rect.Empty;
            }
            double x = Math.Min(topLeft.X, bottomRight.X);
            double y = Math.Min(topLeft.Y, bottomRight.Y);
            double w = Math.Max(1.0, Math.Abs(bottomRight.X - topLeft.X));
            double h = Math.Max(1.0, Math.Abs(bottomRight.Y - topLeft.Y));
            return new Rect(x, y, w, h);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (viewport == null || !viewport.HasImage)
            {
                return;
            }

            double dpi = Math.Max(0.5, viewport.DpiScale);
            double vpW = ActualWidth > 0 ? ActualWidth : viewport.ViewportSizeDip.Width;
            double vpH = ActualHeight > 0 ? ActualHeight : viewport.ViewportSizeDip.Height;
            Rect imageBounds = viewport.ImageBoundsDip;
            lastSelectionViewportRect = ComputeSelectionViewportRect();

            if (!selection.IsValid || lastSelectionViewportRect.IsEmpty)
            {
                if (showInstructionHint)
                {
                    DrawPill(dc, "拖动框选图像区域（支持反向拖动，Esc 退出）", UiTypeface, 12.0,
                        new Point((vpW - 260) * 0.5, 14), vpW, vpH, dpi, centerAtX: true);
                }
                return;
            }

            Rect sel = lastSelectionViewportRect;
            if (!imageBounds.IsEmpty && imageBounds.Width > 0 && imageBounds.Height > 0)
            {
                var maskGeometry = new CombinedGeometry(
                    GeometryCombineMode.Exclude,
                    new RectangleGeometry(imageBounds),
                    new RectangleGeometry(sel));
                dc.DrawGeometry(DimMaskBrush, null, maskGeometry);
            }

            dc.DrawRectangle(null, OuterPen, sel);
            if (sel.Width >= 6 && sel.Height >= 6)
            {
                dc.DrawRectangle(null, InnerPen, new Rect(sel.X + 1, sel.Y + 1, Math.Max(0, sel.Width - 2), Math.Max(0, sel.Height - 2)));
            }

            double tick = Math.Min(10.0, Math.Min(sel.Width, sel.Height) * 0.35);
            if (tick >= 3.0)
            {
                DrawCornerTick(dc, sel.TopLeft, tick, tick);
                DrawCornerTick(dc, sel.TopRight, -tick, tick);
                DrawCornerTick(dc, sel.BottomLeft, tick, -tick);
                DrawCornerTick(dc, sel.BottomRight, -tick, -tick);
            }

            string sizeText = string.Format(CultureInfo.InvariantCulture, "{0} × {1} px", selection.Width, selection.Height);
            Point badgePos = new Point(sel.Left, sel.Top >= 32 ? sel.Top - 28 : sel.Top + 6);
            DrawPill(dc, sizeText, MonoTypeface, 11.5, badgePos, vpW, vpH, dpi, centerAtX: false);
        }

        private static void DrawCornerTick(DrawingContext dc, Point corner, double dx, double dy)
        {
            dc.DrawLine(CornerTickPen, corner, new Point(corner.X + dx, corner.Y));
            dc.DrawLine(CornerTickPen, corner, new Point(corner.X, corner.Y + dy));
        }

        private static void DrawPill(
            DrawingContext dc,
            string text,
            Typeface typeface,
            double fontSize,
            Point preferredTopLeft,
            double vpW,
            double vpH,
            double dpi,
            bool centerAtX)
        {
            if (string.IsNullOrEmpty(text)) return;
            var ft = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                TextBrush,
                dpi);
            double padX = 8;
            double padY = 4;
            double w = ft.Width + padX * 2;
            double h = ft.Height + padY * 2;

            double x = centerAtX && vpW > 0 ? (vpW - w) * 0.5 : preferredTopLeft.X;
            double y = preferredTopLeft.Y;
            if (vpW > 0) x = Math.Max(8, Math.Min(x, Math.Max(8, vpW - w - 8)));
            if (vpH > 0) y = Math.Max(8, Math.Min(y, Math.Max(8, vpH - h - 8)));

            var rect = new Rect(Math.Round(x), Math.Round(y), Math.Ceiling(w), Math.Ceiling(h));
            dc.DrawRoundedRectangle(PillBackground, PillBorderPen, rect, 6, 6);
            dc.DrawText(ft, new Point(rect.X + padX, rect.Y + padY));
        }

        private static SolidColorBrush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }

        private static Pen FreezePen(Pen pen)
        {
            pen.Freeze();
            return pen;
        }
    }

    /// <summary>A06 选区截图深色浮动操作条（挂载于 InteractivePluginOverlayLayer，按钮始终可点击且不超出视口边界）。</summary>
    public sealed class SelectionActionBar : Border
    {
        private static readonly Brush CardBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x1D, 0x20, 0x26)));
        private static readonly Brush CardBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x64, 0x75, 0xCA, 0xFF)));
        private static readonly Brush AccentBg = Freeze(new SolidColorBrush(Color.FromArgb(0x36, 0x75, 0xCA, 0xFF)));
        private static readonly Brush AccentBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x78, 0x75, 0xCA, 0xFF)));
        private static readonly Brush NormalBg = Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x30, 0x3A)));
        private static readonly Brush NormalBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush TextMain = Freeze(new SolidColorBrush(Color.FromRgb(0xED, 0xF3, 0xFA)));
        private static readonly Brush TextAccent = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush TextDanger = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0xA3)));
        private static readonly FontFamily MonoFont = new("Consolas, Microsoft YaHei UI");

        private readonly TranslateTransform translate = new();
        private readonly TextBlock sizeText;
        private Rect anchorSelectionRect = Rect.Empty;

        public Button CopyButton { get; }
        public Button SaveButton { get; }
        public Button ZoomButton { get; }
        public Button PaletteButton { get; }
        public Button ReselectButton { get; }
        public Button ExitButton { get; }
        public Point CurrentPosition => new Point(translate.X, translate.Y);

        public SelectionActionBar(
            Action onCopy,
            Action onSave,
            Action onZoom,
            Action onPalette,
            Action onReselect,
            Action onExit)
        {
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            Background = CardBg;
            BorderBrush = CardBorder;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(9);
            Padding = new Thickness(9, 6, 4, 4);
            SnapsToDevicePixels = true;
            RenderTransform = translate;
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.44 };

            var panel = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            sizeText = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextAccent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 2),
                Text = "0 × 0 px"
            };
            panel.Children.Add(sizeText);

            CopyButton = OverlayButtonHelper.Create("复制选区", AccentBg, AccentBorder, TextAccent);
            SaveButton = OverlayButtonHelper.Create("另存选区", NormalBg, NormalBorder, TextMain);
            ZoomButton = OverlayButtonHelper.Create("放大至选区", NormalBg, NormalBorder, TextMain);
            PaletteButton = OverlayButtonHelper.Create("提取主色", NormalBg, NormalBorder, TextMain);
            ReselectButton = OverlayButtonHelper.Create("重新选择", NormalBg, NormalBorder, TextMain);
            ExitButton = OverlayButtonHelper.Create("退出", NormalBg, NormalBorder, TextDanger);

            CopyButton.Click += (_, _) => onCopy?.Invoke();
            SaveButton.Click += (_, _) => onSave?.Invoke();
            ZoomButton.Click += (_, _) => onZoom?.Invoke();
            PaletteButton.Click += (_, _) => onPalette?.Invoke();
            ReselectButton.Click += (_, _) => onReselect?.Invoke();
            ExitButton.Click += (_, _) => onExit?.Invoke();

            panel.Children.Add(CopyButton);
            panel.Children.Add(SaveButton);
            panel.Children.Add(ZoomButton);
            panel.Children.Add(PaletteButton);
            panel.Children.Add(ReselectButton);
            panel.Children.Add(ExitButton);

            Child = panel;
            SizeChanged += (_, _) => PositionNearSelection(anchorSelectionRect);
        }

        public void SetBusy(bool busy)
        {
            CopyButton.IsEnabled = !busy;
            SaveButton.IsEnabled = !busy;
        }

        public void UpdateSelection(PixelSelectionRect selection, Rect selectionViewportRect)
        {
            sizeText.Text = string.Format(CultureInfo.InvariantCulture, "{0} × {1} px", selection.Width, selection.Height);
            anchorSelectionRect = selectionViewportRect;
            PositionNearSelection(selectionViewportRect);
        }

        protected override void OnVisualParentChanged(DependencyObject oldParent)
        {
            if (oldParent is FrameworkElement oldHost) oldHost.SizeChanged -= OnHostSizeChanged;
            base.OnVisualParentChanged(oldParent);
            if (Parent is FrameworkElement host)
            {
                host.SizeChanged += OnHostSizeChanged;
                PositionNearSelection(anchorSelectionRect);
            }
        }

        private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) =>
            PositionNearSelection(anchorSelectionRect);

        public void PositionNearSelection(Rect selRect)
        {
            if (Parent is not FrameworkElement host || host.ActualWidth <= 0 || host.ActualHeight <= 0)
            {
                return;
            }
            const double margin = 8.0;
            MaxWidth = Math.Max(180, host.ActualWidth - margin * 2);

            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0)
            {
                Measure(new Size(MaxWidth, host.ActualHeight));
                w = DesiredSize.Width;
                h = DesiredSize.Height;
            }

            double preferredX = selRect.IsEmpty
                ? (host.ActualWidth - w) * 0.5
                : selRect.Right - w;
            if (!selRect.IsEmpty && preferredX < margin)
            {
                preferredX = selRect.Left;
            }

            double preferredY;
            if (selRect.IsEmpty)
            {
                preferredY = host.ActualHeight - h - 16;
            }
            else if (selRect.Bottom + 10 + h <= host.ActualHeight - margin)
            {
                preferredY = selRect.Bottom + 10;
            }
            else if (selRect.Top - 10 - h >= margin)
            {
                preferredY = selRect.Top - 10 - h;
            }
            else
            {
                preferredY = host.ActualHeight - h - margin;
            }

            double clampedX = Math.Max(margin, Math.Min(preferredX, Math.Max(margin, host.ActualWidth - w - margin)));
            double clampedY = Math.Max(margin, Math.Min(preferredY, Math.Max(margin, host.ActualHeight - h - margin)));

            translate.X = Math.Round(clampedX);
            translate.Y = Math.Round(clampedY);
        }

        private static SolidColorBrush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>A06 选区主色提取结果浮窗（支持色块/HEX/RGB/单色复制/整组复制，及插件禁用时的清晰降级提示）。</summary>
    public sealed class SelectionPalettePopup : Border
    {
        private static readonly Brush CardBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF5, 0x1D, 0x20, 0x26)));
        private static readonly Brush CardBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x64, 0x75, 0xCA, 0xFF)));
        private static readonly Brush RowBg = Freeze(new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush NormalBg = Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x30, 0x3A)));
        private static readonly Brush NormalBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush SwatchBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush TextMain = Freeze(new SolidColorBrush(Color.FromRgb(0xED, 0xF3, 0xFA)));
        private static readonly Brush TextMuted = Freeze(new SolidColorBrush(Color.FromRgb(0xA9, 0xB7, 0xC6)));
        private static readonly Brush TextAccent = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush TextDanger = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0xA3)));
        private static readonly FontFamily MonoFont = new("Consolas, Microsoft YaHei UI");

        private readonly TranslateTransform translate = new();
        private readonly TextBlock titleText;
        private readonly TextBlock statusText;
        private readonly StackPanel swatchesPanel;
        private readonly Button copyAllButton;
        private readonly Button closeButton;
        private readonly Action<string> copyCallback;
        private SelectionPaletteResult lastResult;
        private Rect anchorRect = Rect.Empty;

        public SelectionPaletteResult LastResult => lastResult;
        public string StatusMessage => statusText.Text;
        public Button CopyAllButton => copyAllButton;
        public Button CloseButton => closeButton;

        public SelectionPalettePopup(Action<string> onCopyText, Action onClose)
        {
            copyCallback = onCopyText;

            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            Width = 324;
            Background = CardBg;
            BorderBrush = CardBorder;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(9);
            Padding = new Thickness(12, 10, 12, 10);
            SnapsToDevicePixels = true;
            RenderTransform = translate;
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.45 };

            var root = new StackPanel();

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            closeButton = OverlayButtonHelper.Create("×", NormalBg, NormalBorder, TextMain, 12);
            closeButton.Padding = new Thickness(7, 1, 7, 2);
            closeButton.Margin = new Thickness(4, 0, 0, 0);
            closeButton.Click += (_, _) => onClose?.Invoke();
            DockPanel.SetDock(closeButton, Dock.Right);

            copyAllButton = OverlayButtonHelper.Create("复制全部", NormalBg, NormalBorder, TextAccent, 11.5);
            copyAllButton.Padding = new Thickness(7, 2, 7, 2);
            copyAllButton.Margin = new Thickness(4, 0, 0, 0);
            copyAllButton.Visibility = Visibility.Collapsed;
            copyAllButton.Click += (_, _) => CopyAll();
            DockPanel.SetDock(copyAllButton, Dock.Right);

            titleText = new TextBlock
            {
                Text = "选区主色（估算）",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextAccent,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };

            header.Children.Add(closeButton);
            header.Children.Add(copyAllButton);
            header.Children.Add(titleText);

            statusText = new TextBlock
            {
                FontSize = 12,
                Foreground = TextMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };

            swatchesPanel = new StackPanel();

            root.Children.Add(header);
            root.Children.Add(statusText);
            root.Children.Add(swatchesPanel);
            Child = root;

            SizeChanged += (_, _) => PositionWithinParent(anchorRect);
        }

        public void ShowLoading(PixelSelectionRect selection, Rect selectionViewportRect)
        {
            anchorRect = selectionViewportRect;
            lastResult = null;
            titleText.Text = string.Format(CultureInfo.InvariantCulture, "选区主色 · {0}×{1}", selection.Width, selection.Height);
            titleText.Foreground = TextAccent;
            statusText.Foreground = TextMuted;
            statusText.Text = "正在提取选区代表色…";
            statusText.Visibility = Visibility.Visible;
            copyAllButton.Visibility = Visibility.Collapsed;
            swatchesPanel.Children.Clear();
            PositionWithinParent(anchorRect);
        }

        public void ShowResult(PixelSelectionRect selection, SelectionPaletteResult result, Rect selectionViewportRect)
        {
            anchorRect = selectionViewportRect;
            lastResult = result;
            swatchesPanel.Children.Clear();

            if (result == null || !result.IsAvailable)
            {
                titleText.Text = "选区提色不可用";
                titleText.Foreground = TextDanger;
                statusText.Foreground = TextDanger;
                string reason = string.IsNullOrWhiteSpace(result?.UnavailableReason)
                    ? "主色提取插件当前已禁用或不可用。"
                    : result.UnavailableReason;
                statusText.Text = reason + "\n选区复制、另存与放大功能不受影响。";
                statusText.Visibility = Visibility.Visible;
                copyAllButton.Visibility = Visibility.Collapsed;
                PositionWithinParent(anchorRect);
                return;
            }

            titleText.Text = string.Format(CultureInfo.InvariantCulture, "选区主色（估算 · {0}×{1}）", selection.Width, selection.Height);
            titleText.Foreground = TextAccent;

            if (result.Colors == null || result.Colors.Count == 0)
            {
                statusText.Foreground = TextMuted;
                statusText.Text = string.Equals(result.EmptyReason, "AllTransparent", StringComparison.OrdinalIgnoreCase)
                    ? "选区内全为透明像素，无有效代表色。"
                    : "选区内无有效可提取像素。";
                statusText.Visibility = Visibility.Visible;
                copyAllButton.Visibility = Visibility.Collapsed;
                PositionWithinParent(anchorRect);
                return;
            }

            statusText.Visibility = Visibility.Collapsed;
            copyAllButton.Visibility = Visibility.Visible;

            foreach (PaletteColorInfo item in result.Colors)
            {
                swatchesPanel.Children.Add(BuildColorRow(item));
            }
            PositionWithinParent(anchorRect);
        }

        private FrameworkElement BuildColorRow(PaletteColorInfo item)
        {
            var rowBorder = new Border
            {
                Background = RowBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 5, 6, 5),
                Margin = new Thickness(0, 0, 0, 4)
            };

            var dock = new DockPanel();

            var copyBtn = OverlayButtonHelper.Create("复制", NormalBg, NormalBorder, TextAccent, 11);
            copyBtn.Padding = new Thickness(7, 2, 7, 2);
            copyBtn.Margin = new Thickness(6, 0, 0, 0);
            copyBtn.VerticalAlignment = VerticalAlignment.Center;
            string hexToCopy = item.Hex;
            copyBtn.Click += (_, _) => copyCallback?.Invoke(hexToCopy);
            DockPanel.SetDock(copyBtn, Dock.Right);

            var pctText = new TextBlock
            {
                Text = string.Format(CultureInfo.InvariantCulture, "{0:0.#}%", item.Percent),
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(pctText, Dock.Right);

            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(4),
                BorderBrush = SwatchBorder,
                BorderThickness = new Thickness(1),
                Background = Freeze(new SolidColorBrush(Color.FromRgb(item.R, item.G, item.B))),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            DockPanel.SetDock(swatch, Dock.Left);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = item.Hex,
                FontFamily = MonoFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMain
            });
            labels.Children.Add(new TextBlock
            {
                Text = item.Rgb,
                FontFamily = MonoFont,
                FontSize = 10.5,
                Foreground = TextMuted
            });

            dock.Children.Add(copyBtn);
            dock.Children.Add(pctText);
            dock.Children.Add(swatch);
            dock.Children.Add(labels);

            rowBorder.Child = dock;
            return rowBorder;
        }

        private void CopyAll()
        {
            if (lastResult?.Colors == null || lastResult.Colors.Count == 0) return;
            var sb = new StringBuilder();
            foreach (PaletteColorInfo c in lastResult.Colors)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0}  {1}  ({2:0.#}%)", c.Hex, c.Rgb, c.Percent);
            }
            copyCallback?.Invoke(sb.ToString());
        }

        protected override void OnVisualParentChanged(DependencyObject oldParent)
        {
            if (oldParent is FrameworkElement oldHost) oldHost.SizeChanged -= OnHostSizeChanged;
            base.OnVisualParentChanged(oldParent);
            if (Parent is FrameworkElement host)
            {
                host.SizeChanged += OnHostSizeChanged;
                PositionWithinParent(anchorRect);
            }
        }

        private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) =>
            PositionWithinParent(anchorRect);

        public void PositionWithinParent(Rect selRect)
        {
            if (Parent is not FrameworkElement host || host.ActualWidth <= 0 || host.ActualHeight <= 0)
            {
                return;
            }
            const double margin = 10.0;
            Width = Math.Min(324, Math.Max(200, host.ActualWidth - margin * 2));

            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight;
            if (h <= 0)
            {
                Measure(new Size(w, host.ActualHeight));
                h = DesiredSize.Height;
            }

            double preferredX = !selRect.IsEmpty && selRect.Right + 12 + w <= host.ActualWidth - margin
                ? selRect.Right + 12
                : (!selRect.IsEmpty && selRect.Left - 12 - w >= margin ? selRect.Left - 12 - w : host.ActualWidth - w - margin);
            double preferredY = !selRect.IsEmpty ? selRect.Top : margin;

            double x = Math.Max(margin, Math.Min(preferredX, Math.Max(margin, host.ActualWidth - w - margin)));
            double y = Math.Max(margin, Math.Min(preferredY, Math.Max(margin, host.ActualHeight - h - margin)));

            translate.X = Math.Round(x);
            translate.Y = Math.Round(y);
        }

        private static SolidColorBrush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }
    }
}
