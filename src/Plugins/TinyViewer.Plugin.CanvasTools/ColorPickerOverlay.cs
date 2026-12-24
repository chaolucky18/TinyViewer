using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.CanvasTools
{
    public sealed class ColorPickerOverlay : Border
    {
        private static readonly Brush CardBackground = Freeze(new SolidColorBrush(Color.FromArgb(0xEC, 0x24, 0x28, 0x30)));
        private static readonly Brush CardBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x48, 0x75, 0xCA, 0xFF)));
        private static readonly Brush SwatchBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush HexTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFA)));
        private static readonly Brush RgbTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xDC, 0xE4, 0xEE)));
        private static readonly Brush CoordTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly DrawingBrush SwatchCheckerboard = CreateCheckerboard();
        private static readonly FontFamily MonoFont = new("Consolas, Microsoft YaHei UI");

        private readonly Border swatchFill;
        private readonly SolidColorBrush swatchBrush;
        private readonly TextBlock hexText;
        private readonly TextBlock rgbText;
        private readonly TextBlock coordText;
        private readonly TranslateTransform translate;
        private Point pointer;
        private readonly WriteableBitmap zoom = new(7, 7, 96, 96, PixelFormats.Bgra32, null);
        private readonly int[] pixels = new int[49];
        private readonly ScaleTransform swatchScale = new();
        private readonly Viewbox lens;
        private readonly StackPanel samples;
        private readonly Border swatchHost;
        private readonly Image magnifier;
        private readonly DispatcherTimer badgeTimer = new() { Interval = TimeSpan.FromMilliseconds(680) };
        private readonly Border badge = new()
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 1, 5, 1),
            Background = new SolidColorBrush(Color.FromRgb(35, 78, 65)), Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = "已复制", FontSize = 10, Foreground = Brushes.White }
        };
        private static bool Animate => SystemParameters.ClientAreaAnimation &&
            Application.Current?.TryFindResource("TinyViewer.EnableAnimations") is not false;
        private int badgeVersion;

        public string CurrentHex => hexText.Text;
        public string CurrentRgb => rgbText.Text;
        public string CurrentCoordinates => coordText.Text;

        public ColorPickerOverlay()
        {
            IsHitTestVisible = false;
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = .4 };
            badgeTimer.Tick += (_, _) => HideBadge();
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            Background = CardBackground;
            BorderBrush = CardBorder;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(10, 8, 12, 8);
            SnapsToDevicePixels = true;

            translate = new TranslateTransform();
            RenderTransform = translate;

            var layout = new DockPanel
            {
                VerticalAlignment = VerticalAlignment.Center
            };

            swatchBrush = new SolidColorBrush(Colors.Transparent);
            swatchFill = new Border
            {
                Background = swatchBrush,
                CornerRadius = new CornerRadius(4)
            };

            swatchHost = new Border
            {
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = swatchScale,
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(5),
                BorderBrush = SwatchBorder,
                BorderThickness = new Thickness(1),
                Background = SwatchCheckerboard,
                VerticalAlignment = VerticalAlignment.Center,
                Child = swatchFill
            };

            var info = new StackPanel
            {
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            hexText = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = HexTextBrush,
                Text = "#000000"
            };

            rgbText = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 11.5,
                Foreground = RgbTextBrush,
                Margin = new Thickness(0, 1, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Text = "RGB(0, 0, 0)"
            };

            coordText = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = CoordTextBrush,
                Margin = new Thickness(0, 1, 0, 0),
                Text = "(0, 0)"
            };

            info.Children.Add(hexText);
            info.Children.Add(rgbText);
            info.Children.Add(coordText);

            magnifier = new Image { Source = zoom, Width = 63, Height = 63, RenderTransformOrigin = new Point(.5, .5) };
            RenderOptions.SetBitmapScalingMode(magnifier, BitmapScalingMode.NearestNeighbor);
            var grid = new Grid { Width = 63, Height = 63, Background = SwatchCheckerboard };
            grid.Children.Add(magnifier);
            var lines = new SolidColorBrush(Color.FromArgb(90, 20, 22, 26));
            for (int i = 1; i < 7; i++)
            {
                grid.Children.Add(new Border { Background = lines, Width = 1, HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(i * 9, 0, 0, 0) });
                grid.Children.Add(new Border { Background = lines, Height = 1, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, i * 9, 0, 0) });
            }
            grid.Children.Add(new Border { Width = 11, Height = 11, BorderThickness = new Thickness(1), BorderBrush = Brushes.White });
            grid.Children.Add(new Border { Width = 9, Height = 9, BorderThickness = new Thickness(1), BorderBrush = Brushes.Red });
            lens = new Viewbox { Child = grid, Width = 63 };
            samples = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Children = { lens, swatchHost }
            };
            layout.Children.Add(samples);
            layout.Children.Add(info);
            // Reserve space for the badge without resizing the overlay on copy.
            hexText.Margin = new Thickness(0, 0, 47, 0);
            Child = new Grid { Children = { layout, badge } };
            SizeChanged += Reposition;
        }

        public void UpdateSample(int pixelX, int pixelY, Color color, Point viewportPoint)
        {
            swatchBrush.Color = color;
            hexText.Text = CanvasToolsPlugin.FormatHexColor(color);
            rgbText.Text = color.A < 255
                ? string.Format(CultureInfo.InvariantCulture, "RGB({0}, {1}, {2})  A:{3}", color.R, color.G, color.B, color.A)
                : string.Format(CultureInfo.InvariantCulture, "RGB({0}, {1}, {2})", color.R, color.G, color.B);
            coordText.Text = string.Format(CultureInfo.InvariantCulture, "({0}, {1})", pixelX, pixelY);

            MoveTo(viewportPoint);
        }

        internal void OrientGrid(int orientation, ViewTransformState view)
        {
            // The viewport maps to decoded pixels. Orient the lens like the displayed image.
            var matrix = Matrix.Identity;
            if (orientation is 2 or 3 or 7 or 8) matrix.Scale(-1, 1);
            if (orientation is 3 or 4 or 6 or 7) matrix.Scale(1, -1);
            if (orientation is >= 5 and <= 8) matrix.Append(new Matrix(0, 1, 1, 0, 0, 0));
            matrix.Scale(view.FlipHorizontal ? -1 : 1, view.FlipVertical ? -1 : 1);
            matrix.Rotate(view.QuarterTurns * 90);
            magnifier.RenderTransform = new MatrixTransform(matrix);
        }

        internal void UpdateGrid(IImageViewportHost viewport, int x, int y, Color center)
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                Color color = center;
                if (i != 24 && !viewport.TrySamplePixelColor(x + i % 7 - 3, y + i / 7 - 3, out color))
                    color = Color.FromRgb(23, 26, 32);
                pixels[i] = color.A << 24 | color.R << 16 | color.G << 8 | color.B;
            }
            zoom.WritePixels(new Int32Rect(0, 0, 7, 7), pixels, 28, 0);
        }

        internal void ShowCopied()
        {
            ResetFeedback();
            badge.Visibility = Visibility.Visible;
            badgeTimer.Interval = TimeSpan.FromMilliseconds(Animate ? 680 : 800);
            badgeTimer.Start();
            if (!Animate) return;
            var pop = new DoubleAnimation(1, 1.18, TimeSpan.FromMilliseconds(100))
                { AutoReverse = true, FillBehavior = FillBehavior.Stop };
            swatchScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            swatchScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }

        internal void ResetFeedback()
        {
            badgeVersion++;
            badgeTimer.Stop();
            badge.BeginAnimation(OpacityProperty, null);
            badge.Visibility = Visibility.Collapsed;
        }

        private void HideBadge()
        {
            badgeTimer.Stop();
            if (!Animate) { ResetFeedback(); return; }
            int version = badgeVersion;
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (_, _) => { if (version == badgeVersion) ResetFeedback(); };
            badge.BeginAnimation(OpacityProperty, fade);
        }

        internal void MoveTo(Point viewportPoint)
        {
            pointer = viewportPoint;
            PositionCard();
        }

        protected override void OnVisualParentChanged(DependencyObject oldParent)
        {
            if (oldParent is FrameworkElement oldHost) oldHost.SizeChanged -= Reposition;
            base.OnVisualParentChanged(oldParent);
            if (Parent is FrameworkElement host)
            {
                host.SizeChanged += Reposition;
                Reposition(host, null);
            }
        }

        private void Reposition(object sender, SizeChangedEventArgs args)
        {
            if (Parent is not FrameworkElement host) return;
            bool compact = host.ActualWidth < 245;
            MaxWidth = Math.Max(0, host.ActualWidth - 16);
            Padding = compact ? new Thickness(6) : new Thickness(10, 8, 12, 8);
            samples.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
            lens.Width = compact ? 42 : 63;
            swatchHost.Margin = compact ? new Thickness(0, 5, 0, 0) : new Thickness(8, 0, 0, 0);
            swatchHost.Height = compact ? 15 : 26;
            PositionCard();
        }

        private void PositionCard()
        {
            if (Parent is not FrameworkElement host || host.ActualWidth <= 0) return;
            translate.X = Offset(pointer.X, ActualWidth, host.ActualWidth);
            translate.Y = Offset(pointer.Y, ActualHeight, host.ActualHeight);

            static double Offset(double point, double size, double extent)
            {
                double limit = extent - size - 8;
                double start = point + 18 <= limit ? point + 18 : point - size - 16;
                return Math.Round(Math.Max(8, Math.Min(start, limit)));
            }
        }

        private static Brush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }

        private static DrawingBrush CreateCheckerboard()
        {
            var group = new DrawingGroup();
            using (DrawingContext dc = group.Open())
            {
                var light = Freeze(new SolidColorBrush(Color.FromRgb(233, 233, 233)));
                var dark = Freeze(new SolidColorBrush(Color.FromRgb(190, 190, 190)));
                dc.DrawRectangle(light, null, new Rect(0, 0, 12, 12));
                dc.DrawRectangle(dark, null, new Rect(0, 0, 6, 6));
                dc.DrawRectangle(dark, null, new Rect(6, 6, 6, 6));
            }
            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 12, 12),
                Stretch = Stretch.None
            };
            brush.Freeze();
            return brush;
        }
    }
}
