using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using System.Windows.Interop;
using Microsoft.Win32;

namespace TinyViewer
{
    public partial class MainWindow : Window
    {
        private const string UpgradeWarning = "无法读取原始尺寸，当前显示预览图";
        private List<string> paths = [];
        private readonly Dictionary<string, ImagePreview> previews = new(StringComparer.OrdinalIgnoreCase);
        private Size previewSize;
        private int index;
        private int pendingSteps;
        private bool dialogOpen;
        private string deferredPath;
        private Task scanTask = Task.CompletedTask;
        private Task detailsTask = Task.CompletedTask;
        private Task displayTask = Task.CompletedTask;
        private bool displayFinished;
        private readonly DecodeLane detailsLane = new(background: true);
        private CancellationTokenSource detailsRequest;
        private CancellationTokenSource scanRequest;
        private CancellationTokenSource imageRequest;
        private bool closing;
        private CancellationTokenSource prefetchRequest;
        private StaticImage currentImage;
        private string currentPath;
        private UpgradeState upgradeState;
        private ImageCanvas.PreservedViewState? pendingPreservedView;
        private bool pendingFitWindowToImage;
        private bool isFullscreen;
        private WindowStyle preFullscreenWindowStyle = WindowStyle.SingleBorderWindow;
        private ResizeMode preFullscreenResizeMode = ResizeMode.CanResize;
        private WindowState preFullscreenWindowState = WindowState.Normal;
        private Rect preFullscreenRect;
        private WindowSettings.WindowPlacement? preFullscreenPlacement;
        private bool hasPendingLastUsedOpenMode;

        internal bool IsFullscreen => isFullscreen;
        internal bool IsDetailsPanelOpen => detailsOpen;

        private enum UpgradeState
        {
            Ready,
            Pending,
            Capped,
            Failed
        }

        public MainWindow()
        {
            InitializeComponent();
            WindowStartupLocation = WindowStartupLocation.Manual;
            pendingFitWindowToImage = AppSettings.Current.WindowStartupMode == WindowStartupMode.FitToImage;
            ApplyDisplayPreferences(AppSettings.Current);
            ApplyShortcutHints();
            InitializePluginHost();
            RegisterOutputActions();
            RegisterPrivacyActions();
            RegisterQrScannerActions();
            RegisterPinActions();
            RegisterStitchActions();
            RegisterOrganize();
            SetFullscreenEscapeHandler(TryExitFullscreen);
            Canvas.CanHandleCanvasGestures = () => !closing && !dialogOpen && !PictureMenu.IsOpen && !AnimationBar.SpeedMenu.IsOpen;
            Canvas.ViewChanged += OnViewChanged;
            Canvas.UserZoomChanged += ShowZoomHud;
            Canvas.MouseNavigateRequested += dir => Navigate(dir);
            Canvas.ToggleFullscreenRequested += ToggleFullscreen;
            Canvas.CloseWindowRequested += () => Close();
            Canvas.ToggleDetailsRequested += () => ToggleDetails(this, new RoutedEventArgs());
            Canvas.ViewModeActivated += RecordLastUsedOpenMode;
            InitializeAnimation();
            AnimationBar.PreviewMouseWheel += (_, e) => e.Handled = true;
            AnimationBar.PreviewMouseDown += (_, _) => Canvas.ResetWheelAccumulator();
            zoomHudTimer.Tick += (_, _) => HideZoomHud();
            FitButton.SizeChanged += (_, _) => UpdateZoomPill(false);
            ActualButton.SizeChanged += (_, _) => UpdateZoomPill(false);
            Viewport.PreviewMouseMove += (_, _) => WakeArrows();
            Viewport.MouseLeave += (_, _) => HideArrows();
            Canvas.GotMouseCapture += (_, _) => HideArrows();
            Canvas.LostMouseCapture += (_, _) => WakeArrows();
            arrowTimer.Tick += (_, _) =>
            {
                arrowTimer.Stop();
                if (!PrevArrow.IsMouseOver && !NextArrow.IsMouseOver) HideArrows();
            };
            RootGrid.SizeChanged += (_, _) =>
            {
                double width = RootGrid.ActualWidth;
                if (width <= 0) return;
                DetailsPanel.MaxWidth = Math.Floor(width * 0.52);
                DetailsContent.Width = Math.Max(0, DetailsWidth - 1);
                if (detailsOpen) Motion.AnimateDouble(DetailsPanel, WidthProperty, DetailsWidth, 0);
            };
            ToolbarGrid.SizeChanged += (_, _) => UpdateToolbarAdaptiveLayout();
            AnimationBar.IsVisibleChanged += (_, _) => UpdateNoticeMargin();
            AnimationBar.IsHitTestVisibleChanged += (_, _) => UpdateNoticeMargin();
            Viewport.SizeChanged += (_, _) =>
                EmptyOpen.Content = Viewport.ActualWidth < 280 ? "打开图片" : "拖入图片，或点击打开";

            // Restore remembered details panel visual state WITHOUT loading any plugin DLL before first core image presents.
            if (AppSettings.Current.RememberDetailsPanelState && AppSettings.Current.LastDetailsPanelOpen)
            {
                SetDetailsPanelOpen(true, animate: false, allowPluginMount: false, persistState: false);
            }
        }

        private void UpdateToolbarAdaptiveLayout()
        {
            double width = ToolbarGrid.ActualWidth > 0 ? ToolbarGrid.ActualWidth : RootGrid.ActualWidth;
            if (width <= 0) return;
            bool narrow = width < 460;
            BrowseGroup.Margin = new Thickness(narrow ? 4 : 10, 0, 0, 0);
            ActionGroup.Margin = new Thickness(0, 0, narrow ? 4 : 10, 0);
            BrowseSeparator.Visibility = DeleteSeparator.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            bool wide = width >= 800;
            OpenButton.Content = wide ? "打开图片" : null;
            InfoButton.Content = wide ? "详细信息" : null;
            SettingsButton.Content = wide ? "设置" : null;
            DeleteButton.Content = wide ? "删除" : null;
            FitButton.Content = width >= 580 ? "适应窗口" : null;
            UpdatePluginToolbarLayout();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            IntPtr handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(ReceiveMessage);
            WindowChromeHelper.ApplyTitleBar(handle);
            WindowSettings.Restore(this, handle);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Program.Register(new WindowInteropHelper(this).Handle);
            if (Program.InitialPath != null)
            {
                OpenImage(Program.InitialPath);
            }
            else if (TryResolveStartupRememberedImage(out string rememberedPath))
            {
                OpenImage(rememberedPath);
            }
            else
            {
                ScheduleIdlePluginInit();
            }
        }

