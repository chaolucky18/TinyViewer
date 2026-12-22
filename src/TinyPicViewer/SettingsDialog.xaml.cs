using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyPicViewer
{
    internal partial class SettingsDialog : Window
    {
        private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(117, 202, 255));
        private static readonly Brush WarningBrush = new SolidColorBrush(Color.FromRgb(255, 171, 163));
        private static readonly Brush NormalBorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        private static readonly Brush NormalTextBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFA));
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0xAA, 0xB2, 0xBF));

        private readonly ShortcutBinding[] draft;
        private readonly Button[] keyButtons = new Button[ShortcutCatalog.Count];
        private readonly Button[] clearButtons = new Button[ShortcutCatalog.Count];
        private int recordingIndex = -1;
        private string transientNote;

        internal ShortcutBinding[] ResultShortcuts { get; private set; }

        internal SettingsDialog(Window owner, ShortcutBinding[] currentShortcuts, bool canWriteDirectory)
        {
            InitializeComponent();
            Owner = owner;
            MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 40);
            draft = currentShortcuts != null && currentShortcuts.Length == ShortcutCatalog.Count
                ? (ShortcutBinding[])currentShortcuts.Clone()
                : ShortcutCatalog.CreateDefaults();

            ReadOnlyBanner.Visibility = canWriteDirectory ? Visibility.Collapsed : Visibility.Visible;
            AssociationStatus.Text = FileAssociation.IsRegistered(out bool moved)
                ? "当前已在系统用户配置中登记本程序。"
                : moved ? "检测到程序路径已变更，请重新登记。" : "尚未登记为默认看图程序。";

            BuildShortcutRows();
            RefreshShortcuts();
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
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

                var label = new TextBlock
                {
                    Text = ShortcutCatalog.Labels[i],
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 13,
                    Margin = new Thickness(4, 0, 8, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(label, 0);

                var keyBtn = new Button { Style = keyStyle, Margin = new Thickness(4, 0, 4, 0) };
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
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
                    Child = row
                };
                ShortcutRows.Children.Add(host);
            }
        }

        private void RefreshShortcuts()
        {
            HashSet<ShortcutBinding> duplicates = ShortcutCatalog.FindDuplicates(draft);
            for (int i = 0; i < ShortcutCatalog.Count; i++)
            {
                bool isRecording = recordingIndex == i;
                ShortcutBinding binding = draft[i];
                bool isConflict = !isRecording && !binding.IsEmpty && duplicates.Contains(binding);

                Button btn = keyButtons[i];
                btn.Content = isRecording ? "请按键…" : (binding.IsEmpty ? "无" : binding.Format());
                if (isRecording)
                {
                    btn.BorderBrush = AccentBrush;
                    btn.Foreground = AccentBrush;
                }
                else if (isConflict)
                {
                    btn.BorderBrush = WarningBrush;
                    btn.Foreground = WarningBrush;
                }
                else
                {
                    btn.BorderBrush = NormalBorderBrush;
                    btn.Foreground = binding.IsEmpty ? MutedBrush : NormalTextBrush;
                }
                clearButtons[i].IsEnabled = !binding.IsEmpty;
            }

            string banner = duplicates.Count > 0
                ? ShortcutCatalog.FormatConflictMessage(duplicates)
                : transientNote;
            if (!string.IsNullOrEmpty(banner))
            {
                ConflictText.Text = banner;
                ConflictBanner.Visibility = Visibility.Visible;
            }
            else
            {
                ConflictText.Text = "";
                ConflictBanner.Visibility = Visibility.Collapsed;
            }

            // Read-only directory still allows applying valid shortcuts for the current session.
            SaveButton.IsEnabled = duplicates.Count == 0 && recordingIndex < 0;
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
                    draft[recordingIndex] = captured;
                    recordingIndex = -1;
                    transientNote = null;
                    RefreshShortcuts();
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
                AssociationStatus.Foreground = AccentBrush;
                AssociationStatus.Text = "已登记 6 种扩展名（JPG/JPEG/PNG/BMP/GIF/WebP）并打开“默认应用”页，请在系统页面确认。";
            }
            catch (Exception ex)
            {
                AssociationStatus.Foreground = WarningBrush;
                AssociationStatus.Text = "登记失败：" + ex.Message;
            }
        }

        private void UnregisterClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                FileAssociation.Unregister();
                AssociationStatus.Foreground = AccentBrush;
                AssociationStatus.Text = "已取消关联并清理本程序的系统登记信息。";
            }
            catch (Exception ex)
            {
                AssociationStatus.Foreground = WarningBrush;
                AssociationStatus.Text = "取消关联失败：" + ex.Message;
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

        private void SaveClicked(object sender, RoutedEventArgs e)
        {
            if (recordingIndex >= 0 || ShortcutCatalog.FindDuplicates(draft).Count > 0) return;
            ResultShortcuts = (ShortcutBinding[])draft.Clone();
            DialogResult = true;
        }

        private void CancelClicked(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
