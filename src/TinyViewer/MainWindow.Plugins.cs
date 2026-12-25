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
        private PointerToolDeactivationReason? pendingPointerDeactivationReason;
        private readonly Dictionary<string, LoadedDetailPanel> loadedDetailPanels = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LoadedCanvasTool> loadedCanvasTools = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyList<HostMenuAction>> registeredHostMenuActions = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<ToolbarActionBinding> toolbarActionBindings = new();
        private readonly List<ContextMenuActionBinding> contextMenuActionBindings = new();
        private readonly List<LazyViewToolMenuItem> lazyViewToolMenuItems = new();
        private CancellationTokenSource cliCommandCts;

        internal PixelSelectionRect? ActiveSelectionRect => viewportHost?.ActiveSelectionRect;

        private sealed class ContextMenuActionBinding
        {
            public string OwnerId { get; set; }
            public HostMenuAction Action { get; set; }
            public MenuItem MenuItem { get; set; }
            public List<ContextMenuActionBinding> Children { get; set; }
        }

        private sealed class LazyViewToolMenuItem
        {
            public PluginEntry Entry { get; set; }
            public CanvasToolUiEntryManifest Manifest { get; set; }
            public MenuItem MenuItem { get; set; }
            public List<LazyViewToolMenuItem> Children { get; set; }
        }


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
                InteractivePluginOverlayLayer,
                BuildImageContextSnapshot,
                () => activePointerToolId,
                OnPointerToolActiveChanged,
                OnCanvasViewTransformChanged,
                CopySelectionToClipboardAsync,
                SaveSelectionAsAsync,
                ExtractSelectionPaletteAsync,
                () => PalettePluginService.IsPalettePluginEnabled(pluginManager),
                () =>
                {
                    if (!closing)
                    {
                        if (Dispatcher.CheckAccess())
                        {
                            RefreshPluginInteractiveStates();
                        }
                        else
                        {
                            Dispatcher.BeginInvoke(new Action(RefreshPluginInteractiveStates));
                        }
                    }
                });

            viewportHost.ActiveSelectionRectChanged += _ => RefreshQrScannerSelectionState();

            Canvas.PointerToolMouseMove += OnCanvasPointerToolMouseMove;
            Canvas.PointerToolMouseLeftDown += OnCanvasPointerToolMouseLeftDown;
            Canvas.PointerToolMouseLeftUp += OnCanvasPointerToolMouseLeftUp;
            Canvas.PointerToolMouseLeave += OnCanvasPointerToolMouseLeave;
            Canvas.PointerToolLostCapture += OnCanvasPointerToolLostCapture;
            Canvas.PointerToolRightClickCancel += OnCanvasPointerToolRightClickCancel;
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
                RefreshQrScannerAvailability();
                if (detailsOpen)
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
            RefreshQrScannerAvailability();
            if (detailsOpen)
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
                        DeactivatePointerTool(PointerToolDeactivationReason.PluginDisabled);
                    }
                    viewportHost?.ClearSelectionForOwner(id);
                    viewportHost?.ClearOverlaysForOwner(id);
                    registeredHostMenuActions.Remove("plugin:" + id);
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
            bool visible = detailsOpen;
            if (loadedDetailPanels.Count == 0)
            {
                return;
            }
            ImageContextSnapshot snapshot = BuildImageContextSnapshot();
            snapshot.CurrentFrameIndex = frameIndex;
            snapshot.IsAnimationPlaying = isPlaying;
            NotifyDetailPanels(visible, snapshot);
        }

        internal ImageOutputSnapshot CreateCurrentOutputSnapshot() =>
            ImageOutputSnapshot.Capture(
                currentPath,
                currentImage,
                currentImage?.IsAnimated == true ? animationFrame : 0,
                Canvas.ViewTransform,
                imageVersionCounter);

        private void NotifyPluginsImageChanged(bool reset)
        {
            imageVersionCounter++;
            if (reset)
            {
                DeactivatePointerTool(PointerToolDeactivationReason.ImageChanged);
                viewportHost?.SetActiveSelectionRectForOwner(null, null);
                viewportHost?.ClearAllOverlays();
                ResetQrScanner();
            }
            else
            {
                RefreshQrScannerUiState();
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
            bool detailsVisible = detailsOpen;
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
                RefreshQrScannerAvailability();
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
            if (closing || !detailsOpen)
            {
                return;
            }

            IReadOnlyList<PluginEntry> entries = pluginManager.GetEnabledEntries(PluginKind.DetailPanel);
            bool addedAny = false;
            foreach (PluginEntry entry in entries)
            {
                // B01 QR scanner is hosted in MainWindow's integrated QrScannerCard and loaded purely on-demand.
                if (string.Equals(entry.Id, QrScannerPluginService.QrScannerPluginId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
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
            RebuildGroupedContextMenus();
            RebuildExternalCommandMenu();
            UpdatePluginToolbarLayout();
            RefreshPluginInteractiveStates();
        }

        internal void RegisterHostMenuActions(string ownerId, IReadOnlyList<HostMenuAction> actions)
        {
            if (string.IsNullOrWhiteSpace(ownerId))
            {
                return;
            }
            if (actions == null || actions.Count == 0)
            {
                registeredHostMenuActions.Remove(ownerId);
            }
            else
            {
                registeredHostMenuActions[ownerId] = actions;
            }
            if (!closing)
            {
                RebuildGroupedContextMenus();
                RefreshPluginInteractiveStates();
            }
        }

        internal void UnregisterHostMenuActions(string ownerId)
        {
            if (string.IsNullOrWhiteSpace(ownerId))
            {
                return;
            }
            if (registeredHostMenuActions.Remove(ownerId) && !closing)
            {
                RebuildGroupedContextMenus();
                RefreshPluginInteractiveStates();
            }
        }

        private void PictureMenuOpened(object sender, RoutedEventArgs e)
        {
            RefreshStar(true);
            if (closing) return;
            RefreshPluginInteractiveStates();
        }

        private void RebuildGroupedContextMenus()
        {
            CopyMenu.Items.Clear();
            ExportMenu.Items.Clear();
            FileOrganizeMenu.Items.Clear();

            // Preserve CanvasTool items already mounted on ViewToolsMenu; remove only previous HostMenuAction items & separators.
            for (int i = ViewToolsMenu.Items.Count - 1; i >= 0; i--)
            {
                if ((ViewToolsMenu.Items[i] is MenuItem existing && existing.DataContext is ContextMenuActionBinding) ||
                    (ViewToolsMenu.Items[i] is Separator sep && Equals(sep.Tag, "ViewToolsHostSeparator")))
                {
                    ViewToolsMenu.Items.RemoveAt(i);
                }
            }
            contextMenuActionBindings.Clear();

            var menuItemStyle = (Style)FindResource("PictureCommand");
            var subMenuStyle = (Style)FindResource("PictureSubMenu");
            var allActions = new List<(string OwnerId, HostMenuAction Action)>();

            foreach (KeyValuePair<string, IReadOnlyList<HostMenuAction>> pair in registeredHostMenuActions)
            {
                if (pair.Value == null) continue;
                foreach (HostMenuAction action in pair.Value)
                {
                    if (action != null && !string.IsNullOrWhiteSpace(action.Label))
                    {
                        allActions.Add((pair.Key, action));
                    }
                }
            }

            bool addedViewToolsSeparator = false;
            foreach (var item in allActions
                .OrderBy(a => a.Action.Group)
                .ThenBy(a => a.Action.Order)
                .ThenBy(a => a.Action.ActionId, StringComparer.OrdinalIgnoreCase))
            {
                MenuItem targetGroup = item.Action.Group switch
                {
                    ContextMenuGroup.Copy => CopyMenu,
                    ContextMenuGroup.SaveAndExport => ExportMenu,
                    ContextMenuGroup.ViewTools => ViewToolsMenu,
                    ContextMenuGroup.FileOrganize => FileOrganizeMenu,
                    _ => ViewToolsMenu
                };

                if (targetGroup == ViewToolsMenu && !addedViewToolsSeparator && ViewToolsMenu.Items.Count > 0)
                {
                    ViewToolsMenu.Items.Add(new Separator { Tag = "ViewToolsHostSeparator" });
                    addedViewToolsSeparator = true;
                }

                ContextMenuActionBinding binding = BuildHostMenuItemBinding(item.OwnerId, item.Action, menuItemStyle, subMenuStyle);
                targetGroup.Items.Add(binding.MenuItem);
                contextMenuActionBindings.Add(binding);
            }

            RefreshGroupedContextMenuVisibility(BuildImageContextSnapshot());
        }

        private ContextMenuActionBinding BuildHostMenuItemBinding(
            string ownerId,
            HostMenuAction action,
            Style menuItemStyle,
            Style subMenuStyle)
        {
            Geometry iconGeometry = TryParseGeometry(action.IconPathData);
            bool hasChildren = action.Children != null && action.Children.Count > 0;
            var binding = new ContextMenuActionBinding
            {
                OwnerId = ownerId,
                Action = action
            };
            var menuItem = new MenuItem
            {
                Style = hasChildren ? subMenuStyle : menuItemStyle,
                Header = action.IsToggle && action.IsChecked ? "✓ " + action.Label : action.Label,
                Tag = iconGeometry,
                InputGestureText = action.InputGestureText ?? "",
                ToolTip = string.IsNullOrWhiteSpace(action.ToolTip) ? null : action.ToolTip,
                DataContext = binding
            };

            if (hasChildren)
            {
                binding.Children = new List<ContextMenuActionBinding>(action.Children.Count);
                foreach (HostMenuAction childAction in action.Children)
                {
                    if (childAction == null || string.IsNullOrWhiteSpace(childAction.Label)) continue;
                    ContextMenuActionBinding childBinding = BuildHostMenuItemBinding(ownerId, childAction, menuItemStyle, subMenuStyle);
                    menuItem.Items.Add(childBinding.MenuItem);
                    binding.Children.Add(childBinding);
                }
            }
            else
            {
                HostMenuAction capturedAction = action;
                string capturedOwner = ownerId;
                menuItem.Click += (_, _) => ExecuteHostMenuAction(capturedOwner, capturedAction);
            }

            binding.MenuItem = menuItem;
            return binding;
        }

        private void ExecuteHostMenuAction(string ownerId, HostMenuAction action)
        {
            if (closing || action?.Execute == null)
            {
                return;
            }
            if (action.RequiresImage && currentImage == null)
            {
                return;
            }
            try
            {
                action.Execute();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning("Host menu action '{0}/{1}' threw: {2}", ownerId, action.ActionId, ex);
                ShowPluginNotice($"操作执行失败：{ex.Message}", 3200);
            }
            RefreshPluginInteractiveStates();
        }

        private void RefreshGroupedContextMenuVisibility(ImageContextSnapshot snapshot)
        {
            bool hasImage = currentImage != null;
            bool isAnimated = currentImage?.IsAnimated == true;

            foreach (ContextMenuActionBinding binding in contextMenuActionBindings)
            {
                RefreshContextMenuBinding(binding, snapshot, hasImage, isAnimated);
            }

            UpdateGroupMenuVisibility(CopyMenu);
            UpdateGroupMenuVisibility(ExportMenu);
            UpdateGroupMenuVisibility(ViewToolsMenu);
            UpdateGroupMenuVisibility(FileOrganizeMenu);
        }

        private static void RefreshContextMenuBinding(
            ContextMenuActionBinding binding,
            ImageContextSnapshot snapshot,
            bool hasImage,
            bool isAnimated)
        {
            HostMenuAction action = binding.Action;
            bool visible = (!action.AnimatedOnly || isAnimated) &&
                           (action.IsVisiblePredicate == null || SafeEvaluatePredicate(action.IsVisiblePredicate, snapshot, fallback: true));
            bool enabled = (!action.RequiresImage || hasImage) &&
                           (action.IsEnabledPredicate == null || SafeEvaluatePredicate(action.IsEnabledPredicate, snapshot, fallback: true));

            if (binding.Children != null && binding.Children.Count > 0)
            {
                bool anyChildVisible = false;
                bool anyChildEnabled = false;
                foreach (ContextMenuActionBinding child in binding.Children)
                {
                    RefreshContextMenuBinding(child, snapshot, hasImage, isAnimated);
                    if (child.MenuItem.Visibility == Visibility.Visible)
                    {
                        anyChildVisible = true;
                        if (child.MenuItem.IsEnabled)
                        {
                            anyChildEnabled = true;
                        }
                    }
                }
                visible = visible && anyChildVisible;
                enabled = enabled && anyChildEnabled;
            }

            binding.MenuItem.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            binding.MenuItem.IsEnabled = enabled;
            binding.MenuItem.Header = action.IsToggle && action.IsChecked
                ? "✓ " + action.Label
                : action.Label;
        }

        private static void UpdateGroupMenuVisibility(MenuItem groupMenu)
        {
            bool anyVisible = false;
            bool anyEnabled = false;
            foreach (object obj in groupMenu.Items)
            {
                if (obj is MenuItem child && child.Visibility == Visibility.Visible)
                {
                    anyVisible = true;
                    if (child.IsEnabled)
                    {
                        anyEnabled = true;
                    }
                }
            }
            groupMenu.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;
            groupMenu.IsEnabled = anyEnabled;
        }

        private static bool SafeEvaluatePredicate(Func<ImageContextSnapshot, bool> predicate, ImageContextSnapshot snapshot, bool fallback)
        {
            try
            {
                return predicate(snapshot);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private void RebuildCanvasToolEntries()
        {
            CanvasToolToolbarHost.Children.Clear();
            ViewToolsMenu.Items.Clear();
            toolbarActionBindings.Clear();
            lazyViewToolMenuItems.Clear();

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
            var subMenuStyle = (Style)FindResource("PictureSubMenu");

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
                    bool addedLazySeparator = false;
                    foreach (CanvasToolUiEntryManifest ui in entry.Manifest.UiEntries)
                    {
                        if (ui.ShowInToolbar && (ui.Children == null || ui.Children.Length == 0))
                        {
                            AddCanvasToolBinding(entry, ui.ActionId, ui.Label, ui.ToolTip, ui.IconPathData,
                                ui.IsToggle, ui.DefaultChecked, null, toolbarButtonStyle, menuItemStyle);
                        }
                        else
                        {
                            if (!addedLazySeparator && ViewToolsMenu.Items.Count > 0)
                            {
                                ViewToolsMenu.Items.Add(new Separator());
                                addedLazySeparator = true;
                            }
                            LazyViewToolMenuItem lazy = BuildLazyViewToolMenuItem(entry, ui, menuItemStyle, subMenuStyle);
                            ViewToolsMenu.Items.Add(lazy.MenuItem);
                            lazyViewToolMenuItems.Add(lazy);
                        }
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
                            RebuildGroupedContextMenus();
                            UpdatePluginToolbarLayout();
                            RefreshPluginInteractiveStates();
                        }
                    };
                    ViewToolsMenu.Items.Add(placeholder);
                }
            }

            ViewToolsMenu.Visibility = ViewToolsMenu.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private LazyViewToolMenuItem BuildLazyViewToolMenuItem(
            PluginEntry entry,
            CanvasToolUiEntryManifest ui,
            Style menuItemStyle,
            Style subMenuStyle)
        {
            Geometry iconGeometry = TryParseGeometry(ui.IconPathData);
            bool hasChildren = ui.Children != null && ui.Children.Length > 0;
            var item = new MenuItem
            {
                Style = hasChildren ? subMenuStyle : menuItemStyle,
                Header = ui.IsToggle && ui.DefaultChecked ? "✓ " + ui.Label : ui.Label,
                Tag = iconGeometry,
                ToolTip = string.IsNullOrWhiteSpace(ui.ToolTip) ? null : ui.ToolTip
            };

            var record = new LazyViewToolMenuItem
            {
                Entry = entry,
                Manifest = ui,
                MenuItem = item
            };

            if (hasChildren)
            {
                record.Children = new List<LazyViewToolMenuItem>(ui.Children.Length);
                foreach (CanvasToolUiEntryManifest child in ui.Children)
                {
                    LazyViewToolMenuItem childRecord = BuildLazyViewToolMenuItem(entry, child, menuItemStyle, subMenuStyle);
                    item.Items.Add(childRecord.MenuItem);
                    record.Children.Add(childRecord);
                }
            }
            else
            {
                PluginEntry capturedEntry = entry;
                string capturedId = ui.ActionId;
                item.Click += (_, _) => ExecuteCanvasToolAction(capturedEntry, capturedId);
            }

            return record;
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
                IImageViewportHost2 scopedViewport = viewportHost.CreateScopedHost(entry.Id);
                IReadOnlyList<CanvasToolAction> actions = plugin.CreateActions(scopedViewport) ?? Array.Empty<CanvasToolAction>();
                var loaded = new LoadedCanvasTool
                {
                    Entry = entry,
                    Plugin = plugin,
                    Actions = actions
                };
                loadedCanvasTools[entry.Id] = loaded;
                if (plugin is IHostMenuActionProvider menuProvider)
                {
                    IReadOnlyList<HostMenuAction> menuActions = menuProvider.CreateMenuActions(scopedViewport);
                    if (menuActions != null && menuActions.Count > 0)
                    {
                        registeredHostMenuActions["plugin:" + entry.Id] = menuActions;
                        RebuildGroupedContextMenus();
                    }
                }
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
                RebuildGroupedContextMenus();
                UpdatePluginToolbarLayout();
            }

            CanvasToolAction action = loaded.Actions.FirstOrDefault(a =>
                string.Equals(a.ActionId, actionId, StringComparison.OrdinalIgnoreCase));
            if (action?.Execute != null)
            {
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
                return;
            }

            if (registeredHostMenuActions.TryGetValue("plugin:" + entry.Id, out IReadOnlyList<HostMenuAction> hostActions))
            {
                HostMenuAction menuAction = FindHostMenuActionRecursive(hostActions, actionId);
                if (menuAction?.Execute != null)
                {
                    ExecuteHostMenuAction("plugin:" + entry.Id, menuAction);
                    return;
                }
            }

            RefreshPluginInteractiveStates();
        }

        private static HostMenuAction FindHostMenuActionRecursive(IReadOnlyList<HostMenuAction> actions, string actionId)
        {
            if (actions == null || string.IsNullOrEmpty(actionId)) return null;
            foreach (HostMenuAction action in actions)
            {
                if (action == null) continue;
                if (string.Equals(action.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
                {
                    return action;
                }
                if (action.Children != null && action.Children.Count > 0)
                {
                    HostMenuAction found = FindHostMenuActionRecursive(action.Children, actionId);
                    if (found != null) return found;
                }
            }
            return null;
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
                Width = 240,
                FontFamily = FontFamily,
                FontSize = 13,
                Template = PictureMenu.Template,
                PlacementTarget = CanvasToolOverflowButton,
                Placement = PlacementMode.Bottom
            };
            var menuItemStyle = (Style)FindResource("PictureCommand");
            var subMenuStyle = (Style)FindResource("PictureSubMenu");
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

            bool hasExtendedViewTools = false;
            foreach (ContextMenuActionBinding binding in contextMenuActionBindings)
            {
                if (binding.Action.Group == ContextMenuGroup.ViewTools && binding.MenuItem.Visibility == Visibility.Visible)
                {
                    if (!hasExtendedViewTools && popup.Items.Count > 0)
                    {
                        popup.Items.Add(new Separator());
                        hasExtendedViewTools = true;
                    }
                    popup.Items.Add(CloneContextMenuBindingForOverflow(binding, menuItemStyle, subMenuStyle));
                }
            }
            foreach (LazyViewToolMenuItem lazy in lazyViewToolMenuItems)
            {
                if (!hasExtendedViewTools && popup.Items.Count > 0)
                {
                    popup.Items.Add(new Separator());
                    hasExtendedViewTools = true;
                }
                popup.Items.Add(BuildLazyViewToolMenuItem(lazy.Entry, lazy.Manifest, menuItemStyle, subMenuStyle).MenuItem);
            }

            if (popup.Items.Count > 0)
            {
                popup.IsOpen = true;
            }
        }

        private MenuItem CloneContextMenuBindingForOverflow(
            ContextMenuActionBinding binding,
            Style menuItemStyle,
            Style subMenuStyle)
        {
            bool hasChildren = binding.Children != null && binding.Children.Count > 0;
            var item = new MenuItem
            {
                Style = hasChildren ? subMenuStyle : menuItemStyle,
                Header = binding.MenuItem.Header,
                Tag = binding.MenuItem.Tag,
                IsEnabled = binding.MenuItem.IsEnabled,
                Visibility = binding.MenuItem.Visibility
            };
            if (hasChildren)
            {
                foreach (ContextMenuActionBinding child in binding.Children)
                {
                    item.Items.Add(CloneContextMenuBindingForOverflow(child, menuItemStyle, subMenuStyle));
                }
            }
            else
            {
                string ownerId = binding.OwnerId;
                HostMenuAction action = binding.Action;
                item.Click += (_, _) => ExecuteHostMenuAction(ownerId, action);
            }
            return item;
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

            double width = ToolbarGrid.ActualWidth;
            CanvasToolOverflowButton.Content = width < 580 ? null : "视图工具 ▾";
            CanvasToolOverflowButton.CommandParameter = width < 580 ? FindResource("tools") : null;
            bool expand = ActualWidth >= CanvasToolExpandMinWidth && toolbarActionBindings.Count > 0;
            CanvasToolToolbarHost.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            CanvasToolOverflowButton.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
            CanvasToolSeparator.Visibility = width < 580 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshPluginInteractiveStates()
        {
            bool hasImage = currentImage != null;
            bool isIdentity = Canvas.ViewTransform.IsIdentity;

            CanvasToolOverflowButton.IsEnabled = hasImage;
            if (Canvas.HasActivePointerTool) HideArrows();
            CanvasToolOverflowButton.Tag = Canvas.HasActivePointerTool ? "Selected" : null;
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

            foreach (LazyViewToolMenuItem lazy in lazyViewToolMenuItems)
            {
                SetLazyMenuEnabledRecursive(lazy, hasImage);
            }

            foreach (object obj in ExternalToolsMenu.Items)
            {
                if (obj is MenuItem item && item.CommandParameter is true)
                {
                    item.IsEnabled = !string.IsNullOrEmpty(currentPath);
                }
            }

            RefreshGroupedContextMenuVisibility(BuildImageContextSnapshot());
        }

        private static void SetLazyMenuEnabledRecursive(LazyViewToolMenuItem item, bool enabled)
        {
            item.MenuItem.IsEnabled = enabled;
            if (item.Children != null)
            {
                foreach (LazyViewToolMenuItem child in item.Children)
                {
                    SetLazyMenuEnabledRecursive(child, enabled);
                }
            }
        }

        private void OnCanvasViewTransformChanged()
        {
            RefreshPluginInteractiveStates();
        }

        private void OnPointerToolActiveChanged(string ownerId, string toolId, bool active, Cursor cursor)
        {
            if (active)
            {
                PluginEntry owner = ResolveCanvasToolOwner(ownerId, toolId);
                if (!string.IsNullOrEmpty(activePointerToolId) &&
                    !string.Equals(activePointerToolId, toolId, StringComparison.OrdinalIgnoreCase))
                {
                    DeactivatePointerTool(PointerToolDeactivationReason.SwitchedTool);
                }
                activePointerToolId = toolId;
                activePointerPluginEntry = owner;
                Canvas.SetPointerToolMode(true, cursor ?? Cursors.Cross);
                HideArrows();
            }
            else if (string.IsNullOrEmpty(toolId) ||
                     string.Equals(activePointerToolId, toolId, StringComparison.OrdinalIgnoreCase))
            {
                string previousToolId = activePointerToolId;
                PluginEntry previousEntry = activePointerPluginEntry;
                activePointerToolId = null;
                activePointerPluginEntry = null;
                Canvas.SetPointerToolMode(false, null);
                NotifyPointerToolDeactivated(
                    previousEntry,
                    previousToolId,
                    pendingPointerDeactivationReason ?? PointerToolDeactivationReason.Requested);
            }
            RefreshPluginInteractiveStates();
        }

        private void DeactivatePointerTool(PointerToolDeactivationReason reason = PointerToolDeactivationReason.Requested)
        {
            string previousToolId = activePointerToolId;
            PluginEntry previousEntry = activePointerPluginEntry;
            activePointerToolId = null;
            activePointerPluginEntry = null;
            Canvas.SetPointerToolMode(false, null);

            if (previousEntry != null &&
                loadedCanvasTools.TryGetValue(previousEntry.Id, out LoadedCanvasTool loaded))
            {
                try
                {
                    loaded.Plugin.OnViewportEscape();
                    if (loaded.Plugin is ICanvasPointerToolPlugin pointerPlugin)
                    {
                        pointerPlugin.OnPointerToolDeactivated(previousToolId, reason);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    IsolateCanvasToolFault(loaded.Entry, ex);
                }
            }
        }

        private void NotifyPointerToolDeactivated(PluginEntry entry, string toolId, PointerToolDeactivationReason reason)
        {
            if (entry == null || string.IsNullOrEmpty(toolId) ||
                !loadedCanvasTools.TryGetValue(entry.Id, out LoadedCanvasTool loaded))
            {
                return;
            }
            if (loaded.Plugin is ICanvasPointerToolPlugin pointerPlugin)
            {
                try
                {
                    pointerPlugin.OnPointerToolDeactivated(toolId, reason);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    IsolateCanvasToolFault(loaded.Entry, ex);
                }
            }
        }

        private PluginEntry ResolveCanvasToolOwner(string ownerId, string toolId)
        {
            if (!string.IsNullOrWhiteSpace(ownerId) &&
                loadedCanvasTools.TryGetValue(ownerId, out LoadedCanvasTool direct))
            {
                return direct.Entry;
            }
            return FindCanvasToolOwner(toolId);
        }

        private PluginEntry FindCanvasToolOwner(string toolId)
        {
            if (!string.IsNullOrWhiteSpace(toolId))
            {
                foreach (LoadedCanvasTool loaded in loadedCanvasTools.Values)
                {
                    if (loaded.Actions != null && loaded.Actions.Any(a =>
                        string.Equals(a.ActionId, toolId, StringComparison.OrdinalIgnoreCase)))
                    {
                        return loaded.Entry;
                    }
                }
                foreach (LoadedCanvasTool loaded in loadedCanvasTools.Values)
                {
                    if (string.Equals(loaded.Entry.Id, toolId, StringComparison.OrdinalIgnoreCase) ||
                        toolId.StartsWith(loaded.Entry.Id + ".", StringComparison.OrdinalIgnoreCase))
                    {
                        return loaded.Entry;
                    }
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

        private bool OnCanvasPointerToolMouseLeftUp(Point point)
        {
            if (!TryGetActivePointerTool(out LoadedCanvasTool loaded)) return false;
            if (loaded.Plugin is not ICanvasPointerToolPlugin pointerPlugin) return false;
            try
            {
                return pointerPlugin.OnViewportMouseLeftUp(point);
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

        private void OnCanvasPointerToolLostCapture()
        {
            if (!TryGetActivePointerTool(out LoadedCanvasTool loaded)) return;
            if (loaded.Plugin is not ICanvasPointerToolPlugin pointerPlugin) return;
            try
            {
                pointerPlugin.OnViewportLostCapture();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                IsolateCanvasToolFault(loaded.Entry, ex);
            }
        }

        private bool OnCanvasPointerToolRightClickCancel() =>
            HandlePluginEscape(PointerToolDeactivationReason.RightClick);

        private bool HandlePluginEscape(PointerToolDeactivationReason reason = PointerToolDeactivationReason.EscapeKey)
        {
            if (!Canvas.HasActivePointerTool)
            {
                return false;
            }
            string previousToolId = activePointerToolId;
            PluginEntry previousEntry = activePointerPluginEntry;
            bool handled = false;
            PointerToolDeactivationReason? previousPending = pendingPointerDeactivationReason;
            pendingPointerDeactivationReason = reason;
            try
            {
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
                    NotifyPointerToolDeactivated(previousEntry, previousToolId, reason);
                    handled = true;
                }
            }
            finally
            {
                pendingPointerDeactivationReason = previousPending;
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
                registeredHostMenuActions.Remove("plugin:" + entry.Id);
                viewportHost?.ClearSelectionForOwner(entry.Id);
                viewportHost?.ClearOverlaysForOwner(entry.Id);
            }
            else
            {
                viewportHost?.SetActiveSelectionRectForOwner(null, null);
                viewportHost?.ClearAllOverlays();
            }
            activePointerToolId = null;
            activePointerPluginEntry = null;
            Canvas.SetPointerToolMode(false, null);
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
                bool isErrorLike = message.Contains("失败") || message.Contains("无法") || message.Contains("异常");
                int effectiveMs = isErrorLike ? durationMs : AppSettings.Current.NoticeDurationMs;
                _ = DismissNoticeAfter(message, effectiveMs);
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
            DeactivatePointerTool(PointerToolDeactivationReason.WindowClosing);
            Cancel(ref cliCommandCts);
            if (pluginManager != null)
            {
                pluginManager.CatalogChanged -= OnPluginCatalogChanged;
                pluginManager.SetNoticeCallback(null);
                pluginManager.Dispose();
            }
            loadedDetailPanels.Clear();
            loadedCanvasTools.Clear();
            registeredHostMenuActions.Clear();
            viewportHost?.Detach();
        }
    }
}
