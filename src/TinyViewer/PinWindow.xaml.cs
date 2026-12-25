using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TinyViewer
{
    /// <summary>
    /// B02 独立桌面贴图悬浮窗：
    /// 无边框深色细边、默认独立置顶、支持拖动/滚轮缩放/Ctrl+滚轮及菜单调透明度(20%-100%)/双击恢复100%/Esc关闭当前贴图，
    /// 仅持有内存冻结 BitmapSource，绝不锁定源文件句柄。
    /// </summary>
    public partial class PinWindow : Window
    {
        internal const double MinPinOpacity = 0.20;
        internal const double MaxPinOpacity = 1.00;
        internal const double MinScale = 0.10;
        internal const double MaxScale = 8.00;
        private const double ShadowPadding = 10.0;
        private const double BorderThicknessTotal = 2.0;
        private const double MinContentDip = 48.0;
        private const double MaxContentDip = 4096.0;

        private BitmapSource pinBitmap;
        private readonly string captionLabel;
        private readonly Action<PinWindow> onClosedCallback;
        private readonly Action onCloseAllRequested;
        private readonly Func<int> openPinCountProvider;
        private readonly DispatcherTimer hudTimer;
        private double scaleFactor = 1.0;
        private double pinOpacity = 1.0;
        private bool showCheckerboard;
        private bool updatingSlider;
        private bool disposed;

        internal BitmapSource PinBitmap => pinBitmap;
        internal double ScaleFactor => scaleFactor;
        internal double PinOpacity => pinOpacity;
        internal bool IsPinnedTopmost => Topmost;
        internal bool IsDisposed => disposed;
        internal int SourcePixelWidth { get; }
        internal int SourcePixelHeight { get; }

        internal PinWindow(
            BitmapSource frozenBitmap,
            string label,
            Rect preferredWorkAreaDip,
            int cascadeIndex,
            Action<PinWindow> onClosedCallback,
            Action onCloseAllRequested,
            Func<int> openPinCountProvider)
        {
            if (frozenBitmap == null)
            {
                throw new ArgumentNullException(nameof(frozenBitmap));
            }

            InitializeComponent();
            pinBitmap = frozenBitmap.IsFrozen ? frozenBitmap : (BitmapSource)frozenBitmap.GetAsFrozen();
            SourcePixelWidth = pinBitmap.PixelWidth;
            SourcePixelHeight = pinBitmap.PixelHeight;
            captionLabel = string.IsNullOrWhiteSpace(label) ? "贴图" : label;
            Title = $"TinyViewer 贴图 · {captionLabel}";
            this.onClosedCallback = onClosedCallback;
            this.onCloseAllRequested = onCloseAllRequested;
            this.openPinCountProvider = openPinCountProvider;

            PinImage.Source = pinBitmap;
            CheckerboardBackdrop.Background = CreateCheckerboardBrush();

            hudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            hudTimer.Tick += (_, _) =>
            {
                hudTimer.Stop();
                HudBadge.Visibility = Visibility.Collapsed;
            };

            Topmost = true;
            Opacity = pinOpacity;

            ApplyInitialSizeAndPosition(preferredWorkAreaDip, cascadeIndex);

            Activated += (_, _) => UpdateFocusFrame(true);
            Deactivated += (_, _) => UpdateFocusFrame(false);
            MouseLeftButtonDown += OnPinMouseLeftButtonDown;
            PreviewMouseWheel += OnPinPreviewMouseWheel;
            PreviewKeyDown += OnPinPreviewKeyDown;
        }

        internal void SetScale(double newScale, bool showHud = true)
        {
            if (disposed || pinBitmap == null)
            {
                return;
            }

            DpiScale dpi = GetEffectiveDpi();
            double naturalW = Math.Max(1.0, SourcePixelWidth / dpi.DpiScaleX);
            double naturalH = Math.Max(1.0, SourcePixelHeight / dpi.DpiScaleY);

            double clampedScale = Math.Max(MinScale, Math.Min(MaxScale, newScale));
            double contentW = naturalW * clampedScale;
            double contentH = naturalH * clampedScale;

            // Enforce minimum and maximum content dimensions while preserving aspect ratio.
            double maxEdge = Math.Max(contentW, contentH);
            if (maxEdge > MaxContentDip)
            {
                double k = MaxContentDip / maxEdge;
                contentW *= k;
                contentH *= k;
                clampedScale *= k;
            }
            double minEdge = Math.Min(contentW, contentH);
            if (minEdge < MinContentDip && Math.Max(naturalW, naturalH) >= MinContentDip)
            {
                double k = MinContentDip / Math.Max(1.0, minEdge);
                if (Math.Max(contentW * k, contentH * k) <= MaxContentDip)
                {
                    contentW *= k;
                    contentH *= k;
                    clampedScale *= k;
                }
            }

            double oldW = ActualWidth > 0 ? ActualWidth : Width;
            double oldH = ActualHeight > 0 ? ActualHeight : Height;
            double newWinW = Math.Round(contentW) + ShadowPadding * 2 + BorderThicknessTotal;
            double newWinH = Math.Round(contentH) + ShadowPadding * 2 + BorderThicknessTotal;

            scaleFactor = clampedScale;
            RenderOptions.SetBitmapScalingMode(
                PinImage,
                scaleFactor >= 3.0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);

            if (!double.IsNaN(Left) && !double.IsNaN(Top) && oldW > 0 && oldH > 0)
            {
                Left += (oldW - newWinW) * 0.5;
                Top += (oldH - newWinH) * 0.5;
            }

            Width = newWinW;
            Height = newWinH;
            EnsureReachableOnScreen();

            if (showHud)
            {
                ShowHud($"缩放 {Math.Round(scaleFactor * 100):0}%");
            }
        }

        internal void ResetToActualSize(bool showHud = true)
        {
            SetScale(1.0, showHud);
            if (showHud)
            {
                ShowHud("100% 原始尺寸");
            }
        }

        internal void SetPinOpacity(double opacity, bool showHud = true)
        {
            if (disposed)
            {
                return;
            }
            double clamped = Math.Max(MinPinOpacity, Math.Min(MaxPinOpacity, Math.Round(opacity, 2)));
            pinOpacity = clamped;
            Opacity = clamped;
            if (showHud)
            {
                ShowHud($"透明度 {Math.Round(clamped * 100):0}%");
            }
        }

        internal void AdjustOpacityByWheel(int wheelDelta)
        {
            if (wheelDelta == 0) return;
            double step = wheelDelta > 0 ? 0.05 : -0.05;
            SetPinOpacity(pinOpacity + step, showHud: true);
        }

        internal void AdjustScaleByWheel(int wheelDelta)
        {
            if (wheelDelta == 0) return;
            double factor = wheelDelta > 0 ? 1.1 : (1.0 / 1.1);
            SetScale(scaleFactor * factor, showHud: true);
        }

        internal bool HandleEscapeKey()
        {
            if (disposed) return false;
            if (PinContextMenu.IsOpen)
            {
                PinContextMenu.IsOpen = false;
                return true;
            }
            Close();
            return true;
        }

        internal void SetPinnedTopmost(bool topmost)
        {
            Topmost = topmost;
            ShowHud(topmost ? "已开启置顶" : "已取消置顶");
        }

        internal void ShowHudForPreview(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            HudText.Text = text;
            HudBadge.Visibility = Visibility.Visible;
        }

        private void ApplyInitialSizeAndPosition(Rect workAreaDip, int cascadeIndex)
        {
            if (workAreaDip.IsEmpty || workAreaDip.Width <= 0 || workAreaDip.Height <= 0)
            {
                workAreaDip = SystemParameters.WorkArea;
            }

            DpiScale dpi = GetEffectiveDpi();
            double naturalW = Math.Max(1.0, SourcePixelWidth / dpi.DpiScaleX);
            double naturalH = Math.Max(1.0, SourcePixelHeight / dpi.DpiScaleY);

            double maxInitW = Math.Max(200.0, workAreaDip.Width * 0.72 - (ShadowPadding * 2 + BorderThicknessTotal));
            double maxInitH = Math.Max(160.0, workAreaDip.Height * 0.72 - (ShadowPadding * 2 + BorderThicknessTotal));

            double initScale = 1.0;
            if (naturalW > maxInitW || naturalH > maxInitH)
            {
                initScale = Math.Min(maxInitW / naturalW, maxInitH / naturalH);
            }
            scaleFactor = Math.Max(MinScale, Math.Min(MaxScale, initScale));

            double contentW = Math.Max(MinContentDip, Math.Round(naturalW * scaleFactor));
            double contentH = Math.Max(MinContentDip, Math.Round(naturalH * scaleFactor));
            if (naturalW < MinContentDip && naturalH < MinContentDip)
            {
                contentW = naturalW;
                contentH = naturalH;
            }

            Width = contentW + ShadowPadding * 2 + BorderThicknessTotal;
            Height = contentH + ShadowPadding * 2 + BorderThicknessTotal;

            int step = Math.Max(0, cascadeIndex % 8);
            double offset = step * 28.0;
            double left = workAreaDip.Left + Math.Max(16.0, (workAreaDip.Width - Width) * 0.5) + offset;
            double top = workAreaDip.Top + Math.Max(16.0, (workAreaDip.Height - Height) * 0.5) + offset;

            Left = Math.Max(workAreaDip.Left, Math.Min(left, Math.Max(workAreaDip.Left, workAreaDip.Right - Width)));
            Top = Math.Max(workAreaDip.Top, Math.Min(top, Math.Max(workAreaDip.Top, workAreaDip.Bottom - Height)));
        }

        private void EnsureReachableOnScreen()
        {
            Rect workArea = WindowSettings.GetMonitorWorkAreaDip(this);
            if (workArea.IsEmpty || workArea.Width <= 0 || workArea.Height <= 0)
            {
                workArea = SystemParameters.WorkArea;
            }

            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : Height;
            if (double.IsNaN(Left) || double.IsNaN(Top))
            {
                return;
            }

            // Guarantee at least 64 DIP of the pin stays inside the active monitor work area so right-click and Esc remain reachable.
            double minVisible = Math.Min(64.0, Math.Min(w, h));
            double minLeft = workArea.Left - w + minVisible;
            double maxLeft = workArea.Right - minVisible;
            double minTop = workArea.Top - h + minVisible;
            double maxTop = workArea.Bottom - minVisible;

            if (Left < minLeft) Left = minLeft;
            if (Left > maxLeft) Left = maxLeft;
            if (Top < minTop) Top = minTop;
            if (Top > maxTop) Top = maxTop;
        }

        private DpiScale GetEffectiveDpi()
        {
            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                if (dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
                {
                    return dpi;
                }
            }
            catch (Exception)
            {
            }
            return new DpiScale(1.0, 1.0);
        }

        private void UpdateFocusFrame(bool active)
        {
            FrameBorder.BorderBrush = active
                ? new SolidColorBrush(Color.FromArgb(0xCC, 0x75, 0xCA, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF));
        }

        private void ShowHud(string text)
        {
            HudText.Text = text;
            HudBadge.Visibility = Visibility.Visible;
            hudTimer.Stop();
            hudTimer.Start();
        }

        private void OnPinMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                ResetToActualSize(showHud: true);
                return;
            }

            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                    EnsureReachableOnScreen();
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        private void OnPinPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                AdjustOpacityByWheel(e.Delta);
            }
            else
            {
                AdjustScaleByWheel(e.Delta);
            }
        }

        private void OnPinPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (HandleEscapeKey())
                {
                    e.Handled = true;
                }
            }
        }

        private void ContextMenuOpened(object sender, RoutedEventArgs e)
        {
            InfoHeaderMenu.Header = $"{SourcePixelWidth}×{SourcePixelHeight} · {Math.Round(scaleFactor * 100):0}% · 透明度 {Math.Round(pinOpacity * 100):0}%";
            TopmostMenu.Header = Topmost ? "✓ 始终置顶" : "始终置顶";
            CheckerboardMenu.Header = showCheckerboard ? "✓ 透明区域棋盘格" : "透明区域棋盘格";

            int total = openPinCountProvider?.Invoke() ?? 1;
            CloseAllPinsMenu.Header = $"关闭全部贴图 ({total})";
            CloseAllPinsMenu.Visibility = total > 1 ? Visibility.Visible : Visibility.Collapsed;

            updatingSlider = true;
            try
            {
                int pct = (int)Math.Round(pinOpacity * 100);
                OpacitySlider.Value = Math.Max(20, Math.Min(100, pct));
                OpacitySliderValueText.Text = $"{pct}%";
            }
            finally
            {
                updatingSlider = false;
            }
        }

        private void ActualSizeClicked(object sender, RoutedEventArgs e) => ResetToActualSize(showHud: true);

        private void OpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (updatingSlider) return;
            int pct = (int)Math.Round(e.NewValue);
            if (OpacitySliderValueText != null)
            {
                OpacitySliderValueText.Text = $"{pct}%";
            }
            SetPinOpacity(pct / 100.0, showHud: false);
        }

        private void OpacityPresetClicked(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem item && int.TryParse(item.Tag as string, out int pct))
            {
                SetPinOpacity(pct / 100.0, showHud: true);
            }
        }

        private void ToggleTopmostClicked(object sender, RoutedEventArgs e) => SetPinnedTopmost(!Topmost);

        private void ToggleCheckerboardClicked(object sender, RoutedEventArgs e)
        {
            showCheckerboard = !showCheckerboard;
            CheckerboardBackdrop.Visibility = showCheckerboard ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void CopyPinImageClicked(object sender, RoutedEventArgs e)
        {
            BitmapSource bmp = pinBitmap;
            if (bmp == null || disposed) return;
            try
            {
                var formats = await Task.Run(() => OutputClipboard.Pixels(bmp));
                await OutputClipboard.WriteAsync(new WindowInteropHelper(this).Handle, formats);
                ShowHud("已复制贴图");
            }
            catch (Exception)
            {
                ShowHud("剪贴板正忙");
            }
        }

        private void ClosePinClicked(object sender, RoutedEventArgs e) => Close();

        private void CloseAllPinsClicked(object sender, RoutedEventArgs e) => onCloseAllRequested?.Invoke();

        protected override void OnClosed(EventArgs e)
        {
            disposed = true;
            hudTimer.Stop();
            PinImage.Source = null;
            pinBitmap = null;
            onClosedCallback?.Invoke(this);
            base.OnClosed(e);
        }

        private static DrawingBrush CreateCheckerboardBrush()
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(
                new SolidColorBrush(Color.FromRgb(0x2B, 0x30, 0x38)), null,
                new RectangleGeometry(new Rect(0, 0, 16, 16))));
            var dark = new SolidColorBrush(Color.FromRgb(0x20, 0x24, 0x2B));
            group.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
            group.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(8, 8, 8, 8))));
            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 16, 16),
                ViewportUnits = BrushMappingMode.Absolute
            };
            brush.Freeze();
            return brush;
        }
    }
}
