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
            Canvas.CheckerboardTheme = settings.CheckerboardTheme;
            Canvas.NavigationTransitionEnabled = settings.EnableImageTransition;
            // Shared resources keep optional plugin assemblies independent of the executable.
            Application.Current.Resources["TinyViewer.EnableAnimations"] = settings.EnableAnimations;
            Application.Current.Resources["TinyViewer.MenuAnimation"] = Motion.IsEnabled
                ? System.Windows.Controls.Primitives.PopupAnimation.Fade
                : System.Windows.Controls.Primitives.PopupAnimation.None;
            if (!Motion.IsEnabled) Spin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
        }

        internal void ApplySettingsDialogResult(
            SettingsDialog dialog,
            SettingsLocation previousLocation,
            IPluginSettingsHost host)
        {
            AppSettings settings = AppSettings.Current;
            settings.EnableAnimations = dialog.ResultEnableAnimations;
            settings.EnableImageTransition = dialog.ResultEnableImageTransition;
            settings.CheckerboardTheme = dialog.ResultCheckerboardTheme;
            ApplyDisplayPreferences(settings);
            settings.ApplyShortcuts(dialog.ResultShortcuts);
            ApplyShortcutHints();

            if (dialog.ResultPluginStates != null && dialog.ResultPluginStates.Count > 0)
            {
                settings.ApplyPluginStates(dialog.ResultPluginStates);
            }

            bool saved = AppSettings.MigrateAndSave(dialog.ResultLocation, out string warningOrError);
            bool locationChanged = saved && AppSettings.ActiveLocation != previousLocation;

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
