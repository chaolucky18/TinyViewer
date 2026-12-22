using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyPicViewer
{
    public sealed class ImageCanvas : FrameworkElement
    {
        private static readonly DrawingBrush Checkerboard = MakeCheckerboard();
        private StaticImage image;
        private BitmapSource activeFrame;
        private bool fit = true;
        private double zoom = 1;
        private Vector offset;
        private Point dragPoint;

        internal event Action ViewChanged;
        internal double Zoom => fit ? FitZoom : zoom;
        internal bool IsFit => fit;
        internal double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
        internal Size PreviewSize => new Size(
            Math.Round(Math.Max(1, ActualWidth - 40) * DpiScale),
            Math.Round(Math.Max(1, ActualHeight - 40) * DpiScale));

        private double FitZoom => image == null ? 1 : Math.Min(1,
            Math.Min(PreviewSize.Width / image.Width, PreviewSize.Height / image.Height));

        internal void SetImage(StaticImage next, bool reset)
        {
            image = next;
            activeFrame = next?.Animation?.ShowFirstFrame() ?? next?.Bitmap;
            if (reset)
            {
                if (IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                }
                fit = true;
                offset = default;
            }
            UpdateView();
        }

        internal void UpdateFrame(BitmapSource frame)
        {
            if (image?.Animation == null || frame == null)
            {
                return;
            }
            activeFrame = frame;
            InvalidateVisual();
        }

        internal void SelectZoom(bool fitWindow)
        {
            fit = fitWindow;
            zoom = 1;
            offset = default;
            UpdateView();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (image == null || activeFrame == null)
            {
                return;
            }

            Rect destination = ImageBounds();
            if (image.HasAlpha)
            {
                drawing.DrawRectangle(Checkerboard, null, destination);
            }

            Matrix orientation = image.Orientation switch
            {
                2 => new Matrix(-1, 0, 0, 1, 1, 0),
                3 => new Matrix(-1, 0, 0, -1, 1, 1),
                4 => new Matrix(1, 0, 0, -1, 0, 1),
                5 => new Matrix(0, 1, 1, 0, 0, 0),
                6 => new Matrix(0, 1, -1, 0, 1, 0),
                7 => new Matrix(0, -1, -1, 0, 1, 1),
                8 => new Matrix(0, -1, 1, 0, 0, 1),
                _ => Matrix.Identity
            };
            orientation.Scale(destination.Width, destination.Height);
            orientation.Translate(destination.X, destination.Y);
            drawing.PushTransform(new MatrixTransform(orientation));
            drawing.DrawImage(activeFrame, new Rect(0, 0, 1, 1));
            drawing.Pop();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateView();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdateView();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (image == null || e.Delta == 0)
            {
                return;
            }
            Point center = new Point(ActualWidth / 2, ActualHeight / 2);
            Vector cursor = e.GetPosition(this) - center;
            double oldZoom = Zoom;
            double next = Math.Max(Math.Min(0.05, FitZoom),
                Math.Min(12, oldZoom * Math.Pow(1.15, e.Delta / 120.0)));
            offset = cursor - (cursor - offset) * (next / oldZoom);
            fit = false;
            zoom = next;
            UpdateView();
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (image != null && (ImageBounds().Width > ActualWidth || ImageBounds().Height > ActualHeight)
                && CaptureMouse())
            {
                dragPoint = e.GetPosition(this);
                Cursor = Cursors.SizeAll;
                e.Handled = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (IsMouseCaptured)
            {
                Point next = e.GetPosition(this);
                offset += next - dragPoint;
                dragPoint = next;
                UpdateView();
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
                e.Handled = true;
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            Cursor = null;
        }

        private Rect ImageBounds()
        {
            double dpi = DpiScale;
            double width = Math.Max(1, Math.Round(image.Width * Zoom));
            double height = Math.Max(1, Math.Round(image.Height * Zoom));
            double x = Math.Round((ActualWidth * dpi - width) / 2 + offset.X * dpi);
            double y = Math.Round((ActualHeight * dpi - height) / 2 + offset.Y * dpi);
            return new Rect(x / dpi, y / dpi, width / dpi, height / dpi);
        }

        private void UpdateView()
        {
            if (image != null)
            {
                Rect bounds = ImageBounds();
                double x = Math.Max(0, bounds.Width - ActualWidth) / 2;
                double y = Math.Max(0, bounds.Height - ActualHeight) / 2;
                offset = new Vector(Math.Max(-x, Math.Min(x, offset.X)), Math.Max(-y, Math.Min(y, offset.Y)));
                if (x == 0 && y == 0 && IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                }
            }
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        private static DrawingBrush MakeCheckerboard()
        {
            var tile = new DrawingGroup();
            using (DrawingContext drawing = tile.Open())
            {
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(233, 233, 233)), null, new Rect(0, 0, 28, 28));
                var dark = new SolidColorBrush(Color.FromRgb(197, 197, 197));
                drawing.DrawRectangle(dark, null, new Rect(0, 0, 14, 14));
                drawing.DrawRectangle(dark, null, new Rect(14, 14, 14, 14));
            }
            var brush = new DrawingBrush(tile)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 28, 28),
                Stretch = Stretch.None
            };
            brush.Freeze();
            return brush;
        }
    }
}
