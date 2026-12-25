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
        private const double WheelNavigateResetMs = 350.0;
        private const double WheelScrollStepDip = 96.0;

        private static readonly Color DarkCheckerLight = Color.FromRgb(0x2A, 0x2E, 0x37);
        private static readonly Color DarkCheckerDark = Color.FromRgb(0x21, 0x25, 0x2C);
        private static readonly Color LightCheckerLight = Color.FromRgb(233, 233, 233);
        private static readonly Color LightCheckerDark = Color.FromRgb(197, 197, 197);
        private static readonly SolidColorBrush ImageBorderBrush = FreezeBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

        internal readonly struct PreservedViewState(double zoom, double normalizedCenterX, double normalizedCenterY)
        {
            internal readonly double Zoom = zoom;
            internal readonly double NormalizedCenterX = normalizedCenterX;
            internal readonly double NormalizedCenterY = normalizedCenterY;
        }

        private readonly struct PointerSample(long timestamp, Point position)
        {
            public readonly long Timestamp = timestamp;
            public readonly Point Position = position;
        }

        private StaticImage image;
        private BitmapSource activeFrame;
        private ViewTransformState viewTransform = ViewTransformState.Identity;
        private CheckerboardTheme checkerboardTheme = CheckerboardTheme.Dark;
        private TransparencyBackgroundMode transparencyMode = TransparencyBackgroundMode.DarkCheckerboard;
        private Color transparencyCustomColor = Color.FromRgb(0x27, 0x2B, 0x32);
        private Brush canvasBackgroundBrush = FreezeBrush(Color.FromRgb(0x27, 0x2B, 0x32));
        private int checkerboardCellSizeDip = 12;
        private Brush cachedTransparencyBrush;
        private ZoomInterpolationMode zoomInterpolation = ZoomInterpolationMode.Auto;
        private int maxZoomPercent = 1200;
        private bool upscaleSmallImages;
        private bool dragInertiaEnabled = true;
        private OpenViewMode? pendingDeferredOpenMode;
        private int wheelNavigateAccumulator;
        private long lastWheelNavigateTimestamp;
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
        internal event Action<ViewTransformState> ViewTransformChanged;
        internal event Action<Point> PointerToolMouseMove;
        internal event Func<Point, bool> PointerToolMouseLeftDown;
        internal event Func<Point, bool> PointerToolMouseLeftUp;
        internal event Action PointerToolMouseLeave;
        internal event Action PointerToolLostCapture;
        internal event Func<bool> PointerToolRightClickCancel;
        internal event Action<int> MouseNavigateRequested;
        internal event Action ToggleFullscreenRequested;
        internal event Action CloseWindowRequested;
        internal event Action ToggleDetailsRequested;
        internal event Action<OpenViewMode> ViewModeActivated;

        internal Func<bool> CanHandleCanvasGestures { get; set; }
        internal MouseWheelAction WheelAction { get; set; } = MouseWheelAction.Zoom;
        internal MouseCtrlWheelAction CtrlWheelAction { get; set; } = MouseCtrlWheelAction.Navigate;
        internal MouseDoubleClickAction DoubleClickAction { get; set; } = MouseDoubleClickAction.ToggleFitZoom;
        internal MouseMiddleClickAction MiddleClickAction { get; set; } = MouseMiddleClickAction.FitWindow;
        internal MouseSideButtonAction XButton1Action { get; set; } = MouseSideButtonAction.Previous;
        internal MouseSideButtonAction XButton2Action { get; set; } = MouseSideButtonAction.Next;
        internal int ZoomStepPercent { get; set; } = 15;
        internal ZoomAnchorMode ZoomAnchor { get; set; } = ZoomAnchorMode.Cursor;
        internal bool InvertWheelDirection { get; set; }

        internal bool DragInertiaEnabled
        {
            get => dragInertiaEnabled;
            set
            {
                if (dragInertiaEnabled != value)
                {
                    dragInertiaEnabled = value;
                    if (!value)
                    {
                        StopInertia();
                        EnsureFrameLoop();
                    }
                }
            }
        }

        internal bool UpscaleSmallImages
        {
            get => upscaleSmallImages;
            set
            {
                if (upscaleSmallImages != value)
                {
                    upscaleSmallImages = value;
                    if (image != null && fit)
                    {
                        UpdateView(snapVisualZoom: true);
                    }
                }
            }
        }

        internal double MaxZoom => maxZoomPercent / 100.0;

        internal int MaxZoomPercent
        {
            get => maxZoomPercent;
            set
            {
                int normalized = AppSettings.IsValidMaxZoomPercent(value) ? value : 1200;
                if (maxZoomPercent != normalized)
                {
                    maxZoomPercent = normalized;
                    if (image != null)
                    {
                        double cap = MaxZoom;
                        if (!fit && zoom > cap)
                        {
                            zoom = cap;
                            UpdateView(snapVisualZoom: true);
                        }
                        else if (fit && upscaleSmallImages)
                        {
                            UpdateView(snapVisualZoom: true);
                        }
                    }
                }
            }
        }

        internal ZoomInterpolationMode ZoomInterpolation
        {
            get => zoomInterpolation;
            set
            {
                if (zoomInterpolation != value)
                {
                    zoomInterpolation = value;
                    SyncBitmapScalingMode(CurrentVisualZoom);
                    InvalidateVisual();
                }
            }
        }

        internal TransparencyBackgroundMode TransparencyMode
        {
            get => transparencyMode;
            set
            {
                if (transparencyMode != value)
                {
                    transparencyMode = value;
                    if (value == TransparencyBackgroundMode.LightCheckerboard)
                    {
                        checkerboardTheme = CheckerboardTheme.Light;
                    }
                    else if (value == TransparencyBackgroundMode.DarkCheckerboard)
                    {
                        checkerboardTheme = CheckerboardTheme.Dark;
                    }
                    cachedTransparencyBrush = null;
                    InvalidateVisual();
                }
            }
        }

        internal Color TransparencyCustomColor
        {
            get => transparencyCustomColor;
            set
            {
                if (transparencyCustomColor != value)
                {
                    transparencyCustomColor = value;
                    if (transparencyMode == TransparencyBackgroundMode.CustomSolid)
                    {
                        cachedTransparencyBrush = null;
                        InvalidateVisual();
                    }
                }
            }
        }

        internal Brush CanvasBackgroundBrush
        {
            get => canvasBackgroundBrush;
            set
            {
                Brush next = value ?? FreezeBrush(Color.FromRgb(0x27, 0x2B, 0x32));
                if (!ReferenceEquals(canvasBackgroundBrush, next))
                {
                    canvasBackgroundBrush = next;
                    if (transparencyMode == TransparencyBackgroundMode.FollowCanvas)
                    {
                        cachedTransparencyBrush = null;
                        InvalidateVisual();
                    }
                }
            }
        }

        internal int CheckerboardCellSizeDip
        {
            get => checkerboardCellSizeDip;
            set
            {
                int clamped = value is >= 4 and <= 32 ? value : 12;
                if (checkerboardCellSizeDip != clamped)
                {
                    checkerboardCellSizeDip = clamped;
                    if (transparencyMode is TransparencyBackgroundMode.DarkCheckerboard or TransparencyBackgroundMode.LightCheckerboard)
                    {
                        cachedTransparencyBrush = null;
                        InvalidateVisual();
                    }
                }
            }
        }

        internal void ResetWheelAccumulator() => wheelNavigateAccumulator = 0;

        internal StaticImage CurrentImage => image;
        internal BitmapSource ActiveFrame => activeFrame;
        internal ViewTransformState ViewTransform => viewTransform;
        internal bool HasActivePointerTool => pointerToolActive;
        internal bool IsPointerToolMouseCaptured => pointerToolActive && IsMouseCaptured;
        internal int DisplayPixelWidth => DisplayWidth;
        internal int DisplayPixelHeight => DisplayHeight;
        internal bool IsFullResolutionLoaded => image != null && image.DecodedWidth >= image.Width && image.DecodedHeight >= image.Height;
        internal double Zoom => fit ? FitZoom : zoom;
        internal bool IsFit => fit;
        internal bool IsAnimating => frameLoopAttached;
        internal bool IsNearestNeighborScaling => isNearestNeighbor;
        internal double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
        internal Size PreviewSize => new Size(
            Math.Round(Math.Max(1, ActualWidth - 40) * DpiScale),
            Math.Round(Math.Max(1, ActualHeight - 40) * DpiScale));

        internal CheckerboardTheme CheckerboardTheme
        {
            get => checkerboardTheme;
            set
            {
                TransparencyMode = value == CheckerboardTheme.Light
                    ? TransparencyBackgroundMode.LightCheckerboard
                    : TransparencyBackgroundMode.DarkCheckerboard;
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

        private Brush ActiveTransparencyBrush => cachedTransparencyBrush ??= BuildTransparencyBrush();

        private Brush BuildTransparencyBrush() => transparencyMode switch
        {
            TransparencyBackgroundMode.LightCheckerboard => MakeCheckerboard(LightCheckerLight, LightCheckerDark, checkerboardCellSizeDip),
            TransparencyBackgroundMode.White => Brushes.White,
            TransparencyBackgroundMode.Black => Brushes.Black,
            TransparencyBackgroundMode.CustomSolid => FreezeBrush(transparencyCustomColor),
            TransparencyBackgroundMode.FollowCanvas => canvasBackgroundBrush,
            _ => MakeCheckerboard(DarkCheckerLight, DarkCheckerDark, checkerboardCellSizeDip)
        };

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

        private double FitZoom
        {
            get
            {
                if (image == null || DisplayWidth <= 0 || DisplayHeight <= 0) return 1;
                double rawFit = Math.Min(PreviewSize.Width / DisplayWidth, PreviewSize.Height / DisplayHeight);
                return upscaleSmallImages ? Math.Min(MaxZoom, rawFit) : Math.Min(1.0, rawFit);
            }
        }

        internal bool TryCapturePreservedView(out PreservedViewState state)
        {
            state = default;
            if (image == null || DisplayWidth <= 0 || DisplayHeight <= 0)
            {
                return false;
            }
            Rect bounds = ImageBounds();
            double u = bounds.Width > 0 ? Math.Max(0.0, Math.Min(1.0, 0.5 - offset.X / bounds.Width)) : 0.5;
            double v = bounds.Height > 0 ? Math.Max(0.0, Math.Min(1.0, 0.5 - offset.Y / bounds.Height)) : 0.5;
            state = new PreservedViewState(Zoom, u, v);
            return true;
        }

        internal void SetImage(StaticImage next, bool reset) =>
            SetImageCore(next, reset, OpenViewMode.FitWindow, preservedView: null);

        internal void SetImageWithView(StaticImage next, OpenViewMode openMode, PreservedViewState? preservedView = null) =>
            SetImageCore(next, reset: true, openMode, preservedView);

        private void SetImageCore(StaticImage next, bool reset, OpenViewMode openMode, PreservedViewState? preservedView)
        {
            bool allowCrossfade = pendingNavigationCrossfade;
            int navDirection = pendingNavigationDirection;
            pendingNavigationCrossfade = false;
            pendingNavigationDirection = 0;

            bool transformWasNonIdentity = false;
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
                transformWasNonIdentity = !viewTransform.IsIdentity;
                viewTransform = ViewTransformState.Identity;
                pendingDeferredOpenMode = null;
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

            if (reset && image != null)
            {
                if (preservedView.HasValue)
                {
                    ApplyPreservedViewCore(preservedView.Value);
                }
                else
                {
                    ApplyOpenModeCore(openMode);
                }
            }

            UpdateView(snapVisualZoom: reset || !zoomAnimating);
            EnsureFrameLoop();
            if (transformWasNonIdentity)
            {
                ViewTransformChanged?.Invoke(viewTransform);
            }
        }

        internal void RequestNavigationCrossfade(int direction = 0)
        {
            pendingNavigationCrossfade = true;
            pendingNavigationDirection = Math.Sign(direction);
        }

        private void ApplyOpenModeCore(OpenViewMode mode)
        {
            if (mode == OpenViewMode.LastUsed)
            {
                mode = OpenViewMode.FitWindow;
            }
            if (image == null || DisplayWidth <= 0 || DisplayHeight <= 0)
            {
                fit = true;
                zoom = 1;
                offset = default;
                pendingDeferredOpenMode = null;
                return;
            }
            if (mode is OpenViewMode.FitWidth or OpenViewMode.FitHeight && (ActualWidth <= 1 || ActualHeight <= 1))
            {
                pendingDeferredOpenMode = mode;
                fit = true;
                zoom = 1;
                offset = default;
                return;
            }

            pendingDeferredOpenMode = null;
            switch (mode)
            {
                case OpenViewMode.ActualSize:
                    fit = false;
                    zoom = Math.Min(MaxZoom, 1.0);
                    offset = default;
                    break;

                case OpenViewMode.FitWidth:
                {
                    double rawW = PreviewSize.Width / DisplayWidth;
                    double target = upscaleSmallImages ? Math.Min(MaxZoom, rawW) : Math.Min(1.0, rawW);
                    fit = false;
                    zoom = Math.Max(Math.Min(0.05, FitZoom), Math.Min(MaxZoom, target));
                    offset = default;
                    Rect bounds = ImageBounds();
                    double maxY = Math.Max(0, bounds.Height - ActualHeight) / 2.0;
                    offset = new Vector(0, maxY);
                    break;
                }

                case OpenViewMode.FitHeight:
                {
                    double rawH = PreviewSize.Height / DisplayHeight;
                    double target = upscaleSmallImages ? Math.Min(MaxZoom, rawH) : Math.Min(1.0, rawH);
                    fit = false;
                    zoom = Math.Max(Math.Min(0.05, FitZoom), Math.Min(MaxZoom, target));
                    offset = default;
                    Rect bounds = ImageBounds();
                    double maxX = Math.Max(0, bounds.Width - ActualWidth) / 2.0;
                    offset = new Vector(maxX, 0);
                    break;
                }

                default: // FitWindow
                    fit = true;
                    zoom = 1;
                    offset = default;
                    break;
            }
        }

        private void ApplyPreservedViewCore(PreservedViewState preserved)
        {
            pendingDeferredOpenMode = null;
            if (image == null || DisplayWidth <= 0 || DisplayHeight <= 0)
            {
                fit = true;
                zoom = 1;
                offset = default;
                return;
            }
            fit = false;
            double minZ = Math.Min(0.05, FitZoom);
            zoom = Math.Max(minZ, Math.Min(MaxZoom, preserved.Zoom));
            double dpi = Math.Max(0.5, DpiScale);
            double widthDip = Math.Max(1.0, Math.Round(DisplayWidth * zoom)) / dpi;
            double heightDip = Math.Max(1.0, Math.Round(DisplayHeight * zoom)) / dpi;
            offset = new Vector(
                (0.5 - preserved.NormalizedCenterX) * widthDip,
                (0.5 - preserved.NormalizedCenterY) * heightDip);
            ClampLogicalOffset();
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
            pendingDeferredOpenMode = null;
            double startZoom = CurrentVisualZoom;
            Vector startOffset = CurrentVisualOffset;

            fit = fitWindow;
            zoom = fitWindow ? 1 : Math.Min(MaxZoom, 1.0);
            offset = default;
            ClampLogicalOffset();

            StartZoomTransitionFrom(startZoom, startOffset);
            UpdateView(snapVisualZoom: !zoomAnimating);
            if (image != null)
            {
                ViewModeActivated?.Invoke(fitWindow ? OpenViewMode.FitWindow : OpenViewMode.ActualSize);
                UserZoomChanged?.Invoke();
            }
        }

        internal void SetZoomAndOffset(double targetZoom, Vector panOffset)
        {
            StopInertia();
            ClearCrossfade();
            pendingDeferredOpenMode = null;
            double startZoom = CurrentVisualZoom;
            Vector startOffset = CurrentVisualOffset;

            fit = false;
            zoom = Math.Max(Math.Min(0.05, FitZoom), Math.Min(MaxZoom, targetZoom));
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
            ViewTransformChanged?.Invoke(viewTransform);
        }

        internal void ResetViewTransform() => SetViewTransform(ViewTransformState.Identity);

        internal void ZoomToDisplayRect(Rect displayPixelRect)
        {
            if (image == null || DisplayWidth <= 0 || DisplayHeight <= 0 || displayPixelRect.IsEmpty)
            {
                return;
            }

            double left = Math.Max(0.0, Math.Min(DisplayWidth, displayPixelRect.Left));
            double top = Math.Max(0.0, Math.Min(DisplayHeight, displayPixelRect.Top));
            double right = Math.Max(0.0, Math.Min(DisplayWidth, displayPixelRect.Right));
            double bottom = Math.Max(0.0, Math.Min(DisplayHeight, displayPixelRect.Bottom));
            double w = right - left;
            double h = bottom - top;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            Size viewportPixels = PreviewSize;
            double minZoom = Math.Min(0.05, FitZoom);
            double targetZoom = Math.Min(viewportPixels.Width / w, viewportPixels.Height / h);
            targetZoom = Math.Max(minZoom, Math.Min(MaxZoom, targetZoom));

            double dpi = Math.Max(0.5, DpiScale);
            double centerX = (left + right) * 0.5;
            double centerY = (top + bottom) * 0.5;
            Vector targetOffset = new Vector(
                -((centerX - DisplayWidth * 0.5) * targetZoom / dpi),
                -((centerY - DisplayHeight * 0.5) * targetZoom / dpi));

            SetZoomAndOffset(targetZoom, targetOffset);
        }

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
            else if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
            Cursor = active ? pointerToolCursor : (IsMouseCaptured ? Cursors.SizeAll : null);
        }

        internal bool TryCapturePointerToolMouse()
        {
            if (!pointerToolActive)
            {
                return false;
            }
            return IsMouseCaptured || CaptureMouse();
        }

        internal void ReleasePointerToolMouseCapture()
        {
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
        }

        internal static Matrix ExifOrientationMatrix(int orientation) =>
            OrientationTransformMath.ExifOrientationMatrix(orientation);

        internal static Matrix UserTransformMatrix(ViewTransformState state) =>
            OrientationTransformMath.UserTransformMatrix(state);

        internal Matrix ComputeRenderMatrix(Rect destination)
        {
            Matrix m = OrientationTransformMath.CombinedOrientationMatrix(image?.Orientation ?? 1, viewTransform);
            m.Scale(destination.Width, destination.Height);
            m.Translate(destination.X, destination.Y);
            return m;
        }

        internal bool TryMapViewportToDisplayPixel(Point viewportPoint, out Point displayPixelPoint, bool clampToImage = false)
        {
            displayPixelPoint = default;
            if (image == null || activeFrame == null || DisplayWidth <= 0 || DisplayHeight <= 0)
            {
                return false;
            }
            return OrientationTransformMath.TryMapViewportDipToDisplayPixel(
                viewportPoint, ImageBounds(), DisplayWidth, DisplayHeight, out displayPixelPoint, clampToImage);
        }

        internal bool TryMapDisplayPixelToViewport(Point displayPixelPoint, out Point viewportPoint)
        {
            viewportPoint = default;
            if (image == null || activeFrame == null || DisplayWidth <= 0 || DisplayHeight <= 0)
            {
                return false;
            }
            return OrientationTransformMath.TryMapDisplayPixelToViewportDip(
                displayPixelPoint, ImageBounds(), DisplayWidth, DisplayHeight, out viewportPoint);
        }

        internal bool TryMapViewportToDisplayPixelIndex(Point viewportPoint, out int displayX, out int displayY)
        {
            displayX = 0;
            displayY = 0;
            if (!TryMapViewportToDisplayPixel(viewportPoint, out Point pt, clampToImage: false))
            {
                return false;
            }
            displayX = SelectionRectHelper.ClampPixelIndex(pt.X, DisplayWidth);
            displayY = SelectionRectHelper.ClampPixelIndex(pt.Y, DisplayHeight);
            return true;
        }

        internal bool TryMapDisplayPixelIndexToDecodedPixel(int displayX, int displayY, out int decodedX, out int decodedY)
        {
            decodedX = 0;
            decodedY = 0;
            if (image == null || activeFrame == null || DisplayWidth <= 0 || DisplayHeight <= 0)
            {
                return false;
            }
            return OrientationTransformMath.TryMapDisplayPixelToRawPixel(
                displayX, displayY,
                DisplayWidth, DisplayHeight,
                activeFrame.PixelWidth, activeFrame.PixelHeight,
                image.Orientation, viewTransform,
                out decodedX, out decodedY);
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
                drawing.DrawRectangle(ActiveTransparencyBrush, null, destination);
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
            if (pendingDeferredOpenMode.HasValue && image != null && ActualWidth > 1 && ActualHeight > 1)
            {
                OpenViewMode mode = pendingDeferredOpenMode.Value;
                pendingDeferredOpenMode = null;
                ApplyOpenModeCore(mode);
                UpdateView(snapVisualZoom: true);
                return;
            }
            UpdateView(snapVisualZoom: !zoomAnimating);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdateView(snapVisualZoom: !zoomAnimating);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (ProcessMouseWheel(e.Delta, (Keyboard.Modifiers & ModifierKeys.Control) != 0, e.GetPosition(this)))
            {
                e.Handled = true;
            }
        }

        internal bool ProcessMouseWheel(int delta, bool ctrlPressed, Point cursorPosition)
        {
            if (delta == 0 || pointerToolActive)
            {
                return false;
            }
            if (CanHandleCanvasGestures != null && !CanHandleCanvasGestures())
            {
                return false;
            }

            int effectiveDelta = InvertWheelDirection ? -delta : delta;

            if (ctrlPressed)
            {
                switch (CtrlWheelAction)
                {
                    case MouseCtrlWheelAction.Navigate:
                        HandleWheelNavigate(effectiveDelta);
                        return true;
                    case MouseCtrlWheelAction.Zoom:
                        if (image != null)
                        {
                            HandleWheelZoom(effectiveDelta, cursorPosition);
                            return true;
                        }
                        return false;
                    case MouseCtrlWheelAction.ScrollHorizontal:
                        if (image != null)
                        {
                            HandleWheelScroll(horizontal: true, effectiveDelta);
                            return true;
                        }
                        return false;
                    default:
                        return false;
                }
            }

            switch (WheelAction)
            {
                case MouseWheelAction.Zoom:
                    if (image != null)
                    {
                        HandleWheelZoom(effectiveDelta, cursorPosition);
                        return true;
                    }
                    return false;
                case MouseWheelAction.Navigate:
                    HandleWheelNavigate(effectiveDelta);
                    return true;
                case MouseWheelAction.ScrollVertical:
                    if (image != null)
                    {
                        HandleWheelScroll(horizontal: false, effectiveDelta);
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        private void HandleWheelZoom(int effectiveDelta, Point cursorPosition)
        {
            StopInertia();
            ClearCrossfade();
            pendingDeferredOpenMode = null;
            double startZoom = CurrentVisualZoom;
            Vector startOffset = CurrentVisualOffset;

            Point center = new Point(ActualWidth / 2, ActualHeight / 2);
            Vector anchor = ZoomAnchor == ZoomAnchorMode.ImageCenter
                ? new Vector(0, 0)
                : cursorPosition - center;
            double oldTargetZoom = Zoom;
            double stepFactor = 1.0 + Math.Max(5, Math.Min(50, ZoomStepPercent)) / 100.0;
            double next = Math.Max(Math.Min(0.05, FitZoom),
                Math.Min(MaxZoom, oldTargetZoom * Math.Pow(stepFactor, effectiveDelta / 120.0)));
            offset = anchor - (anchor - startOffset) * (next / Math.Max(1e-6, startZoom));
            fit = false;
            zoom = next;
            ClampLogicalOffset();

            StartZoomTransitionFrom(startZoom, startOffset);
            UpdateView(snapVisualZoom: !zoomAnimating);
            UserZoomChanged?.Invoke();
        }

        private void HandleWheelNavigate(int effectiveDelta)
        {
            long now = Stopwatch.GetTimestamp();
            double elapsedMs = lastWheelNavigateTimestamp == 0
                ? double.PositiveInfinity
                : (now - lastWheelNavigateTimestamp) * 1000.0 / Stopwatch.Frequency;
            lastWheelNavigateTimestamp = now;

            if (elapsedMs > WheelNavigateResetMs ||
                (wheelNavigateAccumulator != 0 && Math.Sign(effectiveDelta) != Math.Sign(wheelNavigateAccumulator)))
            {
                wheelNavigateAccumulator = 0;
            }

            wheelNavigateAccumulator += effectiveDelta;
            if (Math.Abs(wheelNavigateAccumulator) < 120)
            {
                return;
            }

            int direction = wheelNavigateAccumulator > 0 ? -1 : 1;
            wheelNavigateAccumulator -= Math.Sign(wheelNavigateAccumulator) * 120;
            // Prevent a single oversized high-res wheel burst from skipping multiple images.
            if (Math.Abs(wheelNavigateAccumulator) >= 120)
            {
                wheelNavigateAccumulator = 0;
            }
            MouseNavigateRequested?.Invoke(direction);
        }

        private void HandleWheelScroll(bool horizontal, int effectiveDelta)
        {
            StopInertia();
            ClearCrossfade();
            double deltaDip = (effectiveDelta / 120.0) * WheelScrollStepDip;
            Vector shift = horizontal ? new Vector(deltaDip, 0) : new Vector(0, deltaDip);
            offset += shift;
            if (zoomAnimating)
            {
                visualOffset += shift;
            }
            UpdateView(snapVisualZoom: !zoomAnimating);
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Handled || pointerToolActive)
            {
                return;
            }
            if (CanHandleCanvasGestures != null && !CanHandleCanvasGestures())
            {
                return;
            }

            switch (e.ChangedButton)
            {
                case MouseButton.Middle:
                    switch (MiddleClickAction)
                    {
                        case MouseMiddleClickAction.FitWindow:
                            if (image != null) SelectZoom(true);
                            e.Handled = true;
                            break;
                        case MouseMiddleClickAction.ToggleFullscreen:
                            ToggleFullscreenRequested?.Invoke();
                            e.Handled = true;
                            break;
                        case MouseMiddleClickAction.CloseWindow:
                            CloseWindowRequested?.Invoke();
                            e.Handled = true;
                            break;
                        case MouseMiddleClickAction.ToggleDetails:
                            ToggleDetailsRequested?.Invoke();
                            e.Handled = true;
                            break;
                    }
                    break;

                case MouseButton.XButton1:
                    HandleSideButton(XButton1Action, e);
                    break;

                case MouseButton.XButton2:
                    HandleSideButton(XButton2Action, e);
                    break;
            }
        }

        private void HandleSideButton(MouseSideButtonAction action, MouseButtonEventArgs e)
        {
            switch (action)
            {
                case MouseSideButtonAction.Previous:
                    MouseNavigateRequested?.Invoke(-1);
                    e.Handled = true;
                    break;
                case MouseSideButtonAction.Next:
                    MouseNavigateRequested?.Invoke(1);
                    e.Handled = true;
                    break;
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (pointerToolActive)
            {
                PointerToolMouseLeftDown?.Invoke(e.GetPosition(this));
                e.Handled = true;
                return;
            }
            if (CanHandleCanvasGestures != null && !CanHandleCanvasGestures())
            {
                return;
            }

            StopInertia();
            ClearCrossfade();

            if (e.ClickCount == 2)
            {
                if (IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                }

                switch (DoubleClickAction)
                {
                    case MouseDoubleClickAction.ToggleFitZoom:
                        if (image != null)
                        {
                            if (IsFit)
                            {
                                double startZoom = CurrentVisualZoom;
                                Vector startOffset = CurrentVisualOffset;
                                double target = Math.Min(MaxZoom, Math.Abs(FitZoom - 1.0) < 1e-6 ? 2.0 : 1.0);
                                Point center = new Point(ActualWidth / 2, ActualHeight / 2);
                                Vector anchor = ZoomAnchor == ZoomAnchorMode.ImageCenter
                                    ? new Vector(0, 0)
                                    : e.GetPosition(this) - center;
                                offset = anchor - (anchor - startOffset) * (target / Math.Max(1e-6, startZoom));
                                fit = false;
                                zoom = target;
                                ClampLogicalOffset();

                                StartZoomTransitionFrom(startZoom, startOffset);
                                UpdateView(snapVisualZoom: !zoomAnimating);
                                if (Math.Abs(target - 1.0) < 1e-6)
                                {
                                    ViewModeActivated?.Invoke(OpenViewMode.ActualSize);
                                }
                                UserZoomChanged?.Invoke();
                            }
                            else
                            {
                                SelectZoom(true);
                            }
                        }
                        break;

                    case MouseDoubleClickAction.ToggleFullscreen:
                        ToggleFullscreenRequested?.Invoke();
                        break;

                    case MouseDoubleClickAction.ActualSize:
                        if (image != null) SelectZoom(false);
                        break;

                    case MouseDoubleClickAction.CloseWindow:
                        CloseWindowRequested?.Invoke();
                        break;

                    case MouseDoubleClickAction.None:
                        break;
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
            if (pointerToolActive)
            {
                if (PointerToolMouseLeftUp?.Invoke(e.GetPosition(this)) == true)
                {
                    e.Handled = true;
                }
                return;
            }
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
            if (pointerToolActive)
            {
                Cursor = pointerToolCursor;
                PointerToolLostCapture?.Invoke();
                return;
            }
            Cursor = null;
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
            if (!pointerToolActive && maxX == 0 && maxY == 0 && IsMouseCaptured)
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
            bool wantNearest = zoomInterpolation switch
            {
                ZoomInterpolationMode.Smooth => false,
                ZoomInterpolationMode.NearestNeighbor => image != null,
                _ => image != null && renderZoom >= PixelCrispZoomThreshold - 1e-6
            };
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
            if (!dragInertiaEnabled || !CanAnimate || image == null || pointerSampleCount < 2)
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

        private static DrawingBrush MakeCheckerboard(Color light, Color dark, int cellSizeDip = 12)
        {
            double cell = Math.Max(4, Math.Min(32, cellSizeDip));
            double tileSize = cell * 2.0;
            var lightBrush = FreezeBrush(light);
            var darkBrush = FreezeBrush(dark);
            var tile = new DrawingGroup();
            using (DrawingContext drawing = tile.Open())
            {
                drawing.DrawRectangle(lightBrush, null, new Rect(0, 0, tileSize, tileSize));
                drawing.DrawRectangle(darkBrush, null, new Rect(0, 0, cell, cell));
                drawing.DrawRectangle(darkBrush, null, new Rect(cell, cell, cell, cell));
            }
            tile.Freeze();
            var brush = new DrawingBrush(tile)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, tileSize, tileSize),
                Stretch = Stretch.None
            };
            brush.Freeze();
            return brush;
        }
    }
}
