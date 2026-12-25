using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TinyViewer.Plugins;

namespace TinyViewer
{
    internal partial class SettingsDialog : Window
    {
        private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(117, 202, 255));
        private static readonly Brush WarningBrush = new SolidColorBrush(Color.FromRgb(255, 171, 163));
        private static readonly Brush NormalBorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        private static readonly Brush NormalKeyBgBrush = new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20));
        private static readonly Brush ConflictKeyBgBrush = new SolidColorBrush(Color.FromRgb(0x3C, 0x28, 0x2B));
        private static readonly Brush NormalTextBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFA));
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0xAA, 0xB2, 0xBF));
        private static readonly Brush SubTextBrush = new SolidColorBrush(Color.FromRgb(0xC2, 0xC9, 0xD3));
        private static readonly Brush DisabledCardBrush = new SolidColorBrush(Color.FromRgb(0x24, 0x28, 0x2F));
        private static readonly Brush CardBgBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x26));
        private static readonly Brush CardBorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        private static readonly Brush FaultCardBorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xAB, 0xA3));
        private static readonly Brush FaultBgBrush = new SolidColorBrush(Color.FromRgb(0x53, 0x36, 0x36));
        private static readonly Brush FaultTextBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD0, 0xC9));
        private static readonly Brush SourceBadgeBgBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x31, 0x3A));
        private static readonly Brush RowDividerBrush = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));

        private enum NavPage
        {
            General,
            Browse,
            Mouse,
            Canvas,
            Window,
            Files,
            Shortcuts,
            Plugins,
            About
        }

        internal bool ClearRequested { get; private set; }
        private void ClearHistoryClicked(object sender, RoutedEventArgs args)
        {
            ClearRequested = !ClearRequested;
            ClearHistory.Content = ClearRequested ? "保存后清除（点击撤销）" : "清除浏览记录";
        }

        private readonly ShortcutBinding[] draft;
        private readonly Button[] keyButtons = new Button[ShortcutCatalog.Count];
        private readonly Button[] clearButtons = new Button[ShortcutCatalog.Count];
        private readonly SettingsLocation initialLocation;
        private readonly bool? initialCanWriteOverride;
        private readonly Func<SettingsLocation, bool> canWriteChecker;
        private readonly Dictionary<string, bool> initialPluginStates = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> pluginDraft = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CheckBox> pluginCheckBoxes = new(StringComparer.OrdinalIgnoreCase);
        private readonly bool initialized;
        private NavPage currentPage = NavPage.General;
        private int totalPluginCount;
        private int changedPluginCount;
        private bool hasShortcutConflicts;
        private bool hasColorValidationError;
        private int recordingIndex = -1;
        private string transientNote;
        private int copyFeedbackVersion;

        private UIElement recordingGlow;
        internal bool ResultEnableAnimations { get; private set; }
        internal bool ResultEnableImageTransition { get; private set; }
        internal CheckerboardTheme ResultCheckerboardTheme { get; private set; }
        internal ShortcutBinding[] ResultShortcuts { get; private set; }
        internal SettingsLocation ResultLocation { get; private set; }
        internal Dictionary<string, bool> ResultPluginStates { get; private set; }
        internal bool HasPluginStateChanges { get; private set; }

        // S01 结果
        internal OpenViewMode ResultInitialOpenMode { get; private set; }
        internal bool ResultUpscaleSmallImages { get; private set; }
        internal bool ResultKeepViewOnNavigate { get; private set; }
        internal bool ResultLoopNavigation { get; private set; }
        internal ImageSortField ResultSortBy { get; private set; }
        internal bool ResultSortDescending { get; private set; }
        internal bool ResultIncludeHiddenFiles { get; private set; }
        internal bool ResultRememberLastImage { get; private set; }

        // S02 结果
        internal MouseWheelAction ResultWheelAction { get; private set; }
        internal MouseCtrlWheelAction ResultCtrlWheelAction { get; private set; }
        internal MouseDoubleClickAction ResultDoubleClickAction { get; private set; }
        internal MouseMiddleClickAction ResultMiddleClickAction { get; private set; }
        internal MouseSideButtonAction ResultXButton1Action { get; private set; }
        internal MouseSideButtonAction ResultXButton2Action { get; private set; }
        internal int ResultZoomStepPercent { get; private set; }
        internal ZoomAnchorMode ResultZoomAnchor { get; private set; }
        internal bool ResultInvertWheelDirection { get; private set; }
        internal bool ResultEnableDragInertia { get; private set; }

        // S03 结果
        internal CanvasBackgroundPreset ResultCanvasBackgroundPreset { get; private set; }
        internal string ResultCanvasBackgroundCustomColor { get; private set; }
        internal TransparencyBackgroundMode ResultTransparencyMode { get; private set; }
        internal string ResultTransparencyCustomColor { get; private set; }
        internal int ResultCheckerboardCellSizeDip { get; private set; }
        internal ZoomInterpolationMode ResultZoomInterpolation { get; private set; }
        internal int ResultMaxZoomPercent { get; private set; }
        internal bool ResultShowToolbar { get; private set; }
        internal bool ResultShowStatusBar { get; private set; }
        internal int ResultNoticeDurationMs { get; private set; }

        // S05 结果
        internal WindowStartupMode ResultWindowStartupMode { get; private set; }
        internal bool ResultSingleInstance { get; private set; }
        internal bool ResultAlwaysOnTop { get; private set; }
        internal bool ResultRememberDetailsPanelState { get; private set; }
        internal WindowEscapeBehavior ResultEscapeBehavior { get; private set; }
        internal WindowTitleBarFormat ResultTitleBarFormat { get; private set; }

        internal SettingsLocation SelectedLocation =>
            UserProfileRadio.IsChecked == true ? SettingsLocation.UserProfile : SettingsLocation.AppDirectory;

        internal SettingsDialog(Window owner, ShortcutBinding[] currentShortcuts, bool canWriteDirectory)
            : this(owner, currentShortcuts, AppSettings.ActiveLocation, NullPluginSettingsHost.Instance, AppSettings.Current.PluginStates, canWriteDirectory, null)
        {
        }

        internal SettingsDialog(
            Window owner,
            ShortcutBinding[] currentShortcuts,
            SettingsLocation currentLocation,
            IPluginSettingsHost pluginHost,
            IDictionary<string, bool> savedPluginStates = null,
            bool? canWriteOverride = null,
            Func<SettingsLocation, bool> canWriteChecker = null)
        {
            InitializeComponent();
            Loaded += (_, _) => Motion.AnimateScale((UIElement)Content);
            Owner = owner;
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 40);
            MaxWidth = Math.Max(600, SystemParameters.WorkArea.Width - 40);

            initialLocation = currentLocation;
            initialCanWriteOverride = canWriteOverride;
            this.canWriteChecker = canWriteChecker ?? AppSettings.CanWrite;

            draft = currentShortcuts != null && currentShortcuts.Length == ShortcutCatalog.Count
                ? (ShortcutBinding[])currentShortcuts.Clone()
                : ShortcutCatalog.CreateDefaults();

            InitializeAboutInfo();

            if (currentLocation == SettingsLocation.UserProfile)
            {
                UserProfileRadio.IsChecked = true;
            }
            else
            {
                AppDirectoryRadio.IsChecked = true;
            }

            AnimationsSwitch.IsChecked = AppSettings.Current.EnableAnimations;
            AnimationsSwitch.Checked += (_, _) =>
            {
                SyncToggleSwitch(AnimationsSwitch, true);
                SyncImageTransitionSwitchEnabled();
            };
            AnimationsSwitch.Unchecked += (_, _) =>
            {
                SyncToggleSwitch(AnimationsSwitch, true);
                SyncImageTransitionSwitchEnabled();
            };
            AnimationsSwitch.Loaded += (_, _) => SyncToggleSwitch(AnimationsSwitch, false);

            ImageTransitionSwitch.IsChecked = AppSettings.Current.EnableImageTransition;
            WireToggleSwitch(ImageTransitionSwitch);
            SyncImageTransitionSwitchEnabled();

            InitializeM41SettingsControls(AppSettings.Current);
            SetDisclosure(FormatsToggleButton, FormatsInfoBox, false, "支持的格式", "收起格式");
            Closed += (_, _) => StopRecordingGlow();
            initialized = true;
            RefreshCanvasColorControls();
            RefreshLocationState();
            BuildShortcutRows();
            RefreshShortcuts();
            BuildPluginRows(pluginHost ?? NullPluginSettingsHost.Instance, savedPluginStates);
            ApplyNavPage(NavPage.General);
        }

        private void WireToggleSwitch(CheckBox box)
        {
            box.Checked += (_, _) => SyncToggleSwitch(box, true);
            box.Unchecked += (_, _) => SyncToggleSwitch(box, true);
            box.Loaded += (_, _) => SyncToggleSwitch(box, false);
        }

        private void InitializeM41SettingsControls(AppSettings s)
        {
            // S01 浏览
            SelectComboByTag(InitialOpenModeCombo, s.InitialOpenMode.ToString());
            UpscaleSmallImagesSwitch.IsChecked = s.UpscaleSmallImages;
            KeepViewOnNavigateSwitch.IsChecked = s.KeepViewOnNavigate;
            LoopNavigationSwitch.IsChecked = s.LoopNavigation;
            SelectComboByTag(SortByCombo, s.SortBy.ToString());
            (s.SortDescending ? SortDescRadio : SortAscRadio).IsChecked = true;
            IncludeHiddenFilesSwitch.IsChecked = s.IncludeHiddenFiles;
            RememberLastImageSwitch.IsChecked = s.RememberLastImage;
            AfterTarget.SelectedIndex = (int)s.AfterDeleteTarget;
            AfterLast.SelectedIndex = (int)s.AfterDeleteLastImage;
            Recycle.IsChecked = s.ConfirmRecycleDelete;
            ExpandErrors.IsChecked = s.ExpandDeleteFailureDetails;
            Recent.IsChecked = s.EnableRecentHistory;
            WireToggleSwitch(Recycle);
            WireToggleSwitch(ExpandErrors);
            WireToggleSwitch(Recent);
            for (int i = 5; i <= 100; i++) Limit.Items.Add(new ComboBoxItem { Content = i.ToString() });
            Limit.SelectedIndex = s.RecentHistoryLimit - 5;
            WireToggleSwitch(UpscaleSmallImagesSwitch);
            WireToggleSwitch(KeepViewOnNavigateSwitch);
            WireToggleSwitch(LoopNavigationSwitch);
            WireToggleSwitch(IncludeHiddenFilesSwitch);
            WireToggleSwitch(RememberLastImageSwitch);

            // S02 鼠标
            SelectComboByTag(WheelActionCombo, s.WheelAction.ToString());
            SelectComboByTag(CtrlWheelActionCombo, s.CtrlWheelAction.ToString());
            SelectComboByTag(DoubleClickActionCombo, s.DoubleClickAction.ToString());
            SelectComboByTag(MiddleClickActionCombo, s.MiddleClickAction.ToString());
            SelectComboByTag(XButton1ActionCombo, s.XButton1Action.ToString());
            SelectComboByTag(XButton2ActionCombo, s.XButton2Action.ToString());
            ZoomStepSlider.Value = s.ZoomStepPercent;
            ZoomStepValueText.Text = $"{s.ZoomStepPercent}%";
            SelectComboByTag(ZoomAnchorCombo, s.ZoomAnchor.ToString());
            InvertWheelDirectionSwitch.IsChecked = s.InvertWheelDirection;
            DragInertiaSwitch.IsChecked = s.EnableDragInertia;
            WireToggleSwitch(InvertWheelDirectionSwitch);
            WireToggleSwitch(DragInertiaSwitch);

            // S03 画布
            SelectComboByTag(CanvasBgPresetCombo, s.CanvasBackgroundPreset.ToString());
            CanvasBgCustomTextBox.Text = s.CanvasBackgroundCustomColor;
            SelectComboByTag(TransparencyModeCombo, s.TransparencyMode.ToString());
            TransparencyCustomTextBox.Text = s.TransparencyCustomColor;
            CheckerboardSizeSlider.Value = s.CheckerboardCellSizeDip;
            CheckerboardSizeValueText.Text = $"{s.CheckerboardCellSizeDip} DIP";
            SelectComboByTag(ZoomInterpolationCombo, s.ZoomInterpolation.ToString());
            SelectComboByTag(MaxZoomCombo, s.MaxZoomPercent.ToString());
            ShowToolbarSwitch.IsChecked = s.ShowToolbar;
            ShowStatusBarSwitch.IsChecked = s.ShowStatusBar;
            NoticeDurationSlider.Value = s.NoticeDurationMs;
            NoticeDurationValueText.Text = $"{s.NoticeDurationMs / 1000.0:0.0} 秒";
            WireToggleSwitch(ShowToolbarSwitch);
            WireToggleSwitch(ShowStatusBarSwitch);

            // S05 窗口
            SelectComboByTag(WindowStartupModeCombo, s.WindowStartupMode.ToString());
            SingleInstanceSwitch.IsChecked = s.SingleInstance;
            AlwaysOnTopSwitch.IsChecked = s.AlwaysOnTop;
            RememberDetailsPanelSwitch.IsChecked = s.RememberDetailsPanelState;
            SelectComboByTag(EscapeBehaviorCombo, s.EscapeBehavior.ToString());
            SelectComboByTag(TitleBarFormatCombo, s.TitleBarFormat.ToString());
            WireToggleSwitch(SingleInstanceSwitch);
            WireToggleSwitch(AlwaysOnTopSwitch);
            WireToggleSwitch(RememberDetailsPanelSwitch);
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            foreach (object obj in combo.Items)
            {
                if (obj is ComboBoxItem item &&
                    string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private static TEnum ReadComboEnum<TEnum>(ComboBox combo, TEnum fallback) where TEnum : struct
        {
            if (combo.SelectedItem is ComboBoxItem item &&
                item.Tag is string raw &&
                Enum.TryParse(raw, ignoreCase: true, out TEnum parsed) &&
                Enum.IsDefined(typeof(TEnum), parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static int ReadComboInt(ComboBox combo, int fallback)
        {
            if (combo.SelectedItem is ComboBoxItem item &&
                item.Tag is string raw &&
                int.TryParse(raw, out int parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private void ZoomStepSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ZoomStepValueText != null)
            {
                ZoomStepValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
            }
        }

        private void CheckerboardSizeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (CheckerboardSizeValueText != null)
            {
                CheckerboardSizeValueText.Text = $"{(int)Math.Round(e.NewValue)} DIP";
            }
        }

        private void NoticeDurationSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (NoticeDurationValueText != null)
            {
                NoticeDurationValueText.Text = $"{e.NewValue / 1000.0:0.0} 秒";
            }
        }

        private void CanvasColorOptionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!initialized) return;
            RefreshCanvasColorControls();
        }

        private void CanvasColorTextChanged(object sender, TextChangedEventArgs e)
        {
            if (!initialized) return;
            RefreshCanvasColorControls();
        }

        private void RefreshCanvasColorControls()
        {
            CanvasBackgroundPreset bgPreset = ReadComboEnum(CanvasBgPresetCombo, CanvasBackgroundPreset.DefaultDark);
            TransparencyBackgroundMode transMode = ReadComboEnum(TransparencyModeCombo, TransparencyBackgroundMode.DarkCheckerboard);

            bool showBgCustom = bgPreset == CanvasBackgroundPreset.Custom;
            bool showTransCustom = transMode == TransparencyBackgroundMode.CustomSolid;
            bool isCheckerboard = transMode is TransparencyBackgroundMode.DarkCheckerboard or TransparencyBackgroundMode.LightCheckerboard;

            CanvasBgCustomRow.Visibility = showBgCustom ? Visibility.Visible : Visibility.Collapsed;
            TransparencyCustomRow.Visibility = showTransCustom ? Visibility.Visible : Visibility.Collapsed;
            CheckerboardSizeRow.IsEnabled = isCheckerboard;
            CheckerboardSizeRow.Opacity = isCheckerboard ? 1.0 : 0.45;

            bool bgInvalid = false;
            if (showBgCustom)
            {
                if (AppSettings.TryParseHexColor(CanvasBgCustomTextBox.Text, out string normBg))
                {
                    CanvasBgSwatch.Background = new SolidColorBrush(AppSettings.ParseHexColor(normBg, Color.FromRgb(0x27, 0x2B, 0x32)));
                    CanvasBgCustomTextBox.BorderBrush = NormalBorderBrush;
                    CanvasBgCustomErrorText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    bgInvalid = true;
                    CanvasBgSwatch.Background = ConflictKeyBgBrush;
                    CanvasBgCustomTextBox.BorderBrush = WarningBrush;
                    CanvasBgCustomErrorText.Text = "请输入有效 #RRGGBB 六位十六进制颜色（如 #272B32）";
                    CanvasBgCustomErrorText.Visibility = Visibility.Visible;
                }
            }

            bool transInvalid = false;
            if (showTransCustom)
            {
                if (AppSettings.TryParseHexColor(TransparencyCustomTextBox.Text, out string normTrans))
                {
                    TransparencySwatch.Background = new SolidColorBrush(AppSettings.ParseHexColor(normTrans, Color.FromRgb(0x27, 0x2B, 0x32)));
                    TransparencyCustomTextBox.BorderBrush = NormalBorderBrush;
                    TransparencyCustomErrorText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    transInvalid = true;
                    TransparencySwatch.Background = ConflictKeyBgBrush;
                    TransparencyCustomTextBox.BorderBrush = WarningBrush;
                    TransparencyCustomErrorText.Text = "请输入有效 #RRGGBB 六位十六进制颜色（如 #272B32）";
                    TransparencyCustomErrorText.Visibility = Visibility.Visible;
                }
            }

            hasColorValidationError = bgInvalid || transInvalid;
            CanvasErrorDot.Visibility = hasColorValidationError ? Visibility.Visible : Visibility.Collapsed;
            UpdateSaveButtonEnabled();
            UpdateFooterAndBanners();
        }

        private void UpdateSaveButtonEnabled()
        {
            if (SaveButton != null)
            {
                SaveButton.IsEnabled = !hasShortcutConflicts && recordingIndex < 0 && !hasColorValidationError;
            }
        }

        private void InitializeAssociationState()
        {
            RefreshSupportedFormatsInfo();

            if (FileAssociation.IsRegistered(out bool moved))
            {
                if (FileAssociation.HasExtensionChanges())
                {
                    AssociationStatus.Text = "已登记（可更新）";
                    AssociationStatus.Foreground = WarningBrush;
                    AssociationGuideText.Text = "检测到系统登记信息需要更新（扩展格式或类型显示已变化），请重新登记并在 Windows「默认应用」中确认。";
                }
                else
                {
                    AssociationStatus.Text = "已登记";
                    AssociationStatus.Foreground = AccentBrush;
                    AssociationGuideText.Text = "请在 Windows「默认应用」中确认要使用 TinyViewer 打开的格式。";
                }
            }
            else if (moved)
            {
                AssociationStatus.Text = "路径已变更";
                AssociationStatus.Foreground = WarningBrush;
                AssociationGuideText.Text = "检测到程序路径已变更，请重新登记并在 Windows「默认应用」中确认。";
            }
            else
            {
                AssociationStatus.Text = "尚未登记";
                AssociationStatus.Foreground = MutedBrush;
                AssociationGuideText.Text = "登记后，在 Windows「默认应用」中选择 TinyViewer。";
            }
        }

        private void RefreshSupportedFormatsInfo()
        {
            string[] core = FileAssociation.Extensions;
            string[] all = FileAssociation.GetRegistrableExtensions();
            var coreSet = new HashSet<string>(core, StringComparer.OrdinalIgnoreCase);
            string[] extras = all.Where(ext => !coreSet.Contains(ext)).ToArray();

            SupportedFormatsText.Text = "内置格式：" + FormatExtensionList(core);
            if (extras.Length > 0)
            {
                PluginFormatsText.Text = $"扩展格式（已启用插件，共 {extras.Length} 种）：{FormatExtensionList(extras)}";
                PluginFormatsText.Visibility = Visibility.Visible;
            }
            else
            {
                PluginFormatsText.Text = "";
                PluginFormatsText.Visibility = Visibility.Collapsed;
            }
        }

        private static string FormatExtensionList(IEnumerable<string> extensions) =>
            string.Join("、", extensions.Select(ext =>
            {
                string trimmed = ext.TrimStart('.');
                return string.Equals(trimmed, "webp", StringComparison.OrdinalIgnoreCase)
                    ? "WebP"
                    : trimmed.ToUpperInvariant();
            }));

        private void InitializeAboutInfo()
        {
            var icon = new IconBitmapDecoder(
                new Uri("pack://application:,,,/TinyViewer;component/TinyViewer.ico"),
                BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            TitleIcon.Source = icon.Frames[0];
            AboutIcon.Source = icon.Frames[0];
            foreach (var frame in icon.Frames)
            {
                if (frame.PixelWidth == 48) TitleIcon.Source = frame;
                if (frame.PixelWidth == 128) AboutIcon.Source = frame;
            }
            AboutConfigPathText.Text = AppSettings.GetPathForLocation(initialLocation);
            Version version = typeof(SettingsDialog).Assembly.GetName().Version;
            AboutVersionText.Text = version != null
                ? $"v{version.Major}.{version.Minor}.{version.Build}"
                : "v2.0.0";
        }

        private void ProjectClicked(object sender, RoutedEventArgs e)
        {
            const string url = "https://github.com/chaolucky18/TinyViewer";
            try
            {
                using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                ProjectError.Text = "";
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                ProjectError.Text = "无法打开浏览器，请访问 " + url;
            }
        }

        private void TitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                    // Ignore when window cannot be dragged in current input state.
                }
            }
        }

        private void NavSelectionChanged(object sender, RoutedEventArgs e)
        {
            if (!initialized) return;

            NavPage target = NavPage.General;
            if (NavBrowseRadio.IsChecked == true) target = NavPage.Browse;
            else if (NavMouseRadio.IsChecked == true) target = NavPage.Mouse;
            else if (NavCanvasRadio.IsChecked == true) target = NavPage.Canvas;
            else if (NavFilesRadio.IsChecked == true) target = NavPage.Files;
            else if (NavWindowRadio.IsChecked == true) target = NavPage.Window;
            else if (NavShortcutsRadio.IsChecked == true) target = NavPage.Shortcuts;
            else if (NavPluginsRadio.IsChecked == true) target = NavPage.Plugins;
            else if (NavAboutRadio.IsChecked == true) target = NavPage.About;

            if (sender is RadioButton radio && radio.Template?.FindName("Indicator", radio) is Border indicator)
            {
                Motion.AnimateDouble(indicator, HeightProperty, 4, 0);
                Motion.AnimateDouble(indicator, HeightProperty, 16, 140);
            }
            ApplyNavPage(target);
        }

        private void ApplyNavPage(NavPage page)
        {
            if (recordingIndex >= 0 && page != NavPage.Shortcuts)
            {
                recordingIndex = -1;
                transientNote = null;
                RefreshShortcuts();
            }

            currentPage = page;
            GeneralPage.Visibility = page == NavPage.General ? Visibility.Visible : Visibility.Collapsed;
            BrowsePage.Visibility = page == NavPage.Browse ? Visibility.Visible : Visibility.Collapsed;
            MousePage.Visibility = page == NavPage.Mouse ? Visibility.Visible : Visibility.Collapsed;
            CanvasPage.Visibility = page == NavPage.Canvas ? Visibility.Visible : Visibility.Collapsed;
            FilesPage.Visibility = page == NavPage.Files ? Visibility.Visible : Visibility.Collapsed;
            WindowPage.Visibility = page == NavPage.Window ? Visibility.Visible : Visibility.Collapsed;
            ShortcutsPage.Visibility = page == NavPage.Shortcuts ? Visibility.Visible : Visibility.Collapsed;
            PluginHeader.Visibility = PluginsPage.Visibility = page == NavPage.Plugins ? Visibility.Visible : Visibility.Collapsed;
            AboutPage.Visibility = page == NavPage.About ? Visibility.Visible : Visibility.Collapsed;

            FrameworkElement selected = page switch
            {
                NavPage.Browse => BrowsePage,
                NavPage.Mouse => MousePage,
                NavPage.Canvas => CanvasPage,
                NavPage.Files => FilesPage,
                NavPage.Window => WindowPage,
                NavPage.Shortcuts => ShortcutsPage,
                NavPage.Plugins => PluginsPage,
                NavPage.About => AboutPage,
                _ => GeneralPage
            };
            if (IsLoaded)
            {
                selected.RenderTransform = new TranslateTransform(0, 6);
                Motion.AnimateTranslate((TranslateTransform)selected.RenderTransform, 0, 140);
                Motion.FadeTo(selected, 0, 0);
                Motion.FadeTo(selected, 1, 140);
            }
            if (page == NavPage.General)
            {
                SyncToggleSwitch(AnimationsSwitch, false);
                SyncToggleSwitch(ImageTransitionSwitch, false);
                SyncImageTransitionSwitchEnabled();
            }
            else if (page == NavPage.Browse)
            {
                SyncToggleSwitch(UpscaleSmallImagesSwitch, false);
                SyncToggleSwitch(KeepViewOnNavigateSwitch, false);
                SyncToggleSwitch(LoopNavigationSwitch, false);
                SyncToggleSwitch(IncludeHiddenFilesSwitch, false);
                SyncToggleSwitch(RememberLastImageSwitch, false);
            }
            else if (page == NavPage.Mouse)
            {
                SyncToggleSwitch(InvertWheelDirectionSwitch, false);
                SyncToggleSwitch(DragInertiaSwitch, false);
            }
            else if (page == NavPage.Canvas)
            {
                SyncToggleSwitch(ShowToolbarSwitch, false);
                SyncToggleSwitch(ShowStatusBarSwitch, false);
            }
            else if (page == NavPage.Files)
            {
                SyncToggleSwitch(Recycle, false);
                SyncToggleSwitch(ExpandErrors, false);
                SyncToggleSwitch(Recent, false);
            }
            else if (page == NavPage.Window)
            {
                SyncToggleSwitch(SingleInstanceSwitch, false);
                SyncToggleSwitch(AlwaysOnTopSwitch, false);
                SyncToggleSwitch(RememberDetailsPanelSwitch, false);
            }
            else if (page == NavPage.Plugins)
            {
                foreach (CheckBox box in pluginCheckBoxes.Values)
                {
                    SyncToggleSwitch(box, animate: false);
                }
            }

            ContentScrollViewer?.ScrollToTop();
            UpdateFooterAndBanners();
        }

        private static void ShowBanner(UIElement banner, bool show)
        {
            if (show)
            {
                if (banner.Visibility != Visibility.Visible || banner is FrameworkElement { Tag: false })
                    Motion.SlideFadeIn(banner, 4, 140);
                if (banner is FrameworkElement visible) visible.Tag = true;
            }
            else if (banner.Visibility == Visibility.Visible)
            {
                // The conflict footer must release its slot synchronously when a binding is cleared.
                if (banner is Border { Name: "ReadOnlyBanner" or "CrossPageConflictBanner" } warning)
                {
                    if (warning.Tag is false) return;
                    warning.Tag = false;
                    Motion.SlideFadeOut(warning, () =>
                    {
                        if (warning.Tag is false) warning.Visibility = Visibility.Collapsed;
                    }, 4, 120);
                }
                else banner.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateFooterAndBanners()
        {
            bool showConflict = currentPage == NavPage.Shortcuts && ConflictText.Text.Length > 0;
            ShowBanner(ConflictBanner, showConflict);
            ShowBanner(FooterHintText, !showConflict);
            if (hasColorValidationError)
            {
                FooterHintText.Foreground = WarningBrush;
                FooterHintText.Text = "画布页存在无效的自定义颜色（需为 #RRGGBB），请修正后再保存。";
            }
            else
            {
                FooterHintText.Foreground = currentPage == NavPage.Plugins && changedPluginCount > 0
                    ? AccentBrush : MutedBrush;
                FooterHintText.Text = currentPage switch
                {
                    NavPage.General => "登记和取消关联立即执行，关闭设置不会撤销。",
                    NavPage.Browse => "所有浏览偏好将在点击「保存」后生效。",
                    NavPage.Mouse => "鼠标手势在点击「保存」后生效，不干扰弹窗与画布工具。",
                    NavPage.Canvas => "画布与外观更改将在点击「保存」后立即生效。",
                    NavPage.Window => "窗口设置保存后生效，其中「单实例运行」于下次启动生效。",
                    NavPage.Shortcuts => "点击键帽录入快捷键，按 Esc 取消录入。",
                    NavPage.Plugins when changedPluginCount > 0 => $"已更改 {changedPluginCount} 个插件，保存后生效。",
                    NavPage.Plugins => "勾选要启用的插件，保存后生效。",
                    NavPage.About when SelectedLocation != initialLocation => "配置位置尚未更改，保存后才会迁移。",
                    NavPage.About => "快捷键、窗口状态与插件配置保存在 settings.json 中。",
                    _ => ""
                };
            }

            bool showCrossPageConflict = hasShortcutConflicts && currentPage != NavPage.Shortcuts;
            ShowBanner(CrossPageConflictBanner, showCrossPageConflict);
        }

        private void GoToShortcutsClicked(object sender, RoutedEventArgs e)
        {
            NavShortcutsRadio.IsChecked = true;
        }

        private static void SetDisclosure(Button button, FrameworkElement panel, bool expand, string closed, string open)
        {
            if (button.Content is not StackPanel caption)
            {
                caption = new StackPanel { Orientation = Orientation.Horizontal };
                caption.Children.Add(new TextBlock());
                var arrow = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M1,1 L6,6 11,1"), Stroke = AccentBrush, StrokeThickness = 1.5,
                    StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0), RenderTransformOrigin = new Point(.5, .5),
                    RenderTransform = new RotateTransform()
                };
                caption.Children.Add(arrow);
                button.Content = caption;
            }
            ((TextBlock)caption.Children[0]).Text = expand ? open : closed;
            button.Tag = expand;
            Motion.AnimateDouble((RotateTransform)caption.Children[1].RenderTransform,
                RotateTransform.AngleProperty, expand ? 180 : 0, 160);
            if (expand)
            {
                bool opening = panel.Visibility != Visibility.Visible;
                Motion.SlideFadeIn(panel, 5, 160);
                if (Motion.IsEnabled && panel.Parent is FrameworkElement parent && parent.ActualWidth > 0)
                {
                    double from = opening ? 0 : panel.ActualHeight;
                    panel.BeginAnimation(HeightProperty, null);
                    panel.Height = double.NaN;
                    panel.Measure(new Size(parent.ActualWidth, double.PositiveInfinity));
                    double height = panel.DesiredSize.Height - panel.Margin.Top - panel.Margin.Bottom;
                    panel.ClipToBounds = true;
                    panel.BeginAnimation(HeightProperty, new DoubleAnimation(from, Math.Max(0, height),
                        TimeSpan.FromMilliseconds(160)) { EasingFunction = Motion.EaseOutCubic, FillBehavior = FillBehavior.Stop });
                }
            }
            else if (panel.Visibility == Visibility.Visible)
            {
                double from = panel.ActualHeight;
                panel.BeginAnimation(HeightProperty, null);
                if (Motion.IsEnabled)
                {
                    panel.Height = from;
                    Motion.AnimateDouble(panel, HeightProperty, 0, 140);
                }
                Motion.SlideFadeOut(panel, () =>
                {
                    if (button.Tag is not false) return;
                    panel.Visibility = Visibility.Collapsed;
                    panel.BeginAnimation(HeightProperty, null);
                    panel.Height = double.NaN;
                }, 5, 140);
            }
        }

        private void ToggleFormatsInfoClicked(object sender, RoutedEventArgs e)
        {
            SetDisclosure(FormatsToggleButton, FormatsInfoBox, FormatsToggleButton.Tag is not true, "支持的格式", "收起格式");
        }

        private void SwitchToUserProfileClicked(object sender, RoutedEventArgs e)
        {
            UserProfileRadio.IsChecked = true;
        }

        private bool IsLocationWritable(SettingsLocation location)
        {
            if (initialCanWriteOverride.HasValue && location == initialLocation)
            {
                return initialCanWriteOverride.Value;
            }
            return canWriteChecker(location);
        }

        private void RefreshLocationState()
        {
            if (!initialized) return;

            SettingsLocation selected = SelectedLocation;
            string targetPath = AppSettings.GetPathForLocation(selected);
            ConfigPathText.Text = targetPath;
            ConfigPathText.ToolTip = targetPath;

            bool writable = IsLocationWritable(selected);
            if (!writable)
            {
                bool canSwitchToUser = selected == SettingsLocation.AppDirectory;
                ReadOnlyText.Text = canSwitchToUser
                    ? "便携目录只读，设置无法保存。可切换到用户目录。"
                    : "用户目录只读，设置无法保存。改动仅本次运行生效。";
                SwitchToUserProfileButton.Visibility = canSwitchToUser ? Visibility.Visible : Visibility.Collapsed;
                ShowBanner(ReadOnlyBanner, true);
            }
            else
            {
                ShowBanner(ReadOnlyBanner, false);
                SwitchToUserProfileButton.Visibility = Visibility.Collapsed;
            }

            bool migrating = selected != initialLocation && writable;
            LocationHintText.Foreground = migrating ? AccentBrush : MutedBrush;
            LocationHintText.Text = !writable ? "改动仅本次运行生效。"
                : migrating ? "保存后将迁移配置，并尝试删除原目录中的旧配置。"
                : selected == SettingsLocation.AppDirectory
                    ? "移动整个程序文件夹时，配置也会一起保留。"
                    : "配置保存在当前 Windows 用户的 AppData 目录中。";
            UpdateFooterAndBanners();
        }

        private void LocationRadioChanged(object sender, RoutedEventArgs e)
        {
            RefreshLocationState();
        }

        private async void CopyPathClicked(object sender, RoutedEventArgs e)
        {
            string path = ConfigPathText.Text;
            if (string.IsNullOrEmpty(path)) return;

            bool copied = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetText(path);
                    copied = true;
                    break;
                }
                catch (Exception)
                {
                    if (attempt < 2) Thread.Sleep(25);
                }
            }

            int version = ++copyFeedbackVersion;
            CopyPathButton.Content = copied ? "✓ 已复制" : "复制失败";
            CopyPathButton.Tag = "CopyFeedback";
            AnimateCopyColor(copied ? Color.FromRgb(38, 90, 74) : Color.FromRgb(94, 53, 54));
            await Task.Delay(1500);
            if (copyFeedbackVersion == version)
            {
                CopyPathButton.Content = "复制路径";
                AnimateCopyColor(Color.FromRgb(52, 57, 66), () =>
                {
                    if (version != copyFeedbackVersion) return;
                    CopyPathButton.ClearValue(BackgroundProperty);
                    CopyPathButton.Tag = null;
                });
            }
        }

        private void AnimateCopyColor(Color color, Action done = null)
        {
            Color from = ((SolidColorBrush)CopyPathButton.Background).Color;
            var brush = new SolidColorBrush(color);
            CopyPathButton.Background = brush;
            if (!Motion.IsEnabled) { done?.Invoke(); return; }
            var fade = new ColorAnimation(from, color, TimeSpan.FromMilliseconds(150)) { FillBehavior = FillBehavior.Stop };
            if (done != null) fade.Completed += (_, _) => done();
            brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }

        private void BuildShortcutRows()
        {
            var keyStyle = (Style)FindResource("KeyCaptureButton");
            var clearStyle = (Style)FindResource("ClearKeyButton");

            for (int i = 0; i < ShortcutCatalog.Count; i++)
            {
                int rowIndex = i;
                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 230 });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

                var label = new TextBlock
                {
                    Text = ShortcutCatalog.Labels[i],
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 13,
                    Margin = new Thickness(2, 0, 10, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(label, 0);

                var keyBtn = new Button { Style = keyStyle, Margin = new Thickness(0, 0, 6, 0) };
                AutomationProperties.SetName(keyBtn, "录制" + ShortcutCatalog.Labels[i]);
                keyBtn.Click += (_, _) =>
                {
                    transientNote = null;
                    recordingIndex = recordingIndex == rowIndex ? -1 : rowIndex;
                    RefreshShortcuts();
                };
                Grid.SetColumn(keyBtn, 1);

                var clearBtn = new Button
                {
                    Style = clearStyle,
                    Content = "×",
                    ToolTip = "清除快捷键",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetName(clearBtn, "清除" + ShortcutCatalog.Labels[i]);
                clearBtn.Click += (_, _) =>
                {
                    transientNote = null;
                    draft[rowIndex] = ShortcutBinding.None;
                    recordingIndex = -1;
                    RefreshShortcuts();
                };
                Grid.SetColumn(clearBtn, 2);

                row.Children.Add(label);
                row.Children.Add(keyBtn);
                row.Children.Add(clearBtn);

                keyButtons[i] = keyBtn;
                clearButtons[i] = clearBtn;

                var host = new Border
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = RowDividerBrush,
                    Child = row
                };
                ShortcutRows.Children.Add(host);
            }
        }

        private void BuildPluginRows(IPluginSettingsHost pluginHost, IDictionary<string, bool> savedPluginStates)
        {
            PluginRows.Children.Clear();
            pluginCheckBoxes.Clear();
            initialPluginStates.Clear();
            pluginDraft.Clear();
            totalPluginCount = changedPluginCount = 0;

            IReadOnlyList<PluginDescriptor> plugins;
            try
            {
                plugins = pluginHost?.GetAllPlugins() ?? Array.Empty<PluginDescriptor>();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Failed to query plugin catalog: {0}.", ex.Message);
                plugins = Array.Empty<PluginDescriptor>();
            }

            if (plugins.Count == 0)
            {
                PluginEmptyBorder.Visibility = Visibility.Visible;
                PluginCountText.Text = "";
                PluginsFaultDot.Visibility = Visibility.Collapsed;
                return;
            }

            PluginEmptyBorder.Visibility = Visibility.Collapsed;

            var checkBoxStyle = (Style)FindResource("DarkCheckBox");
            var linkButtonStyle = (Style)FindResource("LinkButton");
            bool hasAnyFault = false;

            foreach (PluginDescriptor plugin in plugins)
            {
                if (plugin == null) continue;
                totalPluginCount++;

                string pluginId = string.IsNullOrWhiteSpace(plugin.Id) ? null : plugin.Id.Trim().ToLowerInvariant();
                bool isFaulted = plugin.Status == PluginStatus.Faulted;
                if (isFaulted) hasAnyFault = true;

                bool isEnabled = ResolveInitialPluginEnabled(plugin, pluginId, savedPluginStates);

                if (pluginId != null)
                {
                    initialPluginStates[pluginId] = isEnabled;
                    pluginDraft[pluginId] = isEnabled;
                }

                string displayName = !string.IsNullOrWhiteSpace(plugin.Name)
                    ? plugin.Name
                    : (pluginId ?? "未命名插件");

                var card = new Border
                {
                    Background = CardBgBrush,
                    BorderBrush = isFaulted ? FaultCardBorderBrush : CardBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var body = new StackPanel();

                // 顶部主行：CheckBox + 名称 + 类型徽章 + 异常徽章 + 右侧「详情」按钮
                var header = new DockPanel { LastChildFill = true };

                var checkBox = new CheckBox
                {
                    Style = checkBoxStyle,
                    IsChecked = isEnabled,
                    IsEnabled = pluginId != null && !isFaulted,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = isFaulted ? "插件异常，无法启用" : "启用或禁用该插件"
                };
                checkBox.Loaded += (_, _) => SyncToggleSwitch(checkBox, animate: false);
                AutomationProperties.SetName(checkBox, "启用插件 " + displayName);

                if (pluginId != null) pluginCheckBoxes[pluginId] = checkBox;

                DockPanel.SetDock(checkBox, Dock.Left);
                header.Children.Add(checkBox);

                // 详情折叠面板（按需展开）
                var detailsPanel = BuildPluginDetailsPanel(plugin, isFaulted);
                var detailsButton = new Button
                {
                    Style = linkButtonStyle,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                SetDisclosure(detailsButton, detailsPanel, false, "展开", "收起");
                AutomationProperties.SetName(detailsButton, "查看插件详情 " + displayName);
                DockPanel.SetDock(detailsButton, Dock.Right);
                header.Children.Add(detailsButton);

                var titleWrap = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                var title = new TextBlock
                {
                    Text = displayName,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = NormalTextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                titleWrap.Children.Add(title);
                titleWrap.Children.Add(CreateKindBadge(plugin.Kind));
                if (!string.IsNullOrWhiteSpace(plugin.Version))
                {
                    titleWrap.Children.Add(new TextBlock
                    {
                        Text = "v" + plugin.Version.Trim(),
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = MutedBrush,
                        FontSize = 11.5,
                        Margin = new Thickness(0, 0, 6, 0)
                    });
                }

                if (isFaulted)
                {
                    titleWrap.Children.Add(CreateBadge("加载异常", FaultBgBrush, FaultTextBrush));
                }

                header.Children.Add(titleWrap);
                body.Children.Add(header);

                // 第二行：单行摘要（异常时显示错误摘要，否则显示简短描述）
                string summaryText = isFaulted || !string.IsNullOrWhiteSpace(plugin.ErrorMessage)
                    ? (string.IsNullOrWhiteSpace(plugin.ErrorMessage) ? "插件清单无效或运行时加载失败。" : plugin.ErrorMessage.Trim())
                    : (string.IsNullOrWhiteSpace(plugin.Description) ? null : plugin.Description.Trim());

                TextBlock summary = null;
                if (!string.IsNullOrWhiteSpace(summaryText))
                {
                    summary = new TextBlock
                    {
                        Text = summaryText,
                        FontSize = 12,
                        Foreground = isFaulted || !string.IsNullOrWhiteSpace(plugin.ErrorMessage) ? FaultTextBrush : SubTextBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(48, 4, 0, 0)
                    };
                    body.Children.Add(summary);
                }

                detailsButton.Click += (_, _) =>
                {
                    bool expand = detailsButton.Tag is not true;
                    SetDisclosure(detailsButton, detailsPanel, expand, "展开", "收起");
                    AutomationProperties.SetName(detailsButton, (expand ? "收起" : "展开") + displayName + "详情");
                    if (summary != null)
                    {
                        bool hasError = isFaulted || !string.IsNullOrWhiteSpace(plugin.ErrorMessage);
                        summary.Visibility = expand && hasError ? Visibility.Collapsed : Visibility.Visible;
                        summary.TextWrapping = expand ? TextWrapping.Wrap : TextWrapping.NoWrap;
                    }
                    if (expand)
                    {
                        card.UpdateLayout();
                        card.BringIntoView(new Rect(0, 0, card.ActualWidth, card.ActualHeight + 8));
                    }
                };

                if (!isFaulted && pluginId != null)
                {
                    void UpdateAppearance(bool enabled)
                    {
                        title.Foreground = enabled ? NormalTextBrush : MutedBrush;
                        card.Background = enabled ? CardBgBrush : DisabledCardBrush;
                        if (summary != null && string.IsNullOrWhiteSpace(plugin.ErrorMessage))
                            summary.Foreground = enabled ? SubTextBrush : MutedBrush;
                    }
                    void OnToggled(object sender, RoutedEventArgs e)
                    {
                        bool enabled = checkBox.IsChecked == true;
                        pluginDraft[pluginId] = enabled;
                        UpdateAppearance(enabled);
                        SyncToggleSwitch(checkBox, animate: checkBox.IsLoaded);
                        RefreshPluginSummary();
                    }
                    checkBox.Checked += OnToggled;
                    checkBox.Unchecked += OnToggled;
                    UpdateAppearance(isEnabled);
                }
                body.Children.Add(detailsPanel);
                card.Child = body;
                PluginRows.Children.Add(card);
            }

            PluginsFaultDot.Visibility = hasAnyFault ? Visibility.Visible : Visibility.Collapsed;
            RefreshPluginSummary();
        }

        private static Border BuildPluginDetailsPanel(PluginDescriptor plugin, bool isFaulted)
        {
            var stack = new StackPanel();

            var metaWrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            string sourceLabel = plugin.IsFromConfigDirectory ? "配置目录" : "程序目录";
            metaWrap.Children.Add(CreateBadge(sourceLabel, SourceBadgeBgBrush, SubTextBrush));
            if (!string.IsNullOrWhiteSpace(plugin.Id))
            {
                metaWrap.Children.Add(new TextBlock
                {
                    Text = plugin.Id.Trim(),
                    FontSize = 11.5,
                    FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                    Foreground = MutedBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            stack.Children.Add(metaWrap);

            if ((isFaulted || !string.IsNullOrWhiteSpace(plugin.ErrorMessage)) && !string.IsNullOrWhiteSpace(plugin.Description))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = plugin.Description.Trim(),
                    FontSize = 12,
                    Foreground = SubTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            if (!string.IsNullOrWhiteSpace(plugin.PluginDirectory))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "目录：" + plugin.PluginDirectory,
                    FontSize = 11.5,
                    FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                    Foreground = MutedBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            if (isFaulted || !string.IsNullOrWhiteSpace(plugin.ErrorMessage))
            {
                string reason = string.IsNullOrWhiteSpace(plugin.ErrorMessage)
                    ? "插件清单无效或运行时加载失败。"
                    : plugin.ErrorMessage.Trim();
                stack.Children.Add(new Border
                {
                    Background = FaultBgBrush,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 6, 0, 0),
                    Child = new TextBlock
                    {
                        Text = "错误原因：" + reason,
                        FontSize = 12,
                        Foreground = FaultTextBrush,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }

            return new Border
            {
                Visibility = Visibility.Collapsed,
                BorderThickness = new Thickness(0, 1, 0, 0),
                BorderBrush = RowDividerBrush,
                Margin = new Thickness(48, 8, 0, 0),
                Padding = new Thickness(0, 8, 0, 0),
                Child = stack
            };
        }

        private void SyncImageTransitionSwitchEnabled()
        {
            bool animationsOn = AnimationsSwitch.IsChecked == true;
            ImageTransitionSwitch.IsEnabled = animationsOn;
            ImageTransitionText.Opacity = animationsOn ? 1.0 : 0.55;
        }

        private static void SyncToggleSwitch(CheckBox checkBox, bool animate)
        {
            checkBox.ApplyTemplate();
            if (checkBox.Template == null) return;
            bool isOn = checkBox.IsChecked == true;
            int ms = animate ? 140 : 0;
            if (checkBox.Template.FindName("ThumbShift", checkBox) is TranslateTransform shift)
            {
                Motion.AnimateDouble(shift, TranslateTransform.XProperty, isOn ? 16 : 0, ms);
            }
            if (checkBox.Template.FindName("Track", checkBox) is UIElement track)
            {
                Motion.FadeTo(track, isOn ? 1 : 0, ms);
            }
        }

        private void RefreshPluginSummary()
        {
            if (totalPluginCount <= 0)
            {
                PluginCountText.Text = "";
                return;
            }

            int enabledCount = 0;
            changedPluginCount = 0;
            foreach (KeyValuePair<string, bool> pair in pluginDraft)
            {
                if (pair.Value && pluginCheckBoxes.TryGetValue(pair.Key, out CheckBox box) && box.IsEnabled)
                {
                    enabledCount++;
                }
                if (!initialPluginStates.TryGetValue(pair.Key, out bool initialValue) || initialValue != pair.Value)
                {
                    changedPluginCount++;
                }
            }

            PluginCountText.Text = $"已勾选 {enabledCount} / {totalPluginCount}";
            UpdateFooterAndBanners();
        }

        private static bool ResolveInitialPluginEnabled(
            PluginDescriptor plugin,
            string normalizedId,
            IDictionary<string, bool> savedPluginStates)
        {
            if (normalizedId != null && savedPluginStates != null && savedPluginStates.TryGetValue(normalizedId, out bool saved))
            {
                return saved;
            }
            if (plugin.Status == PluginStatus.Disabled)
            {
                return false;
            }
            return plugin.Enabled;
        }

        private static Border CreateKindBadge(PluginKind kind) => kind switch
        {
            PluginKind.Decoder => CreateBadge("解码", new SolidColorBrush(Color.FromRgb(0x23, 0x42, 0x5A)), new SolidColorBrush(Color.FromRgb(0x9C, 0xDC, 0xFF))),
            PluginKind.DetailPanel => CreateBadge("信息栏", new SolidColorBrush(Color.FromRgb(0x2D, 0x3A, 0x4F)), new SolidColorBrush(Color.FromRgb(0xB6, 0xD4, 0xFF))),
            PluginKind.CanvasTool => CreateBadge("画布", new SolidColorBrush(Color.FromRgb(0x2B, 0x3E, 0x3A)), new SolidColorBrush(Color.FromRgb(0x9B, 0xE6, 0xD4))),
            PluginKind.Command => CreateBadge("命令", new SolidColorBrush(Color.FromRgb(0x3D, 0x34, 0x4A)), new SolidColorBrush(Color.FromRgb(0xD6, 0xB8, 0xFF))),
            _ => CreateBadge(kind.ToString(), SourceBadgeBgBrush, SubTextBrush)
        };

        private static Border CreateBadge(string text, Brush background, Brush foreground) => new()
        {
            Background = background,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = foreground
            }
        };

        internal CheckBox FindPluginCheckBox(string pluginId)
        {
            if (string.IsNullOrWhiteSpace(pluginId)) return null;
            return pluginCheckBoxes.TryGetValue(pluginId.Trim().ToLowerInvariant(), out CheckBox box) ? box : null;
        }

        private void StopRecordingGlow()
        {
            if (recordingGlow == null) return;
            Motion.StopPulse(recordingGlow);
            recordingGlow.Opacity = 0;
            recordingGlow = null;
        }

        private static UIElement KeyGlow(Button button)
        {
            button.ApplyTemplate();
            return button.Template.FindName("KeyGlow", button) as UIElement;
        }

        private void RefreshShortcuts()
        {
            StopRecordingGlow();
            HashSet<ShortcutBinding> duplicates = ShortcutCatalog.FindDuplicates(draft);
            hasShortcutConflicts = duplicates.Count > 0;

            for (int i = 0; i < ShortcutCatalog.Count; i++)
            {
                bool isRecording = recordingIndex == i;
                ShortcutBinding binding = draft[i];
                bool isConflict = !isRecording && !binding.IsEmpty && duplicates.Contains(binding);

                Button btn = keyButtons[i];
                btn.Content = isRecording ? "请按键…" : (binding.IsEmpty ? "无" : binding.Format());
                if (isRecording)
                {
                    btn.Background = NormalKeyBgBrush;
                    btn.BorderBrush = AccentBrush;
                    btn.Foreground = AccentBrush;
                    recordingGlow = KeyGlow(btn);
                    if (recordingGlow != null)
                    {
                        recordingGlow.Opacity = 1;
                        Motion.StartPulse(recordingGlow);
                    }
                }
                else if (isConflict)
                {
                    btn.Background = ConflictKeyBgBrush;
                    btn.BorderBrush = WarningBrush;
                    btn.Foreground = WarningBrush;
                }
                else
                {
                    btn.Background = NormalKeyBgBrush;
                    btn.BorderBrush = NormalBorderBrush;
                    btn.Foreground = binding.IsEmpty ? MutedBrush : NormalTextBrush;
                }
                btn.ToolTip = isRecording || binding.IsEmpty ? null : btn.Content;
                clearButtons[i].IsEnabled = !binding.IsEmpty;
                clearButtons[i].Visibility = binding.IsEmpty ? Visibility.Hidden : Visibility.Visible;
            }

            ConflictText.Text = hasShortcutConflicts
                ? ShortcutCatalog.FormatConflictMessage(duplicates)
                : transientNote ?? "";

            ShortcutsConflictDot.Visibility = hasShortcutConflicts ? Visibility.Visible : Visibility.Collapsed;
            if (hasShortcutConflicts)
            {
                CrossPageConflictText.Text = ConflictText.Text;
            }
            UpdateFooterAndBanners();

            // Read-only directory still allows applying valid shortcuts for the current session.
            UpdateSaveButtonEnabled();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            Key key = ShortcutBinding.ResolveKey(e);
            ModifierKeys mods = Keyboard.Modifiers;

            // Never intercept Alt+F4.
            if (ShortcutBinding.IsSystemClose(key, mods))
            {
                base.OnPreviewKeyDown(e);
                return;
            }

            if (key == Key.Escape)
            {
                e.Handled = true;
                if (recordingIndex >= 0)
                {
                    recordingIndex = -1;
                    transientNote = null;
                    RefreshShortcuts();
                }
                else
                {
                    DialogResult = false;
                }
                return;
            }

            if (recordingIndex >= 0)
            {
                if (key == Key.Tab)
                {
                    recordingIndex = -1;
                    transientNote = "Tab 为系统焦点切换键，不可绑定，请选择其他快捷键。";
                    RefreshShortcuts();
                    base.OnPreviewKeyDown(e);
                    return;
                }
                if (key is Key.Enter or Key.Return)
                {
                    e.Handled = true;
                    recordingIndex = -1;
                    transientNote = "Enter 为系统确认键，不可绑定，请选择其他快捷键。";
                    RefreshShortcuts();
                    return;
                }

                e.Handled = true;
                if (e.IsRepeat) return;

                if (ShortcutBinding.TryCapture(e, out ShortcutBinding captured, out string rejection))
                {
                    var recordedButton = keyButtons[recordingIndex];
                    draft[recordingIndex] = captured;
                    recordingIndex = -1;
                    transientNote = null;
                    RefreshShortcuts();
                    if (Motion.IsEnabled && !hasShortcutConflicts && KeyGlow(recordedButton) is UIElement glow)
                    {
                        Motion.FadeTo(glow, 1, 0);
                        Motion.FadeTo(glow, 0, 200);
                    }
                }
                else if (!string.IsNullOrEmpty(rejection))
                {
                    recordingIndex = -1;
                    transientNote = rejection;
                    RefreshShortcuts();
                }
                return;
            }

            base.OnPreviewKeyDown(e);
        }

        private void RegisterClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                FileAssociation.Register();
                RefreshSupportedFormatsInfo();
                int total = FileAssociation.GetRegistrableExtensions().Length;
                int coreCount = FileAssociation.Extensions.Length;
                int extraCount = Math.Max(0, total - coreCount);

                AssociationStatus.Text = "已登记";
                AssociationStatus.Foreground = AccentBrush;
                AssociationGuideText.Text = "请在 Windows「默认应用」中确认要使用 TinyViewer 打开的格式。";
                AssociationFeedback.Foreground = AccentBrush;
                AssociationFeedback.Text = extraCount > 0
                    ? $"已登记 {total} 种扩展名（含 {coreCount} 种内置格式与 {extraCount} 种插件扩展格式），已打开「默认应用」页请确认。"
                    : $"已登记 {coreCount} 种扩展名（JPG/JPEG/PNG/BMP/GIF/WebP），已打开「默认应用」页请确认。";
                AssociationFeedback.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                AssociationFeedback.Foreground = WarningBrush;
                AssociationFeedback.Text = "登记失败：" + ex.Message;
                AssociationFeedback.Visibility = Visibility.Visible;
            }
        }

        private void UnregisterClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                FileAssociation.Unregister();
                AssociationStatus.Text = "尚未登记";
                AssociationStatus.Foreground = MutedBrush;
                AssociationGuideText.Text = "登记后，在 Windows「默认应用」中选择 TinyViewer。";
                AssociationFeedback.Foreground = AccentBrush;
                AssociationFeedback.Text = "已取消关联并清理本程序及旧版的系统登记信息。";
                AssociationFeedback.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                AssociationFeedback.Foreground = WarningBrush;
                AssociationFeedback.Text = "取消关联失败：" + ex.Message;
                AssociationFeedback.Visibility = Visibility.Visible;
            }
        }

        private void RestoreDefaultsClicked(object sender, RoutedEventArgs e)
        {
            ShortcutBinding[] defaults = ShortcutCatalog.CreateDefaults();
            Array.Copy(defaults, draft, ShortcutCatalog.Count);
            recordingIndex = -1;
            transientNote = null;
            RefreshShortcuts();
        }

        private void ClearAllClicked(object sender, RoutedEventArgs e)
        {
            Array.Clear(draft, 0, draft.Length);
            recordingIndex = -1;
            transientNote = null;
            RefreshShortcuts();
        }

        internal bool CommitChanges()
        {
            if (recordingIndex >= 0 || ShortcutCatalog.FindDuplicates(draft).Count > 0 || hasColorValidationError) return false;

            string conflict = OrganizeData.Conflict(CompanionDataStore.LoadClassifyTargets(), draft);
            if (conflict != null)
            {
                new OrganizerDialog(this, "快捷键冲突").Confirm(conflict, report:true).ShowDialog();
                return false;
            }
            ResultEnableAnimations = AnimationsSwitch.IsChecked == true;
            ResultEnableImageTransition = ImageTransitionSwitch.IsChecked == true;

            // S01
            ResultInitialOpenMode = ReadComboEnum(InitialOpenModeCombo, OpenViewMode.FitWindow);
            ResultUpscaleSmallImages = UpscaleSmallImagesSwitch.IsChecked == true;
            ResultKeepViewOnNavigate = KeepViewOnNavigateSwitch.IsChecked == true;
            ResultLoopNavigation = LoopNavigationSwitch.IsChecked == true;
            ResultSortBy = ReadComboEnum(SortByCombo, ImageSortField.NameNatural);
            ResultSortDescending = SortDescRadio.IsChecked == true;
            ResultIncludeHiddenFiles = IncludeHiddenFilesSwitch.IsChecked == true;
            ResultRememberLastImage = RememberLastImageSwitch.IsChecked == true;

            // S02
            ResultWheelAction = ReadComboEnum(WheelActionCombo, MouseWheelAction.Zoom);
            ResultCtrlWheelAction = ReadComboEnum(CtrlWheelActionCombo, MouseCtrlWheelAction.Navigate);
            ResultDoubleClickAction = ReadComboEnum(DoubleClickActionCombo, MouseDoubleClickAction.ToggleFitZoom);
            ResultMiddleClickAction = ReadComboEnum(MiddleClickActionCombo, MouseMiddleClickAction.FitWindow);
            ResultXButton1Action = ReadComboEnum(XButton1ActionCombo, MouseSideButtonAction.Previous);
            ResultXButton2Action = ReadComboEnum(XButton2ActionCombo, MouseSideButtonAction.Next);
            ResultZoomStepPercent = Math.Max(5, Math.Min(50, ((int)Math.Round(ZoomStepSlider.Value) / 5) * 5));
            ResultZoomAnchor = ReadComboEnum(ZoomAnchorCombo, ZoomAnchorMode.Cursor);
            ResultInvertWheelDirection = InvertWheelDirectionSwitch.IsChecked == true;
            ResultEnableDragInertia = DragInertiaSwitch.IsChecked == true;

            // S03
            ResultCanvasBackgroundPreset = ReadComboEnum(CanvasBgPresetCombo, CanvasBackgroundPreset.DefaultDark);
            ResultCanvasBackgroundCustomColor = AppSettings.NormalizeHexColor(
                CanvasBgCustomTextBox.Text, AppSettings.DefaultCanvasBackgroundHex);
            ResultTransparencyMode = ReadComboEnum(TransparencyModeCombo, TransparencyBackgroundMode.DarkCheckerboard);
            ResultTransparencyCustomColor = AppSettings.NormalizeHexColor(
                TransparencyCustomTextBox.Text, AppSettings.DefaultCanvasBackgroundHex);
            ResultCheckerboardCellSizeDip = Math.Max(4, Math.Min(32, (int)Math.Round(CheckerboardSizeSlider.Value)));
            ResultZoomInterpolation = ReadComboEnum(ZoomInterpolationCombo, ZoomInterpolationMode.Auto);
            ResultMaxZoomPercent = ReadComboInt(MaxZoomCombo, 1200);
            ResultShowToolbar = ShowToolbarSwitch.IsChecked == true;
            ResultShowStatusBar = ShowStatusBarSwitch.IsChecked == true;
            ResultNoticeDurationMs = Math.Max(500, Math.Min(5000, ((int)Math.Round(NoticeDurationSlider.Value) / 500) * 500));
            ResultCheckerboardTheme = ResultTransparencyMode == TransparencyBackgroundMode.LightCheckerboard
                ? CheckerboardTheme.Light : CheckerboardTheme.Dark;

            // S05
            ResultWindowStartupMode = ReadComboEnum(WindowStartupModeCombo, WindowStartupMode.RememberLast);
            ResultSingleInstance = SingleInstanceSwitch.IsChecked == true;
            ResultAlwaysOnTop = AlwaysOnTopSwitch.IsChecked == true;
            ResultRememberDetailsPanelState = RememberDetailsPanelSwitch.IsChecked == true;
            ResultEscapeBehavior = ReadComboEnum(EscapeBehaviorCombo, WindowEscapeBehavior.ExitModeOnly);
            ResultTitleBarFormat = ReadComboEnum(TitleBarFormatCombo, WindowTitleBarFormat.FileNameAndApp);

            ResultShortcuts = (ShortcutBinding[])draft.Clone();
            ResultLocation = SelectedLocation;
            ResultPluginStates = new Dictionary<string, bool>(pluginDraft, StringComparer.OrdinalIgnoreCase);
            HasPluginStateChanges = changedPluginCount > 0;
            return true;
        }

        private void SaveClicked(object sender, RoutedEventArgs e)
        {
            if (!CommitChanges()) return;
            DialogResult = true;
        }

        private void CancelClicked(object sender, RoutedEventArgs e) => DialogResult = false;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            InitializeAssociationState();
            WindowChromeHelper.ApplyFramelessRoundCorner(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        }
    }
}