        internal static bool TryResolveStartupRememberedImage(out string rememberedPath)
        {
            rememberedPath = null;
            if (!AppSettings.Current.RememberLastImage)
            {
                return false;
            }
            try
            {
                BrowseHistoryData history = CompanionDataStore.LoadBrowseHistory();
                string candidate = history.LastOpenedImagePath;
                if (string.IsNullOrWhiteSpace(candidate) || ImageFiles.Missing(candidate))
                {
                    return false;
                }
                rememberedPath = candidate;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private IntPtr ReceiveMessage(IntPtr hwnd, int message, IntPtr sender, IntPtr data, ref bool handled)
        {
            if (closing || !Program.TryRead(message, data, out string path))
            {
                return IntPtr.Zero;
            }
            handled = true;
            if (dialogOpen)
            {
                if (path.Length > 0) deferredPath = path;
                return new IntPtr(1);
            }
            if (WindowState == WindowState.Minimized)
            {
                SystemCommands.RestoreWindow(this);
            }
            Activate();
            if (path.Length > 0)
            {
                OpenImage(path);
            }
            return new IntPtr(1);
        }

        private void OpenClicked(object sender, RoutedEventArgs e)
        {
            if (dialogOpen) return;
            var dialog = new OpenFileDialog
            {
                Title = "TinyViewer · 打开图片",
                Filter = ImageFiles.Filter,
                CheckFileExists = true
            };
            dialogOpen = true;
            try
            {
                if (dialog.ShowDialog(this) == true)
                {
                    deferredPath = dialog.FileName;
                }
            }
            finally
            {
                EndDialog();
            }
        }

        private void EndDialog()
        {
            dialogOpen = false;
            string path = deferredPath;
            deferredPath = null;
            if (path != null && !closing) OpenImage(path);
        }

        private static string GetDropPath(IDataObject data) =>
            (data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(path =>
                (ImageFiles.Supported(path) || TinyViewer.Plugins.PluginManager.IsKnownHeavyExtension(path)) &&
                File.Exists(ImageFiles.Access(path)));

        private void EmptyHover(object sender, MouseEventArgs e)
        {
            bool over = EmptyOpen.IsMouseOver;
            Motion.AnimateTranslate((TranslateTransform)EmptyOpen.RenderTransform, over ? -2 : 0);
            if (EmptyOpen.Template.FindName("Highlight", EmptyOpen) is UIElement highlight)
                Motion.FadeTo(highlight, over ? 1 : 0);
        }

        private int dragVersion;
        private bool dropActive;

        private void OnDragLeave(object sender, DragEventArgs e)
        {
            int version = dragVersion;
            // Child transitions raise Leave followed by Enter in the same OLE callback.
            if (!new Rect(RenderSize).Contains(e.GetPosition(this))) HideDropOverlay();
            else Dispatcher.BeginInvoke(new Action(() =>
            {
                if (version == dragVersion) HideDropOverlay();
            }));
        }

        private void HideDropOverlay()
        {
            if (!dropActive) return;
            dropActive = false;
            Motion.FadeTo(DropOverlay, 0, Motion.Micro, () =>
            {
                if (!dropActive) DropOverlay.Visibility = Visibility.Collapsed;
            });
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = (e.Data.GetData(DataFormats.FileDrop) as string[])?.Any(path =>
                ImageFiles.Supported(path) || TinyViewer.Plugins.PluginManager.IsKnownHeavyExtension(path)) == true
                ? DragDropEffects.Copy : DragDropEffects.None;
            dragVersion++;
            bool valid = e.Effects == DragDropEffects.Copy;
            DropFrame.Stroke = (Brush)FindResource(valid ? "AccentBrush" : "DangerBrush");
            DropLabel.Text = valid ? "松开以打开图片" : "不支持的文件格式";
            if (!dropActive)
            {
                dropActive = true;
                DropOverlay.Visibility = Visibility.Visible;
                Motion.FadeTo(DropOverlay, 1);
            }
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            HideDropOverlay();
            string path = GetDropPath(e.Data);
            if (path != null)
            {
                OpenImage(path);
            }
            e.Handled = true;
        }

        private Button pillTarget;

        private void UpdateZoomPill(bool animate)
        {
            Button target = currentImage == null ? null : Canvas.IsFit ? FitButton : Canvas.Zoom == 1 ? ActualButton : null;
            if (animate && target == pillTarget) return;
            pillTarget = target;
            if (target == null)
            {
                Motion.FadeTo(ZoomHighlightPill, 0);
                return;
            }
            if (target.ActualWidth <= 0) return;
            int ms = animate && ZoomHighlightPill.Opacity > 0 ? Motion.Standard : 0;
            Motion.AnimateDouble(PillOffset, TranslateTransform.XProperty, target.TranslatePoint(new Point(), ZoomTrack).X, ms);
            Motion.AnimateDouble(ZoomHighlightPill, WidthProperty, target.ActualWidth, ms);
            Motion.FadeTo(ZoomHighlightPill, 1);
        }

        private readonly DispatcherTimer zoomHudTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
        private int zoomHudVersion;

        private void ShowZoomHud()
        {
            if (closing || currentImage == null) return;
            ZoomHudText.Text = $"{Canvas.Zoom:P0}";
            zoomHudVersion++;
            zoomHudTimer.Stop();
            Motion.SlideFadeIn(ZoomHud, 4, Motion.Micro);
            zoomHudTimer.Start();
        }

        private void HideZoomHud()
        {
            zoomHudTimer.Stop();
            int version = ++zoomHudVersion;
            if (ZoomHud.Visibility == Visibility.Visible)
            {
                Motion.SlideFadeOut(ZoomHud, () =>
                {
                    if (version == zoomHudVersion) ZoomHud.Visibility = Visibility.Collapsed;
                }, 4, 160);
            }
        }

        private readonly DispatcherTimer arrowTimer = new() { Interval = TimeSpan.FromSeconds(1.8) };
        private bool arrowsVisible;

        private void WakeArrows()
        {
            if (closing || !Viewport.IsMouseOver || Canvas.ActiveFrame == null || paths.Count < 2 ||
                Canvas.IsMouseCaptured || Canvas.HasActivePointerTool)
            {
                HideArrows();
                return;
            }
            bool loop = AppSettings.Current.LoopNavigation;
            bool showPrev = loop || index > 0;
            bool showNext = loop || index < paths.Count - 1;
            if (!showPrev && !showNext)
            {
                HideArrows();
                return;
            }
            arrowTimer.Stop();
            arrowTimer.Start();
            arrowsVisible = true;
            AnimateArrow(PrevArrow, -10, showPrev);
            AnimateArrow(NextArrow, 10, showNext);
        }

        private void HideArrows()
        {
            arrowTimer.Stop();
            if (!arrowsVisible) return;
            arrowsVisible = false;
            AnimateArrow(PrevArrow, -10, false);
            AnimateArrow(NextArrow, 10, false);
        }

        private void AnimateArrow(Button arrow, double offset, bool visible)
        {
            if (visible)
            {
                arrow.Visibility = Visibility.Visible;
            }
            arrow.IsHitTestVisible = visible;
            Motion.AnimateDouble((TranslateTransform)arrow.RenderTransform, TranslateTransform.XProperty,
                visible ? 0 : offset, 160);
            Motion.FadeTo(arrow, visible ? 1 : 0, 160, () =>
            {
                if (!arrow.IsHitTestVisible) arrow.Visibility = Visibility.Collapsed;
            });
        }

        private void ArrowHover(object sender, MouseEventArgs e)
        {
            var arrow = (Button)sender;
            if (!arrow.IsMouseOver && arrowsVisible) arrowTimer.Start();
            if (arrow.Template.FindName("Glyph", arrow) is not UIElement glyph) return;
            if (glyph.RenderTransform is not TranslateTransform move)
            {
                move = new TranslateTransform();
                glyph.RenderTransform = move;
            }
            Motion.AnimateDouble(move, TranslateTransform.XProperty,
                arrow.IsMouseOver ? (arrow == PrevArrow ? -2 : 2) : 0, Motion.Micro);
        }

        private bool detailsOpen;
        private int detailsVersion;
        private double DetailsWidth
        {
            get
            {
                double max = DetailsPanel.MaxWidth;
                if (double.IsNaN(max) || double.IsInfinity(max) || max <= 0)
                {
                    double refWidth = RootGrid.ActualWidth > 0 ? RootGrid.ActualWidth : (Width > 0 ? Width : 960);
                    max = Math.Floor(refWidth * 0.52);
                }
                return Math.Min(296, max);
            }
        }

        private void ToggleDetails(object sender, RoutedEventArgs e) =>
            SetDetailsPanelOpen(!detailsOpen, animate: true, allowPluginMount: true, persistState: true);

        private void SetDetailsPanelOpen(bool show, bool animate, bool allowPluginMount, bool persistState)
        {
            detailsOpen = show;
            int version = ++detailsVersion;
            int duration = animate ? Motion.Panel : 0;
            if (show) DetailsPanel.Visibility = Visibility.Visible;
            DetailsPanel.IsHitTestVisible = show;
            DetailsContent.Width = Math.Max(0, DetailsWidth - 1);
            Motion.AnimateDouble(DetailsPanel, WidthProperty, show ? DetailsWidth : 0, duration, () =>
            {
                if (!detailsOpen && version == detailsVersion) DetailsPanel.Visibility = Visibility.Collapsed;
            });
            Motion.AnimateDouble(DetailsOffset, TranslateTransform.XProperty, show ? 0 : 14, duration);
            Motion.FadeTo(DetailsContent, show ? 1 : 0, duration);
            InfoButton.Tag = show ? "Selected" : null;
            InfoMenu.Header = show ? "关闭详细信息面板" : "打开详细信息面板";
            ResetDetails();
            if (show && displayFinished) detailsTask = ReadDetails();
            if (allowPluginMount)
            {
                OnDetailsPanelVisibilityChanged(show);
            }
            if (persistState && AppSettings.Current.RememberDetailsPanelState)
            {
                AppSettings.SavePartial(s => s.LastDetailsPanelOpen = show);
            }
        }

        private void CopyDetail(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string value } button || string.IsNullOrWhiteSpace(value) || value == "无") return;
            string message;
            try
            {
                Clipboard.SetText(value);
                message = System.Windows.Automation.AutomationProperties.GetName(button);
                message = message.StartsWith("复制", StringComparison.Ordinal) ? "已" + message : "已复制字段值";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                message = "无法复制，剪贴板正忙";
            }
            ShowTransientNotice(message);
        }

        private void ResetDetails()
        {
            Cancel(ref detailsRequest);
            ResetAnalysisDetails();
            if (!detailsOpen) return;
            PathValue.Text = string.IsNullOrEmpty(currentPath) ? "无" : ImageFiles.Display(currentPath);
            ShowDetails(new ImageDetails());
            DetailsScroll.ScrollToTop();
        }

        private void ShowDetails(ImageDetails details)
        {
            CameraRows.ItemsSource = details.Camera;
            ApplyEnhancedDetails(details);
        }

        private async Task ReadDetails()
        {
            if (currentImage == null || !detailsOpen || closing) return;
            string path = currentPath;
            StaticImage imageSnapshot = currentImage;
            detailsRequest = new CancellationTokenSource();
            var token = detailsRequest.Token;
            Task privacyTask = ReadPrivacyDetailsAsync(path);
            try
            {
                var details = await detailsLane.Run(() => ImageDetails.Read(path, imageSnapshot, token), token);
                if (!token.IsCancellationRequested && currentPath == path && detailsOpen)
                {
                    MergeExtraCameraMetadata(details);
                    ShowDetails(details);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                Trace.TraceInformation("Metadata unavailable: {0}.", error.GetType().Name);
                if (!token.IsCancellationRequested && currentPath == path && detailsOpen &&
                    currentImage?.ExtraCameraMetadata != null)
                {
                    var fallback = new ImageDetails();
                    MergeExtraCameraMetadata(fallback);
                    ShowDetails(fallback);
                }
            }
            finally
            {
                if (!token.IsCancellationRequested) Cancel(ref detailsRequest);
            }
            try { await privacyTask; }
            catch (OperationCanceledException) { }
        }

        private void FitClicked(object sender, RoutedEventArgs e) => Canvas.SelectZoom(true);
        private void ActualSizeClicked(object sender, RoutedEventArgs e) => Canvas.SelectZoom(false);

        internal void OpenImage(string path)
        {
            if (dialogOpen)
            {
                deferredPath = path;
                return;
            }
            pendingPreservedView = null;
            Canvas.ResetWheelAccumulator();
            string canonical = ImageFiles.Canonical(path);
            EnsurePluginsReadyForPath(canonical);
            Cancel(ref scanRequest);
            paths.Clear();
            pendingSteps = 0;
            index = 0;
            paths.Add(canonical);
            if (ImageFiles.Supported(canonical))
            {
                scanRequest = new CancellationTokenSource();
                Display(canonical);
                scanTask = ScanAsync(canonical, scanRequest.Token);
            }
            else
            {
                Display(canonical);
            }
        }

        internal void RescanCurrentDirectory()
        {
            if (closing || string.IsNullOrEmpty(currentPath) || !ImageFiles.Supported(currentPath))
            {
                return;
            }
            Cancel(ref scanRequest);
            ClearPreviews();
            scanRequest = new CancellationTokenSource();
            scanTask = ScanAsync(currentPath, scanRequest.Token);
        }

        private async Task ScanAsync(string path, CancellationToken token)
        {
            ImageSortField sortBy = AppSettings.Current.SortBy;
            bool sortDescending = AppSettings.Current.SortDescending;
            bool includeHidden = AppSettings.Current.IncludeHiddenFiles;
            List<string> files;
            try
            {
                files = await Task.Run(() => ImageFiles.Scan(path, token, sortBy, sortDescending, includeHidden), token);
            }
            catch (Exception exception)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }
                Trace.TraceWarning("Folder scan failed: {0}.", exception.GetType().Name);
                files = exception is DirectoryNotFoundException ? [] : [path];
            }
            if (token.IsCancellationRequested || !string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Cancel(ref scanRequest);
            int found = files.FindIndex(file => string.Equals(path, file, StringComparison.OrdinalIgnoreCase));
            if (found < 0)
            {
                string targetName = Path.GetFileName(path);
                found = files.FindIndex(file => string.Equals(targetName, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
            }
            if (found >= 0)
            {
                paths = files;
                index = found;
            }
            else if (!dialogOpen && ImageFiles.Missing(path))
            {
                paths = files;
                index = 0;
                if (files.Count == 0)
                {
                    Display(null);
                    return;
                }
                Display(files[0]);
            }
            else
            {
                // File exists (e.g. hidden/system attribute or alternate spelling); keep it browsable alongside siblings.
                files.Insert(0, path);
                paths = files;
                index = 0;
            }
            UpdateCount();
            if (pendingSteps != 0)
            {
                int steps = pendingSteps;
                pendingSteps = 0;
                Navigate(steps);
            }
            else if (displayFinished)
            {
                StartPrefetch();
            }
        }

        private void ApplyShortcutHints()
        {
            AppSettings settings = AppSettings.Current;
            string Hint(string caption, ShortcutAction action)
            {
                string key = settings.GetShortcut(action).Format();
                return string.IsNullOrEmpty(key) ? caption : $"{caption} ({key})";
            }

            OpenButton.ToolTip = Hint("打开图片", ShortcutAction.Open);
            PreviousButton.ToolTip = PrevArrow.ToolTip = Hint("上一张", ShortcutAction.Previous);
            NextButton.ToolTip = NextArrow.ToolTip = Hint("下一张", ShortcutAction.Next);
            FitButton.ToolTip = Hint("适应窗口", ShortcutAction.ToggleZoom);
            ActualButton.ToolTip = Hint("100% 原始尺寸", ShortcutAction.ToggleZoom);
            InfoButton.ToolTip = Hint("详细信息", ShortcutAction.ToggleDetails);
            SettingsButton.ToolTip = Hint("设置", ShortcutAction.OpenSettings);
            DeleteButton.ToolTip = Hint("删除当前图片", ShortcutAction.Delete);

            EmptyOpen.Tag = OpenMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Open).Format();
            PreviousButtonMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Previous).Format();
            NextButtonMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Next).Format();
            ZoomMenu.InputGestureText = settings.GetShortcut(ShortcutAction.ToggleZoom).Format();
            InfoMenu.InputGestureText = settings.GetShortcut(ShortcutAction.ToggleDetails).Format();
            SettingsMenu.InputGestureText = settings.GetShortcut(ShortcutAction.OpenSettings).Format();
            UpdateAnimationHints();
            DeleteMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Delete).Format();
        }

