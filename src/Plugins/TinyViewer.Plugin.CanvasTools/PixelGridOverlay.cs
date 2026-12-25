using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.CanvasTools
{
    /// <summary>
    /// B07 像素网格覆盖层：非交互（IsHitTestVisible = false），仅在每个原图像素占用 ≥ 8 物理屏幕像素且高清原图已加载时，
    /// 仅绘制当前可视区域内严格对齐原图像素边界的网格线。降采样预览期间显示等待提示而不伪装绘制网格。
    /// </summary>
    public sealed class PixelGridOverlay : Grid
    {
        public const double MinScreenPixelsPerImagePixel = 8.0;

        private readonly PixelGridRenderer renderer;
        private readonly Border waitingBadge;
        private IImageViewportHost2 viewport;
        private bool isGridEnabled;

        public bool IsGridEnabled => isGridEnabled;
        public bool IsGridRendered => renderer.IsGridRendered;
        public bool IsWaitingForFullResolution => renderer.IsWaitingForFullResolution;
        public double ScreenPixelsPerImagePixel => renderer.ScreenPixelsPerImagePixel;
        public int VisibleFirstCol => renderer.VisibleFirstCol;
        public int VisibleLastCol => renderer.VisibleLastCol;
        public int VisibleFirstRow => renderer.VisibleFirstRow;
        public int VisibleLastRow => renderer.VisibleLastRow;
        public int RenderedLineCount => renderer.RenderedLineCount;

        public PixelGridOverlay()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            SnapsToDevicePixels = true;

            renderer = new PixelGridRenderer();
            Children.Add(renderer);

            waitingBadge = new Border
            {
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 14, 12, 0),
                Padding = new Thickness(12, 6, 12, 6),
                CornerRadius = new CornerRadius(14),
                Background = Freeze(new SolidColorBrush(Color.FromArgb(0xEC, 0x1D, 0x20, 0x26))),
                BorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0x75, 0xCA, 0xFF))),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 },
                Child = new TextBlock
                {
                    Text = "正在等待原分辨率加载，加载完成后自动显示像素网格",
                    FontSize = 12,
                    Foreground = Freeze(new SolidColorBrush(Color.FromRgb(0xDC, 0xE6, 0xF2))),
                    TextWrapping = TextWrapping.Wrap
                }
            };
            Children.Add(waitingBadge);
        }

        public void Refresh(IImageViewportHost2 viewportHost, bool enabled)
        {
            viewport = viewportHost;
            isGridEnabled = enabled;
            renderer.UpdateState(viewportHost, enabled);
            waitingBadge.Visibility = renderer.IsWaitingForFullResolution
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        public double GetExactVerticalBoundaryDip(int col)
        {
            if (viewport == null || !viewport.HasImage || viewport.DisplayPixelWidth <= 0)
            {
                return double.NaN;
            }
            Rect bounds = viewport.ImageBoundsDip;
            if (bounds.IsEmpty || bounds.Width <= 0)
            {
                return double.NaN;
            }
            return bounds.Left + (col / (double)viewport.DisplayPixelWidth) * bounds.Width;
        }

        public double GetExactHorizontalBoundaryDip(int row)
        {
            if (viewport == null || !viewport.HasImage || viewport.DisplayPixelHeight <= 0)
            {
                return double.NaN;
            }
            Rect bounds = viewport.ImageBoundsDip;
            if (bounds.IsEmpty || bounds.Height <= 0)
            {
                return double.NaN;
            }
            return bounds.Top + (row / (double)viewport.DisplayPixelHeight) * bounds.Height;
        }

        private static SolidColorBrush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }

        private sealed class PixelGridRenderer : FrameworkElement
        {
            private static readonly SolidColorBrush DarkLineBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x6C, 0x0D, 0x10, 0x15)));
            private static readonly SolidColorBrush LightLineBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x5A, 0xF0, 0xF6, 0xFF)));

            private IImageViewportHost2 viewport;
            private bool enabled;
            private double cachedPenDpi;
            private Pen darkPen;
            private Pen lightPen;

            public bool IsGridRendered { get; private set; }
            public bool IsWaitingForFullResolution { get; private set; }
            public double ScreenPixelsPerImagePixel { get; private set; }
            public int VisibleFirstCol { get; private set; }
            public int VisibleLastCol { get; private set; }
            public int VisibleFirstRow { get; private set; }
            public int VisibleLastRow { get; private set; }
            public int RenderedLineCount { get; private set; }

            public PixelGridRenderer()
            {
                IsHitTestVisible = false;
                SnapsToDevicePixels = true;
            }

            public void UpdateState(IImageViewportHost2 viewportHost, bool isEnabled)
            {
                viewport = viewportHost;
                enabled = isEnabled;
                RecomputeMetrics();
                InvalidateVisual();
            }

            private void RecomputeMetrics()
            {
                IsGridRendered = false;
                IsWaitingForFullResolution = false;
                ScreenPixelsPerImagePixel = 0;
                VisibleFirstCol = 0;
                VisibleLastCol = -1;
                VisibleFirstRow = 0;
                VisibleLastRow = -1;
                RenderedLineCount = 0;

                if (!enabled || viewport == null || !viewport.HasImage)
                {
                    return;
                }

                Rect bounds = viewport.ImageBoundsDip;
                int displayW = viewport.DisplayPixelWidth;
                int displayH = viewport.DisplayPixelHeight;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 || displayW <= 0 || displayH <= 0)
                {
                    return;
                }

                double dpi = Math.Max(0.5, viewport.DpiScale);
                double cellPxX = (bounds.Width * dpi) / displayW;
                double cellPxY = (bounds.Height * dpi) / displayH;
                double minCellPx = Math.Min(cellPxX, cellPxY);
                ScreenPixelsPerImagePixel = minCellPx;

                if (minCellPx < MinScreenPixelsPerImagePixel - 1e-6)
                {
                    return;
                }

                if (!viewport.IsFullResolutionLoaded)
                {
                    IsWaitingForFullResolution = true;
                    return;
                }

                Size vpSize = viewport.ViewportSizeDip;
                double vpW = vpSize.Width > 0 ? vpSize.Width : ActualWidth;
                double vpH = vpSize.Height > 0 ? vpSize.Height : ActualHeight;

                double visLeft = vpW > 0 ? Math.Max(0.0, bounds.Left) : bounds.Left;
                double visRight = vpW > 0 ? Math.Min(vpW, bounds.Right) : bounds.Right;
                double visTop = vpH > 0 ? Math.Max(0.0, bounds.Top) : bounds.Top;
                double visBottom = vpH > 0 ? Math.Min(vpH, bounds.Bottom) : bounds.Bottom;

                if (visRight <= visLeft || visBottom <= visTop)
                {
                    return;
                }

                int firstCol = Math.Max(0, (int)Math.Floor((visLeft - bounds.Left) / bounds.Width * displayW));
                int lastCol = Math.Min(displayW, (int)Math.Ceiling((visRight - bounds.Left) / bounds.Width * displayW));
                int firstRow = Math.Max(0, (int)Math.Floor((visTop - bounds.Top) / bounds.Height * displayH));
                int lastRow = Math.Min(displayH, (int)Math.Ceiling((visBottom - bounds.Top) / bounds.Height * displayH));

                VisibleFirstCol = firstCol;
                VisibleLastCol = lastCol;
                VisibleFirstRow = firstRow;
                VisibleLastRow = lastRow;
                RenderedLineCount = Math.Max(0, lastCol - firstCol + 1) + Math.Max(0, lastRow - firstRow + 1);
                IsGridRendered = RenderedLineCount > 0;
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                base.OnRender(drawingContext);
                RecomputeMetrics();
                if (!IsGridRendered || viewport == null)
                {
                    return;
                }

                Rect bounds = viewport.ImageBoundsDip;
                int displayW = viewport.DisplayPixelWidth;
                int displayH = viewport.DisplayPixelHeight;
                double dpi = Math.Max(0.5, viewport.DpiScale);

                Size vpSize = viewport.ViewportSizeDip;
                double vpW = vpSize.Width > 0 ? vpSize.Width : ActualWidth;
                double vpH = vpSize.Height > 0 ? vpSize.Height : ActualHeight;
                double visLeft = vpW > 0 ? Math.Max(0.0, bounds.Left) : bounds.Left;
                double visRight = vpW > 0 ? Math.Min(vpW, bounds.Right) : bounds.Right;
                double visTop = vpH > 0 ? Math.Max(0.0, bounds.Top) : bounds.Top;
                double visBottom = vpH > 0 ? Math.Min(vpH, bounds.Bottom) : bounds.Bottom;

                EnsurePens(dpi);

                var geometry = new StreamGeometry();
                using (StreamGeometryContext ctx = geometry.Open())
                {
                    for (int col = VisibleFirstCol; col <= VisibleLastCol; col++)
                    {
                        double exactX = bounds.Left + (col / (double)displayW) * bounds.Width;
                        double x = SnapToDevicePixelCenter(exactX, dpi);
                        ctx.BeginFigure(new Point(x, visTop), isFilled: false, isClosed: false);
                        ctx.LineTo(new Point(x, visBottom), isStroked: true, isSmoothJoin: false);
                    }

                    for (int row = VisibleFirstRow; row <= VisibleLastRow; row++)
                    {
                        double exactY = bounds.Top + (row / (double)displayH) * bounds.Height;
                        double y = SnapToDevicePixelCenter(exactY, dpi);
                        ctx.BeginFigure(new Point(visLeft, y), isFilled: false, isClosed: false);
                        ctx.LineTo(new Point(visRight, y), isStroked: true, isSmoothJoin: false);
                    }
                }
                geometry.Freeze();

                drawingContext.PushClip(new RectangleGeometry(new Rect(visLeft, visTop, Math.Max(0, visRight - visLeft), Math.Max(0, visBottom - visTop))));
                drawingContext.DrawGeometry(null, darkPen, geometry);
                drawingContext.DrawGeometry(null, lightPen, geometry);
                drawingContext.Pop();
            }

            private void EnsurePens(double dpi)
            {
                if (darkPen != null && lightPen != null && Math.Abs(cachedPenDpi - dpi) <= 1e-4)
                {
                    return;
                }
                cachedPenDpi = dpi;
                double thickness = 1.0 / dpi;

                var dp = new Pen(DarkLineBrush, thickness);
                dp.Freeze();
                darkPen = dp;

                var lp = new Pen(LightLineBrush, thickness)
                {
                    DashStyle = new DashStyle(new[] { 2.0, 2.0 }, 0.0)
                };
                lp.Freeze();
                lightPen = lp;
            }

            private static double SnapToDevicePixelCenter(double dip, double dpi) =>
                (Math.Floor(dip * dpi + 0.5) + 0.5) / dpi;
        }
    }
}
