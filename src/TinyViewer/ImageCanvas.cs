using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public sealed class ImageCanvas : FrameworkElement
    {
        private static readonly DrawingBrush Checkerboard = MakeCheckerboard();
        private StaticImage image;
        private BitmapSource activeFrame;
        private ViewTransformState viewTransform = ViewTransformState.Identity;
        private bool fit = true;
        private double zoom = 1;
        private Vector offset;
        private Point dragPoint;
        private bool pointerToolActive;
        private Cursor pointerToolCursor;

        internal event Action ViewChanged;
        internal event Action<Point> PointerToolMouseMove;
        internal event Func<Point, bool> PointerToolMouseLeftDown;
        internal event Action PointerToolMouseLeave;
        internal event Func<bool> PointerToolRightClickCancel;

        internal StaticImage CurrentImage => image;
        internal BitmapSource ActiveFrame => activeFrame;
        internal ViewTransformState ViewTransform => viewTransform;
        internal bool HasActivePointerTool => pointerToolActive;
        internal double Zoom => fit ? FitZoom : zoom;
        internal bool IsFit => fit;
        internal double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
        internal Size PreviewSize => new Size(
            Math.Round(Math.Max(1, ActualWidth - 40) * DpiScale),
            Math.Round(Math.Max(1, ActualHeight - 40) * DpiScale));

        private int DisplayWidth => image == null ? 0 : ((viewTransform.QuarterTurns & 1) == 1 ? image.Height : image.Width);
        private int DisplayHeight => image == null ? 0 : ((viewTransform.QuarterTurns & 1) == 1 ? image.Width : image.Height);

        private double FitZoom => image == null || DisplayWidth <= 0 || DisplayHeight <= 0 ? 1 : Math.Min(1,
            Math.Min(PreviewSize.Width / DisplayWidth, PreviewSize.Height / DisplayHeight));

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
                viewTransform = ViewTransformState.Identity;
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

        internal void SetZoomAndOffset(double targetZoom, Vector panOffset)
        {
            fit = false;
            zoom = Math.Max(Math.Min(0.05, FitZoom), Math.Min(12, targetZoom));
            offset = panOffset;
            UpdateView();
        }

        internal void SetViewTransform(ViewTransformState state)
        {
            if (viewTransform.Equals(state))
            {
                return;
            }
            viewTransform = state;
            UpdateView();
        }

        internal void ResetViewTransform() => SetViewTransform(ViewTransformState.Identity);

        internal void SetPointerToolMode(bool active, Cursor cursor = null)
        {
            pointerToolActive = active;
            pointerToolCursor = active ? cursor : null;
            if (active && IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
            Cursor = active ? pointerToolCursor : (IsMouseCaptured ? Cursors.SizeAll : null);
        }

        internal static Matrix ExifOrientationMatrix(int orientation) => orientation switch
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

        internal static Matrix UserTransformMatrix(ViewTransformState state)
        {
            Matrix m = Matrix.Identity;
            if (state.FlipHorizontal)
            {
                m.Append(new Matrix(-1, 0, 0, 1, 1, 0));
            }
            if (state.FlipVertical)
            {
                m.Append(new Matrix(1, 0, 0, -1, 0, 1));
            }
            Matrix rot = state.QuarterTurns switch
            {
                1 => new Matrix(0, 1, -1, 0, 1, 0),
                2 => new Matrix(-1, 0, 0, -1, 1, 1),
                3 => new Matrix(0, -1, 1, 0, 0, 1),
                _ => Matrix.Identity
            };
            if (!rot.IsIdentity)
            {
                m.Append(rot);
            }
            return m;
        }

        internal Matrix ComputeRenderMatrix(Rect destination)
        {
            Matrix m = ExifOrientationMatrix(image?.Orientation ?? 1);
            Matrix user = UserTransformMatrix(viewTransform);
            if (!user.IsIdentity)
            {
                m.Append(user);
            }
            m.Scale(destination.Width, destination.Height);
            m.Translate(destination.X, destination.Y);
            return m;
        }

        internal bool TryMapViewportPointToPixel(Point viewportPoint, out int pixelX, out int pixelY)
        {
            pixelX = 0;
            pixelY = 0;
            if (image == null || activeFrame == null)
            {
                return false;
            }
            Rect destination = ImageBounds();
            if (destination.Width <= 0 || destination.Height <= 0 ||
                viewportPoint.X < destination.Left || viewportPoint.X >= destination.Right ||
                viewportPoint.Y < destination.Top || viewportPoint.Y >= destination.Bottom)
            {
                return false;
            }

            Matrix m = ComputeRenderMatrix(destination);
            if (!m.HasInverse)
            {
                return false;
            }
            m.Invert();
            Point unit = m.Transform(viewportPoint);
            if (unit.X < -1e-9 || unit.X > 1.0 + 1e-9 || unit.Y < -1e-9 || unit.Y > 1.0 + 1e-9)
            {
                return false;
            }

            double u = Math.Max(0.0, Math.Min(1.0 - 1e-12, unit.X));
            double v = Math.Max(0.0, Math.Min(1.0 - 1e-12, unit.Y));
            int w = activeFrame.PixelWidth;
            int h = activeFrame.PixelHeight;
            if (w <= 0 || h <= 0)
            {
                return false;
            }

            pixelX = Math.Max(0, Math.Min(w - 1, (int)Math.Floor(u * w)));
            pixelY = Math.Max(0, Math.Min(h - 1, (int)Math.Floor(v * h)));
            return true;
        }

        internal bool TrySamplePixelColor(int pixelX, int pixelY, out Color color)
        {
            color = default;
            BitmapSource source = activeFrame;
            if (source == null || pixelX < 0 || pixelY < 0 ||
                pixelX >= source.PixelWidth || pixelY >= source.PixelHeight)
            {
                return false;
            }

            try
            {
                PixelFormat fmt = source.Format;
                if (fmt == PixelFormats.Bgra32)
                {
                    byte[] px = new byte[4];
                    source.CopyPixels(new Int32Rect(pixelX, pixelY, 1, 1), px, 4, 0);
                    color = Color.FromArgb(px[3], px[2], px[1], px[0]);
                    return true;
                }
                if (fmt == PixelFormats.Bgr32)
                {
                    byte[] px = new byte[4];
                    source.CopyPixels(new Int32Rect(pixelX, pixelY, 1, 1), px, 4, 0);
                    color = Color.FromArgb(255, px[2], px[1], px[0]);
                    return true;
                }
                if (fmt == PixelFormats.Bgr24)
                {
                    byte[] px = new byte[3];
                    source.CopyPixels(new Int32Rect(pixelX, pixelY, 1, 1), px, 3, 0);
                    color = Color.FromArgb(255, px[2], px[1], px[0]);
                    return true;
                }
                if (fmt == PixelFormats.Pbgra32)
                {
                    byte[] px = new byte[4];
                    source.CopyPixels(new Int32Rect(pixelX, pixelY, 1, 1), px, 4, 0);
                    byte a = px[3];
                    if (a == 0)
                    {
                        color = Color.FromArgb(0, 0, 0, 0);
                    }
                    else if (a == 255)
                    {
                        color = Color.FromArgb(255, px[2], px[1], px[0]);
                    }
                    else
                    {
                        byte r = (byte)Math.Min(255, (px[2] * 255 + a / 2) / a);
                        byte g = (byte)Math.Min(255, (px[1] * 255 + a / 2) / a);
                        byte b = (byte)Math.Min(255, (px[0] * 255 + a / 2) / a);
                        color = Color.FromArgb(a, r, g, b);
                    }
                    return true;
                }

                var cropped = new CroppedBitmap(source, new Int32Rect(pixelX, pixelY, 1, 1));
                var converted = new FormatConvertedBitmap(cropped, PixelFormats.Bgra32, null, 0);
                byte[] buf = new byte[4];
                converted.CopyPixels(new Int32Rect(0, 0, 1, 1), buf, 4, 0);
                color = Color.FromArgb(buf[3], buf[2], buf[1], buf[0]);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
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

            Matrix transform = ComputeRenderMatrix(destination);
            drawing.PushTransform(new MatrixTransform(transform));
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
            if (pointerToolActive)
            {
                PointerToolMouseLeftDown?.Invoke(e.GetPosition(this));
                e.Handled = true;
                return;
            }
            if (image != null && (ImageBounds().Width > ActualWidth || ImageBounds().Height > ActualHeight)
                && CaptureMouse())
            {
                dragPoint = e.GetPosition(this);
                Cursor = Cursors.SizeAll;
                e.Handled = true;
            }
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            if (pointerToolActive && PointerToolRightClickCancel?.Invoke() == true)
            {
                e.Handled = true;
                return;
            }
            base.OnMouseRightButtonDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerToolActive)
            {
                PointerToolMouseMove?.Invoke(e.GetPosition(this));
                return;
            }
            if (IsMouseCaptured)
            {
                Point next = e.GetPosition(this);
                offset += next - dragPoint;
                dragPoint = next;
                UpdateView();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (pointerToolActive)
            {
                PointerToolMouseLeave?.Invoke();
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
            Cursor = pointerToolActive ? pointerToolCursor : null;
        }

        internal Rect ImageBounds()
        {
            if (image == null)
            {
                return Rect.Empty;
            }
            double dpi = DpiScale;
            double width = Math.Max(1, Math.Round(DisplayWidth * Zoom));
            double height = Math.Max(1, Math.Round(DisplayHeight * Zoom));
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
