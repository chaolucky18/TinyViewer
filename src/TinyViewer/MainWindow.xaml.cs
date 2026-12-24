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
            ApplyDisplayPreferences(AppSettings.Current);
            WindowStartupLocation = WindowStartupLocation.Manual;
            ApplyShortcutHints();
            InitializePluginHost();
            Canvas.ViewChanged += OnViewChanged;
            Canvas.UserZoomChanged += ShowZoomHud;
            InitializeAnimation();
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
            ToolbarGrid.SizeChanged += (_, _) =>
            {
                double width = ToolbarGrid.ActualWidth;
                DetailsPanel.MaxWidth = Math.Floor(width * 0.52);
                DetailsContent.Width = Math.Max(0, DetailsWidth - 1);
                if (detailsOpen) Motion.AnimateDouble(DetailsPanel, WidthProperty, DetailsWidth, 0);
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
            };
            AnimationBar.IsVisibleChanged += (_, _) => UpdateNoticeMargin();
            AnimationBar.IsHitTestVisibleChanged += (_, _) => UpdateNoticeMargin();
            Viewport.SizeChanged += (_, _) =>
                EmptyOpen.Content = Viewport.ActualWidth < 280 ? "打开图片" : "拖入图片，或点击打开";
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
            else
            {
                ScheduleIdlePluginInit();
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
            arrowTimer.Stop();
            arrowTimer.Start();
            if (arrowsVisible) return;
            arrowsVisible = true;
            AnimateArrow(PrevArrow, -10);
            AnimateArrow(NextArrow, 10);
        }

        private void HideArrows()
        {
            arrowTimer.Stop();
            if (!arrowsVisible) return;
            arrowsVisible = false;
            AnimateArrow(PrevArrow, -10);
            AnimateArrow(NextArrow, 10);
        }

        private void AnimateArrow(Button arrow, double offset)
        {
            arrow.Visibility = Visibility.Visible;
            arrow.IsHitTestVisible = arrowsVisible;
            Motion.AnimateDouble((TranslateTransform)arrow.RenderTransform, TranslateTransform.XProperty,
                arrowsVisible ? 0 : offset, 160);
            Motion.FadeTo(arrow, arrowsVisible ? 1 : 0, 160, () =>
            {
                if (!arrowsVisible) arrow.Visibility = Visibility.Collapsed;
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
        private double DetailsWidth => Math.Min(296, DetailsPanel.MaxWidth);

        private void ToggleDetails(object sender, RoutedEventArgs e)
        {
            bool show = !detailsOpen;
            detailsOpen = show;
            int version = ++detailsVersion;
            if (show) DetailsPanel.Visibility = Visibility.Visible;
            DetailsPanel.IsHitTestVisible = show;
            Motion.AnimateDouble(DetailsPanel, WidthProperty, show ? DetailsWidth : 0, Motion.Panel, () =>
            {
                if (!detailsOpen && version == detailsVersion) DetailsPanel.Visibility = Visibility.Collapsed;
            });
            Motion.AnimateDouble(DetailsOffset, TranslateTransform.XProperty, show ? 0 : 14, Motion.Panel);
            Motion.FadeTo(DetailsContent, show ? 1 : 0, Motion.Panel);
            InfoButton.Tag = show ? "Selected" : null;
            InfoMenu.Header = show ? "关闭详细信息面板" : "打开详细信息面板";
            ResetDetails();
            if (show && displayFinished) detailsTask = ReadDetails();
            OnDetailsPanelVisibilityChanged(show);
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
            ShowNotice(message);
            _ = DismissNoticeAfter(message, 1800);
        }

        private void ResetDetails()
        {
            Cancel(ref detailsRequest);
            if (!detailsOpen) return;
            PathValue.Text = string.IsNullOrEmpty(currentPath) ? "无" : ImageFiles.Display(currentPath);
            ShowDetails(new ImageDetails());
            DetailsScroll.ScrollToTop();
        }

        private void ShowDetails(ImageDetails details)
        {
            CameraRows.ItemsSource = details.Camera;
            GpsRows.ItemsSource = details.Location;
        }

        private async Task ReadDetails()
        {
            if (currentImage == null || !detailsOpen || closing) return;
            string path = currentPath;
            detailsRequest = new CancellationTokenSource();
            var token = detailsRequest.Token;
            try
            {
                var details = await detailsLane.Run(() => ImageDetails.Read(path, token), token);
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

        private async Task ScanAsync(string path, CancellationToken token)
        {
            List<string> files;
            try
            {
                files = await Task.Run(() => ImageFiles.Scan(path, token), token);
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
            if (token.IsCancellationRequested)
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

        private void PreviousClicked(object sender, RoutedEventArgs e) => Navigate(-1);
        private void NextClicked(object sender, RoutedEventArgs e) => Navigate(1);
        private void ToggleClicked(object sender, RoutedEventArgs e) => Canvas.SelectZoom(!Canvas.IsFit);

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled || dialogOpen || PictureMenu.IsOpen) return;

            Key key = ShortcutBinding.ResolveKey(e);
            ModifierKeys mods = Keyboard.Modifiers;

            // System keys always take priority.
            if (key == Key.Escape)
            {
                if (HandlePluginEscape())
                {
                    e.Handled = true;
                }
                return;
            }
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
                bool isTextCopy = (mods == ModifierKeys.Control && key is Key.C or Key.A or Key.Insert);
                if (isTextNav || isTextCopy) return;
            }

            if (Keyboard.FocusedElement is System.Windows.Controls.Button && key == Key.Space && mods == ModifierKeys.None)
            {
                return;
            }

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
            int startIndex = index;
            int startCount = paths.Count;
            int direction = Math.Sign(steps);
            int remaining = Math.Abs(steps);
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

        private void UpdateCount()
        {
            // During navigation the previous frame remains visible until its replacement
            // arrives. Keep the hovered arrow available for repeated clicks.
            if (currentPath == null || paths.Count < 2 || Canvas.ActiveFrame == null) HideArrows();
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
            PreviousButton.IsEnabled = NextButton.IsEnabled =
                PreviousButtonMenu.IsEnabled = NextButtonMenu.IsEnabled = paths.Count > 0;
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
            StopAnimation();
            HideZoomHud();
            Cancel(ref imageRequest);
            // Keep just the old rendered surface visible. No upgrade or tick may target it.
            currentImage?.Dispose();
            currentImage = null;
            displayFinished = false;
            currentPath = path;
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
            HideNotice();
            ZoomControls.IsEnabled = ZoomMenu.IsEnabled = true;
            if (transitionDirection != 0) Canvas.RequestNavigationCrossfade(transitionDirection);
            Canvas.SetImage(currentImage, reset);
            if (currentImage.Animation != null)
            {
                StartAnimation(currentImage.Animation);
            }
            NotifyPluginsImageChanged(reset);
            if (!string.IsNullOrEmpty(wrapNotice))
            {
                ShowNotice(wrapNotice);
                _ = DismissNoticeAfter(wrapNotice, 1200);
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
            string next = paths[(index + 1) % paths.Count];
            string previous = paths[(index + paths.Count - 1) % paths.Count];
            await Task.Delay(70);
            foreach (string path in new[] { next, previous })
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

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!e.Cancel)
            {
                closing = true;
                arrowTimer.Stop();
                zoomHudTimer.Stop();
                Cancel(ref detailsRequest);
                WindowSettings.Save(this, new WindowInteropHelper(this).Handle);
            }
        }

        protected override void OnClosed(EventArgs e)
        {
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
