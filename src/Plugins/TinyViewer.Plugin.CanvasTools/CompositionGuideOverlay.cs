using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.CanvasTools
{
    public enum CompositionGuideMode
    {
        Off = 0,
        RuleOfThirds = 1,
        CenterLines = 2,
        GoldenRatio = 3
    }

    /// <summary>
    /// B08 构图辅助线覆盖层：非交互（IsHitTestVisible = false），严格限定于当前渲染图像内容边界内，
    /// 随缩放、平移、旋转、翻转与窗口尺寸实时更新，可与像素网格独立共存。
    /// </summary>
    public sealed class CompositionGuideOverlay : FrameworkElement
    {
        private static readonly double GoldenRatioMajor = (Math.Sqrt(5.0) - 1.0) / 2.0; // ~0.6180339887
        private static readonly double GoldenRatioMinor = 1.0 - GoldenRatioMajor;        // ~0.3819660113

        private static readonly SolidColorBrush ShadowBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x78, 0x0A, 0x0C, 0x10)));
        private static readonly SolidColorBrush MainLineBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0xF0, 0xF6, 0xFF)));
        private static readonly SolidColorBrush AccentLineBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xD6, 0x75, 0xCA, 0xFF)));

        private readonly List<double> renderedVerticalXs = new();
        private readonly List<double> renderedHorizontalYs = new();

        private IImageViewportHost2 viewport;
        private CompositionGuideMode mode = CompositionGuideMode.Off;
        private Rect lastRenderedBoundsDip = Rect.Empty;
        private double cachedPenDpi;
        private Pen shadowPen;
        private Pen mainPen;
        private Pen accentPen;

        public CompositionGuideMode Mode => mode;
        public Rect LastRenderedBoundsDip => lastRenderedBoundsDip;
        public IReadOnlyList<double> RenderedVerticalXs => renderedVerticalXs;
        public IReadOnlyList<double> RenderedHorizontalYs => renderedHorizontalYs;

        public CompositionGuideOverlay()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            SnapsToDevicePixels = true;
        }

        public void Refresh(IImageViewportHost2 viewportHost, CompositionGuideMode guideMode)
        {
            viewport = viewportHost;
            mode = guideMode;
            RecomputeLines();
            InvalidateVisual();
        }

        private void RecomputeLines()
        {
            renderedVerticalXs.Clear();
            renderedHorizontalYs.Clear();
            lastRenderedBoundsDip = Rect.Empty;

            if (mode == CompositionGuideMode.Off || viewport == null || !viewport.HasImage)
            {
                return;
            }

            Rect bounds = viewport.ImageBoundsDip;
            if (bounds.IsEmpty || bounds.Width < 2.0 || bounds.Height < 2.0)
            {
                return;
            }

            lastRenderedBoundsDip = bounds;
            double[] ratios = GetRatios(mode);
            foreach (double r in ratios)
            {
                renderedVerticalXs.Add(bounds.Left + bounds.Width * r);
                renderedHorizontalYs.Add(bounds.Top + bounds.Height * r);
            }
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            RecomputeLines();
            if (mode == CompositionGuideMode.Off || lastRenderedBoundsDip.IsEmpty)
            {
                return;
            }

            Rect bounds = lastRenderedBoundsDip;
            double dpi = Math.Max(0.5, viewport?.DpiScale ?? 1.0);
            EnsurePens(dpi);

            var lines = new StreamGeometry();
            using (StreamGeometryContext ctx = lines.Open())
            {
                foreach (double exactX in renderedVerticalXs)
                {
                    double x = SnapToDevicePixelCenter(exactX, dpi);
                    ctx.BeginFigure(new Point(x, bounds.Top), isFilled: false, isClosed: false);
                    ctx.LineTo(new Point(x, bounds.Bottom), isStroked: true, isSmoothJoin: false);
                }

                foreach (double exactY in renderedHorizontalYs)
                {
                    double y = SnapToDevicePixelCenter(exactY, dpi);
                    ctx.BeginFigure(new Point(bounds.Left, y), isFilled: false, isClosed: false);
                    ctx.LineTo(new Point(bounds.Right, y), isStroked: true, isSmoothJoin: false);
                }
            }
            lines.Freeze();

            drawingContext.PushClip(new RectangleGeometry(bounds));
            drawingContext.DrawGeometry(null, shadowPen, lines);
            drawingContext.DrawGeometry(null, mode == CompositionGuideMode.GoldenRatio ? accentPen : mainPen, lines);

            if (mode == CompositionGuideMode.CenterLines && bounds.Width >= 24 && bounds.Height >= 24)
            {
                double cx = SnapToDevicePixelCenter(renderedVerticalXs[0], dpi);
                double cy = SnapToDevicePixelCenter(renderedHorizontalYs[0], dpi);
                double arm = Math.Min(8.0, Math.Min(bounds.Width, bounds.Height) * 0.15);
                var cross = new StreamGeometry();
                using (StreamGeometryContext ctx = cross.Open())
                {
                    ctx.BeginFigure(new Point(cx - arm, cy), false, false);
                    ctx.LineTo(new Point(cx + arm, cy), true, false);
                    ctx.BeginFigure(new Point(cx, cy - arm), false, false);
                    ctx.LineTo(new Point(cx, cy + arm), true, false);
                }
                cross.Freeze();
                drawingContext.DrawGeometry(null, accentPen, cross);
            }
            else if ((mode == CompositionGuideMode.RuleOfThirds || mode == CompositionGuideMode.GoldenRatio) &&
                     bounds.Width >= 36 && bounds.Height >= 36)
            {
                Brush dotBrush = mode == CompositionGuideMode.GoldenRatio ? AccentLineBrush : MainLineBrush;
                foreach (double x in renderedVerticalXs)
                {
                    foreach (double y in renderedHorizontalYs)
                    {
                        drawingContext.DrawEllipse(ShadowBrush, null, new Point(x, y), 3.0, 3.0);
                        drawingContext.DrawEllipse(dotBrush, null, new Point(x, y), 2.0, 2.0);
                    }
                }
            }

            drawingContext.Pop();
        }

        private void EnsurePens(double dpi)
        {
            if (shadowPen != null && mainPen != null && accentPen != null && Math.Abs(cachedPenDpi - dpi) <= 1e-4)
            {
                return;
            }
            cachedPenDpi = dpi;
            double fine = Math.Max(1.0 / dpi, 1.0);
            double shadow = fine + 1.4 / dpi;

            shadowPen = FreezePen(new Pen(ShadowBrush, shadow));
            mainPen = FreezePen(new Pen(MainLineBrush, fine));
            accentPen = FreezePen(new Pen(AccentLineBrush, fine));
        }

        private static double[] GetRatios(CompositionGuideMode guideMode) => guideMode switch
        {
            CompositionGuideMode.RuleOfThirds => new[] { 1.0 / 3.0, 2.0 / 3.0 },
            CompositionGuideMode.CenterLines => new[] { 0.5 },
            CompositionGuideMode.GoldenRatio => new[] { GoldenRatioMinor, GoldenRatioMajor },
            _ => Array.Empty<double>()
        };

        private static double SnapToDevicePixelCenter(double dip, double dpi) =>
            (Math.Floor(dip * dpi + 0.5) + 0.5) / dpi;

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
}
