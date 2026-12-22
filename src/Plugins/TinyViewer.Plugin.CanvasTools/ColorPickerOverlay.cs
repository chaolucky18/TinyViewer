using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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

        public string CurrentHex => hexText.Text;
        public string CurrentRgb => rgbText.Text;
        public string CurrentCoordinates => coordText.Text;

        public ColorPickerOverlay()
        {
            IsHitTestVisible = false;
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

            var layout = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            swatchBrush = new SolidColorBrush(Colors.Transparent);
            swatchFill = new Border
            {
                Background = swatchBrush,
                CornerRadius = new CornerRadius(4)
            };

            var swatchHost = new Border
            {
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

            layout.Children.Add(swatchHost);
            layout.Children.Add(info);
            Child = layout;
        }

        public void UpdateSample(int pixelX, int pixelY, Color color, Point viewportPoint)
        {
            swatchBrush.Color = color;
            hexText.Text = CanvasToolsPlugin.FormatHexColor(color);
            rgbText.Text = color.A < 255
                ? string.Format(CultureInfo.InvariantCulture, "RGB({0}, {1}, {2})  A:{3}", color.R, color.G, color.B, color.A)
                : string.Format(CultureInfo.InvariantCulture, "RGB({0}, {1}, {2})", color.R, color.G, color.B);
            coordText.Text = string.Format(CultureInfo.InvariantCulture, "({0}, {1})", pixelX, pixelY);

            double cardWidth = ActualWidth > 0 ? ActualWidth : (DesiredSize.Width > 0 ? DesiredSize.Width : 184);
            double cardHeight = ActualHeight > 0 ? ActualHeight : (DesiredSize.Height > 0 ? DesiredSize.Height : 64);

            double left = viewportPoint.X + 18;
            double top = viewportPoint.Y + 18;

            if (VisualTreeHelper.GetParent(this) is FrameworkElement parent)
            {
                double hostW = parent.ActualWidth;
                double hostH = parent.ActualHeight;
                if (hostW > 0 && left + cardWidth + 8 > hostW)
                {
                    left = Math.Max(8, viewportPoint.X - cardWidth - 16);
                }
                if (hostH > 0 && top + cardHeight + 8 > hostH)
                {
                    top = Math.Max(8, viewportPoint.Y - cardHeight - 16);
                }
            }

            translate.X = Math.Round(Math.Max(0, left));
            translate.Y = Math.Round(Math.Max(0, top));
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
