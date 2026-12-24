using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public enum CheckerboardTheme
    {
        Dark,
        Light
    }

    public sealed class ImageCanvas : FrameworkElement
    {
        private const double ZoomDampingTauSec = 0.024;
        private const double TransformDurationSec = 0.18;
        private const double CrossfadeDurationSec = 0.18;
        private const double NavigationEnterShiftDip = 36.0;
        private const double NavigationExitShiftDip = 20.0;
        private const double InertiaTauSec = 0.055;
        private const double InertiaLaunchThreshold = 140.0;
        private const double InertiaStopThreshold = 25.0;
        private const double InertiaMaxSpeed = 4500.0;
        private const double RapidSwitchSkipMs = 120.0;
        private const double PixelCrispZoomThreshold = 3.0;

        private static readonly DrawingBrush DarkCheckerboard = MakeCheckerboard(
            Color.FromRgb(0x2A, 0x2E, 0x37),
            Color.FromRgb(0x21, 0x25, 0x2C));
        private static readonly DrawingBrush LightCheckerboard = MakeCheckerboard(
            Color.FromRgb(233, 233, 233),
            Color.FromRgb(197, 197, 197));
        private static readonly SolidColorBrush ImageBorderBrush = FreezeBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

        private readonly struct PointerSample(long timestamp, Point position)
        {
            public readonly long Timestamp = timestamp;
            public readonly Point Position = position;
        }

        private StaticImage image;
        private BitmapSource activeFrame;
        private ViewTransformState viewTransform = ViewTransformState.Identity;
        private CheckerboardTheme checkerboardTheme = CheckerboardTheme.Dark;
        private bool fit = true;
        private double zoom = 1;
        private Vector offset;
        private Point dragPoint;
        private bool pointerToolActive;
        private Cursor pointerToolCursor;

        // Visual interpolation state (decoupled from logical Zoom / IsFit / ViewTransform / ImageBounds)
        private bool frameLoopAttached;
        private long lastFrameTimestamp;
        private bool zoomAnimating;
        private double visualZoom = 1;
        private Vector visualOffset;

        private bool transformAnimating;
        private double startAngleDeg;
        private double startFlipX = 1;
        private double startFlipY = 1;
        private double visualAngleDeg;
        private double visualFlipX = 1;
        private double visualFlipY = 1;
        private double transformAnimElapsed;

        private bool pendingNavigationCrossfade;
        private int pendingNavigationDirection;
        private bool navigationTransitionEnabled = true;
        private long lastResetTimestamp;
        private bool fadeActive;
        private int fadeDirection;
        private BitmapSource fadeBitmap;
        private Rect fadeBounds;
        private Matrix fadeImageMatrix;
        private bool fadeHasVisualDelta;
        private Matrix fadeVisualDelta;
        private bool fadeHasAlpha;
        private double fadeElapsed;

        private readonly PointerSample[] pointerSamples = new PointerSample[12];
        private int pointerSampleCount;
        private int pointerSampleHead;
        private bool inertiaActive;
        private Vector inertiaVelocity;

        private bool isNearestNeighbor;
        private double cachedBorderDpi;
        private Pen cachedBorderPen;

        public ImageCanvas()
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Fant);
            Unloaded += OnUnloaded;
        }

        internal event Action ViewChanged;
        internal event Action UserZoomChanged;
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
        internal bool IsAnimating => frameLoopAttached;
        internal double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
        internal Size PreviewSize => new Size(
            Math.Round(Math.Max(1, ActualWidth - 40) * DpiScale),
            Math.Round(Math.Max(1, ActualHeight - 40) * DpiScale));

        internal CheckerboardTheme CheckerboardTheme
        {
            get => checkerboardTheme;
            set
            {
                if (checkerboardTheme != value)
                {
                    checkerboardTheme = value;
                    InvalidateVisual();
                }
            }
        }

        internal bool UseLightCheckerboard
        {
            get => checkerboardTheme == CheckerboardTheme.Light;
            set => CheckerboardTheme = value ? CheckerboardTheme.Light : CheckerboardTheme.Dark;
        }

        internal bool NavigationTransitionEnabled
        {
            get => navigationTransitionEnabled;
            set
            {
                if (navigationTransitionEnabled != value)
                {
                    navigationTransitionEnabled = value;
                    if (!value && fadeActive)
                    {
                        ClearCrossfade();
                        EnsureFrameLoop();
                        InvalidateVisual();
                    }
                }
            }
        }

        private DrawingBrush ActiveCheckerboard =>
            checkerboardTheme == CheckerboardTheme.Light ? LightCheckerboard : DarkCheckerboard;

        private bool CanAnimate => Motion.IsEnabled && IsLoaded;

        private double CurrentVisualZoom => zoomAnimating ? visualZoom : Zoom;
        private Vector CurrentVisualOffset => zoomAnimating ? visualOffset : offset;

        private bool HasNonIdentityVisualTransform =>
            transformAnimating &&
            (Math.Abs(visualAngleDeg) > 0.01 ||
             Math.Abs(visualFlipX - 1.0) > 0.001 ||
             Math.Abs(visualFlipY - 1.0) > 0.001);

        private int DisplayWidth => image == null ? 0 : ((viewTransform.QuarterTurns & 1) == 1 ? image.Height : image.Width);
        private int DisplayHeight => image == null ? 0 : ((viewTransform.QuarterTurns & 1) == 1 ? image.Width : image.Height);

        private double FitZoom => image == null || DisplayWidth <= 0 || DisplayHeight <= 0 ? 1 : Math.Min(1,
            Math.Min(PreviewSize.Width / DisplayWidth, PreviewSize.Height / DisplayHeight));

        internal void RequestNavigationCrossfade(int direction = 0)
        {
            pendingNavigationCrossfade = true;
            pendingNavigationDirection = Math.Sign(direction);
        }

        internal void SetImage(StaticImage next, bool reset)
        {
            bool allowCrossfade = pendingNavigationCrossfade;
            int navDirection = pendingNavigationDirection;
            pendingNavigationCrossfade = false;
            pendingNavigationDirection = 0;

            if (reset)
            {
                long now = Stopwatch.GetTimestamp();
                double sinceLastResetMs = lastResetTimestamp == 0
                    ? double.PositiveInfinity
                    : (now - lastResetTimestamp) * 1000.0 / Stopwatch.Frequency;
                lastResetTimestamp = now;

                Rect prevBounds = default;
                Matrix prevImageMatrix = Matrix.Identity;
                bool prevHasDelta = false;
                Matrix prevDelta = Matrix.Identity;
                BitmapSource prevBitmap = null;
                bool prevHasAlpha = false;

                if (allowCrossfade &&
                    navigationTransitionEnabled &&
                    next != null &&
                    image != null &&
                    activeFrame != null &&
                    CanAnimate &&
                    sinceLastResetMs >= RapidSwitchSkipMs &&
                    ActualWidth > 1 &&
                    ActualHeight > 1)
                {
                    prevBounds = VisualImageBounds();
                    if (prevBounds.Width > 0 && prevBounds.Height > 0)
                    {
                        if (fadeActive && fadeDirection != 0)
                        {
                            double u = Math.Max(0.0, Math.Min(1.0, fadeElapsed / CrossfadeDurationSec));
                            double inv = 1.0 - u;
                            double ease = 1.0 - inv * inv * inv;
                            prevBounds.X += fadeDirection * NavigationEnterShiftDip * (1.0 - ease);
                        }
                        prevBitmap = activeFrame;
                        prevImageMatrix = ComputeRenderMatrix(prevBounds);
                        prevHasDelta = HasNonIdentityVisualTransform;
                        prevDelta = prevHasDelta ? ComputeVisualDeltaMatrix(prevBounds) : Matrix.Identity;
                        prevHasAlpha = image.HasAlpha;
                    }
                }

                ClearCrossfade();
                if (prevBitmap != null)
                {
                    fadeBitmap = prevBitmap;
                    fadeBounds = prevBounds;
                    fadeImageMatrix = prevImageMatrix;
                    fadeHasVisualDelta = prevHasDelta;
                    fadeVisualDelta = prevDelta;
                    fadeHasAlpha = prevHasAlpha;
                    fadeDirection = navDirection;
                    fadeElapsed = 0;
                    fadeActive = true;
                }

                StopInertia();
                ClearPointerSamples();
                zoomAnimating = false;
                ClearTransformAnimation();

                if (IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                }
                viewTransform = ViewTransformState.Identity;
                fit = true;
                zoom = 1;
                offset = default;
            }
            else
            {
                ClearCrossfade();
            }

            image = next;
            activeFrame = next?.Animation?.ShowFirstFrame() ?? next?.Bitmap;
            UpdateView(snapVisualZoom: reset || !zoomAnimating);
            EnsureFrameLoop();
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
            StopInertia();
            ClearCrossfade();
            double startZoom = CurrentVisualZoom;
            Vector startOffset = CurrentVisualOffset;

            fit = fitWindow;
            zoom = 1;
            offset = default;
            ClampLogicalOffset();

            StartZoomTransitionFrom(startZoom, startOffset);
            UpdateView(snapVisualZoom: !zoomAnimating);
            if (image != null)
            {
                UserZoomChanged?.Invoke();
            }
        }

        internal void SetZoomAndOffset(double targetZoom, Vector panOffset)
        {
            StopInertia();
            ClearCrossfade();
            double startZoom = CurrentVisualZoom;
            Vector startOffset = CurrentVisualOffset;

            fit = false;
            zoom = Math.Max(Math.Min(0.05, FitZoom), Math.Min(12, targetZoom));
            offset = panOffset;
            ClampLogicalOffset();

            StartZoomTransitionFrom(startZoom, startOffset);
            UpdateView(snapVisualZoom: !zoomAnimating);
            if (image != null)
            {
                UserZoomChanged?.Invoke();
            }
        }

        internal void SetViewTransform(ViewTransformState state)
        {
            if (viewTransform.Equals(state))
            {
                return;
            }

            StopInertia();
            ClearCrossfade();
            ViewTransformState prev = viewTransform;
            double startZoom = CurrentVisualZoom;
            Vector startOffset = CurrentVisualOffset;

            viewTransform = state;
            ClampLogicalOffset();

            if (CanAnimate && image != null && activeFrame != null && !pointerToolActive)
            {
                BeginTransformTransition(prev, state);
                StartZoomTransitionFrom(startZoom, startOffset);
                UpdateView(snapVisualZoom: !zoomAnimating);
            }
            else
            {
                ClearTransformAnimation();
                UpdateView(snapVisualZoom: true);
            }
        }

        internal void ResetViewTransform() => SetViewTransform(ViewTransformState.Identity);

        internal void SetPointerToolMode(bool active, Cursor cursor = null)
        {
            pointerToolActive = active;
            pointerToolCursor = active ? cursor : null;
            if (active)
            {
                if (IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                }
                SnapAllAnimations(invalidate: true);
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

            bool transitionActive = fadeActive && fadeBitmap != null;
            if (transitionActive)
            {
                double u = Math.Max(0.0, Math.Min(1.0, fadeElapsed / CrossfadeDurationSec));
                double inv = 1.0 - u;
                double ease = 1.0 - inv * inv * inv;

                double oldOpacity = 1.0 - ease;
                if (oldOpacity > 0.005)
                {
                    double oldDx = -fadeDirection * NavigationExitShiftDip * ease;
                    bool shiftOld = Math.Abs(oldDx) > 0.01;
                    if (shiftOld)
                    {
                        drawing.PushTransform(new TranslateTransform(oldDx, 0));
                    }
                    drawing.PushOpacity(oldOpacity);
                    DrawImageLayer(drawing, fadeBitmap, fadeBounds, fadeImageMatrix, fadeHasVisualDelta, fadeVisualDelta, fadeHasAlpha);
                    drawing.Pop();
                    if (shiftOld)
                    {
                        drawing.Pop();
                    }
                }

                if (image != null && activeFrame != null && ease > 0.005)
                {
                    Rect destination = VisualImageBounds();
                    Matrix transform = ComputeRenderMatrix(destination);
                    bool hasDelta = HasNonIdentityVisualTransform;
                    Matrix delta = hasDelta ? ComputeVisualDeltaMatrix(destination) : Matrix.Identity;
                    double newDx = fadeDirection * NavigationEnterShiftDip * (1.0 - ease);
                    bool shiftNew = Math.Abs(newDx) > 0.01;
                    if (shiftNew)
                    {
                        drawing.PushTransform(new TranslateTransform(newDx, 0));
                    }
                    drawing.PushOpacity(ease);
                    DrawImageLayer(drawing, activeFrame, destination, transform, hasDelta, delta, image.HasAlpha);
                    drawing.Pop();
                    if (shiftNew)
                    {
                        drawing.Pop();
                    }
                }
            }
            else if (image != null && activeFrame != null)
            {
                Rect destination = VisualImageBounds();
                Matrix transform = ComputeRenderMatrix(destination);
                bool hasDelta = HasNonIdentityVisualTransform;
                Matrix delta = hasDelta ? ComputeVisualDeltaMatrix(destination) : Matrix.Identity;
                DrawImageLayer(drawing, activeFrame, destination, transform, hasDelta, delta, image.HasAlpha);
            }
        }

        private void DrawImageLayer(
            DrawingContext drawing,
            BitmapSource bitmap,
            Rect destination,
            Matrix imageMatrix,
            bool hasVisualDelta,
            Matrix visualDelta,
            bool hasAlpha)
        {
            if (bitmap == null || destination.Width <= 0 || destination.Height <= 0)
            {
                return;
            }

            if (hasVisualDelta)
            {
                drawing.PushTransform(new MatrixTransform(visualDelta));
            }

            if (hasAlpha)
            {
                drawing.DrawRectangle(ActiveCheckerboard, null, destination);
            }

            drawing.PushTransform(new MatrixTransform(imageMatrix));
            drawing.DrawImage(bitmap, new Rect(0, 0, 1, 1));
            drawing.Pop();

            double dpi = Math.Max(0.5, DpiScale);
            double half = 0.5 / dpi;
            double expand = 1.0 / dpi;
            var borderRect = new Rect(
                destination.X - half,
                destination.Y - half,
                destination.Width + expand,
                destination.Height + expand);
            drawing.DrawRectangle(null, GetBorderPen(dpi), borderRect);

            if (hasVisualDelta)
            {
                drawing.Pop();
            }
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateView(snapVisualZoom: !zoomAnimating);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdateView(snapVisualZoom: !zoomAnimating);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (image == null || e.Delta == 0)
            {
                return;
            }

            StopInertia();
            ClearCrossfade();
            double startZoom = CurrentVisualZoom;
            Vector startOffset = CurrentVisualOffset;

            Point center = new Point(ActualWidth / 2, ActualHeight / 2);
            Vector cursor = e.GetPosition(this) - center;
            double oldTargetZoom = Zoom;
            double next = Math.Max(Math.Min(0.05, FitZoom),
                Math.Min(12, oldTargetZoom * Math.Pow(1.15, e.Delta / 120.0)));
            offset = cursor - (cursor - startOffset) * (next / Math.Max(1e-6, startZoom));
            fit = false;
            zoom = next;
            ClampLogicalOffset();

            StartZoomTransitionFrom(startZoom, startOffset);
            UpdateView(snapVisualZoom: !zoomAnimating);
            UserZoomChanged?.Invoke();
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

            StopInertia();
            ClearCrossfade();

            if (image != null && e.ClickCount == 2)
            {
                if (IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                }

                if (IsFit)
                {
                    double startZoom = CurrentVisualZoom;
                    Vector startOffset = CurrentVisualOffset;
                    double target = FitZoom >= 1.0 - 1e-6 ? 2.0 : 1.0;
                    Point center = new Point(ActualWidth / 2, ActualHeight / 2);
                    Vector cursor = e.GetPosition(this) - center;
                    offset = cursor - (cursor - startOffset) * (target / Math.Max(1e-6, startZoom));
                    fit = false;
                    zoom = target;
                    ClampLogicalOffset();

                    StartZoomTransitionFrom(startZoom, startOffset);
                    UpdateView(snapVisualZoom: !zoomAnimating);
                    UserZoomChanged?.Invoke();
                }
                else
                {
                    SelectZoom(true);
                }

                e.Handled = true;
                return;
            }

            if (image != null && (ImageBounds().Width > ActualWidth || ImageBounds().Height > ActualHeight)
                && CaptureMouse())
            {
                dragPoint = e.GetPosition(this);
                ResetPointerSamples(dragPoint);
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
                RecordPointerSample(next);
                Vector delta = next - dragPoint;
                offset += delta;
                if (zoomAnimating)
                {
                    visualOffset += delta;
                }
                dragPoint = next;
                UpdateView(snapVisualZoom: !zoomAnimating);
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
                Point releasePos = e.GetPosition(this);
                RecordPointerSample(releasePos);
                ReleaseMouseCapture();
                TryLaunchInertia();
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

        private Rect VisualImageBounds()
        {
            if (image == null)
            {
                return Rect.Empty;
            }
            if (!zoomAnimating && !transformAnimating && !inertiaActive)
            {
                return ImageBounds();
            }

            double z = CurrentVisualZoom;
            Vector off = CurrentVisualOffset;
            double dpi = DpiScale;
            double width = Math.Max(1.0, DisplayWidth * z) / dpi;
            double height = Math.Max(1.0, DisplayHeight * z) / dpi;
            double x = (ActualWidth - width) / 2.0 + off.X;
            double y = (ActualHeight - height) / 2.0 + off.Y;
            return new Rect(x, y, width, height);
        }

        private Matrix ComputeVisualDeltaMatrix(Rect destination)
        {
            double cx = destination.X + destination.Width * 0.5;
            double cy = destination.Y + destination.Height * 0.5;
            Matrix m = Matrix.Identity;
            m.Translate(-cx, -cy);
            m.Scale(visualFlipX, visualFlipY);
            if (Math.Abs(visualAngleDeg) > 1e-4)
            {
                m.Rotate(visualAngleDeg);
            }
            m.Translate(cx, cy);
            return m;
        }

        private void BeginTransformTransition(ViewTransformState prev, ViewTransformState next)
        {
            Matrix p = UserTransformMatrix(prev);
            Matrix n = UserTransformMatrix(next);

            // D = Linear(n)^T * Linear(p) in row-vector convention
            int d11 = (int)Math.Round(n.M11 * p.M11 + n.M21 * p.M21);
            int d12 = (int)Math.Round(n.M11 * p.M12 + n.M21 * p.M22);
            int d21 = (int)Math.Round(n.M12 * p.M11 + n.M22 * p.M21);
            int d22 = (int)Math.Round(n.M12 * p.M12 + n.M22 * p.M22);

            int det = d11 * d22 - d12 * d21;
            int dfx = 1;
            int dfy = 1;
            double dAngle = 0;

            if (det >= 0)
            {
                if (d11 == 0 && d12 == 1)
                {
                    dAngle = 90;
                }
                else if (d11 == 0 && d12 == -1)
                {
                    dAngle = -90;
                }
                else if (d11 == -1 && d22 == -1)
                {
                    dAngle = -180;
                }
            }
            else
            {
                if (d11 == -1 && d22 == 1)
                {
                    dfx = -1;
                }
                else if (d11 == 1 && d22 == -1)
                {
                    dfy = -1;
                }
                else if (d12 == -1 && d21 == -1)
                {
                    dfx = -1;
                    dAngle = 90;
                }
                else if (d12 == 1 && d21 == 1)
                {
                    dfx = -1;
                    dAngle = -90;
                }
            }

            double curFx = transformAnimating ? visualFlipX : 1.0;
            double curFy = transformAnimating ? visualFlipY : 1.0;
            double curAngle = transformAnimating ? visualAngleDeg : 0.0;

            if (Math.Abs(Math.Abs(dAngle) - 90.0) < 1.0)
            {
                (curFx, curFy) = (curFy, curFx);
            }

            curAngle = Math.Max(-270.0, Math.Min(270.0, curAngle + dAngle));
            curFx *= dfx;
            curFy *= dfy;

            startAngleDeg = visualAngleDeg = curAngle;
            startFlipX = visualFlipX = curFx;
            startFlipY = visualFlipY = curFy;
            transformAnimElapsed = 0;
            transformAnimating =
                Math.Abs(startAngleDeg) > 0.05 ||
                Math.Abs(startFlipX - 1.0) > 0.002 ||
                Math.Abs(startFlipY - 1.0) > 0.002;
        }

        private void StartZoomTransitionFrom(double startZoom, Vector startOffset)
        {
            double targetZoom = Zoom;
            if (CanAnimate &&
                image != null &&
                activeFrame != null &&
                (Math.Abs(startZoom - targetZoom) > Math.Max(0.0005, targetZoom * 0.0005) ||
                 (startOffset - offset).Length > 0.15))
            {
                visualZoom = startZoom;
                visualOffset = startOffset;
                zoomAnimating = true;
            }
            else
            {
                visualZoom = targetZoom;
                visualOffset = offset;
                zoomAnimating = false;
            }
        }

        private void ClampLogicalOffset()
        {
            if (image == null)
            {
                offset = default;
                return;
            }
            Rect bounds = ImageBounds();
            double maxX = Math.Max(0, bounds.Width - ActualWidth) / 2;
            double maxY = Math.Max(0, bounds.Height - ActualHeight) / 2;
            offset = new Vector(
                Math.Max(-maxX, Math.Min(maxX, offset.X)),
                Math.Max(-maxY, Math.Min(maxY, offset.Y)));
            if (maxX == 0 && maxY == 0 && IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
        }

        private void UpdateView(bool snapVisualZoom = true)
        {
            ClampLogicalOffset();
            if (snapVisualZoom || !CanAnimate)
            {
                visualZoom = Zoom;
                visualOffset = offset;
                zoomAnimating = false;
                if (!CanAnimate)
                {
                    ClearTransformAnimation();
                    ClearCrossfade();
                    StopInertia();
                }
            }

            SyncBitmapScalingMode(CurrentVisualZoom);
            EnsureFrameLoop();
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        private void SyncBitmapScalingMode(double renderZoom)
        {
            bool wantNearest = image != null && renderZoom >= PixelCrispZoomThreshold - 1e-6;
            if (wantNearest != isNearestNeighbor)
            {
                isNearestNeighbor = wantNearest;
                RenderOptions.SetBitmapScalingMode(
                    this,
                    wantNearest ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Fant);
            }
        }

        private void ResetPointerSamples(Point initial)
        {
            pointerSampleCount = 1;
            pointerSampleHead = 0;
            pointerSamples[0] = new PointerSample(Stopwatch.GetTimestamp(), initial);
        }

        private void ClearPointerSamples()
        {
            pointerSampleCount = 0;
            pointerSampleHead = 0;
        }

        private void RecordPointerSample(Point point)
        {
            long now = Stopwatch.GetTimestamp();
            if (pointerSampleCount == 0)
            {
                ResetPointerSamples(point);
                return;
            }
            pointerSampleHead = (pointerSampleHead + 1) % pointerSamples.Length;
            pointerSamples[pointerSampleHead] = new PointerSample(now, point);
            if (pointerSampleCount < pointerSamples.Length)
            {
                pointerSampleCount++;
            }
        }

        private void TryLaunchInertia()
        {
            if (!CanAnimate || image == null || pointerSampleCount < 2)
            {
                ClearPointerSamples();
                return;
            }

            Rect bounds = ImageBounds();
            double maxX = Math.Max(0, bounds.Width - ActualWidth) / 2;
            double maxY = Math.Max(0, bounds.Height - ActualHeight) / 2;
            if (maxX <= 0 && maxY <= 0)
            {
                ClearPointerSamples();
                return;
            }

            long now = Stopwatch.GetTimestamp();
            double freq = Stopwatch.Frequency;
            PointerSample latest = pointerSamples[pointerSampleHead];
            if ((now - latest.Timestamp) * 1000.0 / freq > 55.0)
            {
                ClearPointerSamples();
                return;
            }

            long windowTicks = (long)(0.065 * freq);
            PointerSample oldest = latest;
            for (int i = 1; i < pointerSampleCount; i++)
            {
                int idx = (pointerSampleHead - i + pointerSamples.Length) % pointerSamples.Length;
                PointerSample candidate = pointerSamples[idx];
                if (now - candidate.Timestamp > windowTicks)
                {
                    if (oldest.Timestamp == latest.Timestamp)
                    {
                        oldest = candidate;
                    }
                    break;
                }
                oldest = candidate;
            }

            ClearPointerSamples();
            double dt = (latest.Timestamp - oldest.Timestamp) / freq;
            if (dt < 0.004 || dt > 0.12)
            {
                return;
            }

            Vector velocity = (latest.Position - oldest.Position) / dt;
            if (maxX <= 0)
            {
                velocity.X = 0;
            }
            if (maxY <= 0)
            {
                velocity.Y = 0;
            }

            double speed = velocity.Length;
            if (speed < InertiaLaunchThreshold)
            {
                return;
            }
            if (speed > InertiaMaxSpeed)
            {
                velocity *= InertiaMaxSpeed / speed;
            }

            inertiaVelocity = velocity;
            inertiaActive = true;
            EnsureFrameLoop();
        }

        private void StopInertia()
        {
            inertiaActive = false;
            inertiaVelocity = default;
        }

        private void ClearTransformAnimation()
        {
            transformAnimating = false;
            startAngleDeg = 0;
            startFlipX = 1;
            startFlipY = 1;
            visualAngleDeg = 0;
            visualFlipX = 1;
            visualFlipY = 1;
            transformAnimElapsed = 0;
        }

        private void ClearCrossfade()
        {
            fadeActive = false;
            fadeDirection = 0;
            fadeBitmap = null;
            fadeBounds = default;
            fadeImageMatrix = Matrix.Identity;
            fadeHasVisualDelta = false;
            fadeVisualDelta = Matrix.Identity;
            fadeHasAlpha = false;
            fadeElapsed = 0;
        }

        private bool HasActiveAnimations =>
            zoomAnimating || transformAnimating || fadeActive || inertiaActive;

        private void EnsureFrameLoop()
        {
            if (!CanAnimate)
            {
                SnapAllAnimations(invalidate: false);
                return;
            }
            if (!HasActiveAnimations)
            {
                DetachFrameLoop();
                return;
            }
            if (!frameLoopAttached)
            {
                lastFrameTimestamp = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += OnCompositionRendering;
                frameLoopAttached = true;
            }
        }

        private void DetachFrameLoop()
        {
            if (frameLoopAttached)
            {
                CompositionTarget.Rendering -= OnCompositionRendering;
                frameLoopAttached = false;
            }
        }

        private void SnapAllAnimations(bool invalidate)
        {
            zoomAnimating = false;
            visualZoom = Zoom;
            visualOffset = offset;
            ClearTransformAnimation();
            ClearCrossfade();
            StopInertia();
            ClearPointerSamples();
            DetachFrameLoop();
            SyncBitmapScalingMode(Zoom);
            if (invalidate)
            {
                InvalidateVisual();
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            SnapAllAnimations(invalidate: false);
        }

        private void OnCompositionRendering(object sender, EventArgs e)
        {
            if (!CanAnimate)
            {
                SnapAllAnimations(invalidate: true);
                return;
            }

            long now = Stopwatch.GetTimestamp();
            double dt = (now - lastFrameTimestamp) / (double)Stopwatch.Frequency;
            lastFrameTimestamp = now;
            if (dt <= 0)
            {
                dt = 0.001;
            }
            else if (dt > 0.05)
            {
                dt = 0.05;
            }

            bool logicalOffsetChanged = false;

            if (inertiaActive)
            {
                if (image == null || IsMouseCaptured)
                {
                    StopInertia();
                }
                else
                {
                    double decay = Math.Exp(-dt / InertiaTauSec);
                    Vector step = inertiaVelocity * (InertiaTauSec * (1.0 - decay));
                    inertiaVelocity *= decay;

                    Rect bounds = ImageBounds();
                    double maxX = Math.Max(0, bounds.Width - ActualWidth) / 2;
                    double maxY = Math.Max(0, bounds.Height - ActualHeight) / 2;

                    double nextX = Math.Max(-maxX, Math.Min(maxX, offset.X + step.X));
                    double nextY = Math.Max(-maxY, Math.Min(maxY, offset.Y + step.Y));

                    if (maxX <= 0 || (Math.Abs(nextX - offset.X) < 1e-5 && Math.Abs(step.X) > 1e-5))
                    {
                        inertiaVelocity.X = 0;
                    }
                    if (maxY <= 0 || (Math.Abs(nextY - offset.Y) < 1e-5 && Math.Abs(step.Y) > 1e-5))
                    {
                        inertiaVelocity.Y = 0;
                    }

                    Vector newOffset = new Vector(nextX, nextY);
                    if ((newOffset - offset).Length > 1e-5)
                    {
                        offset = newOffset;
                        if (!zoomAnimating)
                        {
                            visualOffset = offset;
                        }
                        logicalOffsetChanged = true;
                    }

                    if (inertiaVelocity.Length < InertiaStopThreshold)
                    {
                        StopInertia();
                    }
                }
            }

            if (zoomAnimating)
            {
                double targetZoom = Zoom;
                double alpha = 1.0 - Math.Exp(-dt / ZoomDampingTauSec);
                visualZoom += (targetZoom - visualZoom) * alpha;
                visualOffset += (offset - visualOffset) * alpha;

                if (Math.Abs(visualZoom - targetZoom) <= Math.Max(0.0005, targetZoom * 0.0005) &&
                    (visualOffset - offset).Length <= 0.15)
                {
                    visualZoom = targetZoom;
                    visualOffset = offset;
                    zoomAnimating = false;
                }
            }
            else
            {
                visualZoom = Zoom;
                visualOffset = offset;
            }

            if (transformAnimating)
            {
                transformAnimElapsed += dt;
                if (transformAnimElapsed >= TransformDurationSec)
                {
                    ClearTransformAnimation();
                }
                else
                {
                    double u = transformAnimElapsed / TransformDurationSec;
                    double inv = 1.0 - u;
                    double ease = 1.0 - inv * inv * inv;
                    visualAngleDeg = startAngleDeg * (1.0 - ease);
                    visualFlipX = startFlipX + (1.0 - startFlipX) * ease;
                    visualFlipY = startFlipY + (1.0 - startFlipY) * ease;
                }
            }

            if (fadeActive)
            {
                fadeElapsed += dt;
                if (fadeElapsed >= CrossfadeDurationSec || fadeBitmap == null)
                {
                    ClearCrossfade();
                }
            }

            SyncBitmapScalingMode(CurrentVisualZoom);
            if (!HasActiveAnimations)
            {
                DetachFrameLoop();
            }

            InvalidateVisual();
            if (logicalOffsetChanged)
            {
                ViewChanged?.Invoke();
            }
        }

        private Pen GetBorderPen(double dpi)
        {
            if (cachedBorderPen == null || Math.Abs(cachedBorderDpi - dpi) > 1e-4)
            {
                cachedBorderDpi = dpi;
                var pen = new Pen(ImageBorderBrush, 1.0 / dpi);
                pen.Freeze();
                cachedBorderPen = pen;
            }
            return cachedBorderPen;
        }

        private static SolidColorBrush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static DrawingBrush MakeCheckerboard(Color light, Color dark)
        {
            var lightBrush = FreezeBrush(light);
            var darkBrush = FreezeBrush(dark);
            var tile = new DrawingGroup();
            using (DrawingContext drawing = tile.Open())
            {
                drawing.DrawRectangle(lightBrush, null, new Rect(0, 0, 28, 28));
                drawing.DrawRectangle(darkBrush, null, new Rect(0, 0, 14, 14));
                drawing.DrawRectangle(darkBrush, null, new Rect(14, 14, 14, 14));
            }
            tile.Freeze();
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
