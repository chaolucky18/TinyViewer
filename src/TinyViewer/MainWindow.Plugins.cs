using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public partial class MainWindow
    {
        private const double CanvasToolExpandMinWidth = 920;

        private PluginManager pluginManager;
        private ViewportHostAdapter viewportHost;
        private bool idlePluginInitScheduled;
        private long imageVersionCounter;
        private string activePointerToolId;
        private PluginEntry activePointerPluginEntry;
        private readonly Dictionary<string, LoadedDetailPanel> loadedDetailPanels = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LoadedCanvasTool> loadedCanvasTools = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<ToolbarActionBinding> toolbarActionBindings = new();
        private CancellationTokenSource cliCommandCts;


        private sealed class LoadedDetailPanel
        {
            public PluginEntry Entry { get; set; }
            public IDetailPanelPlugin Plugin { get; set; }
            public DetailPanelSection Section { get; set; }
            public FrameworkElement Container { get; set; }
        }

        private sealed class LoadedCanvasTool
        {
            public PluginEntry Entry { get; set; }
            public ICanvasToolPlugin Plugin { get; set; }
            public IReadOnlyList<CanvasToolAction> Actions { get; set; }
        }

        private sealed class ToolbarActionBinding
        {
            public PluginEntry Entry { get; set; }
            public string ActionId { get; set; }
            public CanvasToolAction LiveAction { get; set; }
            public Button ToolbarButton { get; set; }
            public MenuItem MenuItem { get; set; }
        }

        private void InitializePluginHost()
        {
            PluginSettingsHost = pluginManager = PluginManager.Current;
            pluginManager.SetNoticeCallback(ShowPluginNotice);
            pluginManager.CatalogChanged += OnPluginCatalogChanged;

            viewportHost = new ViewportHostAdapter(
                Canvas,
                PluginOverlayLayer,
                BuildImageContextSnapshot,
                OnPointerToolActiveChanged,
                OnCanvasViewTransformChanged);

            Canvas.PointerToolMouseMove += OnCanvasPointerToolMouseMove;
            Canvas.PointerToolMouseLeftDown += OnCanvasPointerToolMouseLeftDown;
            Canvas.PointerToolMouseLeave += OnCanvasPointerToolMouseLeave;
            Canvas.PointerToolRightClickCancel += HandlePluginEscape;
        }

        private void ScheduleIdlePluginInit()
        {
            if (idlePluginInitScheduled || closing)
            {
                return;
            }
            idlePluginInitScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (closing) return;
                pluginManager.EnsureCatalogScanned();
                RefreshDecoderSiblings();
                RebuildPluginUiEntries();
                if (DetailsPanel.Visibility == Visibility.Visible)
                {
                    EnsureDetailPanelsMounted();
                    NotifyDetailPanels(isPanelVisible: true);
                }
            }));
        }

        private string[] scannedExtensions = ImageFiles.CoreExtensions;

        private void RefreshDecoderSiblings()
        {
            var extensions = ImageFiles.ActiveExtensions.ToArray();
            if (extensions.SequenceEqual(scannedExtensions, StringComparer.OrdinalIgnoreCase)) return;
            scannedExtensions = extensions;
            if (currentPath == null || currentImage == null) return;
            Cancel(ref scanRequest);
            ClearPreviews();
            scanRequest = new CancellationTokenSource();
            scanTask = ScanAsync(currentPath, scanRequest.Token);
        }

        private void EnsurePluginsReadyForPath(string path)
        {
            if (string.IsNullOrEmpty(path) || ImageFiles.IsCoreExtension(path))
            {
                return;
            }
            pluginManager.EnsureCatalogScanned();
            scannedExtensions = ImageFiles.ActiveExtensions.ToArray();
        }

        private void OnPluginCatalogChanged()
        {
            if (closing) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnPluginCatalogChanged));
                return;
            }
            RefreshDecoderSiblings();
            ReconcileLoadedPluginsAfterCatalogChange();
            RebuildPluginUiEntries();
            if (DetailsPanel.Visibility == Visibility.Visible)
            {
                EnsureDetailPanelsMounted();
                NotifyDetailPanels(isPanelVisible: true);
            }
        }

        private void ReconcileLoadedPluginsAfterCatalogChange()
        {
            var enabledDetails = new HashSet<string>(
                pluginManager.GetEnabledEntries(PluginKind.DetailPanel).Select(e => e.Id),
                StringComparer.OrdinalIgnoreCase);

            foreach (string id in loadedDetailPanels.Keys.ToArray())
            {
                if (!enabledDetails.Contains(id) || loadedDetailPanels[id].Entry.Instance == null)
                {
                    LoadedDetailPanel panel = loadedDetailPanels[id];
                    loadedDetailPanels.Remove(id);
                    if (panel.Container != null)
                    {
                        DetailPluginSectionsHost.Children.Remove(panel.Container);
                    }
                }
            }
            DetailPluginSectionsHost.Visibility = DetailPluginSectionsHost.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;

            var enabledTools = new HashSet<string>(
                pluginManager.GetEnabledEntries(PluginKind.CanvasTool).Select(e => e.Id),
                StringComparer.OrdinalIgnoreCase);

            foreach (string id in loadedCanvasTools.Keys.ToArray())
            {
                if (!enabledTools.Contains(id) || loadedCanvasTools[id].Entry.Instance == null)
                {
                    if (activePointerPluginEntry != null &&
                        string.Equals(activePointerPluginEntry.Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        DeactivatePointerTool();
                        viewportHost?.ClearAllOverlays();
                    }
                    loadedCanvasTools.Remove(id);
                }
            }
        }

        private ImageContextSnapshot BuildImageContextSnapshot()
        {
            StaticImage img = currentImage;
            if (img == null)
            {
                return new ImageContextSnapshot
                {
                    FilePath = currentPath,
                    Orientation = 1,
                    ImageVersion = imageVersionCounter
                };
            }
            return new ImageContextSnapshot
            {
                FilePath = currentPath,
                OriginalWidth = img.Width,
                OriginalHeight = img.Height,
                Orientation = img.Orientation,
                Format = img.Format,
                IsAnimated = img.IsAnimated,
                CurrentFrameIndex = img.IsAnimated ? animationFrame : 0,
                FrameCount = img.Animation?.FrameCount ?? 1,
                IsAnimationPlaying = img.IsAnimated && Playing,
                DisplayBitmap = Canvas.ActiveFrame,
                ImageVersion = imageVersionCounter
            };
        }

        partial void OnAnimationFramePresented(int frameIndex, bool isPlaying)
        {
            if (closing || currentImage == null)
            {
                return;
            }
            if (isPlaying) return; // Initial frame is sent by NotifyPluginsImageChanged.
            bool visible = DetailsPanel.Visibility == Visibility.Visible;
            if (loadedDetailPanels.Count == 0)
            {
                return;
            }
            ImageContextSnapshot snapshot = BuildImageContextSnapshot();
            snapshot.CurrentFrameIndex = frameIndex;
            snapshot.IsAnimationPlaying = isPlaying;
            NotifyDetailPanels(visible, snapshot);
        }

        private void NotifyPluginsImageChanged(bool reset)
        {
            imageVersionCounter++;
            if (reset)
            {
                DeactivatePointerTool();
                viewportHost?.ClearAllOverlays();
            }

            ImageContextSnapshot snapshot = BuildImageContextSnapshot();

            // Notify loaded canvas-tool plugins without eagerly loading unloaded ones.
            foreach (LoadedCanvasTool loaded in loadedCanvasTools.Values.ToArray())
            {
                try
                {
                    loaded.Plugin.OnImageChanged(snapshot);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    IsolateCanvasToolFault(loaded.Entry, ex);
                }
            }

            // Notify loaded detail-panel plugins (with accurate visibility so hidden panels do zero work).
            bool detailsVisible = DetailsPanel.Visibility == Visibility.Visible;
            if (detailsVisible && pluginManager.IsCatalogScanned)
            {
                EnsureDetailPanelsMounted();
            }
            NotifyDetailPanels(detailsVisible, snapshot);
            RefreshPluginInteractiveStates();
        }

        private void OnDetailsPanelVisibilityChanged(bool isVisible)
        {
            if (isVisible)
            {
                pluginManager.EnsureCatalogScanned();
                EnsureDetailPanelsMounted();
                NotifyDetailPanels(isPanelVisible: true);
            }
            else
            {
                // Never load unloaded detail-panel plugins when panel is collapsed.
                NotifyDetailPanels(isPanelVisible: false);
            }
        }

        private void EnsureDetailPanelsMounted()
        {
            if (closing || DetailsPanel.Visibility != Visibility.Visible)
            {
                return;
            }

            IReadOnlyList<PluginEntry> entries = pluginManager.GetEnabledEntries(PluginKind.DetailPanel);
            bool addedAny = false;
            foreach (PluginEntry entry in entries)
            {
                if (loadedDetailPanels.ContainsKey(entry.Id))
                {
                    continue;
                }
                if (!pluginManager.TryGetOrLoadPlugin(entry, out IDetailPanelPlugin plugin))
                {
                    continue;
                }
                try
                {
                    DetailPanelSection section = plugin.CreateSection();
                    if (section == null || section.Content == null)
                    {
                        pluginManager.MarkFaulted(entry, "详情面板插件未返回有效的视图内容。");
                        continue;
                    }
                    FrameworkElement container = BuildDetailSectionContainer(section);
                    loadedDetailPanels[entry.Id] = new LoadedDetailPanel
                    {
                        Entry = entry,
                        Plugin = plugin,
                        Section = section,
                        Container = container
                    };
                    addedAny = true;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning("DetailPanel plugin '{0}' CreateSection failed: {1}", entry.Id, ex);
                    pluginManager.MarkFaulted(entry, $"详情面板创建失败：{ex.Message}");
                }
            }

            if (addedAny)
            {
                DetailPluginSectionsHost.Children.Clear();
                foreach (LoadedDetailPanel item in loadedDetailPanels.Values
                    .OrderBy(p => p.Section.Order)
                    .ThenBy(p => p.Entry.Id, StringComparer.OrdinalIgnoreCase))
                {
                    DetailPluginSectionsHost.Children.Add(item.Container);
                }
            }
            DetailPluginSectionsHost.Visibility = DetailPluginSectionsHost.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private FrameworkElement BuildDetailSectionContainer(DetailPanelSection section)
        {
            var stack = new StackPanel();
            stack.Children.Add(new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 12, 0, 0)
            });

            var heading = new StackPanel
            {
                Style = (Style)FindResource("GroupHeading")
            };
            Geometry iconGeometry = TryParseGeometry(section.IconPathData);
            if (iconGeometry != null)
            {
                heading.Children.Add(new Path
                {
                    Style = (Style)FindResource("Icon"),
                    Data = iconGeometry,
                    Margin = new Thickness(0, 0, 8, 0)
                });
            }
            heading.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(section.Title) ? "扩展信息" : section.Title
            });
            stack.Children.Add(heading);
            stack.Children.Add(section.Content);
            return stack;
        }

        private void NotifyDetailPanels(bool isPanelVisible, ImageContextSnapshot snapshot = null)
        {
            if (loadedDetailPanels.Count == 0)
            {
                return;
            }
            snapshot ??= BuildImageContextSnapshot();
            foreach (LoadedDetailPanel loaded in loadedDetailPanels.Values.ToArray())
            {
                try
                {
                    loaded.Plugin.OnImageContextChanged(snapshot, isPanelVisible);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning("DetailPanel plugin '{0}' OnImageContextChanged failed: {1}", loaded.Entry.Id, ex);
                    loadedDetailPanels.Remove(loaded.Entry.Id);
                    if (loaded.Container != null)
                    {
                        DetailPluginSectionsHost.Children.Remove(loaded.Container);
                    }
                    pluginManager.MarkFaulted(loaded.Entry, $"详情面板更新失败：{ex.Message}");
                }
            }
            DetailPluginSectionsHost.Visibility = DetailPluginSectionsHost.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RebuildPluginUiEntries()
        {
            RebuildCanvasToolEntries();
            RebuildExternalCommandMenu();
            UpdatePluginToolbarLayout();
            RefreshPluginInteractiveStates();
        }

        private void RebuildCanvasToolEntries()
        {
            CanvasToolToolbarHost.Children.Clear();
            ViewToolsMenu.Items.Clear();
            toolbarActionBindings.Clear();

            IReadOnlyList<PluginEntry> entries = pluginManager.GetEnabledEntries(PluginKind.CanvasTool);
            if (entries.Count == 0)
            {
                ViewToolsMenu.Visibility = Visibility.Collapsed;
                CanvasToolToolbarHost.Visibility = Visibility.Collapsed;
                CanvasToolOverflowButton.Visibility = Visibility.Collapsed;
                CanvasToolSeparator.Visibility = Visibility.Collapsed;
                return;
            }

            var toolbarButtonStyle = (Style)FindResource("ToolbarButton");
            var menuItemStyle = (Style)FindResource("PictureCommand");

            foreach (PluginEntry entry in entries)
            {
                if (loadedCanvasTools.TryGetValue(entry.Id, out LoadedCanvasTool loaded) && loaded.Actions != null)
                {
                    foreach (CanvasToolAction action in loaded.Actions)
                    {
                        AddCanvasToolBinding(entry, action.ActionId, action.Label, action.ToolTip, action.IconPathData,
                            action.IsToggle, action.IsChecked, action, toolbarButtonStyle, menuItemStyle);
                    }
                }
                else if (entry.Manifest?.UiEntries != null && entry.Manifest.UiEntries.Length > 0)
                {
                    // Lightweight manifest-driven entries: DLL is not loaded until first click.
                    foreach (CanvasToolUiEntryManifest ui in entry.Manifest.UiEntries)
                    {
                        AddCanvasToolBinding(entry, ui.ActionId, ui.Label, ui.ToolTip, ui.IconPathData,
                            ui.IsToggle, false, null, toolbarButtonStyle, menuItemStyle);
                    }
                }
                else
                {
                    // Lazy placeholder for canvas-tool plugins without uiEntries.
                    var placeholder = new MenuItem
                    {
                        Header = entry.Name,
                        Style = menuItemStyle
                    };
                    PluginEntry captured = entry;
                    placeholder.Click += (_, _) =>
                    {
                        if (EnsureCanvasToolLoaded(captured) != null)
                        {
                            RebuildCanvasToolEntries();
                            UpdatePluginToolbarLayout();
                            RefreshPluginInteractiveStates();
                        }
                    };
                    ViewToolsMenu.Items.Add(placeholder);
                }
            }

            ViewToolsMenu.Visibility = ViewToolsMenu.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddCanvasToolBinding(
            PluginEntry entry,
            string actionId,
            string label,
            string toolTip,
            string iconPathData,
            bool isToggle,
            bool isChecked,
            CanvasToolAction liveAction,
            Style toolbarButtonStyle,
            Style menuItemStyle)
        {
            Geometry iconGeometry = TryParseGeometry(iconPathData);
            var btn = new Button
            {
                Style = toolbarButtonStyle,
                Height = 30,
                MinWidth = 30,
                Padding = new Thickness(5, 0, 5, 0),
                ToolTip = string.IsNullOrWhiteSpace(toolTip) ? label : toolTip,
                CommandParameter = iconGeometry,
                Content = iconGeometry == null ? label : null,
                Tag = isToggle && isChecked ? "Selected" : null
            };
            AutomationProperties.SetName(btn, label);
            btn.Click += (_, _) => ExecuteCanvasToolAction(entry, actionId);
            CanvasToolToolbarHost.Children.Add(btn);

            var menuItem = new MenuItem
            {
                Style = menuItemStyle,
                Header = isToggle && isChecked ? "✓ " + label : label,
                Tag = iconGeometry
            };
            menuItem.Click += (_, _) => ExecuteCanvasToolAction(entry, actionId);
            ViewToolsMenu.Items.Add(menuItem);

            toolbarActionBindings.Add(new ToolbarActionBinding
            {
                Entry = entry,
                ActionId = actionId,
                LiveAction = liveAction,
                ToolbarButton = btn,
                MenuItem = menuItem
            });
        }

        private LoadedCanvasTool EnsureCanvasToolLoaded(PluginEntry entry)
        {
            if (loadedCanvasTools.TryGetValue(entry.Id, out LoadedCanvasTool existing))
            {
                return existing;
            }
            if (!pluginManager.TryGetOrLoadPlugin(entry, out ICanvasToolPlugin plugin))
            {
                return null;
            }
            try
            {
                IReadOnlyList<CanvasToolAction> actions = plugin.CreateActions(viewportHost) ?? Array.Empty<CanvasToolAction>();
                var loaded = new LoadedCanvasTool
                {
                    Entry = entry,
                    Plugin = plugin,
                    Actions = actions
                };
                loadedCanvasTools[entry.Id] = loaded;
                plugin.OnImageChanged(BuildImageContextSnapshot());
                return loaded;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                IsolateCanvasToolFault(entry, ex);
                return null;
            }
        }

        private void ExecuteCanvasToolAction(PluginEntry entry, string actionId)
        {
            if (closing || currentImage == null)
            {
                return;
            }
            bool wasUnloaded = !loadedCanvasTools.ContainsKey(entry.Id);
            LoadedCanvasTool loaded = EnsureCanvasToolLoaded(entry);
            if (loaded == null)
            {
                return;
            }

            if (wasUnloaded)
            {
                RebuildCanvasToolEntries();
                UpdatePluginToolbarLayout();
            }

            CanvasToolAction action = loaded.Actions.FirstOrDefault(a =>
                string.Equals(a.ActionId, actionId, StringComparison.OrdinalIgnoreCase));
            if (action?.Execute == null)
            {
                return;
            }

            try
            {
                action.Execute();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                IsolateCanvasToolFault(entry, ex);
                return;
            }

            RefreshPluginInteractiveStates();
        }

        private void CanvasToolOverflowClicked(object sender, RoutedEventArgs e)
        {
            if (closing || currentImage == null)
            {
                return;
            }
            // Ensure plugins without static uiEntries are loaded when user explicitly opens the tool menu.
            bool loadedAny = false;
            foreach (PluginEntry entry in pluginManager.GetEnabledEntries(PluginKind.CanvasTool))
            {
                if (!loadedCanvasTools.ContainsKey(entry.Id) &&
                    (entry.Manifest?.UiEntries == null || entry.Manifest.UiEntries.Length == 0))
                {
                    if (EnsureCanvasToolLoaded(entry) != null)
                    {
                        loadedAny = true;
                    }
                }
            }
            if (loadedAny)
            {
                RebuildCanvasToolEntries();
                UpdatePluginToolbarLayout();
                RefreshPluginInteractiveStates();
            }

            var popup = new ContextMenu
            {
                Width = 220,
                FontFamily = FontFamily,
                FontSize = 13,
                Template = PictureMenu.Template,
                PlacementTarget = CanvasToolOverflowButton,
                Placement = PlacementMode.Bottom
            };
            var menuItemStyle = (Style)FindResource("PictureCommand");
            foreach (ToolbarActionBinding binding in toolbarActionBindings)
            {
                bool isToggle = binding.LiveAction?.IsToggle == true;
                bool isChecked = binding.LiveAction?.IsChecked == true;
                string label = binding.LiveAction?.Label ?? binding.MenuItem?.Header?.ToString() ?? binding.ActionId;
                var item = new MenuItem
                {
                    Style = menuItemStyle,
                    Header = isToggle && isChecked && !label.StartsWith("✓ ", StringComparison.Ordinal) ? "✓ " + label : label,
                    Tag = binding.MenuItem?.Tag,
                    IsEnabled = binding.ToolbarButton?.IsEnabled ?? (currentImage != null)
                };
                PluginEntry capturedEntry = binding.Entry;
                string capturedId = binding.ActionId;
                item.Click += (_, _) => ExecuteCanvasToolAction(capturedEntry, capturedId);
                popup.Items.Add(item);
            }
            if (popup.Items.Count > 0)
            {
                popup.IsOpen = true;
            }
        }

        private void ViewToolsSubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (closing) return;
            bool loadedAny = false;
            foreach (PluginEntry entry in pluginManager.GetEnabledEntries(PluginKind.CanvasTool))
            {
                if (!loadedCanvasTools.ContainsKey(entry.Id) &&
                    (entry.Manifest?.UiEntries == null || entry.Manifest.UiEntries.Length == 0))
                {
                    if (EnsureCanvasToolLoaded(entry) != null)
                    {
                        loadedAny = true;
                    }
                }
            }
            if (loadedAny)
            {
                RebuildCanvasToolEntries();
                UpdatePluginToolbarLayout();
            }
            RefreshPluginInteractiveStates();
        }

        private void RebuildExternalCommandMenu()
        {
            ExternalToolsMenu.Items.Clear();
            IReadOnlyList<PluginEntry> cmdPlugins = pluginManager.GetEnabledEntries(PluginKind.Command);
            var menuItemStyle = (Style)FindResource("PictureCommand");

            foreach (PluginEntry entry in cmdPlugins)
            {
                if (entry.Manifest?.Commands == null) continue;
                foreach (CliCommandManifest cmd in entry.Manifest.Commands)
                {
                    var item = new MenuItem
                    {
                        Style = menuItemStyle,
                        Header = cmd.Label,
                        CommandParameter = cmd.RequireImage
                    };
                    PluginEntry capturedEntry = entry;
                    CliCommandManifest capturedCmd = cmd;
                    item.Click += async (_, _) => await ExecuteCliCommandAsync(capturedEntry, capturedCmd);
                    ExternalToolsMenu.Items.Add(item);
                }
            }

            bool hasCommands = ExternalToolsMenu.Items.Count > 0;
            ExternalToolsSeparator.Visibility = hasCommands ? Visibility.Visible : Visibility.Collapsed;
            ExternalToolsMenu.Visibility = hasCommands ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task ExecuteCliCommandAsync(PluginEntry entry, CliCommandManifest command)
        {
            if (closing) return;
            string targetPath = currentPath;
            if (command.RequireImage && string.IsNullOrEmpty(targetPath))
            {
                ShowPluginNotice("当前未打开图片", 2000);
                return;
            }

            Cancel(ref cliCommandCts);
            cliCommandCts = new CancellationTokenSource();
            CancellationToken token = cliCommandCts.Token;

            try
            {
                CliCommandResult result = await CliPluginRunner.RunCommandAsync(
                    entry.PluginDirectory, command, targetPath, token);
                if (!closing && !string.IsNullOrEmpty(result.Message))
                {
                    ShowPluginNotice(result.Message, result.Success ? 2200 : 3200);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning("CLI command '{0}/{1}' threw: {2}", entry.Id, command.Id, ex.Message);
                if (!closing)
                {
                    ShowPluginNotice($"外部命令执行失败：{ex.Message}", 3200);
                }
            }
        }

        private void UpdatePluginToolbarLayout()
        {
            bool hasCanvasTools = pluginManager != null &&
                                  pluginManager.IsCatalogScanned &&
                                  pluginManager.GetEnabledEntries(PluginKind.CanvasTool).Count > 0;
            if (!hasCanvasTools)
            {
                CanvasToolToolbarHost.Visibility = Visibility.Collapsed;
                CanvasToolOverflowButton.Visibility = Visibility.Collapsed;
                CanvasToolSeparator.Visibility = Visibility.Collapsed;
                return;
            }

            CanvasToolOverflowButton.Content = ActualWidth < 580 ? "▾" : "视图工具 ▾";
            bool expand = ActualWidth >= CanvasToolExpandMinWidth && toolbarActionBindings.Count > 0;
            CanvasToolToolbarHost.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            CanvasToolOverflowButton.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
            CanvasToolSeparator.Visibility = ActualWidth < 580 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshPluginInteractiveStates()
        {
            bool hasImage = currentImage != null;
            bool isIdentity = Canvas.ViewTransform.IsIdentity;

            CanvasToolOverflowButton.IsEnabled = hasImage;
            ViewToolsMenu.IsEnabled = hasImage;

            foreach (ToolbarActionBinding binding in toolbarActionBindings)
            {
                bool isReset = binding.ActionId != null &&
                               binding.ActionId.IndexOf("reset", StringComparison.OrdinalIgnoreCase) >= 0;
                bool enabled = hasImage && (!isReset || !isIdentity);
                bool isToggle = binding.LiveAction?.IsToggle == true;
                bool isChecked = binding.LiveAction?.IsChecked == true;

                if (binding.ToolbarButton != null)
                {
                    binding.ToolbarButton.IsEnabled = enabled;
                    binding.ToolbarButton.Tag = isToggle && isChecked ? "Selected" : null;
                }
                if (binding.MenuItem != null)
                {
                    binding.MenuItem.IsEnabled = enabled;
                    if (binding.LiveAction != null)
                    {
                        binding.MenuItem.Header = isToggle && isChecked
                            ? "✓ " + binding.LiveAction.Label
                            : binding.LiveAction.Label;
                    }
                }
            }

            foreach (object obj in ExternalToolsMenu.Items)
            {
                if (obj is MenuItem item && item.CommandParameter is true)
                {
                    item.IsEnabled = !string.IsNullOrEmpty(currentPath);
                }
            }
        }

        private void OnCanvasViewTransformChanged()
        {
            RefreshPluginInteractiveStates();
        }

        private void OnPointerToolActiveChanged(string toolId, bool active, Cursor cursor)
        {
            if (active)
            {
                PluginEntry owner = FindCanvasToolOwner(toolId);
                if (activePointerPluginEntry != null && owner != null &&
                    !string.Equals(activePointerPluginEntry.Id, owner.Id, StringComparison.OrdinalIgnoreCase))
                {
                    DeactivatePointerTool();
                }
                activePointerToolId = toolId;
                activePointerPluginEntry = owner;
                Canvas.SetPointerToolMode(true, cursor ?? Cursors.Cross);
            }
            else if (string.IsNullOrEmpty(toolId) ||
                     string.Equals(activePointerToolId, toolId, StringComparison.OrdinalIgnoreCase))
            {
                activePointerToolId = null;
                activePointerPluginEntry = null;
                Canvas.SetPointerToolMode(false, null);
            }
            RefreshPluginInteractiveStates();
        }

        private void DeactivatePointerTool()
        {
            if (activePointerPluginEntry != null &&
                loadedCanvasTools.TryGetValue(activePointerPluginEntry.Id, out LoadedCanvasTool loaded))
            {
                try { loaded.Plugin.OnViewportEscape(); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    IsolateCanvasToolFault(loaded.Entry, ex);
                }
            }
            activePointerToolId = null;
            activePointerPluginEntry = null;
            Canvas.SetPointerToolMode(false, null);
        }

        private PluginEntry FindCanvasToolOwner(string toolId)
        {
            foreach (LoadedCanvasTool loaded in loadedCanvasTools.Values)
            {
                if (loaded.Actions != null && loaded.Actions.Any(a =>
                    string.Equals(a.ActionId, toolId, StringComparison.OrdinalIgnoreCase)))
                {
                    return loaded.Entry;
                }
            }
            return loadedCanvasTools.Values.FirstOrDefault()?.Entry;
        }

        private void OnCanvasPointerToolMouseMove(Point point)
        {
            if (!TryGetActivePointerTool(out LoadedCanvasTool loaded)) return;
            try
            {
                loaded.Plugin.OnViewportMouseMove(point);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                IsolateCanvasToolFault(loaded.Entry, ex);
            }
        }

        private bool OnCanvasPointerToolMouseLeftDown(Point point)
        {
            if (!TryGetActivePointerTool(out LoadedCanvasTool loaded)) return false;
            try
            {
                return loaded.Plugin.OnViewportMouseLeftDown(point);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                IsolateCanvasToolFault(loaded.Entry, ex);
                return false;
            }
        }

        private void OnCanvasPointerToolMouseLeave()
        {
            if (!TryGetActivePointerTool(out LoadedCanvasTool loaded)) return;
            try
            {
                loaded.Plugin.OnViewportMouseLeave();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                IsolateCanvasToolFault(loaded.Entry, ex);
            }
        }

        private bool HandlePluginEscape()
        {
            if (!Canvas.HasActivePointerTool)
            {
                return false;
            }
            bool handled = false;
            if (TryGetActivePointerTool(out LoadedCanvasTool loaded))
            {
                try
                {
                    handled = loaded.Plugin.OnViewportEscape();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    IsolateCanvasToolFault(loaded.Entry, ex);
                    return true;
                }
            }
            if (Canvas.HasActivePointerTool)
            {
                activePointerToolId = null;
                activePointerPluginEntry = null;
                Canvas.SetPointerToolMode(false, null);
                handled = true;
            }
            RefreshPluginInteractiveStates();
            return handled;
        }

        private bool TryGetActivePointerTool(out LoadedCanvasTool loaded)
        {
            loaded = null;
            if (activePointerPluginEntry != null &&
                loadedCanvasTools.TryGetValue(activePointerPluginEntry.Id, out loaded))
            {
                return true;
            }
            return false;
        }

        private void IsolateCanvasToolFault(PluginEntry entry, Exception ex)
        {
            Trace.TraceWarning("CanvasTool plugin '{0}' threw: {1}", entry?.Id, ex);
            if (entry != null)
            {
                loadedCanvasTools.Remove(entry.Id);
            }
            activePointerToolId = null;
            activePointerPluginEntry = null;
            Canvas.SetPointerToolMode(false, null);
            viewportHost?.ClearAllOverlays();
            if (entry != null)
            {
                pluginManager.MarkFaulted(entry, $"画布工具插件异常：{ex.Message}");
            }
            ShowPluginNotice($"画布工具插件异常，已自动隔离：{ex.Message}", 3200);
        }

        private void ShowPluginNotice(string message, int durationMs)
        {
            if (closing || string.IsNullOrEmpty(message))
            {
                return;
            }
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => ShowPluginNotice(message, durationMs)));
                return;
            }
            ShowNotice(message);
            if (durationMs > 0)
            {
                _ = DismissNoticeAfter(message, durationMs);
            }
        }

        private static Geometry TryParseGeometry(string pathData)
        {
            if (string.IsNullOrWhiteSpace(pathData))
            {
                return null;
            }
            try
            {
                Geometry g = Geometry.Parse(pathData);
                if (g.CanFreeze) g.Freeze();
                return g;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void MergeExtraCameraMetadata(ImageDetails details)
        {
            IDictionary<string, string> extra = currentImage?.ExtraCameraMetadata;
            if (extra == null || extra.Count == 0)
            {
                return;
            }
            foreach (var pair in extra)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    details.Camera[pair.Key] = pair.Value;
                }
            }
        }

        private void DisposePlugins()
        {
            Cancel(ref cliCommandCts);
            if (pluginManager != null)
            {
                pluginManager.CatalogChanged -= OnPluginCatalogChanged;
                pluginManager.SetNoticeCallback(null);
                pluginManager.Dispose();
            }
            loadedDetailPanels.Clear();
            loadedCanvasTools.Clear();
            viewportHost?.ClearAllOverlays();
        }
    }
}