        private async Task DismissNoticeAfter(string message, int delayMs)
        {
            int version = noticeVersion;
            await Task.Delay(delayMs);
            if (!closing && version == noticeVersion && Notice.Text == message)
            {
                RemoveTemporaryNotice();
            }
        }

        private void ShowTransientNotice(string message)
        {
            ShowNotice(message);
            _ = DismissNoticeAfter(message, AppSettings.Current.NoticeDurationMs);
        }

        private void CycleTransparencyBackground()
        {
            TransparencyBackgroundMode next = AppSettings.Current.TransparencyMode switch
            {
                TransparencyBackgroundMode.DarkCheckerboard => TransparencyBackgroundMode.LightCheckerboard,
                TransparencyBackgroundMode.LightCheckerboard => TransparencyBackgroundMode.White,
                TransparencyBackgroundMode.White => TransparencyBackgroundMode.Black,
                TransparencyBackgroundMode.Black => TransparencyBackgroundMode.CustomSolid,
                TransparencyBackgroundMode.CustomSolid => TransparencyBackgroundMode.FollowCanvas,
                _ => TransparencyBackgroundMode.DarkCheckerboard
            };
            AppSettings.SavePartial(s => s.TransparencyMode = next);
            Canvas.TransparencyMode = next;
            string label = next switch
            {
                TransparencyBackgroundMode.DarkCheckerboard => "深色棋盘格",
                TransparencyBackgroundMode.LightCheckerboard => "浅色棋盘格",
                TransparencyBackgroundMode.White => "纯白",
                TransparencyBackgroundMode.Black => "纯黑",
                TransparencyBackgroundMode.CustomSolid => "自定义纯色",
                TransparencyBackgroundMode.FollowCanvas => "跟随画布",
                _ => "深色棋盘格"
            };
            ShowTransientNotice("透明背景：" + label);
        }

