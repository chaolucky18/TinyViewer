using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.CanvasTools
{
    public sealed class CanvasToolsPlugin : ICanvasToolPlugin, ICanvasPointerToolPlugin, IHostMenuActionProvider
    {
        public const string PluginId = "tinyviewer.canvas-tools";

        public const string EyedropperToolId = "tinyviewer.canvas-tools.eyedropper";
        public const string MeasureToolId = "tinyviewer.canvas-tools.measure";
        public const string SelectionToolId = "tinyviewer.canvas-tools.selection";

        public const string EyedropperOverlayKey = "tinyviewer.canvas-tools.eyedropper-overlay";
        public const string MeasureOverlayKey = "tinyviewer.canvas-tools.measure-overlay";
        public const string MeasureBarOverlayKey = "tinyviewer.canvas-tools.measure-bar";
        public const string SelectionOverlayKey = "tinyviewer.canvas-tools.selection-overlay";
        public const string SelectionBarOverlayKey = "tinyviewer.canvas-tools.selection-bar";
        public const string SelectionPaletteOverlayKey = "tinyviewer.canvas-tools.selection-palette";
        public const string PixelGridOverlayKey = "tinyviewer.canvas-tools.pixel-grid";
        public const string CompositionGuideOverlayKey = "tinyviewer.canvas-tools.composition-guide";

        private const string RotateCcwIcon = "M3 12a9 9 0 1 0 3-6.7L3 8M3 3v5h5";
        private const string RotateCwIcon = "M21 12a9 9 0 1 1-3-6.7L21 8M21 3v5h-5";
        private const string FlipHorizontalIcon = "M12 3v18M8 7L3 12l5 5V7ZM16 7l5 5-5 5V7Z";
        private const string FlipVerticalIcon = "M3 12h18M7 8l5-5 5 5H7ZM7 16l5 5 5-5H7Z";
        private const string EyedropperIcon = "M19.5 4.5a2.1 2.1 0 0 0-3 0L13 8l-1.5-1.5L10 8l1.5 1.5L4 17v3h3l7.5-7.5L16 14l1.5-1.5L16 11l3.5-3.5a2.1 2.1 0 0 0 0-3Z";
        private const string ResetTransformIcon = "M4 12a8 8 0 1 1 2.3 5.6M4 7v5h5";
        private const string MeasureIcon = "M3 17L17 3l4 4L7 21H3v-4ZM14 6l2 2M11 9l2 2M8 12l2 2";
        private const string SelectionIcon = "M4 8V4h4M16 4h4v4M4 16v4h4M16 20h4v-4M9 4h6M9 20h6M4 9v6M20 9v6";
        private const string PixelGridIcon = "M3 3h18v18H3ZM9 3v18M15 3v18M3 9h18M3 15h18";
        private const string CompositionGuideIcon = "M3 3h18v18H3ZM12 3v18M3 12h18";

        private enum ActivePointerTool
        {
            None = 0,
            Eyedropper = 1,
            Measure = 2,
            Selection = 3
        }

        private IPluginHostContext host;
        private IImageViewportHost viewport;
        private IImageViewportHost2 viewport2;
        private IViewportSelectionServices selectionServices;

        private CanvasToolAction eyedropperAction;
        private HostMenuAction measureMenuAction;
        private HostMenuAction selectionMenuAction;
        private HostMenuAction pixelGridMenuAction;
        private HostMenuAction guideOffMenuAction;
        private HostMenuAction guideThirdsMenuAction;
        private HostMenuAction guideCenterMenuAction;
        private HostMenuAction guideGoldenMenuAction;

        private ActivePointerTool activeTool = ActivePointerTool.None;
        private string lastImageFilePath;
        private bool disposed;

        // Eyedropper state
        private ColorPickerOverlay overlay;
        private bool overlayAttached;
        private int sampledX, sampledY;

        // A05 Measure state
        private MeasureOverlay measureOverlay;
        private MeasureActionBar measureBar;
        private bool measureOverlaysAttached;
        private bool hasMeasurement;
        private int measureStartX, measureStartY, measureEndX, measureEndY;
        private bool hasMeasureCursor;
        private int measureCursorX, measureCursorY;
        private Point measureCursorViewportPoint;
        private int measureDragHandle; // 0 = none, 1 = start, 2 = end
        private MeasurementSnapshot currentMeasurement = new();

        // A06 Selection state
        private SelectionOverlay selectionOverlay;
        private SelectionActionBar selectionBar;
        private SelectionPalettePopup palettePopup;
        private bool selectionOverlayAttached;
        private bool selectionBarAttached;
        private bool palettePopupAttached;
        private bool selectionDragging;
        private Point selectionDragStartDisplay;
        private PixelSelectionRect currentSelection = PixelSelectionRect.Empty;
        private CancellationTokenSource paletteCts;

        // B07 Pixel Grid state (default off)
        private PixelGridOverlay pixelGridOverlay;
        private bool isPixelGridEnabled;
        private bool pixelGridAttached;

        // B08 Composition Guide state (default off)
        private CompositionGuideOverlay compositionGuideOverlay;
        private CompositionGuideMode guideMode = CompositionGuideMode.Off;
        private bool compositionGuideAttached;

        public CanvasToolsPlugin()
        {
        }

        public string Id => PluginId;
        public bool IsEyedropperActive => activeTool == ActivePointerTool.Eyedropper;
        public bool IsMeasureActive => activeTool == ActivePointerTool.Measure;
        public bool IsSelectionActive => activeTool == ActivePointerTool.Selection;
        public bool IsPixelGridEnabled => isPixelGridEnabled;
        public CompositionGuideMode GuideMode => guideMode;

        public ColorPickerOverlay Overlay => overlay;
        public MeasureOverlay MeasureOverlayControl => measureOverlay;
        public MeasureActionBar MeasureBarControl => measureBar;
        public MeasurementSnapshot CurrentMeasurement => currentMeasurement;
        public SelectionOverlay SelectionOverlayControl => selectionOverlay;
        public SelectionActionBar SelectionBarControl => selectionBar;
        public SelectionPalettePopup PalettePopupControl => palettePopup;
        public PixelSelectionRect CurrentSelection => currentSelection;
        public PixelGridOverlay PixelGridControl => pixelGridOverlay;
        public CompositionGuideOverlay CompositionGuideControl => compositionGuideOverlay;

        public void Initialize(IPluginHostContext hostContext)
        {
            host = hostContext;
        }

        public IReadOnlyList<CanvasToolAction> CreateActions(IImageViewportHost viewportHost)
        {
            BindViewport(viewportHost);

            eyedropperAction = new CanvasToolAction
            {
                ActionId = "eyedropper",
                Label = "像素取色器",
                ToolTip = "像素取色器（左键复制 #RRGGBB，右键或 Esc 退出）",
                IconPathData = EyedropperIcon,
                IsToggle = true,
                IsChecked = IsEyedropperActive,
                Execute = ToggleEyedropper
            };

            return Array.AsReadOnly(new[]
            {
                new CanvasToolAction
                {
                    ActionId = "rotate-ccw",
                    Label = "逆时针旋转 90°",
                    ToolTip = "逆时针旋转 90°（仅视图）",
                    IconPathData = RotateCcwIcon,
                    IsToggle = false,
                    Execute = RotateCounterClockwise
                },
                new CanvasToolAction
                {
                    ActionId = "rotate-cw",
                    Label = "顺时针旋转 90°",
                    ToolTip = "顺时针旋转 90°（仅视图）",
                    IconPathData = RotateCwIcon,
                    IsToggle = false,
                    Execute = RotateClockwise
                },
                new CanvasToolAction
                {
                    ActionId = "flip-horizontal",
                    Label = "水平翻转",
                    ToolTip = "水平翻转（仅视图）",
                    IconPathData = FlipHorizontalIcon,
                    IsToggle = false,
                    Execute = FlipHorizontal
                },
                new CanvasToolAction
                {
                    ActionId = "flip-vertical",
                    Label = "垂直翻转",
                    ToolTip = "垂直翻转（仅视图）",
                    IconPathData = FlipVerticalIcon,
                    IsToggle = false,
                    Execute = FlipVertical
                },
                eyedropperAction,
                new CanvasToolAction
                {
                    ActionId = "reset-transform",
                    Label = "重置视图变换",
                    ToolTip = "重置旋转与翻转",
                    IconPathData = ResetTransformIcon,
                    IsToggle = false,
                    Execute = ResetTransform
                }
            });
        }

        public IReadOnlyList<HostMenuAction> CreateMenuActions(IImageViewportHost viewportHost)
        {
            BindViewport(viewportHost);

            measureMenuAction = new HostMenuAction
            {
                ActionId = "measure",
                Group = ContextMenuGroup.ViewTools,
                Label = "像素测量",
                ToolTip = "测量两点原图像素距离、角度与矩形尺寸（Esc 退出）",
                IconPathData = MeasureIcon,
                Order = 10,
                RequiresImage = true,
                IsToggle = true,
                IsChecked = IsMeasureActive,
                Execute = ToggleMeasure
            };

            selectionMenuAction = new HostMenuAction
            {
                ActionId = "selection",
                Group = ContextMenuGroup.ViewTools,
                Label = "选区截图",
                ToolTip = "框选图像区域进行原分辨率复制、另存、放大或提取主色（Esc 退出）",
                IconPathData = SelectionIcon,
                Order = 20,
                RequiresImage = true,
                IsToggle = true,
                IsChecked = IsSelectionActive,
                Execute = ToggleSelection
            };

            pixelGridMenuAction = new HostMenuAction
            {
                ActionId = "pixel-grid",
                Group = ContextMenuGroup.ViewTools,
                Label = "像素网格",
                ToolTip = "放大至每原图像素 ≥ 8 屏幕像素时显示精确像素网格",
                IconPathData = PixelGridIcon,
                Order = 30,
                RequiresImage = true,
                IsToggle = true,
                IsChecked = isPixelGridEnabled,
                Execute = TogglePixelGrid
            };

            guideOffMenuAction = new HostMenuAction
            {
                ActionId = "guide-off",
                Group = ContextMenuGroup.ViewTools,
                Label = "关闭",
                Order = 1,
                RequiresImage = true,
                IsToggle = true,
                IsChecked = guideMode == CompositionGuideMode.Off,
                Execute = () => SetGuideMode(CompositionGuideMode.Off)
            };

            guideThirdsMenuAction = new HostMenuAction
            {
                ActionId = "guide-thirds",
                Group = ContextMenuGroup.ViewTools,
                Label = "九宫格",
                Order = 2,
                RequiresImage = true,
                IsToggle = true,
                IsChecked = guideMode == CompositionGuideMode.RuleOfThirds,
                Execute = () => SetGuideMode(CompositionGuideMode.RuleOfThirds)
            };

            guideCenterMenuAction = new HostMenuAction
            {
                ActionId = "guide-center",
                Group = ContextMenuGroup.ViewTools,
                Label = "中心线",
                Order = 3,
                RequiresImage = true,
                IsToggle = true,
                IsChecked = guideMode == CompositionGuideMode.CenterLines,
                Execute = () => SetGuideMode(CompositionGuideMode.CenterLines)
            };

            guideGoldenMenuAction = new HostMenuAction
            {
                ActionId = "guide-golden",
                Group = ContextMenuGroup.ViewTools,
                Label = "黄金分割线",
                Order = 4,
                RequiresImage = true,
                IsToggle = true,
                IsChecked = guideMode == CompositionGuideMode.GoldenRatio,
                Execute = () => SetGuideMode(CompositionGuideMode.GoldenRatio)
            };

            var guideSubMenu = new HostMenuAction
            {
                ActionId = "composition-guide",
                Group = ContextMenuGroup.ViewTools,
                Label = "构图辅助线",
                ToolTip = "在图像内容边界内叠加构图参考线",
                IconPathData = CompositionGuideIcon,
                Order = 40,
                RequiresImage = true,
                Children = Array.AsReadOnly(new[]
                {
                    guideOffMenuAction,
                    guideThirdsMenuAction,
                    guideCenterMenuAction,
                    guideGoldenMenuAction
                })
            };

            return Array.AsReadOnly(new[]
            {
                measureMenuAction,
                selectionMenuAction,
                pixelGridMenuAction,
                guideSubMenu
            });
        }

        private void BindViewport(IImageViewportHost viewportHost)
        {
            if (ReferenceEquals(viewport, viewportHost))
            {
                return;
            }
            if (viewport2 != null)
            {
                viewport2.ViewportChanged -= OnViewportChanged;
                viewport2.ViewTransformChanged -= OnViewTransformChanged;
            }

            viewport = viewportHost;
            viewport2 = viewportHost as IImageViewportHost2;
            selectionServices = viewportHost as IViewportSelectionServices;

            if (viewport2 != null)
            {
                viewport2.ViewportChanged += OnViewportChanged;
                viewport2.ViewTransformChanged += OnViewTransformChanged;
            }
        }

        public void OnImageChanged(ImageContextSnapshot snapshot)
        {
            if (disposed)
            {
                return;
            }

            string nextPath = snapshot?.FilePath;
            bool hasImage = viewport != null && viewport.HasImage && !string.IsNullOrEmpty(nextPath);
            bool imageSwitched = !hasImage || !string.Equals(lastImageFilePath, nextPath, StringComparison.OrdinalIgnoreCase);
            lastImageFilePath = hasImage ? nextPath : null;

            if (imageSwitched)
            {
                // Real image switch or empty window: clear transient pointer tools & selection state.
                if (activeTool != ActivePointerTool.None)
                {
                    DeactivateActivePointerTool(notifyHost: true);
                }
                else
                {
                    DetachEyedropperOverlay();
                    CleanupMeasureOverlays();
                    CleanupSelectionOverlays(clearHostSelection: true);
                }

                // Host ClearAllOverlays() cleared PluginOverlayLayer on reset; mark persistent overlays detached so we re-attach cleanly.
                pixelGridAttached = false;
                compositionGuideAttached = false;
            }

            // Re-attach or refresh persistent non-pointer view overlays (B07 & B08).
            SyncPixelGridOverlay();
            SyncCompositionGuideOverlay();

            if (!imageSwitched)
            {
                // Full-resolution upgrade of the same image: keep active pointer tool and refresh visuals.
                if (activeTool == ActivePointerTool.Measure)
                {
                    RefreshMeasureVisuals();
                }
                else if (activeTool == ActivePointerTool.Selection)
                {
                    RefreshSelectionVisuals();
                }
            }

            SyncMenuStates();
        }

        private void OnViewportChanged()
        {
            if (disposed || viewport2 == null)
            {
                return;
            }

            if (isPixelGridEnabled)
            {
                SyncPixelGridOverlay();
            }
            if (guideMode != CompositionGuideMode.Off)
            {
                SyncCompositionGuideOverlay();
            }
            if (activeTool == ActivePointerTool.Measure)
            {
                RefreshMeasureVisuals();
            }
            else if (activeTool == ActivePointerTool.Selection)
            {
                RefreshSelectionVisuals();
            }
        }

        private void OnViewTransformChanged(ViewTransformState state)
        {
            if (disposed)
            {
                return;
            }

            if (overlayAttached && overlay != null && viewport != null)
            {
                overlay.OrientGrid(viewport.CurrentSnapshot?.Orientation ?? 1, state);
            }

            if (activeTool == ActivePointerTool.Measure && hasMeasurement)
            {
                // Display coordinate frame changed; clear stale endpoints while keeping tool active.
                ClearMeasurementState();
            }
            else if (activeTool == ActivePointerTool.Selection && currentSelection.IsValid)
            {
                // Display coordinate frame changed; clear stale selection rect while keeping tool active.
                ResetSelectionRectOnly();
            }

            if (isPixelGridEnabled)
            {
                SyncPixelGridOverlay();
            }
            if (guideMode != CompositionGuideMode.Off)
            {
                SyncCompositionGuideOverlay();
            }
        }

        // ==================== Pointer Lifecycle ====================

        public void OnViewportMouseMove(Point viewportPoint)
        {
            if (disposed || viewport == null || !viewport.HasImage)
            {
                return;
            }

            switch (activeTool)
            {
                case ActivePointerTool.Eyedropper:
                    if (!UpdateEyedropperOverlay(viewportPoint)) DetachEyedropperOverlay();
                    break;
                case ActivePointerTool.Measure:
                    HandleMeasureMouseMove(viewportPoint);
                    break;
                case ActivePointerTool.Selection:
                    HandleSelectionMouseMove(viewportPoint);
                    break;
            }
        }

        public bool OnViewportMouseLeftDown(Point viewportPoint)
        {
            if (disposed || viewport == null || !viewport.HasImage)
            {
                return false;
            }

            switch (activeTool)
            {
                case ActivePointerTool.Eyedropper:
                    return HandleEyedropperLeftDown(viewportPoint);
                case ActivePointerTool.Measure:
                    return HandleMeasureLeftDown(viewportPoint);
                case ActivePointerTool.Selection:
                    return HandleSelectionLeftDown(viewportPoint);
                default:
                    return false;
            }
        }

        public bool OnViewportMouseLeftUp(Point viewportPoint)
        {
            if (disposed || viewport == null)
            {
                return false;
            }

            switch (activeTool)
            {
                case ActivePointerTool.Measure:
                    return HandleMeasureLeftUp(viewportPoint);
                case ActivePointerTool.Selection:
                    return HandleSelectionLeftUp(viewportPoint);
                default:
                    return false;
            }
        }

        public void OnViewportMouseLeave()
        {
            if (disposed)
            {
                return;
            }

            if (activeTool == ActivePointerTool.Eyedropper)
            {
                DetachEyedropperOverlay();
            }
            else if (activeTool == ActivePointerTool.Measure && measureDragHandle == 0)
            {
                hasMeasureCursor = false;
                RefreshMeasureVisuals();
            }
        }

        public void OnViewportLostCapture()
        {
            if (disposed)
            {
                return;
            }

            if (activeTool == ActivePointerTool.Measure && measureDragHandle != 0)
            {
                measureDragHandle = 0;
                RefreshMeasureVisuals();
            }
            else if (activeTool == ActivePointerTool.Selection && selectionDragging)
            {
                selectionDragging = false;
                if (currentSelection.IsValid)
                {
                    selectionServices?.SetActiveSelectionRect(currentSelection);
                    ShowSelectionActionBar();
                }
                else
                {
                    ResetSelectionRectOnly();
                }
                RefreshSelectionVisuals();
            }
        }

        public bool OnViewportEscape()
        {
            if (activeTool == ActivePointerTool.None)
            {
                return false;
            }
            DeactivateActivePointerTool(notifyHost: true);
            return true;
        }

        public void OnPointerToolDeactivated(string toolId, PointerToolDeactivationReason reason)
        {
            if (string.IsNullOrEmpty(toolId))
            {
                DeactivateActivePointerTool(notifyHost: false);
                return;
            }

            if (activeTool == ActivePointerTool.Eyedropper && string.Equals(toolId, EyedropperToolId, StringComparison.OrdinalIgnoreCase))
            {
                DeactivateActivePointerTool(notifyHost: false);
            }
            else if (activeTool == ActivePointerTool.Measure && string.Equals(toolId, MeasureToolId, StringComparison.OrdinalIgnoreCase))
            {
                DeactivateActivePointerTool(notifyHost: false);
            }
            else if (activeTool == ActivePointerTool.Selection && string.Equals(toolId, SelectionToolId, StringComparison.OrdinalIgnoreCase))
            {
                DeactivateActivePointerTool(notifyHost: false);
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;

            if (viewport2 != null)
            {
                viewport2.ViewportChanged -= OnViewportChanged;
                viewport2.ViewTransformChanged -= OnViewTransformChanged;
            }

            DeactivateActivePointerTool(notifyHost: true);
            DetachPixelGridOverlay();
            DetachCompositionGuideOverlay();
            CancelPaletteExtraction();
            selectionServices?.SetActiveSelectionRect(null);
        }

        public static string FormatHexColor(Color color) =>
            $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        // ==================== Transform Commands ====================

        private void RotateCounterClockwise()
        {
            if (viewport == null || !viewport.HasImage) return;
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns - 1, current.FlipHorizontal, current.FlipVertical));
        }

        private void RotateClockwise()
        {
            if (viewport == null || !viewport.HasImage) return;
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns + 1, current.FlipHorizontal, current.FlipVertical));
        }

        private void FlipHorizontal()
        {
            if (viewport == null || !viewport.HasImage) return;
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns, !current.FlipHorizontal, current.FlipVertical));
        }

        private void FlipVertical()
        {
            if (viewport == null || !viewport.HasImage) return;
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns, current.FlipHorizontal, !current.FlipVertical));
        }

        private void ResetTransform()
        {
            if (viewport == null || !viewport.HasImage || viewport.ViewTransform.IsIdentity) return;
            viewport.ResetViewTransform();
        }

        // ==================== Pointer Tool Switching (Mutually Exclusive) ====================

        private void DeactivateActivePointerTool(bool notifyHost)
        {
            ActivePointerTool prev = activeTool;
            if (prev == ActivePointerTool.None)
            {
                return;
            }
            activeTool = ActivePointerTool.None;
            string prevToolId = GetToolId(prev);

            switch (prev)
            {
                case ActivePointerTool.Eyedropper:
                    DetachEyedropperOverlay();
                    break;
                case ActivePointerTool.Measure:
                    viewport2?.ReleasePointerCapture(MeasureToolId);
                    CleanupMeasureOverlays();
                    break;
                case ActivePointerTool.Selection:
                    viewport2?.ReleasePointerCapture(SelectionToolId);
                    CleanupSelectionOverlays(clearHostSelection: true);
                    break;
            }

            SyncMenuStates();
            if (notifyHost && viewport != null && !string.IsNullOrEmpty(prevToolId))
            {
                viewport.SetPointerToolActive(prevToolId, false, null);
            }
            selectionServices?.RequestMenuRefresh();
        }

        private static string GetToolId(ActivePointerTool tool) => tool switch
        {
            ActivePointerTool.Eyedropper => EyedropperToolId,
            ActivePointerTool.Measure => MeasureToolId,
            ActivePointerTool.Selection => SelectionToolId,
            _ => null
        };

        private void SyncMenuStates()
        {
            if (eyedropperAction != null) eyedropperAction.IsChecked = IsEyedropperActive;
            if (measureMenuAction != null) measureMenuAction.IsChecked = IsMeasureActive;
            if (selectionMenuAction != null) selectionMenuAction.IsChecked = IsSelectionActive;
            if (pixelGridMenuAction != null) pixelGridMenuAction.IsChecked = isPixelGridEnabled;
            if (guideOffMenuAction != null) guideOffMenuAction.IsChecked = guideMode == CompositionGuideMode.Off;
            if (guideThirdsMenuAction != null) guideThirdsMenuAction.IsChecked = guideMode == CompositionGuideMode.RuleOfThirds;
            if (guideCenterMenuAction != null) guideCenterMenuAction.IsChecked = guideMode == CompositionGuideMode.CenterLines;
            if (guideGoldenMenuAction != null) guideGoldenMenuAction.IsChecked = guideMode == CompositionGuideMode.GoldenRatio;
        }

        // ==================== Eyedropper ====================

        public void ToggleEyedropper()
        {
            if (activeTool == ActivePointerTool.Eyedropper)
            {
                DeactivateActivePointerTool(notifyHost: true);
                return;
            }
            if (viewport == null || !viewport.HasImage)
            {
                host?.ShowNotice("当前未打开图片");
                return;
            }

            DeactivateActivePointerTool(notifyHost: true);
            activeTool = ActivePointerTool.Eyedropper;
            SyncMenuStates();
            viewport.SetPointerToolActive(EyedropperToolId, true, Cursors.Cross);
            selectionServices?.RequestMenuRefresh();
        }

        private bool UpdateEyedropperOverlay(Point point)
        {
            if (!viewport.TryMapViewportPointToPixel(point, out int x, out int y)) return false;
            if (overlayAttached && sampledX == x && sampledY == y)
            {
                overlay.MoveTo(point);
                return true;
            }
            if (!viewport.TrySamplePixelColor(x, y, out Color center)) return false;
            EnsureEyedropperOverlayAttached();
            sampledX = x;
            sampledY = y;
            overlay.UpdateSample(x, y, center, point);
            overlay.UpdateGrid(viewport, x, y, center);
            return true;
        }

        private bool HandleEyedropperLeftDown(Point viewportPoint)
        {
            if (UpdateEyedropperOverlay(viewportPoint))
            {
                string hex = overlay.CurrentHex;
                if (TryCopyToClipboard(hex))
                {
                    overlay.ShowCopied();
                }
                else
                {
                    host?.ShowNotice("剪贴板正忙，颜色值：" + hex);
                }
                return true;
            }
            return true;
        }

        private void EnsureEyedropperOverlayAttached()
        {
            if (overlay == null)
            {
                overlay = new ColorPickerOverlay();
            }
            if (!overlayAttached && viewport != null)
            {
                overlay.OrientGrid(viewport.CurrentSnapshot?.Orientation ?? 1, viewport.ViewTransform);
                viewport.SetOverlayElement(EyedropperOverlayKey, overlay);
                overlayAttached = true;
            }
        }

        private void DetachEyedropperOverlay()
        {
            if (overlayAttached && viewport != null)
            {
                overlay.ResetFeedback();
                viewport.RemoveOverlayElement(EyedropperOverlayKey);
                overlayAttached = false;
            }
        }

        // ==================== A05 Pixel Measurement ====================

        public void ToggleMeasure()
        {
            if (activeTool == ActivePointerTool.Measure)
            {
                DeactivateActivePointerTool(notifyHost: true);
                return;
            }
            if (viewport2 == null || !viewport2.HasImage)
            {
                host?.ShowNotice("当前未打开图片");
                return;
            }

            DeactivateActivePointerTool(notifyHost: true);
            activeTool = ActivePointerTool.Measure;
            hasMeasurement = false;
            hasMeasureCursor = false;
            measureDragHandle = 0;
            currentMeasurement = new MeasurementSnapshot();

            EnsureMeasureOverlaysAttached();
            RefreshMeasureVisuals();
            SyncMenuStates();
            viewport.SetPointerToolActive(MeasureToolId, true, Cursors.Cross);
            selectionServices?.RequestMenuRefresh();
        }

        private void EnsureMeasureOverlaysAttached()
        {
            if (viewport2 == null) return;
            measureOverlay ??= new MeasureOverlay();
            measureBar ??= new MeasureActionBar(
                onCopy: () => CopyMeasurementResult(),
                onClear: ClearMeasurementState,
                onExit: () => DeactivateActivePointerTool(notifyHost: true));

            if (!measureOverlaysAttached)
            {
                viewport2.SetOverlayElement(MeasureOverlayKey, measureOverlay);
                viewport2.SetInteractiveOverlayElement(MeasureBarOverlayKey, measureBar);
                measureOverlaysAttached = true;
            }
        }

        private void CleanupMeasureOverlays()
        {
            hasMeasurement = false;
            hasMeasureCursor = false;
            measureDragHandle = 0;
            currentMeasurement = new MeasurementSnapshot();

            if (measureOverlaysAttached && viewport2 != null)
            {
                viewport2.RemoveOverlayElement(MeasureOverlayKey);
                viewport2.RemoveInteractiveOverlayElement(MeasureBarOverlayKey);
                measureOverlaysAttached = false;
            }
        }

        private void ClearMeasurementState()
        {
            hasMeasurement = false;
            measureDragHandle = 0;
            RefreshMeasureVisuals();
        }

        private bool HandleMeasureLeftDown(Point viewportPoint)
        {
            if (viewport2 == null || !viewport2.HasImage) return false;

            // Allow dragging existing Start/End handle for fine adjustment.
            if (hasMeasurement)
            {
                if (viewport2.TryMapDisplayPixelToViewport(new Point(measureStartX, measureStartY), out Point p1) &&
                    (viewportPoint - p1).Length <= 10.0)
                {
                    measureDragHandle = 1;
                    viewport2.TryCapturePointer(MeasureToolId);
                    RefreshMeasureVisuals();
                    return true;
                }
                if (viewport2.TryMapDisplayPixelToViewport(new Point(measureEndX, measureEndY), out Point p2) &&
                    (viewportPoint - p2).Length <= 10.0)
                {
                    measureDragHandle = 2;
                    viewport2.TryCapturePointer(MeasureToolId);
                    RefreshMeasureVisuals();
                    return true;
                }
            }

            if (!TryMapToClampedGridPoint(viewportPoint, out int gx, out int gy))
            {
                return true;
            }

            measureStartX = gx;
            measureStartY = gy;
            measureEndX = gx;
            measureEndY = gy;
            hasMeasurement = false;
            measureDragHandle = 2;
            UpdateMeasureCursor(viewportPoint);
            viewport2.TryCapturePointer(MeasureToolId);
            RefreshMeasureVisuals();
            return true;
        }

        private void HandleMeasureMouseMove(Point viewportPoint)
        {
            if (viewport2 == null || !viewport2.HasImage) return;

            UpdateMeasureCursor(viewportPoint);
            if (measureDragHandle != 0 && TryMapToClampedGridPoint(viewportPoint, out int gx, out int gy))
            {
                if (measureDragHandle == 1)
                {
                    measureStartX = gx;
                    measureStartY = gy;
                }
                else
                {
                    measureEndX = gx;
                    measureEndY = gy;
                }
                hasMeasurement = measureStartX != measureEndX || measureStartY != measureEndY;
            }
            RefreshMeasureVisuals();
        }

        private bool HandleMeasureLeftUp(Point viewportPoint)
        {
            if (viewport2 == null) return false;
            if (measureDragHandle != 0)
            {
                if (TryMapToClampedGridPoint(viewportPoint, out int gx, out int gy))
                {
                    if (measureDragHandle == 1)
                    {
                        measureStartX = gx;
                        measureStartY = gy;
                    }
                    else
                    {
                        measureEndX = gx;
                        measureEndY = gy;
                    }
                }
                hasMeasurement = measureStartX != measureEndX || measureStartY != measureEndY;
                measureDragHandle = 0;
                viewport2.ReleasePointerCapture(MeasureToolId);
                UpdateMeasureCursor(viewportPoint);
                RefreshMeasureVisuals();
            }
            return true;
        }

        private bool TryMapToClampedGridPoint(Point viewportPoint, out int gridX, out int gridY)
        {
            gridX = 0;
            gridY = 0;
            if (viewport2 == null || viewport2.DisplayPixelWidth <= 0 || viewport2.DisplayPixelHeight <= 0)
            {
                return false;
            }
            if (!viewport2.TryMapViewportToDisplayPixel(viewportPoint, out Point displayPt, clampToImage: true))
            {
                return false;
            }
            gridX = Math.Max(0, Math.Min(viewport2.DisplayPixelWidth, (int)Math.Round(displayPt.X)));
            gridY = Math.Max(0, Math.Min(viewport2.DisplayPixelHeight, (int)Math.Round(displayPt.Y)));
            return true;
        }

        private void UpdateMeasureCursor(Point viewportPoint)
        {
            measureCursorViewportPoint = viewportPoint;
            if (viewport2 != null && viewport2.TryMapViewportToDisplayPixelIndex(viewportPoint, out int cx, out int cy))
            {
                hasMeasureCursor = true;
                measureCursorX = cx;
                measureCursorY = cy;
            }
            else
            {
                hasMeasureCursor = false;
            }
        }

        private void RefreshMeasureVisuals()
        {
            currentMeasurement = MeasurementSnapshot.Create(
                hasMeasurement,
                measureStartX,
                measureStartY,
                measureEndX,
                measureEndY,
                hasMeasureCursor,
                measureCursorX,
                measureCursorY);

            measureOverlay?.Update(viewport2, currentMeasurement, measureCursorViewportPoint, measureDragHandle);
            measureBar?.UpdateReadout(currentMeasurement);
        }

        public bool CopyMeasurementResult()
        {
            if (!currentMeasurement.HasMeasurement || string.IsNullOrEmpty(currentMeasurement.FormattedSummary))
            {
                return false;
            }
            if (TryCopyToClipboard(currentMeasurement.FormattedSummary))
            {
                host?.ShowNotice("已复制测量结果：" + currentMeasurement.DistanceText + " · " + currentMeasurement.AngleText);
                return true;
            }
            host?.ShowNotice("剪贴板正忙，无法复制测量结果");
            return false;
        }

        // ==================== A06 Selection Screenshot ====================

        public void ToggleSelection()
        {
            if (activeTool == ActivePointerTool.Selection)
            {
                DeactivateActivePointerTool(notifyHost: true);
                return;
            }
            if (viewport2 == null || !viewport2.HasImage)
            {
                host?.ShowNotice("当前未打开图片");
                return;
            }

            DeactivateActivePointerTool(notifyHost: true);
            activeTool = ActivePointerTool.Selection;
            selectionDragging = false;
            currentSelection = PixelSelectionRect.Empty;
            selectionServices?.SetActiveSelectionRect(null);

            EnsureSelectionOverlayAttached();
            RefreshSelectionVisuals();
            SyncMenuStates();
            viewport.SetPointerToolActive(SelectionToolId, true, Cursors.Cross);
            selectionServices?.RequestMenuRefresh();
        }

        private void EnsureSelectionOverlayAttached()
        {
            if (viewport2 == null) return;
            selectionOverlay ??= new SelectionOverlay();
            if (!selectionOverlayAttached)
            {
                viewport2.SetOverlayElement(SelectionOverlayKey, selectionOverlay);
                selectionOverlayAttached = true;
            }
        }

        private void ShowSelectionActionBar()
        {
            if (viewport2 == null || !currentSelection.IsValid) return;
            selectionBar ??= new SelectionActionBar(
                onCopy: () => _ = CopyCurrentSelectionAsync(),
                onSave: () => _ = SaveCurrentSelectionAsync(),
                onZoom: ZoomToCurrentSelection,
                onPalette: () => _ = ExtractCurrentSelectionPaletteAsync(),
                onReselect: ResetSelectionRectOnly,
                onExit: () => DeactivateActivePointerTool(notifyHost: true));

            if (!selectionBarAttached)
            {
                viewport2.SetInteractiveOverlayElement(SelectionBarOverlayKey, selectionBar);
                selectionBarAttached = true;
            }
            Rect selVpRect = selectionOverlay?.ComputeSelectionViewportRect() ?? Rect.Empty;
            selectionBar.UpdateSelection(currentSelection, selVpRect);
        }

        private void HideSelectionActionBar()
        {
            if (selectionBarAttached && viewport2 != null)
            {
                viewport2.RemoveInteractiveOverlayElement(SelectionBarOverlayKey);
                selectionBarAttached = false;
            }
        }

        private void HideSelectionPalettePopup()
        {
            CancelPaletteExtraction();
            if (palettePopupAttached && viewport2 != null)
            {
                viewport2.RemoveInteractiveOverlayElement(SelectionPaletteOverlayKey);
                palettePopupAttached = false;
            }
        }

        private void CleanupSelectionOverlays(bool clearHostSelection)
        {
            selectionDragging = false;
            currentSelection = PixelSelectionRect.Empty;
            HideSelectionPalettePopup();
            HideSelectionActionBar();

            if (selectionOverlayAttached && viewport2 != null)
            {
                viewport2.RemoveOverlayElement(SelectionOverlayKey);
                selectionOverlayAttached = false;
            }

            if (clearHostSelection)
            {
                selectionServices?.SetActiveSelectionRect(null);
            }
        }

        public void ResetSelectionRectOnly()
        {
            selectionDragging = false;
            currentSelection = PixelSelectionRect.Empty;
            HideSelectionPalettePopup();
            HideSelectionActionBar();
            selectionServices?.SetActiveSelectionRect(null);
            RefreshSelectionVisuals();
        }

        private bool HandleSelectionLeftDown(Point viewportPoint)
        {
            if (viewport2 == null || !viewport2.HasImage) return false;
            int w = viewport2.DisplayPixelWidth;
            int h = viewport2.DisplayPixelHeight;
            if (w <= 0 || h <= 0) return true;

            // Extrapolated coordinates allow starting outside image and dragging in, or clamping inside.
            viewport2.TryMapViewportToDisplayPixel(viewportPoint, out selectionDragStartDisplay, clampToImage: false);
            selectionDragging = true;
            currentSelection = PixelSelectionRect.Empty;
            HideSelectionPalettePopup();
            HideSelectionActionBar();
            selectionServices?.SetActiveSelectionRect(null);

            viewport2.TryCapturePointer(SelectionToolId);
            RefreshSelectionVisuals();
            return true;
        }

        private void HandleSelectionMouseMove(Point viewportPoint)
        {
            if (!selectionDragging || viewport2 == null || !viewport2.HasImage) return;

            viewport2.TryMapViewportToDisplayPixel(viewportPoint, out Point currentDisplay, clampToImage: false);
            currentSelection = SelectionRectHelper.NormalizeFromPoints(
                selectionDragStartDisplay,
                currentDisplay,
                viewport2.DisplayPixelWidth,
                viewport2.DisplayPixelHeight);
            RefreshSelectionVisuals();
        }

        private bool HandleSelectionLeftUp(Point viewportPoint)
        {
            if (viewport2 == null) return false;
            if (!selectionDragging) return true;

            selectionDragging = false;
            viewport2.ReleasePointerCapture(SelectionToolId);

            if (viewport2.HasImage)
            {
                viewport2.TryMapViewportToDisplayPixel(viewportPoint, out Point endDisplay, clampToImage: false);
                currentSelection = SelectionRectHelper.NormalizeFromPoints(
                    selectionDragStartDisplay,
                    endDisplay,
                    viewport2.DisplayPixelWidth,
                    viewport2.DisplayPixelHeight);
            }
            else
            {
                currentSelection = PixelSelectionRect.Empty;
            }

            if (currentSelection.IsValid)
            {
                selectionServices?.SetActiveSelectionRect(currentSelection);
                RefreshSelectionVisuals();
                ShowSelectionActionBar();
            }
            else
            {
                selectionServices?.SetActiveSelectionRect(null);
                HideSelectionActionBar();
                HideSelectionPalettePopup();
                RefreshSelectionVisuals();
            }
            return true;
        }

        private void RefreshSelectionVisuals()
        {
            if (selectionOverlay == null || viewport2 == null) return;
            bool showHint = activeTool == ActivePointerTool.Selection && !selectionDragging && !currentSelection.IsValid;
            selectionOverlay.Update(viewport2, currentSelection, showHint);

            Rect selVpRect = selectionOverlay.LastSelectionViewportRect;
            if (selectionBarAttached && selectionBar != null && currentSelection.IsValid)
            {
                selectionBar.UpdateSelection(currentSelection, selVpRect);
            }
            if (palettePopupAttached && palettePopup != null)
            {
                palettePopup.PositionWithinParent(selVpRect);
            }
        }

        public async Task<bool> CopyCurrentSelectionAsync()
        {
            if (!currentSelection.IsValid || selectionServices == null) return false;
            selectionBar?.SetBusy(true);
            try
            {
                return await selectionServices.CopySelectionToClipboardAsync(currentSelection);
            }
            finally
            {
                selectionBar?.SetBusy(false);
            }
        }

        public async Task<bool> SaveCurrentSelectionAsync()
        {
            if (!currentSelection.IsValid || selectionServices == null) return false;
            selectionBar?.SetBusy(true);
            try
            {
                return await selectionServices.SaveSelectionAsAsync(currentSelection);
            }
            finally
            {
                selectionBar?.SetBusy(false);
            }
        }

        public void ZoomToCurrentSelection()
        {
            if (!currentSelection.IsValid || viewport2 == null) return;
            viewport2.ZoomToDisplayRect(currentSelection.ToRect());
            RefreshSelectionVisuals();
        }

        public async Task<SelectionPaletteResult> ExtractCurrentSelectionPaletteAsync()
        {
            if (!currentSelection.IsValid || selectionServices == null || viewport2 == null)
            {
                return null;
            }

            CancelPaletteExtraction();
            paletteCts = new CancellationTokenSource();
            CancellationToken token = paletteCts.Token;
            PixelSelectionRect capturedSelection = currentSelection;
            Rect selVpRect = selectionOverlay?.ComputeSelectionViewportRect() ?? Rect.Empty;

            palettePopup ??= new SelectionPalettePopup(
                onCopyText: text =>
                {
                    if (TryCopyToClipboard(text))
                    {
                        host?.ShowNotice("已复制颜色：" + (text.Contains("\n") ? "整组主色" : text));
                    }
                    else
                    {
                        host?.ShowNotice("剪贴板正忙，无法复制颜色");
                    }
                },
                onClose: HideSelectionPalettePopup);

            if (!palettePopupAttached)
            {
                viewport2.SetInteractiveOverlayElement(SelectionPaletteOverlayKey, palettePopup);
                palettePopupAttached = true;
            }
            palettePopup.ShowLoading(capturedSelection, selVpRect);

            try
            {
                SelectionPaletteResult result = await selectionServices.ExtractSelectionPaletteAsync(
                    capturedSelection, maxColors: 6, ignoreNearBlack: false, ignoreNearWhite: false, cancellationToken: token);

                if (token.IsCancellationRequested || disposed || activeTool != ActivePointerTool.Selection || !currentSelection.Equals(capturedSelection))
                {
                    return result;
                }

                Rect latestSelRect = selectionOverlay?.ComputeSelectionViewportRect() ?? Rect.Empty;
                palettePopup.ShowResult(capturedSelection, result, latestSelRect);
                if (result != null && !result.IsAvailable && !string.IsNullOrWhiteSpace(result.UnavailableReason))
                {
                    host?.ShowNotice(result.UnavailableReason, 3500);
                }
                return result;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!token.IsCancellationRequested && palettePopupAttached && palettePopup != null)
                {
                    var fallback = new SelectionPaletteResult
                    {
                        IsAvailable = false,
                        UnavailableReason = "选区提色失败：" + ex.Message
                    };
                    palettePopup.ShowResult(capturedSelection, fallback, selectionOverlay?.ComputeSelectionViewportRect() ?? Rect.Empty);
                    return fallback;
                }
                return null;
            }
        }

        private void CancelPaletteExtraction()
        {
            CancellationTokenSource cts = paletteCts;
            paletteCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }

        // ==================== B07 Pixel Grid ====================

        public void TogglePixelGrid() => SetPixelGridEnabled(!isPixelGridEnabled);

        public void SetPixelGridEnabled(bool enabled)
        {
            if (isPixelGridEnabled == enabled)
            {
                return;
            }
            isPixelGridEnabled = enabled;
            SyncPixelGridOverlay();
            SyncMenuStates();
            selectionServices?.RequestMenuRefresh();

            if (enabled && viewport2 != null && viewport2.HasImage)
            {
                if (!viewport2.IsFullResolutionLoaded && pixelGridOverlay?.IsWaitingForFullResolution == true)
                {
                    host?.ShowNotice("像素网格已开启，正在等待原分辨率加载");
                }
                else if (pixelGridOverlay != null && !pixelGridOverlay.IsGridRendered)
                {
                    host?.ShowNotice("像素网格已开启（放大至 ≥ 800% 自动显示）");
                }
            }
        }

        private void SyncPixelGridOverlay()
        {
            if (viewport2 == null) return;
            if (!isPixelGridEnabled || !viewport2.HasImage)
            {
                DetachPixelGridOverlay();
                return;
            }

            pixelGridOverlay ??= new PixelGridOverlay();
            if (!pixelGridAttached)
            {
                viewport2.SetOverlayElement(PixelGridOverlayKey, pixelGridOverlay);
                pixelGridAttached = true;
            }
            pixelGridOverlay.Refresh(viewport2, enabled: true);
        }

        private void DetachPixelGridOverlay()
        {
            pixelGridOverlay?.Refresh(viewport2, enabled: false);
            if (pixelGridAttached && viewport2 != null)
            {
                viewport2.RemoveOverlayElement(PixelGridOverlayKey);
                pixelGridAttached = false;
            }
        }

        // ==================== B08 Composition Guides ====================

        public void SetGuideMode(CompositionGuideMode mode)
        {
            if (guideMode == mode)
            {
                SyncCompositionGuideOverlay();
                return;
            }
            guideMode = mode;
            SyncCompositionGuideOverlay();
            SyncMenuStates();
            selectionServices?.RequestMenuRefresh();
        }

        private void SyncCompositionGuideOverlay()
        {
            if (viewport2 == null) return;
            if (guideMode == CompositionGuideMode.Off || !viewport2.HasImage)
            {
                DetachCompositionGuideOverlay();
                return;
            }

            compositionGuideOverlay ??= new CompositionGuideOverlay();
            if (!compositionGuideAttached)
            {
                viewport2.SetOverlayElement(CompositionGuideOverlayKey, compositionGuideOverlay);
                compositionGuideAttached = true;
            }
            compositionGuideOverlay.Refresh(viewport2, guideMode);
        }

        private void DetachCompositionGuideOverlay()
        {
            compositionGuideOverlay?.Refresh(viewport2, CompositionGuideMode.Off);
            if (compositionGuideAttached && viewport2 != null)
            {
                viewport2.RemoveOverlayElement(CompositionGuideOverlayKey);
                compositionGuideAttached = false;
            }
        }

        // ==================== Clipboard Helper ====================

        private bool TryCopyToClipboard(string text)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(text, true);
                    return true;
                }
                catch (ExternalException)
                {
                    if (attempt < 2)
                    {
                        Thread.Sleep(25);
                    }
                }
                catch (Exception ex)
                {
                    host?.TraceWarning("写入剪贴板失败: " + ex.Message);
                    return false;
                }
            }
            return false;
        }
    }
}
