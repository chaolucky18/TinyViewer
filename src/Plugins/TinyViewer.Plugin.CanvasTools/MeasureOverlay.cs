using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.CanvasTools
{
    /// <summary>A05 像素测量实时数据快照（原图显示坐标系）。</summary>
    public sealed class MeasurementSnapshot
    {
        public bool HasMeasurement { get; set; }
        public int StartX { get; set; }
        public int StartY { get; set; }
        public int EndX { get; set; }
        public int EndY { get; set; }
        public int DeltaX { get; set; }
        public int DeltaY { get; set; }
        public double DistancePx { get; set; }
        public double AngleDegrees { get; set; }
        public int RectWidth { get; set; }
        public int RectHeight { get; set; }
        public string DistanceText { get; set; } = "";
        public string AngleText { get; set; } = "";
        public string AspectRatioText { get; set; } = "—";
        public string FormattedSummary { get; set; } = "";

        public bool HasCursor { get; set; }
        public int CursorX { get; set; }
        public int CursorY { get; set; }

        public static MeasurementSnapshot Create(
            bool hasMeasurement,
            int startX,
            int startY,
            int endX,
            int endY,
            bool hasCursor,
            int cursorX,
            int cursorY)
        {
            if (!hasMeasurement)
            {
                return new MeasurementSnapshot
                {
                    HasMeasurement = false,
                    HasCursor = hasCursor,
                    CursorX = cursorX,
                    CursorY = cursorY
                };
            }

            int dx = endX - startX;
            int dy = endY - startY;
            double distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
            double angle = (dx == 0 && dy == 0) ? 0.0 : Math.Atan2(dy, dx) * (180.0 / Math.PI);
            if (Math.Abs(angle) < 1e-9) angle = 0.0;

            int rectW = Math.Abs(dx);
            int rectH = Math.Abs(dy);
            string distText = FormatNumber(distance) + " px";
            string angleText = FormatNumber(angle) + "°";

            string aspectText = "—";
            if (rectW > 0 && rectH > 0)
            {
                int gcd = ComputeGcd(rectW, rectH);
                double ratio = (double)rectW / rectH;
                aspectText = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}:{1} ({2})",
                    rectW / gcd,
                    rectH / gcd,
                    FormatNumber(ratio));
            }

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "起点: ({0}, {1}) → 终点: ({2}, {3}) | 距离: {4} (Δx={5}, Δy={6}) | 角度: {7} | 矩形: {8} × {9} px | 宽高比: {10}",
                startX, startY, endX, endY, distText, dx, dy, angleText, rectW, rectH, aspectText);

            return new MeasurementSnapshot
            {
                HasMeasurement = true,
                StartX = startX,
                StartY = startY,
                EndX = endX,
                EndY = endY,
                DeltaX = dx,
                DeltaY = dy,
                DistancePx = distance,
                AngleDegrees = angle,
                RectWidth = rectW,
                RectHeight = rectH,
                DistanceText = distText,
                AngleText = angleText,
                AspectRatioText = aspectText,
                FormattedSummary = summary,
                HasCursor = hasCursor,
                CursorX = cursorX,
                CursorY = cursorY
            };
        }

        private static string FormatNumber(double value)
        {
            double rounded = Math.Round(value);
            if (Math.Abs(value - rounded) < 1e-6)
            {
                if (Math.Abs(rounded) < 1e-9) rounded = 0;
                return rounded.ToString("0", CultureInfo.InvariantCulture);
            }
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static int ComputeGcd(int a, int b)
        {
            a = Math.Abs(a);
            b = Math.Abs(b);
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }
            return Math.Max(1, a);
        }
    }

    /// <summary>A05 像素测量视觉覆盖层（非交互，绘制测距线段、参考矩形、端点手柄与实时坐标浮标）。</summary>
    public sealed class MeasureOverlay : FrameworkElement
    {
        private static readonly Brush RectFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x1C, 0x75, 0xCA, 0xFF)));
        private static readonly Brush ShadowBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xA8, 0x0B, 0x0E, 0x13)));
        private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush HandleFillBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x26)));
        private static readonly Brush ActiveHandleFillBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush PillBackground = Freeze(new SolidColorBrush(Color.FromArgb(0xEC, 0x1D, 0x20, 0x26)));
        private static readonly Brush PillBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0x75, 0xCA, 0xFF)));
        private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0xF5, 0xFA)));
        private static readonly Typeface MonoTypeface = new(new FontFamily("Consolas, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        private static readonly Pen DashedRectShadowPen = FreezePen(new Pen(ShadowBrush, 2.2) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) });
        private static readonly Pen DashedRectPen = FreezePen(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xAA, 0x75, 0xCA, 0xFF))), 1.1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) });
        private static readonly Pen LineShadowPen = FreezePen(new Pen(ShadowBrush, 3.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        private static readonly Pen LinePen = FreezePen(new Pen(AccentBrush, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        private static readonly Pen HandleRingPen = FreezePen(new Pen(AccentBrush, 1.8));
        private static readonly Pen HandleOuterPen = FreezePen(new Pen(ShadowBrush, 3.2));
        private static readonly Pen PillBorderPen = FreezePen(new Pen(PillBorder, 1.0));

        private IImageViewportHost2 viewport;
        private MeasurementSnapshot snapshot = new();
        private Point cursorViewportPoint;
        private int activeHandle; // 0 = none, 1 = start, 2 = end

        public MeasureOverlay()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            SnapsToDevicePixels = true;
        }

        public void Update(IImageViewportHost2 viewportHost, MeasurementSnapshot data, Point cursorPoint, int draggingHandle)
        {
            viewport = viewportHost;
            snapshot = data ?? new MeasurementSnapshot();
            cursorViewportPoint = cursorPoint;
            activeHandle = draggingHandle;
            InvalidateVisual();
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

            if (snapshot.HasMeasurement &&
                viewport.TryMapDisplayPixelToViewport(new Point(snapshot.StartX, snapshot.StartY), out Point p1) &&
                viewport.TryMapDisplayPixelToViewport(new Point(snapshot.EndX, snapshot.EndY), out Point p2))
            {
                if (snapshot.RectWidth > 0 && snapshot.RectHeight > 0)
                {
                    Rect box = new Rect(
                        Math.Min(p1.X, p2.X),
                        Math.Min(p1.Y, p2.Y),
                        Math.Abs(p2.X - p1.X),
                        Math.Abs(p2.Y - p1.Y));
                    dc.DrawRectangle(RectFillBrush, DashedRectShadowPen, box);
                    dc.DrawRectangle(null, DashedRectPen, box);
                }

                dc.DrawLine(LineShadowPen, p1, p2);
                dc.DrawLine(LinePen, p1, p2);

                DrawHandle(dc, p1, activeHandle == 1);
                DrawHandle(dc, p2, activeHandle == 2);

                // Inline pill near midpoint showing distance & angle
                string label = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}  ·  {1}",
                    snapshot.DistanceText,
                    snapshot.AngleText);
                Point mid = new Point((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5);
                DrawPill(dc, label, new Point(mid.X + 10, mid.Y - 26), vpW, vpH, dpi);
            }

            if (snapshot.HasCursor)
            {
                string coordLabel = string.Format(CultureInfo.InvariantCulture, "({0}, {1})", snapshot.CursorX, snapshot.CursorY);
                DrawPill(dc, coordLabel, new Point(cursorViewportPoint.X + 14, cursorViewportPoint.Y + 14), vpW, vpH, dpi);
            }
        }

        private static void DrawHandle(DrawingContext dc, Point center, bool highlighted)
        {
            dc.DrawEllipse(null, HandleOuterPen, center, 5.2, 5.2);
            dc.DrawEllipse(highlighted ? ActiveHandleFillBrush : HandleFillBrush, HandleRingPen, center, 4.5, 4.5);
        }

        private static void DrawPill(DrawingContext dc, string text, Point preferredTopLeft, double vpW, double vpH, double dpi)
        {
            if (string.IsNullOrEmpty(text)) return;
            var ft = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                MonoTypeface,
                11.5,
                TextBrush,
                dpi);
            double padX = 7;
            double padY = 3;
            double w = ft.Width + padX * 2;
            double h = ft.Height + padY * 2;

            double x = preferredTopLeft.X;
            double y = preferredTopLeft.Y;
            if (vpW > 0)
            {
                x = Math.Max(8, Math.Min(x, Math.Max(8, vpW - w - 8)));
            }
            if (vpH > 0)
            {
                y = Math.Max(8, Math.Min(y, Math.Max(8, vpH - h - 8)));
            }

            var rect = new Rect(Math.Round(x), Math.Round(y), Math.Ceiling(w), Math.Ceiling(h));
            dc.DrawRoundedRectangle(PillBackground, PillBorderPen, rect, 5, 5);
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

    /// <summary>A05 像素测量交互操作条（挂载于 InteractivePluginOverlayLayer，展示完整读数并提供复制结果/重测/退出）。</summary>
    public sealed class MeasureActionBar : Border
    {
        private static readonly Brush CardBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF0, 0x1D, 0x20, 0x26)));
        private static readonly Brush CardBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x60, 0x75, 0xCA, 0xFF)));
        private static readonly Brush TextMain = Freeze(new SolidColorBrush(Color.FromRgb(0xED, 0xF3, 0xFA)));
        private static readonly Brush TextAccent = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush TextMuted = Freeze(new SolidColorBrush(Color.FromRgb(0xA9, 0xB7, 0xC6)));
        private static readonly Brush DangerText = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0xA3)));
        private static readonly FontFamily MonoFont = new("Consolas, Microsoft YaHei UI");

        private readonly TranslateTransform translate = new();
        private readonly TextBlock primaryReadout;
        private readonly TextBlock secondaryReadout;
        private readonly Button copyButton;
        private readonly Button clearButton;
        private readonly Button exitButton;

        public Button CopyButton => copyButton;
        public Button ClearButton => clearButton;
        public Button ExitButton => exitButton;
        public string PrimaryText => primaryReadout.Text;
        public string SecondaryText => secondaryReadout.Text;

        public MeasureActionBar(Action onCopy, Action onClear, Action onExit)
        {
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            Background = CardBg;
            BorderBrush = CardBorder;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(9);
            Padding = new Thickness(12, 8, 12, 8);
            SnapsToDevicePixels = true;
            RenderTransform = translate;
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.42 };

            var root = new StackPanel();

            primaryReadout = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextAccent,
                TextWrapping = TextWrapping.Wrap,
                Text = "像素测量 · 拖动鼠标测量两点距离与角度"
            };
            secondaryReadout = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 11.5,
                Foreground = TextMuted,
                Margin = new Thickness(0, 2, 0, 7),
                TextWrapping = TextWrapping.Wrap,
                Text = "向右为 0°，屏幕顺时针为正 · 拖动端点可调整，Esc 退出"
            };

            var actions = new WrapPanel { Orientation = Orientation.Horizontal };
            copyButton = CreateActionButton("复制结果", isPrimary: true, isDanger: false);
            clearButton = CreateActionButton("重测", isPrimary: false, isDanger: false);
            exitButton = CreateActionButton("退出", isPrimary: false, isDanger: true);

            copyButton.Click += (_, _) => onCopy?.Invoke();
            clearButton.Click += (_, _) => onClear?.Invoke();
            exitButton.Click += (_, _) => onExit?.Invoke();

            actions.Children.Add(copyButton);
            actions.Children.Add(clearButton);
            actions.Children.Add(exitButton);

            root.Children.Add(primaryReadout);
            root.Children.Add(secondaryReadout);
            root.Children.Add(actions);

            Child = root;
            SizeChanged += (_, _) => PositionWithinParent();
            UpdateReadout(new MeasurementSnapshot());
        }

        public void UpdateReadout(MeasurementSnapshot snap)
        {
            if (snap != null && snap.HasMeasurement)
            {
                primaryReadout.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "距离 {0}   (Δx={1}, Δy={2})   ·   角度 {3}",
                    snap.DistanceText,
                    snap.DeltaX,
                    snap.DeltaY,
                    snap.AngleText);
                secondaryReadout.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "矩形 {0} × {1} px   ·   宽高比 {2}   ·   ({3}, {4}) → ({5}, {6})",
                    snap.RectWidth,
                    snap.RectHeight,
                    snap.AspectRatioText,
                    snap.StartX,
                    snap.StartY,
                    snap.EndX,
                    snap.EndY);
                copyButton.IsEnabled = true;
                clearButton.IsEnabled = true;
            }
            else
            {
                string cursorInfo = snap != null && snap.HasCursor
                    ? string.Format(CultureInfo.InvariantCulture, "   ·   坐标 ({0}, {1})", snap.CursorX, snap.CursorY)
                    : "";
                primaryReadout.Text = "像素测量" + cursorInfo;
                secondaryReadout.Text = "拖动鼠标测量距离、角度与宽高，拖动端点可微调（Esc 退出）";
                copyButton.IsEnabled = false;
                clearButton.IsEnabled = false;
            }
            PositionWithinParent();
        }

        protected override void OnVisualParentChanged(DependencyObject oldParent)
        {
            if (oldParent is FrameworkElement oldHost) oldHost.SizeChanged -= OnHostSizeChanged;
            base.OnVisualParentChanged(oldParent);
            if (Parent is FrameworkElement host)
            {
                host.SizeChanged += OnHostSizeChanged;
                PositionWithinParent();
            }
        }

        private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) => PositionWithinParent();

        public void PositionWithinParent()
        {
            if (Parent is not FrameworkElement host || host.ActualWidth <= 0 || host.ActualHeight <= 0)
            {
                return;
            }
            MaxWidth = Math.Max(200, host.ActualWidth - 20);
            double w = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
            double h = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
            if (w <= 0)
            {
                Measure(new Size(MaxWidth, host.ActualHeight));
                w = DesiredSize.Width;
                h = DesiredSize.Height;
            }

            double x = Math.Max(10, Math.Min((host.ActualWidth - w) * 0.5, host.ActualWidth - w - 10));
            double y = Math.Max(10, host.ActualHeight - h - 16);
            translate.X = Math.Round(x);
            translate.Y = Math.Round(y);
        }

        private static Button CreateActionButton(string label, bool isPrimary, bool isDanger)
        {
            var bg = isPrimary
                ? Freeze(new SolidColorBrush(Color.FromArgb(0x36, 0x75, 0xCA, 0xFF)))
                : Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x30, 0x3A)));
            var border = isPrimary
                ? Freeze(new SolidColorBrush(Color.FromArgb(0x70, 0x75, 0xCA, 0xFF)))
                : Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
            var fg = isDanger ? DangerText : isPrimary ? TextAccent : TextMain;

            return OverlayButtonHelper.Create(label, bg, border, fg);
        }

        private static SolidColorBrush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }
    }

    internal static class OverlayButtonHelper
    {
        internal static Button Create(string label, Brush bg, Brush border, Brush fg, double fontSize = 12)
        {
            var btn = new Button
            {
                Content = label,
                Foreground = fg,
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                FontSize = fontSize,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 2),
                Cursor = Cursors.Hand,
                Focusable = false
            };

            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border), "Face");
            borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            borderFactory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            borderFactory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            borderFactory.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));

            var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            contentFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(contentFactory);
            template.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.84, "Face"));
            template.Triggers.Add(hoverTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4, "Face"));
            template.Triggers.Add(disabledTrigger);

            btn.Template = template;
            return btn;
        }
    }
}
