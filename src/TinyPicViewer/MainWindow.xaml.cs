using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TinyPicViewer
{
    public partial class MainWindow : Window
    {
        private const int UseImmersiveDarkMode = 20;
        private const int UseImmersiveDarkModeLegacy = 19;
        private const int CaptionColor = 35;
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
        private CancellationTokenSource animationRequest;
        private DispatcherTimer animationTimer;
        private Stopwatch animationClock;
        private int animationFrame;
        private int animationPlaysCompleted;
        private bool animationPaused;
        private bool animationAdvancing;
        private long frameDue;
        private bool closing;
        private CancellationTokenSource prefetchRequest;
        private StaticImage currentImage;
        private string currentPath;
        private UpgradeState upgradeState;

        private enum UpgradeState
        {
            Ready,
            Pending,
            Failed
        }

        public MainWindow()
        {
            InitializeComponent();
            WindowStartupLocation = WindowStartupLocation.Manual;
            ApplyShortcutHints();
            Canvas.ViewChanged += OnViewChanged;
            StateChanged += OnStateChanged;
            SizeChanged += (_, _) =>
            {
                DetailsPanel.MaxWidth = Math.Floor(ActualWidth * 0.52);
                bool wide = ActualWidth >= 740;
                OpenButton.Content = wide ? "打开图片" : null;
                InfoButton.Content = wide ? "详细信息" : null;
                SettingsButton.Content = wide ? "设置" : null;
                DeleteButton.Content = wide ? "删除" : null;
                FitButton.Content = ActualWidth >= 510 ? "适应窗口" : null;
            };
            Viewport.SizeChanged += (_, _) =>
                EmptyOpen.Content = Viewport.ActualWidth < 280 ? "打开图片" : "拖入图片，或点击这里打开";
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            IntPtr handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(ReceiveMessage);
            int enabled = 1;
            if (DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int)) < 0)
            {
                DwmSetWindowAttribute(handle, UseImmersiveDarkModeLegacy, ref enabled, sizeof(int));
            }
            int caption = 0x26201D;
            DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
            WindowSettings.Restore(this, handle);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Program.Register(new WindowInteropHelper(this).Handle);
            if (Program.InitialPath != null)
            {
                OpenImage(Program.InitialPath);
            }
        }

        private void OnStateChanged(object sender, EventArgs e)
        {
            if (currentImage?.Animation == null)
            {
                return;
            }
            if (WindowState == WindowState.Minimized)
            {
                PauseAnimation();
            }
            else
            {
                ResumeAnimation();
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
                ImageFiles.Supported(path) && File.Exists(ImageFiles.Access(path)));

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = (e.Data.GetData(DataFormats.FileDrop) as string[])?.Any(ImageFiles.Supported) == true
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            string path = GetDropPath(e.Data);
            if (path != null)
            {
                OpenImage(path);
            }
            e.Handled = true;
        }

        private void ToggleDetails(object sender, RoutedEventArgs e)
        {
            bool show = DetailsPanel.Visibility != Visibility.Visible;
            DetailsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            InfoButton.Tag = show ? "Selected" : null;
            InfoMenu.Header = show ? "关闭详细信息面板" : "打开详细信息面板";
            ResetDetails();
            if (show && displayFinished) detailsTask = ReadDetails();
        }

        private void ResetDetails()
        {
            Cancel(ref detailsRequest);
            if (DetailsPanel.Visibility != Visibility.Visible) return;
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
            if (currentImage == null || DetailsPanel.Visibility != Visibility.Visible || closing) return;
            string path = currentPath;
            detailsRequest = new CancellationTokenSource();
            var token = detailsRequest.Token;
            try
            {
                var details = await detailsLane.Run(() => ImageDetails.Read(path, token), token);
                if (!token.IsCancellationRequested && currentPath == path && DetailsPanel.Visibility == Visibility.Visible)
                    ShowDetails(details);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                Trace.TraceInformation("Metadata unavailable: {0}.", error.GetType().Name);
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

        private void SettingsClicked(object sender, RoutedEventArgs e)
        {
            if (dialogOpen) return;
            dialogOpen = true;
            try
            {
                var dialog = new SettingsDialog(this, AppSettings.Current.CloneShortcuts(), AppSettings.CanWrite());
                if (dialog.ShowDialog() == true && dialog.ResultShortcuts != null)
                {
                    AppSettings.Current.ApplyShortcuts(dialog.ResultShortcuts);
                    ApplyShortcutHints();
                    if (!AppSettings.Save())
                    {
                        ShowNotice("设置无法保存，快捷键改动仅本次运行生效");
                        _ = DismissNoticeAfter("设置无法保存，快捷键改动仅本次运行生效", 3500);
                    }
                }
            }
            finally
            {
                EndDialog();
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

            OpenMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Open).Format();
            PreviousButtonMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Previous).Format();
            NextButtonMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Next).Format();
            ZoomMenu.InputGestureText = settings.GetShortcut(ShortcutAction.ToggleZoom).Format();
            InfoMenu.InputGestureText = settings.GetShortcut(ShortcutAction.ToggleDetails).Format();
            SettingsMenu.InputGestureText = settings.GetShortcut(ShortcutAction.OpenSettings).Format();
            DeleteMenu.InputGestureText = settings.GetShortcut(ShortcutAction.Delete).Format();
        }

        private async Task DismissNoticeAfter(string message, int delayMs)
        {
            await Task.Delay(delayMs);
            if (!closing && Notice.Text == message)
            {
                HideNotice();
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
            if (key == Key.Escape || key == Key.Tab || key is Key.Enter or Key.Return ||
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
            Display(paths[index], direction);
        }

        private void UpdateCount()
        {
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

        private void Display(string path, int direction = 0) => displayTask = DisplayAsync(path, direction);

        private async Task DisplayAsync(string path, int direction)
        {
            StopAnimation();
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
                    throw new NotSupportedException();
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
                ApplyLoadedImage(result);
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
        }

        private void ApplyLoadedImage(ImagePreview result, bool reset = true)
        {
            currentImage = result.Image;
            string size = result.Bytes >= 1048576 ? $"{result.Bytes / 1048576d:F2} MB" : $"{result.Bytes / 1024d:F2} KB";
            DetailStatus.Text = $"{currentImage.Width} × {currentImage.Height} 像素    {size}    " +
                $"{currentImage.Format}    修改于 {result.Modified:yyyy-MM-dd HH:mm:ss}";
            HideNotice();
            ZoomControls.IsEnabled = ZoomMenu.IsEnabled = true;
            Canvas.SetImage(currentImage, reset);
            if (currentImage.Animation != null)
            {
                StartAnimation(currentImage.Animation);
            }
        }

        private void HandleLoadError(string path, Exception exception)
        {
            StopAnimation();
            StaticImage previous = currentImage;
            currentImage = null;
            ZoomControls.IsEnabled = ZoomMenu.IsEnabled = false;
            Canvas.SetImage(null, true);
            previous?.Dispose();
            Trace.TraceWarning("Image load failed ({0}): {1}.", path, exception.GetType().Name);
            DetailStatus.Text = "无";
            bool isWebp = path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
            ShowNotice(exception switch
            {
                FileNotFoundException or DirectoryNotFoundException => "无法打开：文件已不存在",
                UnauthorizedAccessException => "无法打开：没有读取权限",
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

        private void StartAnimation(AnimatedImage animation)
        {
            StopAnimation();
            animationRequest = new CancellationTokenSource();
            animation.StartFilling();
            animationFrame = 0;
            animationPlaysCompleted = 0;
            animationPaused = WindowState == WindowState.Minimized;
            animationClock = new Stopwatch();
            frameDue = animation.GetDelayMs(0);
            animationTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(animation.GetDelayMs(0))
            };
            animationTimer.Tick += OnAnimationTick;
            if (!animationPaused)
            {
                animationClock.Start();
                animationTimer.Start();
            }
        }

        private void PauseAnimation()
        {
            if (animationTimer != null && !animationPaused)
            {
                animationPaused = true;
                animationClock.Stop();
                animationTimer.Stop();
            }
        }

        private void ResumeAnimation()
        {
            if (animationTimer != null && animationPaused)
            {
                animationPaused = false;
                animationClock.Start();
                if (!animationAdvancing)
                {
                    ScheduleFrame();
                }
            }
        }

        private void ScheduleFrame()
        {
            animationTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, frameDue - animationClock.ElapsedMilliseconds));
            animationTimer.Start();
        }

        private void StopAnimation()
        {
            if (animationTimer != null)
            {
                animationTimer.Stop();
                animationTimer.Tick -= OnAnimationTick;
                animationTimer = null;
            }
            Cancel(ref animationRequest);
            animationClock = null;
            animationPaused = false;
            animationAdvancing = false;
            animationFrame = 0;
            animationPlaysCompleted = 0;
        }

        private async void OnAnimationTick(object sender, EventArgs e)
        {
            AnimatedImage animation = currentImage?.Animation;
            if (sender != animationTimer || animation == null || animationRequest == null || animationAdvancing || animationPaused)
            {
                return;
            }
            animationTimer.Stop();
            animationAdvancing = true;
            CancellationToken token = animationRequest.Token;

            try
            {
                int nextFrame = animationFrame + 1;
                if (nextFrame >= animation.FrameCount)
                {
                    animationPlaysCompleted++;
                    if (animation.LoopCount > 0 && animationPlaysCompleted >= animation.LoopCount)
                    {
                        StopAnimation();
                        animation.Dispose();
                        return;
                    }
                    nextFrame = 0;
                }

                BitmapSource bitmap = await animation.GetFrameAsync(nextFrame, token);
                if (token.IsCancellationRequested || currentImage?.Animation != animation || bitmap == null)
                {
                    return;
                }

                animationFrame = nextFrame;
                Canvas.UpdateFrame(bitmap);

                // Accumulate deadlines, limiting catch-up after a prolonged decoder/UI stall.
                frameDue = Math.Max(frameDue, animationClock.ElapsedMilliseconds - 50) + animation.GetDelayMs(nextFrame);
                if (!animationPaused)
                {
                    ScheduleFrame();
                }
            }
            catch (OperationCanceledException)
            {
                // Switched images or closed.
            }
            catch (Exception exception)
            {
                if (!token.IsCancellationRequested)
                {
                    Trace.TraceWarning("Animation playback failed: {0}.", exception.GetType().Name);
                    StopAnimation();
                    animation.Dispose();
                    ShowNotice("无法继续播放：动图损坏或可用内存不足");
                }
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    animationAdvancing = false;
                }
            }
        }

        private async Task ShowLoading(CancellationToken cancellation)
        {
            await Task.Delay(150);
            if (!cancellation.IsCancellationRequested && !displayFinished && NoticeHost.Visibility == Visibility.Collapsed)
            {
                ShowNotice("加载中");
            }
        }

        private void ShowNotice(string message)
        {
            Notice.Text = message;
            NoticeHost.Visibility = Visibility.Visible;
        }

        private void HideNotice()
        {
            NoticeHost.Visibility = Visibility.Collapsed;
        }

        private async void OnViewChanged()
        {
            ZoomStatus.Text = currentImage == null ? "" : $"{Canvas.Zoom:P0}";
            FitButton.Tag = currentImage != null && Canvas.IsFit ? "Selected" : null;
            ActualButton.Tag = !Canvas.IsFit && Canvas.Zoom == 1 ? "Selected" : null;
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
                if (previous != currentImage)
                {
                    previous?.Dispose();
                }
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
            base.OnClosed(e);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr window, int attribute, ref int value, int valueSize);
    }
}
