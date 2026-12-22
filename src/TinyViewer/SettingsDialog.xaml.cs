using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TinyViewer.Plugins;

namespace TinyViewer
{
    internal partial class SettingsDialog : Window
    {
        private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(117, 202, 255));
        private static readonly Brush WarningBrush = new SolidColorBrush(Color.FromRgb(255, 171, 163));
        private static readonly Brush NormalBorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        private static readonly Brush NormalTextBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFA));
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0xAA, 0xB2, 0xBF));
        private static readonly Brush SubTextBrush = new SolidColorBrush(Color.FromRgb(0xC2, 0xC9, 0xD3));
        private static readonly Brush CardBgBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x26));
        private static readonly Brush CardBorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        private static readonly Brush FaultCardBorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xAB, 0xA3));
        private static readonly Brush FaultBgBrush = new SolidColorBrush(Color.FromRgb(0x53, 0x36, 0x36));
        private static readonly Brush FaultTextBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD0, 0xC9));
        private static readonly Brush SourceBadgeBgBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x31, 0x3A));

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
        private int recordingIndex = -1;
        private string transientNote;
        private int copyFeedbackVersion;

        internal ShortcutBinding[] ResultShortcuts { get; private set; }
        internal SettingsLocation ResultLocation { get; private set; }
        internal Dictionary<string, bool> ResultPluginStates { get; private set; }
        internal bool HasPluginStateChanges { get; private set; }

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
            Owner = owner;
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 40);

            initialLocation = currentLocation;
            initialCanWriteOverride = canWriteOverride;
            this.canWriteChecker = canWriteChecker ?? AppSettings.CanWrite;

            draft = currentShortcuts != null && currentShortcuts.Length == ShortcutCatalog.Count
                ? (ShortcutBinding[])currentShortcuts.Clone()
                : ShortcutCatalog.CreateDefaults();

            AssociationStatus.Text = FileAssociation.IsRegistered(out bool moved)
                ? "当前已在系统用户配置中登记本程序。"
                : moved ? "检测到程序路径已变更，请重新登记。" : "尚未登记为默认看图程序。";

            if (currentLocation == SettingsLocation.UserProfile)
            {
                UserProfileRadio.IsChecked = true;
            }
            else
            {
                AppDirectoryRadio.IsChecked = true;
            }

            initialized = true;
            RefreshLocationState();
            BuildShortcutRows();
            RefreshShortcuts();
            BuildPluginRows(pluginHost ?? NullPluginSettingsHost.Instance, savedPluginStates);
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

            bool writable = IsLocationWritable(selected);
            if (!writable)
            {
                ReadOnlyText.Text = selected == SettingsLocation.AppDirectory
                    ? "当前选中的软件同级目录为只读或不可写入。可切换为“用户家目录”持久化保存，否则改动仅本次运行生效。"
                    : "当前选中的用户家目录不可写入。改动仅本次运行生效，看图功能照常可用。";
                ReadOnlyBanner.Visibility = Visibility.Visible;
            }
            else
            {
                ReadOnlyBanner.Visibility = Visibility.Collapsed;
            }

            if (selected != initialLocation)
            {
                LocationHintText.Text = selected == SettingsLocation.UserProfile
                    ? "点击「保存」后将把配置原子迁移至用户家目录，并尝试自动清理软件同级目录的旧 settings.json。"
                    : "点击「保存」后将把配置原子迁移至软件同级目录，并尝试自动清理用户家目录的旧 settings.json。";
                LocationHintText.Visibility = Visibility.Visible;
            }
            else
            {
                LocationHintText.Text = "";
                LocationHintText.Visibility = Visibility.Collapsed;
            }

            FooterHintText.Text = selected == SettingsLocation.UserProfile
                ? "快捷键、窗口状态与插件配置将保存至用户家目录（settings.json）"
                : "快捷键、窗口状态与插件配置将保存至软件同级目录（settings.json）";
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
            CopyPathButton.Content = copied ? "已复制" : "复制失败";
            await Task.Delay(1500);
            if (copyFeedbackVersion == version)
            {
                CopyPathButton.Content = "复制路径";
            }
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

        private void BuildPluginRows(IPluginSettingsHost pluginHost, IDictionary<string, bool> savedPluginStates)
        {
            PluginRows.Children.Clear();
            pluginCheckBoxes.Clear();
            initialPluginStates.Clear();
            pluginDraft.Clear();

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
                return;
            }

            PluginEmptyBorder.Visibility = Visibility.Collapsed;
            PluginCountText.Text = $"共 {plugins.Count} 个插件";

            var checkBoxStyle = (Style)FindResource("DarkCheckBox");

            foreach (PluginDescriptor plugin in plugins)
            {
                if (plugin == null) continue;

                string pluginId = string.IsNullOrWhiteSpace(plugin.Id) ? null : plugin.Id.Trim().ToLowerInvariant();
                bool isFaulted = plugin.Status == PluginStatus.Faulted;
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
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };

                var body = new StackPanel();

                // Header line: checkbox + name + version + kind badge + source badge + fault badge
                var header = new DockPanel { LastChildFill = true };

                var checkBox = new CheckBox
                {
                    Style = checkBoxStyle,
                    IsChecked = isEnabled,
                    IsEnabled = pluginId != null && !isFaulted,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = isFaulted ? "插件异常，无法启用" : "启用或禁用该插件"
                };
                AutomationProperties.SetName(checkBox, "启用插件 " + displayName);

                if (pluginId != null)
                {
                    string capturedId = pluginId;
                    checkBox.Checked += (_, _) => pluginDraft[capturedId] = true;
                    checkBox.Unchecked += (_, _) => pluginDraft[capturedId] = false;
                    pluginCheckBoxes[pluginId] = checkBox;
                }

                DockPanel.SetDock(checkBox, Dock.Left);
                header.Children.Add(checkBox);

                var titleWrap = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                titleWrap.Children.Add(new TextBlock
                {
                    Text = displayName,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = NormalTextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                });

                if (!string.IsNullOrWhiteSpace(plugin.Version))
                {
                    titleWrap.Children.Add(new TextBlock
                    {
                        Text = "v" + plugin.Version.Trim(),
                        FontSize = 12,
                        Foreground = MutedBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    });
                }

                titleWrap.Children.Add(CreateKindBadge(plugin.Kind));

                string sourceLabel = plugin.IsFromConfigDirectory ? "配置目录" : "程序目录";
                var sourceBadge = CreateBadge(sourceLabel, SourceBadgeBgBrush, SubTextBrush);
                if (!string.IsNullOrWhiteSpace(plugin.PluginDirectory))
                {
                    sourceBadge.ToolTip = plugin.PluginDirectory;
                }
                titleWrap.Children.Add(sourceBadge);

                if (isFaulted)
                {
                    titleWrap.Children.Add(CreateBadge("加载异常", FaultBgBrush, FaultTextBrush));
                }

                header.Children.Add(titleWrap);
                body.Children.Add(header);

                // Description & source directory
                if (!string.IsNullOrWhiteSpace(plugin.Description))
                {
                    body.Children.Add(new TextBlock
                    {
                        Text = plugin.Description.Trim(),
                        FontSize = 12,
                        Foreground = SubTextBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(27, 4, 0, 0)
                    });
                }

                if (!string.IsNullOrWhiteSpace(plugin.PluginDirectory))
                {
                    body.Children.Add(new TextBlock
                    {
                        Text = "目录：" + plugin.PluginDirectory,
                        FontSize = 11,
                        Foreground = MutedBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        ToolTip = plugin.PluginDirectory,
                        Margin = new Thickness(27, 3, 0, 0)
                    });
                }

                if (isFaulted || !string.IsNullOrWhiteSpace(plugin.ErrorMessage))
                {
                    string reason = string.IsNullOrWhiteSpace(plugin.ErrorMessage)
                        ? "插件清单无效或运行时加载失败。"
                        : plugin.ErrorMessage.Trim();
                    var errorBox = new Border
                    {
                        Background = FaultBgBrush,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(8, 5, 8, 5),
                        Margin = new Thickness(27, 5, 0, 0),
                        Child = new TextBlock
                        {
                            Text = "错误原因：" + reason,
                            FontSize = 12,
                            Foreground = FaultTextBrush,
                            TextWrapping = TextWrapping.Wrap
                        }
                    };
                    body.Children.Add(errorBox);
                }

                card.Child = body;
                PluginRows.Children.Add(card);
            }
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
            PluginKind.DetailPanel => CreateBadge("详情", new SolidColorBrush(Color.FromRgb(0x2D, 0x3A, 0x4F)), new SolidColorBrush(Color.FromRgb(0xB6, 0xD4, 0xFF))),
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
                AssociationStatus.Text = "已登记 6 种扩展名（JPG/JPEG/PNG/BMP/GIF/WebP）并清理旧版关联，已打开“默认应用”页请确认。";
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
                AssociationStatus.Text = "已取消关联并清理本程序及旧版的系统登记信息。";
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

        internal bool CommitChanges()
        {
            if (recordingIndex >= 0 || ShortcutCatalog.FindDuplicates(draft).Count > 0) return false;

            ResultShortcuts = (ShortcutBinding[])draft.Clone();
            ResultLocation = SelectedLocation;
            ResultPluginStates = new Dictionary<string, bool>(pluginDraft, StringComparer.OrdinalIgnoreCase);

            bool changed = false;
            foreach (KeyValuePair<string, bool> pair in pluginDraft)
            {
                if (!initialPluginStates.TryGetValue(pair.Key, out bool initialValue) || initialValue != pair.Value)
                {
                    changed = true;
                    break;
                }
            }
            HasPluginStateChanges = changed;
            return true;
        }

        private void SaveClicked(object sender, RoutedEventArgs e)
        {
            if (!CommitChanges()) return;
            DialogResult = true;
        }

        private void CancelClicked(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
