using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TinyViewer.Plugin.Histogram
{
    public enum HistogramDisplayMode
    {
        RgbAndLuminance = 0,
        LuminanceOnly = 1
    }

    public sealed class HistogramView : StackPanel
    {
        private static readonly Brush CardBackgroundBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x29)));
        private static readonly Brush CardBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush ActiveTabBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x23, 0x42, 0x5A)));
        private static readonly Brush ActiveTabFgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9C, 0xDC, 0xFF)));
        private static readonly Brush ActiveTabBorderBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x75, 0xCA, 0xFF)));
        private static readonly Brush InactiveTabBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)));
        private static readonly Brush InactiveTabFgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xAA, 0xB2, 0xBF)));
        private static readonly Brush InactiveTabBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush MutedTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xAA, 0xB2, 0xBF)));
        private static readonly Brush ValueTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xDC, 0xE4, 0xEE)));

        private readonly Border rgbModeTab;
        private readonly Border lumaModeTab;
        private readonly TextBlock rgbModeText;
        private readonly TextBlock lumaModeText;
        private readonly HistogramCanvas chartCanvas;
        private readonly TextBlock placeholder = new()
        {
            Text = "暂无图像数据", FontSize = 12, Foreground = MutedTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        private static bool Animate => SystemParameters.ClientAreaAnimation &&
            Application.Current?.TryFindResource("TinyViewer.EnableAnimations") is not false;
        private readonly TextBlock meanValueText;
        private readonly TextBlock shadowValueText;
        private readonly TextBlock highlightValueText;

        private HistogramDisplayMode mode = HistogramDisplayMode.RgbAndLuminance;
        private HistogramData currentData = HistogramData.Empty;

        public HistogramDisplayMode Mode
        {
            get => mode;
            set
            {
                if (mode == value)
                {
                    return;
                }
                mode = value;
                UpdateModeTabs();
                chartCanvas.SetMode(mode);
                RefreshChart();
            }
        }

        public HistogramData CurrentData => currentData;

        public HistogramView()
        {
            Margin = new Thickness(0, 4, 0, 8);

            var card = new Border
            {
                Background = CardBackgroundBrush,
                BorderBrush = CardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10)
            };

            var cardBody = new StackPanel();

            // Top channel-mode switcher
            var switcher = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            switcher.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            switcher.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            switcher.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            rgbModeText = new TextBlock
            {
                Text = "RGB + 亮度",
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            rgbModeTab = CreateModeTab(rgbModeText, () => Mode = HistogramDisplayMode.RgbAndLuminance);
            Grid.SetColumn(rgbModeTab, 0);

            lumaModeText = new TextBlock
            {
                Text = "仅亮度",
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            lumaModeTab = CreateModeTab(lumaModeText, () => Mode = HistogramDisplayMode.LuminanceOnly);
            Grid.SetColumn(lumaModeTab, 2);

            switcher.Children.Add(rgbModeTab);
            switcher.Children.Add(lumaModeTab);
            cardBody.Children.Add(switcher);

            // Chart area
            chartCanvas = new HistogramCanvas
            {
                Height = 112,
                SnapsToDevicePixels = true
            };
            var chartFrame = new Border
            {
                Background = InactiveTabBgBrush,
                BorderBrush = InactiveTabBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true,
                Child = new Grid { Children = { chartCanvas, placeholder } }
            };
            cardBody.Children.Add(chartFrame);

            // Bottom summary row
            var summary = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            summary.Children.Add(CreateStatCell("平均亮度", out meanValueText, 0));
            summary.Children.Add(CreateStatCell("暗部", out shadowValueText, 1));
            summary.Children.Add(CreateStatCell("高光", out highlightValueText, 2));
            cardBody.Children.Add(summary);

            card.Child = cardBody;
            Children.Add(card);

            UpdateModeTabs();
            Clear();
        }

        public void UpdateData(HistogramData data)
        {
            currentData = data ?? HistogramData.Empty;
            chartCanvas.SetData(currentData);
            RefreshChart();

            if (currentData.SampledPixels <= 0)
            {
                meanValueText.Text = "--";
                shadowValueText.Text = "--";
                highlightValueText.Text = "--";
                return;
            }

            meanValueText.Text = currentData.MeanLuminance.ToString("0", CultureInfo.InvariantCulture);
            shadowValueText.Text = currentData.ShadowPercent.ToString("0.#", CultureInfo.InvariantCulture) + "%";
            highlightValueText.Text = currentData.HighlightPercent.ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }

        public void Clear()
        {
            UpdateData(HistogramData.Empty);
        }

        private void RefreshChart()
        {
            bool empty = currentData.SampledPixels <= 0;
            placeholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            chartCanvas.BeginAnimation(OpacityProperty, Animate && !empty
                ? new DoubleAnimation(.45, 1, TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop }
                : null);
        }

        private Border CreateModeTab(TextBlock label, Action onClick)
        {
            var border = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = label
            };
            border.MouseEnter += (_, _) => UpdateModeTabs();
            border.MouseLeave += (_, _) => UpdateModeTabs();
            border.MouseLeftButtonDown += (_, e) =>
            {
                onClick();
                e.Handled = true;
            };
            return border;
        }

        private static StackPanel CreateStatCell(string caption, out TextBlock valueText, int column)
        {
            var panel = new StackPanel();
            valueText = new TextBlock
            {
                Text = "--",
                FontSize = 12,
                Foreground = ValueTextBrush,
                FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Center
            };
            panel.Children.Add(valueText);
            panel.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = 11,
                Foreground = MutedTextBrush,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(panel, column);
            return panel;
        }

        private void UpdateModeTabs()
        {
            bool isRgb = mode == HistogramDisplayMode.RgbAndLuminance;
            ApplyTabStyle(rgbModeTab, rgbModeText, isRgb);
            ApplyTabStyle(lumaModeTab, lumaModeText, !isRgb);
        }

        private static void ApplyTabStyle(Border tab, TextBlock text, bool active)
        {
            var background = active ? ActiveTabBgBrush : InactiveTabBgBrush;
            if (tab.IsMouseOver)
                background = new SolidColorBrush(active ? Color.FromRgb(47, 84, 112) : Color.FromRgb(47, 55, 68));
            tab.Background = Transition(tab.Background, background);
            tab.BorderBrush = Transition(tab.BorderBrush, active ? ActiveTabBorderBrush : InactiveTabBorderBrush);
            text.Foreground = Transition(text.Foreground, active || tab.IsMouseOver ? ActiveTabFgBrush : InactiveTabFgBrush);
            text.FontWeight = active ? FontWeights.Medium : FontWeights.Normal;
        }

        private static Brush Transition(Brush previous, Brush next)
        {
            if (!Animate || previous is not SolidColorBrush from || next is not SolidColorBrush to || from.Color == to.Color)
                return next;
            var brush = new SolidColorBrush(to.Color);
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(from.Color, to.Color,
                TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop });
            return brush;
        }

        private static Brush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }

        private sealed class HistogramCanvas : FrameworkElement
        {
            private static readonly Brush PlotBackground = Freeze(new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)));
            private static readonly Pen GridPen = FreezePen(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), 1.0);
            private static readonly Pen MidlinePen = FreezePen(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF), 1.0);

            private static readonly Brush RedFill = Freeze(new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0x5C, 0x5C)));
            private static readonly Pen RedStroke = FreezePen(Color.FromArgb(0xD8, 0xFF, 0x6B, 0x6B), 1.0);
            private static readonly Brush GreenFill = Freeze(new SolidColorBrush(Color.FromArgb(0x42, 0x4C, 0xD9, 0x64)));
            private static readonly Pen GreenStroke = FreezePen(Color.FromArgb(0xD8, 0x58, 0xE0, 0x70), 1.0);
            private static readonly Brush BlueFill = Freeze(new SolidColorBrush(Color.FromArgb(0x48, 0x4D, 0xA6, 0xFF)));
            private static readonly Pen BlueStroke = FreezePen(Color.FromArgb(0xDC, 0x62, 0xB4, 0xFF), 1.0);

            private static readonly Brush LumaOverlayFill = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xE6, 0xEE, 0xF8)));
            private static readonly Pen LumaOverlayStroke = FreezePen(Color.FromArgb(0xC8, 0xE6, 0xEE, 0xF8), 1.15);

            private static readonly Brush LumaSoloFill = Freeze(new SolidColorBrush(Color.FromArgb(0x52, 0x75, 0xCA, 0xFF)));
            private static readonly Pen LumaSoloStroke = FreezePen(Color.FromArgb(0xF0, 0x75, 0xCA, 0xFF), 1.25);

            private HistogramData data = HistogramData.Empty;
            private HistogramDisplayMode displayMode = HistogramDisplayMode.RgbAndLuminance;

            public void SetData(HistogramData next)
            {
                data = next ?? HistogramData.Empty;
                InvalidateVisual();
            }

            public void SetMode(HistogramDisplayMode next)
            {
                displayMode = next;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);
                double width = ActualWidth;
                double height = ActualHeight;
                if (width <= 2 || height <= 2)
                {
                    return;
                }

                dc.DrawRectangle(PlotBackground, null, new Rect(0, 0, width, height));

                // 3 vertical quarter grid lines + horizontal midline
                for (int q = 1; q <= 3; q++)
                {
                    double x = Math.Round(width * q / 4.0) + 0.5;
                    dc.DrawLine(GridPen, new Point(x, 0), new Point(x, height));
                }
                double midY = Math.Round(height * 0.5) + 0.5;
                dc.DrawLine(MidlinePen, new Point(0, midY), new Point(width, midY));

                if (data == null || data.SampledPixels <= 0)
                {
                    return;
                }

                double topPad = 6.0;
                double plotHeight = Math.Max(1.0, height - topPad);

                if (displayMode == HistogramDisplayMode.LuminanceOnly)
                {
                    double peak = ComputeNormalizedPeak(data.Luminance);
                    if (peak > 0)
                    {
                        DrawChannel(dc, data.Luminance, peak, width, height, plotHeight, LumaSoloFill, LumaSoloStroke);
                    }
                    return;
                }

                double rgbPeak = Math.Max(
                    ComputeNormalizedPeak(data.Red),
                    Math.Max(ComputeNormalizedPeak(data.Green), ComputeNormalizedPeak(data.Blue)));
                if (rgbPeak <= 0)
                {
                    rgbPeak = ComputeNormalizedPeak(data.Luminance);
                }
                if (rgbPeak <= 0)
                {
                    return;
                }

                DrawChannel(dc, data.Blue, rgbPeak, width, height, plotHeight, BlueFill, BlueStroke);
                DrawChannel(dc, data.Green, rgbPeak, width, height, plotHeight, GreenFill, GreenStroke);
                DrawChannel(dc, data.Red, rgbPeak, width, height, plotHeight, RedFill, RedStroke);

                double lumaPeak = ComputeNormalizedPeak(data.Luminance);
                if (lumaPeak > 0)
                {
                    DrawChannel(dc, data.Luminance, Math.Max(rgbPeak, lumaPeak), width, height, plotHeight, LumaOverlayFill, LumaOverlayStroke);
                }
            }

            // Exclude extreme 0 and 255 spikes using interior 99th-percentile-like ceiling
            // so solid black/white borders do not flatten midtone distribution.
            private static double ComputeNormalizedPeak(int[] bins)
            {
                if (bins == null || bins.Length < 256)
                {
                    return 0;
                }

                int max1 = 0;
                int max2 = 0;
                int max3 = 0;
                for (int i = 1; i < 255; i++)
                {
                    int v = bins[i];
                    if (v >= max1)
                    {
                        max3 = max2;
                        max2 = max1;
                        max1 = v;
                    }
                    else if (v >= max2)
                    {
                        max3 = max2;
                        max2 = v;
                    }
                    else if (v > max3)
                    {
                        max3 = v;
                    }
                }

                // 3rd largest of 254 interior bins approximates ~99th percentile without allocating/sorting.
                int reference = max3 > 0 ? max3 : (max2 > 0 ? max2 : max1);
                if (reference > 0)
                {
                    return reference;
                }

                return Math.Max(bins[0], bins[255]);
            }

            private static void DrawChannel(
                DrawingContext dc,
                int[] bins,
                double peak,
                double width,
                double height,
                double plotHeight,
                Brush fill,
                Pen stroke)
            {
                var fillGeometry = new StreamGeometry();
                var lineGeometry = new StreamGeometry();

                using (StreamGeometryContext fillCtx = fillGeometry.Open())
                using (StreamGeometryContext lineCtx = lineGeometry.Open())
                {
                    double xScale = width / 255.0;
                    double firstNorm = Math.Min(1.0, bins[0] / peak);
                    double firstY = height - firstNorm * plotHeight;

                    fillCtx.BeginFigure(new Point(0, height), true, true);
                    fillCtx.LineTo(new Point(0, firstY), false, false);
                    lineCtx.BeginFigure(new Point(0, firstY), false, false);

                    for (int i = 1; i < 256; i++)
                    {
                        double norm = Math.Min(1.0, bins[i] / peak);
                        double x = i * xScale;
                        double y = height - norm * plotHeight;
                        var pt = new Point(x, y);
                        fillCtx.LineTo(pt, false, false);
                        lineCtx.LineTo(pt, true, false);
                    }

                    fillCtx.LineTo(new Point(width, height), false, false);
                }

                fillGeometry.Freeze();
                lineGeometry.Freeze();

                dc.DrawGeometry(fill, null, fillGeometry);
                dc.DrawGeometry(null, stroke, lineGeometry);
            }

            private static Pen FreezePen(Color color, double thickness)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
                pen.Freeze();
                return pen;
            }
        }
    }
}
