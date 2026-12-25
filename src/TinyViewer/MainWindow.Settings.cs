using System;
using System.Diagnostics;
using System.Windows;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public partial class MainWindow
    {
        internal IPluginSettingsHost PluginSettingsHost { get; set; } = NullPluginSettingsHost.Instance;

        private void SettingsClicked(object sender, RoutedEventArgs e)
        {
            if (dialogOpen) return;
            dialogOpen = true;
            try
            {
                IPluginSettingsHost host = PluginSettingsHost ?? NullPluginSettingsHost.Instance;
                SettingsLocation previousLocation = AppSettings.ActiveLocation;
                var dialog = new SettingsDialog(
                    this,
                    AppSettings.Current.CloneShortcuts(),
                    previousLocation,
                    host,
                    AppSettings.Current.PluginStates);

                if (ShowModal(dialog) == true && dialog.ResultShortcuts != null)
                {
                    ApplySettingsDialogResult(dialog, previousLocation, host);
                }
            }
            finally
            {
                EndDialog();
            }
        }

        private void ApplyDisplayPreferences(AppSettings settings)
        {
            // S01 浏览
            Canvas.UpscaleSmallImages = settings.UpscaleSmallImages;

            // S02 鼠标
            Canvas.WheelAction = settings.WheelAction;
            Canvas.CtrlWheelAction = settings.CtrlWheelAction;
            Canvas.DoubleClickAction = settings.DoubleClickAction;
            Canvas.MiddleClickAction = settings.MiddleClickAction;
            Canvas.XButton1Action = settings.XButton1Action;
            Canvas.XButton2Action = settings.XButton2Action;
            Canvas.ZoomStepPercent = settings.ZoomStepPercent;
            Canvas.ZoomAnchor = settings.ZoomAnchor;
            Canvas.InvertWheelDirection = settings.InvertWheelDirection;
            Canvas.DragInertiaEnabled = settings.EnableDragInertia;

            // S03 画布与外观（仅作用于画布，不改变全局深色主题）
            var canvasBrush = new System.Windows.Media.SolidColorBrush(settings.ResolveCanvasBackgroundColor());
            canvasBrush.Freeze();
            Viewport.Background = canvasBrush;
            Canvas.CanvasBackgroundBrush = canvasBrush;
            Canvas.TransparencyMode = settings.TransparencyMode;
            Canvas.TransparencyCustomColor = AppSettings.ParseHexColor(
                settings.TransparencyCustomColor,
                System.Windows.Media.Color.FromRgb(0x27, 0x2B, 0x32));
            Canvas.CheckerboardCellSizeDip = settings.CheckerboardCellSizeDip;
            Canvas.ZoomInterpolation = settings.ZoomInterpolation;
            Canvas.MaxZoomPercent = settings.MaxZoomPercent;
            ApplyChromeVisibility();

            // S05 窗口行为
            Topmost = settings.AlwaysOnTop;
            UpdateWindowTitle();
            UpdateDisplayMenuStates();
            UpdateCount();

            Canvas.NavigationTransitionEnabled = settings.EnableImageTransition;
            // Shared resources keep optional plugin assemblies independent of the executable.
            if (Application.Current != null)
            {
                Application.Current.Resources["TinyViewer.EnableAnimations"] = settings.EnableAnimations;
                Application.Current.Resources["TinyViewer.MenuAnimation"] = Motion.IsEnabled
                    ? System.Windows.Controls.Primitives.PopupAnimation.Fade
                    : System.Windows.Controls.Primitives.PopupAnimation.None;
            }
            if (!Motion.IsEnabled) Spin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
        }

        internal void ApplySettingsDialogResult(
            SettingsDialog dialog,
            SettingsLocation previousLocation,
            IPluginSettingsHost host)
        {
            AppSettings settings = AppSettings.Current;
            bool sortOrFilterChanged =
                settings.SortBy != dialog.ResultSortBy ||
                settings.SortDescending != dialog.ResultSortDescending ||
                settings.IncludeHiddenFiles != dialog.ResultIncludeHiddenFiles;
            bool wasRememberLast = settings.RememberLastImage;
            bool wasRecent = settings.EnableRecentHistory;
            settings.AfterDeleteTarget = (AfterDeleteNavigation)dialog.AfterTarget.SelectedIndex;
            settings.AfterDeleteLastImage = (LastImageDeleteBehavior)dialog.AfterLast.SelectedIndex;
            settings.ConfirmRecycleDelete = dialog.Recycle.IsChecked == true;
            settings.ExpandDeleteFailureDetails = dialog.ExpandErrors.IsChecked == true;
            settings.EnableRecentHistory = dialog.Recent.IsChecked == true;
            settings.RecentHistoryLimit = dialog.Limit.SelectedIndex + 5;

            settings.EnableAnimations = dialog.ResultEnableAnimations;
            settings.EnableImageTransition = dialog.ResultEnableImageTransition;

            // S01
            settings.InitialOpenMode = dialog.ResultInitialOpenMode;
            settings.UpscaleSmallImages = dialog.ResultUpscaleSmallImages;
            settings.KeepViewOnNavigate = dialog.ResultKeepViewOnNavigate;
            settings.LoopNavigation = dialog.ResultLoopNavigation;
            settings.SortBy = dialog.ResultSortBy;
            settings.SortDescending = dialog.ResultSortDescending;
            settings.IncludeHiddenFiles = dialog.ResultIncludeHiddenFiles;
            settings.RememberLastImage = dialog.ResultRememberLastImage;

            // S02
            settings.WheelAction = dialog.ResultWheelAction;
            settings.CtrlWheelAction = dialog.ResultCtrlWheelAction;
            settings.DoubleClickAction = dialog.ResultDoubleClickAction;
            settings.MiddleClickAction = dialog.ResultMiddleClickAction;
            settings.XButton1Action = dialog.ResultXButton1Action;
            settings.XButton2Action = dialog.ResultXButton2Action;
            settings.ZoomStepPercent = dialog.ResultZoomStepPercent;
            settings.ZoomAnchor = dialog.ResultZoomAnchor;
            settings.InvertWheelDirection = dialog.ResultInvertWheelDirection;
            settings.EnableDragInertia = dialog.ResultEnableDragInertia;

            // S03
            settings.CanvasBackgroundPreset = dialog.ResultCanvasBackgroundPreset;
            settings.CanvasBackgroundCustomColor = dialog.ResultCanvasBackgroundCustomColor;
            settings.TransparencyMode = dialog.ResultTransparencyMode;
            settings.TransparencyCustomColor = dialog.ResultTransparencyCustomColor;
            settings.CheckerboardCellSizeDip = dialog.ResultCheckerboardCellSizeDip;
            settings.ZoomInterpolation = dialog.ResultZoomInterpolation;
            settings.MaxZoomPercent = dialog.ResultMaxZoomPercent;
            settings.ShowToolbar = dialog.ResultShowToolbar;
            settings.ShowStatusBar = dialog.ResultShowStatusBar;
            settings.NoticeDurationMs = dialog.ResultNoticeDurationMs;

            // S05
            settings.WindowStartupMode = dialog.ResultWindowStartupMode;
            settings.SingleInstance = dialog.ResultSingleInstance;
            settings.AlwaysOnTop = dialog.ResultAlwaysOnTop;
            settings.RememberDetailsPanelState = dialog.ResultRememberDetailsPanelState;
            settings.LastDetailsPanelOpen = dialog.ResultRememberDetailsPanelState && detailsOpen;
            settings.EscapeBehavior = dialog.ResultEscapeBehavior;
            settings.TitleBarFormat = dialog.ResultTitleBarFormat;

            ApplyDisplayPreferences(settings);
            settings.ApplyShortcuts(dialog.ResultShortcuts);
            ApplyShortcutHints();

            if (dialog.ResultPluginStates != null && dialog.ResultPluginStates.Count > 0)
            {
                settings.ApplyPluginStates(dialog.ResultPluginStates);
            }

            bool saved = AppSettings.MigrateAndSave(dialog.ResultLocation, out string warningOrError);
            bool locationChanged = saved && AppSettings.ActiveLocation != previousLocation;

            try
            {
                if (dialog.ClearRequested)
                    OrganizeData.Require(CompanionDataStore.ClearAllBrowseHistory(), CompanionDataStore.HistoryFileName);
                else if (wasRecent || wasRememberLast || settings.RememberLastImage)
                    OrganizeData.History(h =>
                    {
                        if (!settings.EnableRecentHistory) h.RecentItems.Clear();
                        if (!settings.RememberLastImage) h.LastOpenedImagePath = "";
                        else if (!wasRememberLast && currentImage != null) h.LastOpenedImagePath = currentPath;
                    });
            }
            catch (Exception ex) { ShowModal(new OrganizerDialog(this,"浏览记录未保存").Confirm(ex.Message,report:true)); }
            RegisterOrganize();

            if (sortOrFilterChanged && !string.IsNullOrEmpty(currentPath))
            {
                RescanCurrentDirectory();
            }

            if (host != null)
            {
                try
                {
                    if (locationChanged)
                    {
                        host.RefreshCatalog();
                    }
                    if (dialog.HasPluginStateChanges || locationChanged)
                    {
                        host.ApplyPluginStates(settings.ClonePluginStates());
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("Plugin settings synchronization failed: {0}.", ex.Message);
                }
            }

            if (!saved)
            {
                string message = string.IsNullOrEmpty(warningOrError)
                    ? "设置无法保存，改动仅本次运行生效"
                    : warningOrError;
                message += " 当前配置：" + AppSettings.FilePath;
                ShowNotice(message);
                _ = DismissNoticeAfter(message, 4500);
            }
            else if (!string.IsNullOrEmpty(warningOrError))
            {
                ShowNotice(warningOrError);
                _ = DismissNoticeAfter(warningOrError, 7000);
            }
        }
    }
}