        private void RecordLastUsedOpenMode(OpenViewMode mode)
        {
            if (mode == OpenViewMode.LastUsed) return;
            if (AppSettings.Current.LastUsedOpenMode != mode)
            {
                AppSettings.Current.LastUsedOpenMode = mode;
                hasPendingLastUsedOpenMode = true;
            }
        }

        private static OpenViewMode ResolveEffectiveOpenMode(AppSettings settings)
        {
            OpenViewMode mode = settings.InitialOpenMode == OpenViewMode.LastUsed
                ? settings.LastUsedOpenMode
                : settings.InitialOpenMode;
            return mode == OpenViewMode.LastUsed ? OpenViewMode.FitWindow : mode;
        }

        private void FullscreenClicked(object sender, RoutedEventArgs e) => ToggleFullscreen();

        private void ToggleToolbarClicked(object sender, RoutedEventArgs e)
        {
            bool next = !AppSettings.Current.ShowToolbar;
            AppSettings.SavePartial(s => s.ShowToolbar = next);
            ApplyChromeVisibility();
        }

        private void ToggleStatusBarClicked(object sender, RoutedEventArgs e)
        {
            bool next = !AppSettings.Current.ShowStatusBar;
            AppSettings.SavePartial(s => s.ShowStatusBar = next);
            ApplyChromeVisibility();
        }

        private void ToggleAlwaysOnTopClicked(object sender, RoutedEventArgs e)
        {
            bool next = !AppSettings.Current.AlwaysOnTop;
            AppSettings.SavePartial(s => s.AlwaysOnTop = next);
            Topmost = next;
            UpdateDisplayMenuStates();
        }

        internal void ToggleFullscreen()
        {
            if (isFullscreen) ExitFullscreen();
            else EnterFullscreen();
        }

        internal void EnterFullscreen()
        {
            if (isFullscreen || closing) return;
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero && WindowSettings.CapturePlacement(handle, out WindowSettings.WindowPlacement captured))
            {
                preFullscreenPlacement = captured;
            }
            else
            {
                preFullscreenPlacement = null;
            }
            preFullscreenWindowStyle = WindowStyle;
            preFullscreenResizeMode = ResizeMode;
            preFullscreenWindowState = WindowState;
            preFullscreenRect = RestoreBounds.IsEmpty || RestoreBounds.Width <= 0
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            isFullscreen = true;
            ApplyChromeVisibility();
            ResizeMode = ResizeMode.NoResize;
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            UpdateDisplayMenuStates();
        }

        internal void ExitFullscreen()
        {
            if (!isFullscreen) return;
            isFullscreen = false;
            WindowStyle = preFullscreenWindowStyle;
            ResizeMode = preFullscreenResizeMode;
            if (WindowState == WindowState.Maximized && preFullscreenWindowState != WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }

            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero && preFullscreenPlacement.HasValue)
            {
                WindowSettings.RestorePlacement(handle, preFullscreenPlacement.Value);
                WindowChromeHelper.ApplyTitleBar(handle);
            }
            else
            {
                WindowState = preFullscreenWindowState;
                if (preFullscreenWindowState == WindowState.Normal && preFullscreenRect.Width > 0 && preFullscreenRect.Height > 0)
                {
                    Left = preFullscreenRect.Left;
                    Top = preFullscreenRect.Top;
                    Width = preFullscreenRect.Width;
                    Height = preFullscreenRect.Height;
                }
            }
            preFullscreenPlacement = null;
            ApplyChromeVisibility();
            UpdateDisplayMenuStates();
        }

        private bool TryExitFullscreen()
        {
            if (!isFullscreen) return false;
            ExitFullscreen();
            return true;
        }

        private void ApplyChromeVisibility()
        {
            AppSettings settings = AppSettings.Current;
            bool showToolbar = !isFullscreen && settings.ShowToolbar;
            bool showStatusBar = !isFullscreen && settings.ShowStatusBar;
            ToolbarGrid.Visibility = showToolbar ? Visibility.Visible : Visibility.Collapsed;
            StatusBarBorder.Visibility = showStatusBar ? Visibility.Visible : Visibility.Collapsed;
            if (showToolbar)
            {
                UpdateToolbarAdaptiveLayout();
            }
            UpdateDisplayMenuStates();
        }

        private void UpdateDisplayMenuStates()
        {
            AppSettings settings = AppSettings.Current;
            FullscreenMenu.Header = isFullscreen ? "退出全屏" : "进入全屏";
            ToggleToolbarMenu.Header = settings.ShowToolbar ? "✓ 工具栏" : "显示工具栏";
            ToggleStatusBarMenu.Header = settings.ShowStatusBar ? "✓ 状态栏" : "显示状态栏";
            AlwaysOnTopMenu.Header = settings.AlwaysOnTop ? "✓ 始终置顶" : "始终置顶";
        }

        internal void UpdateWindowTitle()
        {
            WindowTitleBarFormat format = AppSettings.Current.TitleBarFormat;
            if (string.IsNullOrEmpty(currentPath))
            {
                Title = format == WindowTitleBarFormat.Hidden ? "" : "TinyViewer";
                System.Windows.Automation.AutomationProperties.SetName(this, "TinyViewer");
                return;
            }

            string displayPath = ImageFiles.Display(currentPath);
            string fileName = Path.GetFileName(displayPath);
            if (string.IsNullOrEmpty(fileName)) fileName = displayPath;

            string accessibleName = $"{fileName} - TinyViewer";
            Title = format switch
            {
                WindowTitleBarFormat.FileNameOnly => fileName,
                WindowTitleBarFormat.FullPath => displayPath,
                WindowTitleBarFormat.FileNameAndDimensions => currentImage != null
                    ? $"{fileName} ({currentImage.Width} × {currentImage.Height})"
                    : fileName,
                WindowTitleBarFormat.Hidden => "",
                _ => accessibleName
            };
            System.Windows.Automation.AutomationProperties.SetName(this, accessibleName);
        }

        private void FitWindowToCurrentImageIfNeeded()
        {
            if (!pendingFitWindowToImage || currentImage == null || closing) return;
            pendingFitWindowToImage = false;
            if (isFullscreen || WindowState != WindowState.Normal) return;

            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            double dpi = Math.Max(0.5, Canvas.DpiScale);
            double desiredCanvasW = currentImage.Width / dpi + 40.0;
            double desiredCanvasH = currentImage.Height / dpi + 40.0;

            double chromeW = ActualWidth > 0 && RootGrid.ActualWidth > 0
                ? Math.Max(0, ActualWidth - RootGrid.ActualWidth)
                : 16.0;
            double chromeH = ActualHeight > 0 && RootGrid.ActualHeight > 0
                ? Math.Max(0, ActualHeight - RootGrid.ActualHeight)
                : 39.0;

            double detailsW = detailsOpen ? DetailsWidth : 0.0;
            double toolbarH = ToolbarGrid.Visibility == Visibility.Visible ? 52.0 : 0.0;
            double statusH = StatusBarBorder.Visibility == Visibility.Visible
                ? (StatusBarBorder.ActualHeight > 0 ? StatusBarBorder.ActualHeight : 36.0)
                : 0.0;

            WindowSettings.FitWindowToImage(
                this,
                handle,
                desiredCanvasW + detailsW + chromeW,
                desiredCanvasH + toolbarH + statusH + chromeH);
        }

        private void PreviousClicked(object sender, RoutedEventArgs e) => Navigate(-1);
        private void NextClicked(object sender, RoutedEventArgs e) => Navigate(1);
        private void ToggleClicked(object sender, RoutedEventArgs e) => Canvas.SelectZoom(!Canvas.IsFit);

        internal static bool PreserveTextCopy(IInputElement focus, Key key, ModifierKeys modifiers) =>
            focus is System.Windows.Controls.TextBox && modifiers == ModifierKeys.Control && key is Key.C or Key.A or Key.Insert;

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled || dialogOpen) return;

            Key key = ShortcutBinding.ResolveKey(e);
            ModifierKeys mods = Keyboard.Modifiers;

            // Layered Esc handling (§2.2): popup/menu -> active pointer tool -> fullscreen -> window default (S05).
            if (key == Key.Escape)
            {
                if (HandleEscapeKey())
                {
                    e.Handled = true;
                }
                return;
            }

            if (PictureMenu.IsOpen) return;
            if (key == Key.Tab || key is Key.Enter or Key.Return ||
                ShortcutBinding.IsSystemClose(key, mods) ||
                (mods & ModifierKeys.Windows) != 0)
            {
                return;
            }

            // Do not steal text selection/copy keys when focus is inside a read-only detail TextBox.
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            {
                bool isTextNav = key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End &&
                                 (mods == ModifierKeys.None || mods == ModifierKeys.Shift);
                bool isTextCopy = PreserveTextCopy(Keyboard.FocusedElement, key, mods);
                if (isTextNav || isTextCopy) return;
            }

            if (Keyboard.FocusedElement is System.Windows.Controls.Button && key == Key.Space && mods == ModifierKeys.None)
            {
                return;
            }

            if (MatchSlot(key, mods, e.IsRepeat)) { e.Handled = true; return; }
            if (!AppSettings.Current.TryMatchShortcut(key, mods & ShortcutBinding.AllowedModifiers, out ShortcutAction action))
            {
                return;
            }

            e.Handled = true;
            if (e.IsRepeat && action is not (ShortcutAction.Previous or ShortcutAction.Next))
            {
                return;
            }

            switch (action)
            {
                case >= ShortcutAction.CopyImage and <= ShortcutAction.CopyBase64:
                    CopyOutput(action);
                    break;
                case ShortcutAction.Open:
                    OpenClicked(this, new RoutedEventArgs());
                    break;
                case ShortcutAction.Previous:
                    Navigate(-1);
                    break;
                case ShortcutAction.Next:
                    Navigate(1);
                    break;
                case ShortcutAction.ToggleZoom:
                    if (currentImage != null) ToggleClicked(this, new RoutedEventArgs());
                    break;
                case ShortcutAction.ToggleDetails:
                    ToggleDetails(this, new RoutedEventArgs());
                    break;
                case ShortcutAction.OpenSettings:
                    SettingsClicked(this, new RoutedEventArgs());
                    break;
                case ShortcutAction.ToggleAnimationPlayback:
                    ToggleAnimationPlayback();
                    break;
                case ShortcutAction.Delete:
                    DeleteClicked(this, new RoutedEventArgs());
                    break;
                case ShortcutAction.CycleTransparencyBackground:
                    CycleTransparencyBackground();
                    break;
            }
        }

        private void Navigate(int steps)
        {
            if (dialogOpen) return;
            if (scanRequest != null)
            {
                pendingSteps += steps;
                return;
            }
            if (paths.Count == 0)
            {
                return;
            }
            if (paths.Count == 1 && !ImageFiles.Missing(paths[0]))
            {
                return;
            }

            bool loop = AppSettings.Current.LoopNavigation;
            int startIndex = index;
            int startCount = paths.Count;
            int direction = Math.Sign(steps);
            int remaining = Math.Abs(steps);

            if (!loop)
            {
                NavigateBounded(direction, remaining);
                return;
            }

            bool leavingCurrent = true;
            while (paths.Count > 0)
            {
                if (ImageFiles.Missing(paths[index]))
                {
                    if (leavingCurrent)
                    {
                        remaining--;
                        leavingCurrent = false;
                    }
                    paths.RemoveAt(index);
                    if (paths.Count == 0)
                    {
                        Display(null);
                        return;
                    }
                    if (direction < 0)
                    {
                        index--;
                    }
                    index = (index + paths.Count) % paths.Count;
                    continue;
                }
                if (remaining == 0)
                {
                    break;
                }
                index = (index + direction + paths.Count) % paths.Count;
                leavingCurrent = false;
                remaining--;
            }
            if (string.Equals(paths[index], currentPath, StringComparison.OrdinalIgnoreCase))
            {
                UpdateCount();
                return;
            }
            string wrapNotice = null;
            if (startCount >= 3 && paths.Count >= 3 && Math.Abs(steps) == 1)
            {
                if (direction > 0 && index < startIndex) wrapNotice = "已循环至第一张";
                else if (direction < 0 && index > startIndex) wrapNotice = "已循环至最后一张";
            }
            Display(paths[index], direction, wrapNotice);
        }

        private void NavigateBounded(int direction, int remaining)
        {
            if (direction == 0 || paths.Count == 0)
            {
                UpdateCount();
                return;
            }

            int candidate = index;
            while (remaining > 0)
            {
                int next = candidate + direction;
                if (next < 0 || next >= paths.Count)
                {
                    break;
                }
                if (ImageFiles.Missing(paths[next]))
                {
                    paths.RemoveAt(next);
                    if (next <= candidate)
                    {
                        candidate = Math.Max(0, candidate - 1);
                    }
                    if (next < index)
                    {
                        index = Math.Max(0, index - 1);
                    }
                    if (paths.Count == 0)
                    {
                        index = 0;
                        Display(null);
                        return;
                    }
                    continue;
                }
                candidate = next;
                remaining--;
            }

            index = Math.Max(0, Math.Min(paths.Count - 1, candidate));
            if (string.Equals(paths[index], currentPath, StringComparison.OrdinalIgnoreCase))
            {
                UpdateCount();
                return;
            }
            Display(paths[index], direction);
        }

        private void UpdateCount()
        {
            // During navigation the previous frame remains visible until its replacement
            // arrives. Keep the hovered arrow available for repeated clicks.
            if (currentPath == null || paths.Count < 2 || Canvas.ActiveFrame == null) HideArrows();
            RefreshStar();
            DeleteButton.IsEnabled = DeleteMenu.IsEnabled = currentPath != null;
            if (paths.Count == 0)
            {
                CountStatus.Text = "";
            }
            else if (scanRequest != null)
            {
                CountStatus.Text = "– / –";
            }
            else
            {
                CountStatus.Text = $"{index + 1} / {paths.Count}";
            }
            if (AppSettings.Current.LoopNavigation)
            {
                PreviousButton.IsEnabled = NextButton.IsEnabled =
                    PreviousButtonMenu.IsEnabled = NextButtonMenu.IsEnabled = paths.Count > 0;
            }
            else
            {
                bool canPrev = paths.Count > 1 && index > 0;
                bool canNext = paths.Count > 1 && index < paths.Count - 1;
                PreviousButton.IsEnabled = PreviousButtonMenu.IsEnabled = canPrev;
                NextButton.IsEnabled = NextButtonMenu.IsEnabled = canNext;
            }
        }

        private static void Cancel(ref CancellationTokenSource source)
        {
            source?.Cancel();
            source?.Dispose();
            source = null;
        }

        private void ClearPreviews(ImagePreview keep = null)
        {
            Cancel(ref prefetchRequest);
            foreach (ImagePreview preview in previews.Values)
            {
                if (preview != keep)
                {
                    preview.Image.Dispose();
                }
            }
            previews.Clear();
        }

        private void Display(string path, int direction = 0, string wrapNotice = null) =>
            displayTask = DisplayAsync(path, direction, wrapNotice);

        private async Task DisplayAsync(string path, int direction, string wrapNotice)
        {
            if (direction != 0 && AppSettings.Current.KeepViewOnNavigate)
            {
                if (currentImage != null && Canvas.TryCapturePreservedView(out ImageCanvas.PreservedViewState captured))
                {
                    pendingPreservedView = captured;
                }
            }
            else if (direction == 0)
            {
                pendingPreservedView = null;
            }

            StopAnimation();
            HideZoomHud();
            Cancel(ref imageRequest);
            // Keep just the old rendered surface visible. No upgrade or tick may target it.
            currentImage?.Dispose();
            currentImage = null;
            displayFinished = false;
            currentPath = path;
            UpdateWindowTitle();
            ResetDetails();
            upgradeState = UpgradeState.Ready;
            FileStatus.Text = path == null ? "未打开图片" : Path.GetFileName(path);
            DetailStatus.Text = ZoomStatus.Text = "";
            ZoomControls.IsEnabled = ZoomMenu.IsEnabled = false;
            HideNotice();
            EmptyOpen.Visibility = path == null ? Visibility.Visible : Visibility.Collapsed;
            UpdateCount();

            ImagePreview cached = null;
            if (direction != 0 && previewSize == Canvas.PreviewSize && path != null)
            {
                previews.TryGetValue(path, out cached);
            }
            ClearPreviews(cached);
            if (path == null)
            {
                Canvas.SetImage(null, true);
                HideArrows();
                NotifyPluginsImageChanged(reset: true);
                ScheduleIdlePluginInit();
                return;
            }

            imageRequest = new CancellationTokenSource();
            CancellationToken token = imageRequest.Token;
            _ = ShowLoading(token);
            ImagePreview result = null;
            try
            {
                if (!ImageFiles.Supported(path))
                {
                    EnsurePluginsReadyForPath(path);
                    if (!ImageFiles.Supported(path))
                    {
                        if (File.Exists(ImageFiles.Access(path)) &&
                            pluginManager.TryBuildMissingDecoderException(path, out MissingDecoderPluginException missing))
                        {
                            throw missing;
                        }
                        if (!File.Exists(ImageFiles.Access(path)))
                        {
                            throw new FileNotFoundException("Image file not found.", path);
                        }
                        throw new NotSupportedException();
                    }
                }
                while (true)
                {
                    try
                    {
                        var pending = ImagePreview.Load(path, Canvas.PreviewSize, token, cached);
                        using (ImagePreview.ReleaseIfAbandoned(pending, token))
                        {
                            result = await pending;
                        }
                        break;
                    }
                    catch (DecodeSupersededException)
                    {
                        token.ThrowIfCancellationRequested();
                    }
                }
                token.ThrowIfCancellationRequested();
                ApplyLoadedImage(result, reset: true, transitionDirection: direction, wrapNotice: wrapNotice);
            }
            catch (Exception exception)
            {
                if (token.IsCancellationRequested)
                {
                    result?.Image.Dispose();
                    return;
                }
                if (direction != 0 && exception is (FileNotFoundException or DirectoryNotFoundException) &&
                    ImageFiles.Missing(path))
                {
                    Navigate(direction);
                    return;
                }
                HandleLoadError(path, exception);
            }
            finally
            {
                if (cached != result)
                {
                    cached?.Image.Dispose();
                }
            }
            displayFinished = true;
            detailsTask = ReadDetails();
            StartPrefetch();
            ScheduleIdlePluginInit();
        }

        private void ApplyLoadedImage(ImagePreview result, bool reset = true, int transitionDirection = 0, string wrapNotice = null)
        {
            currentImage = result.Image;
            string size = result.Bytes >= 1048576 ? $"{result.Bytes / 1048576d:F2} MB" : $"{result.Bytes / 1024d:F2} KB";
            DetailStatus.Text = $"{currentImage.Width} × {currentImage.Height} 像素    {size}    " +
                $"{currentImage.Format}    修改于 {result.Modified:yyyy-MM-dd HH:mm:ss}";
            UpdateWindowTitle();
            HideNotice();
            ZoomControls.IsEnabled = ZoomMenu.IsEnabled = true;
            if (transitionDirection != 0) Canvas.RequestNavigationCrossfade(transitionDirection);

            if (reset)
            {
                ImageCanvas.PreservedViewState? preserved =
                    transitionDirection != 0 && AppSettings.Current.KeepViewOnNavigate
                        ? pendingPreservedView
                        : null;
                pendingPreservedView = null;
                OpenViewMode effectiveMode = ResolveEffectiveOpenMode(AppSettings.Current);
                if (!preserved.HasValue && AppSettings.Current.InitialOpenMode != OpenViewMode.LastUsed)
                {
                    RecordLastUsedOpenMode(effectiveMode);
                }
                FitWindowToCurrentImageIfNeeded();
                Canvas.SetImageWithView(currentImage, effectiveMode, preserved);
            }
            else
            {
                Canvas.SetImage(currentImage, false);
            }

            if (currentImage.Animation != null)
            {
                StartAnimation(currentImage.Animation);
            }
            NotifyPluginsImageChanged(reset);
            RefreshStar();
            if (reset && currentPath != null)
            {
                try { OrganizeData.Opened(currentPath); }
                catch (Exception e) { ShowTransientNotice(e.Message); }
            }
            if (!string.IsNullOrEmpty(wrapNotice))
            {
                ShowTransientNotice(wrapNotice);
            }
        }

        private void HandleLoadError(string path, Exception exception)
        {
            StopAnimation();
            StaticImage previous = currentImage;
            currentImage = null;
            ZoomControls.IsEnabled = ZoomMenu.IsEnabled = false;
            Canvas.SetImage(null, true);
            HideArrows();
            previous?.Dispose();
            NotifyPluginsImageChanged(reset: true);
            Trace.TraceWarning("Image load failed ({0}): {1}.", path, exception.GetType().Name);
            DetailStatus.Text = "无";
            bool isWebp = path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
            ShowError(exception switch
            {
                FileNotFoundException or DirectoryNotFoundException => "无法打开：文件已不存在",
                UnauthorizedAccessException => "无法打开：没有读取权限",
                MissingDecoderPluginException missing => missing.Message,
                NotSupportedException when isWebp => "无法打开：当前系统缺少 WebP 解码组件或文件已损坏",
                NotSupportedException => "无法打开：格式不受支持或文件已损坏",
                OutOfMemoryException => "无法打开：图片尺寸过大或可用内存不足",
                _ => "无法打开：文件无法读取或图片已损坏"
            });
        }

        private static long PrefetchBudget(Size size, long currentBytes)
        {
            long surface = (long)Math.Ceiling(size.Width) * (long)Math.Ceiling(size.Height) * 4;
            long available = Math.Max(0, AnimatedImage.CacheBudgetBytes - currentBytes);
            return Math.Min(available, Math.Max(12L * 1024 * 1024, surface * 2));
        }

        private async void StartPrefetch()
        {
            if (paths.Count < 2 || scanRequest != null || imageRequest == null || !displayFinished ||
                upgradeState == UpgradeState.Pending || closing)
            {
                return;
            }
            ClearPreviews();
            Size size = previewSize = Canvas.PreviewSize;
            long budget = PrefetchBudget(size, currentImage?.MemoryBytes ?? 0);
            if (budget == 0)
            {
                return;
            }
            prefetchRequest = new CancellationTokenSource();
            CancellationToken token = prefetchRequest.Token;
            var targets = new List<string>(2);
            if (AppSettings.Current.LoopNavigation)
            {
                targets.Add(paths[(index + 1) % paths.Count]);
                targets.Add(paths[(index + paths.Count - 1) % paths.Count]);
            }
            else
            {
                if (index + 1 < paths.Count) targets.Add(paths[index + 1]);
                if (index - 1 >= 0) targets.Add(paths[index - 1]);
            }
            if (targets.Count == 0) return;
            await Task.Delay(70);
            foreach (string path in targets)
            {
                // A sibling file must not cause a decoder DLL to load before the user opens it.
                if (!ImageFiles.IsCoreExtension(path)) continue;
                if (token.IsCancellationRequested || previews.ContainsKey(path))
                {
                    return;
                }
                try
                {
                    var pending = ImagePreview.Load(path, size, token, background: true, budget: budget);
                    ImagePreview preview;
                    using (ImagePreview.ReleaseIfAbandoned(pending, token))
                    {
                        preview = await pending;
                    }
                    if (token.IsCancellationRequested)
                    {
                        preview?.Image?.Dispose();
                        return;
                    }
                    if (preview != null)
                    {
                        previews[path] = preview;
                        budget -= preview.Image.MemoryBytes;
                        if (budget <= 0)
                        {
                            return;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception exception)
                {
                    Trace.TraceInformation("Prefetch skipped: {0}.", exception.GetType().Name);
                }
            }
        }

        private async Task ShowLoading(CancellationToken cancellation)
        {
            await Task.Delay(150);
            if (!cancellation.IsCancellationRequested && !displayFinished)
            {
                loadingPending = true;
                if (!noticeActive) PresentNotice("加载中…", loading: true);
            }
        }

        private void RemoveTemporaryNotice()
        {
            if (blockingMessage != null) ShowError(blockingMessage);
            else if (loadingPending && !displayFinished)
            {
                PresentNotice("加载中…", loading: true);
            }
            else HideNotice();
        }

        private int noticeVersion;
        private bool noticeActive, toast, loadingPending;
        private string blockingMessage;

        private void ShowNotice(string message) => PresentNotice(message);
        private void ShowError(string message) => PresentNotice(blockingMessage = message, error: true);

        private void PresentNotice(string message, bool loading = false, bool error = false)
        {
            noticeVersion++;
            noticeActive = true;
            toast = !loading && !error;
            Notice.Text = message;
            NoticeDot.Visibility = toast ? Visibility.Visible : Visibility.Collapsed;
            NoticeDot.Fill = (Brush)FindResource(message.Contains("失败") || message.Contains("无法") || message.Contains("异常")
                ? "DangerBrush" : message.StartsWith("已", StringComparison.Ordinal) ? "SuccessBrush" : "AccentBrush");
            ErrorHeading.Visibility = ErrorIcon.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
            Spinner.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            Spin.BeginAnimation(RotateTransform.AngleProperty, loading && Motion.IsEnabled
                ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
            NoticeHost.CornerRadius = new CornerRadius(error ? 12 : 22);
            NoticeHost.VerticalAlignment = toast ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            UpdateNoticeMargin();
            Motion.SlideFadeIn(NoticeHost, toast ? 8 : 0);
        }

        private void UpdateNoticeMargin() => NoticeHost.Margin = toast
            ? new Thickness(16, 8, 16, AnimationBar.Visibility == Visibility.Visible && AnimationBar.IsHitTestVisible ? 92 : 30)
            : new Thickness(16);

        private void HideNotice()
        {
            loadingPending = false;
            blockingMessage = null;
            noticeActive = false;
            int version = ++noticeVersion;
            Spin.BeginAnimation(RotateTransform.AngleProperty, null);
            if (toast && NoticeHost.Visibility == Visibility.Visible)
                Motion.SlideFadeOut(NoticeHost, () =>
                {
                    if (version == noticeVersion) NoticeHost.Visibility = Visibility.Collapsed;
                });
            else NoticeHost.Visibility = Visibility.Collapsed;
        }

        private async void OnViewChanged()
        {
            ZoomStatus.Text = currentImage == null ? "" : $"{Canvas.Zoom:P0}";
            FitButton.Tag = currentImage != null && Canvas.IsFit ? "ZoomSelected" : null;
            ActualButton.Tag = currentImage != null && !Canvas.IsFit && Canvas.Zoom == 1 ? "ZoomSelected" : null;
            UpdateZoomPill(true);
            ZoomMenu.Header = Canvas.IsFit ? "100% 原始尺寸" : "适应窗口";
            if (displayFinished && previewSize != Canvas.PreviewSize && !closing)
            {
                StartPrefetch();
            }
            if (closing || imageRequest == null || currentImage == null || currentImage.IsAnimated || upgradeState != UpgradeState.Ready || !NeedsUpgrade())
            {
                return;
            }

            ClearPreviews();
            upgradeState = UpgradeState.Pending;
            CancellationToken token = imageRequest.Token;
            try
            {
                await Task.Delay(90, token);
                token.ThrowIfCancellationRequested();
                if (!NeedsUpgrade())
                {
                    return;
                }
                double ratio = Canvas.Zoom >= 1 ? 1 : Math.Min(Canvas.Zoom * 1.12, (1 + Canvas.Zoom) / 2);
                var target = new Size(currentImage.Width * ratio, currentImage.Height * ratio);
                var result = await ImagePreview.Load(currentPath, target, token, background: true, allowAnimation: false);
                token.ThrowIfCancellationRequested();
                StaticImage previous = currentImage;
                currentImage = result.Image;
                Canvas.SetImage(currentImage, false);
                if (previous != null &&
                    currentImage.DecodedWidth <= previous.DecodedWidth &&
                    currentImage.DecodedHeight <= previous.DecodedHeight)
                {
                    upgradeState = UpgradeState.Capped;
                }
                if (previous != currentImage)
                {
                    previous?.Dispose();
                }
                NotifyPluginsImageChanged(reset: false);
            }
            catch (DecodeSupersededException)
            {
                // Finally rechecks whether this view still needs an upgrade.
            }
            catch (Exception exception)
            {
                if (!token.IsCancellationRequested)
                {
                    Trace.TraceWarning("Image upgrade failed: {0}.", exception.GetType().Name);
                    upgradeState = UpgradeState.Failed;
                    ShowNotice(UpgradeWarning);
                    _ = DismissUpgradeWarning(token);
                }
            }
            finally
            {
                if (!token.IsCancellationRequested && upgradeState == UpgradeState.Pending)
                {
                    upgradeState = UpgradeState.Ready;
                    if (NeedsUpgrade())
                    {
                        OnViewChanged();
                    }
                    else
                    {
                        StartPrefetch();
                    }
                }
            }
        }

        private bool NeedsUpgrade()
        {
            double ratio = Math.Min(1, Canvas.Zoom);
            return currentImage.DecodedWidth < Math.Round(currentImage.Width * ratio) ||
                currentImage.DecodedHeight < Math.Round(currentImage.Height * ratio);
        }

        private async Task DismissUpgradeWarning(CancellationToken cancellation)
        {
            await Task.Delay(3000);
            if (!cancellation.IsCancellationRequested && Notice.Text == UpgradeWarning)
            {
                HideNotice();
            }
        }

        private Func<bool> fullscreenEscapeHandler;
        private readonly List<Func<bool>> activePopupDismissers = new();

        internal void RegisterActivePopupDismisser(Func<bool> dismisser)
        {
            if (dismisser != null && !activePopupDismissers.Contains(dismisser))
            {
                activePopupDismissers.Add(dismisser);
            }
        }

        internal void UnregisterActivePopupDismisser(Func<bool> dismisser)
        {
            if (dismisser != null)
            {
                activePopupDismissers.Remove(dismisser);
            }
        }

        internal void SetFullscreenEscapeHandler(Func<bool> handler)
        {
            fullscreenEscapeHandler = handler;
        }

        internal bool HandleEscapeKey()
        {
            // Layer 1: Top-level open menu or popup.
            if (TryDismissActivePopup())
            {
                return true;
            }

            // Layer 2: Active pointer tool.
            if (HandlePluginEscape(TinyViewer.Plugins.PointerToolDeactivationReason.EscapeKey))
            {
                return true;
            }

            // Layer 3: Fullscreen mode (hook for M4.1).
            if (fullscreenEscapeHandler != null && fullscreenEscapeHandler())
            {
                return true;
            }

            // Layer 4: Window default / S05 behavior (only ExitModeOnly / None active in M4.0 baseline).
            return TryHandleWindowEscapeBehavior();
        }

        private bool TryDismissActivePopup()
        {
            if (PictureMenu.IsOpen)
            {
                PictureMenu.IsOpen = false;
                return true;
            }
            if (AnimationBar.SpeedMenu.IsOpen)
            {
                AnimationBar.SpeedMenu.IsOpen = false;
                return true;
            }
            for (int i = activePopupDismissers.Count - 1; i >= 0; i--)
            {
                if (activePopupDismissers[i]())
                {
                    return true;
                }
            }
            return false;
        }

        private bool TryHandleWindowEscapeBehavior()
        {
            switch (AppSettings.Current.EscapeBehavior)
            {
                case WindowEscapeBehavior.CloseImage:
                    if (currentPath == null && currentImage == null)
                    {
                        return false;
                    }
                    Cancel(ref scanRequest);
                    paths.Clear();
                    index = 0;
                    pendingSteps = 0;
                    pendingPreservedView = null;
                    Display(null);
                    return true;

                case WindowEscapeBehavior.CloseWindow:
                    Close();
                    return true;

                default: // ExitModeOnly / None
                    return false;
            }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (organizing) { e.Cancel = true; return; }
            if (outputJob != null)
            {
                e.Cancel = true;
                outputJob.RequestStop();
                return;
            }
            if (!ConfirmCloseWhenPinsOpen())
            {
                e.Cancel = true;
                return;
            }
            base.OnClosing(e);
            if (!e.Cancel)
            {
                closing = true;
                DeactivatePointerTool(TinyViewer.Plugins.PointerToolDeactivationReason.WindowClosing);
                arrowTimer.Stop();
                zoomHudTimer.Stop();
                Cancel(ref detailsRequest);
                DisposeAnalysis();
                DisposeQrScanner();
                if (AppSettings.Current.RememberDetailsPanelState || hasPendingLastUsedOpenMode)
                {
                    bool rememberDetails = AppSettings.Current.RememberDetailsPanelState;
                    bool currentDetailsOpen = detailsOpen;
                    OpenViewMode lastMode = AppSettings.Current.LastUsedOpenMode;
                    bool saveLastMode = hasPendingLastUsedOpenMode;
                    hasPendingLastUsedOpenMode = false;
                    AppSettings.SavePartial(s =>
                    {
                        if (rememberDetails) s.LastDetailsPanelOpen = currentDetailsOpen;
                        if (saveLastMode) s.LastUsedOpenMode = lastMode;
                    });
                }
                WindowSettings.Save(this, new WindowInteropHelper(this).Handle, isFullscreen ? preFullscreenPlacement : null);
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            CloseAllPinWindows();
            StopAnimation();
            Cancel(ref scanRequest);
            Cancel(ref imageRequest);
            ClearPreviews();
            currentImage?.Dispose();
            currentImage = null;
            Canvas.SetImage(null, true);
            DisposePlugins();
            base.OnClosed(e);
        }

        private bool? ShowModal(Window dialog)
        {
            try
            {
                Motion.FadeTo(ModalBackdrop, .35);
                return dialog.ShowDialog();
            }
            finally
            {
                Motion.FadeTo(ModalBackdrop, 0);
            }
        }
    }
}
