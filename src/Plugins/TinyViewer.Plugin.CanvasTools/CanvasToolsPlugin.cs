using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TinyViewer.Plugins;

namespace TinyViewer.Plugin.CanvasTools
{
    public sealed class CanvasToolsPlugin : ICanvasToolPlugin
    {
        public const string PluginId = "tinyviewer.canvas-tools";
        public const string EyedropperToolId = "tinyviewer.canvas-tools.eyedropper";
        public const string EyedropperOverlayKey = "tinyviewer.canvas-tools.eyedropper-overlay";

        private const string RotateCcwIcon = "M3 12a9 9 0 1 0 3-6.7L3 8M3 3v5h5";
        private const string RotateCwIcon = "M21 12a9 9 0 1 1-3-6.7L21 8M21 3v5h-5";
        private const string FlipHorizontalIcon = "M12 3v18M8 7L3 12l5 5V7ZM16 7l5 5-5 5V7Z";
        private const string FlipVerticalIcon = "M3 12h18M7 8l5-5 5 5H7ZM7 16l5 5 5-5H7Z";
        private const string EyedropperIcon = "M19.5 4.5a2.1 2.1 0 0 0-3 0L13 8l-1.5-1.5L10 8l1.5 1.5L4 17v3h3l7.5-7.5L16 14l1.5-1.5L16 11l3.5-3.5a2.1 2.1 0 0 0 0-3Z";
        private const string ResetTransformIcon = "M4 12a8 8 0 1 1 2.3 5.6M4 7v5h5";

        private IPluginHostContext host;
        private IImageViewportHost viewport;
        private CanvasToolAction eyedropperAction;
        private ColorPickerOverlay overlay;
        private bool overlayAttached;
        private int sampledX, sampledY;
        private bool isEyedropperActive;
        private bool disposed;

        public CanvasToolsPlugin()
        {
        }

        public string Id => PluginId;
        public bool IsEyedropperActive => isEyedropperActive;
        public ColorPickerOverlay Overlay => overlay;

        public void Initialize(IPluginHostContext hostContext)
        {
            host = hostContext;
        }

        public IReadOnlyList<CanvasToolAction> CreateActions(IImageViewportHost viewportHost)
        {
            viewport = viewportHost;

            eyedropperAction = new CanvasToolAction
            {
                ActionId = "eyedropper",
                Label = "像素取色器",
                ToolTip = "像素取色器（左键复制 #RRGGBB，右键或 Esc 退出）",
                IconPathData = EyedropperIcon,
                IsToggle = true,
                IsChecked = false,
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

        public void OnImageChanged(ImageContextSnapshot snapshot)
        {
            if (isEyedropperActive)
            {
                DeactivateEyedropper();
            }
            else
            {
                DetachOverlay();
            }
        }

        public void OnViewportMouseMove(Point viewportPoint)
        {
            if (disposed || !isEyedropperActive || viewport == null || !viewport.HasImage)
            {
                return;
            }

            if (!UpdateOverlay(viewportPoint)) DetachOverlay();
        }

        private bool UpdateOverlay(Point point)
        {
            if (!viewport.TryMapViewportPointToPixel(point, out int x, out int y)) return false;
            if (overlayAttached && sampledX == x && sampledY == y)
            {
                overlay.MoveTo(point);
                return true;
            }
            if (!viewport.TrySamplePixelColor(x, y, out Color center)) return false;
            EnsureOverlayAttached();
            sampledX = x;
            sampledY = y;
            overlay.UpdateSample(x, y, center, point);
            overlay.UpdateGrid(viewport, x, y, center);
            return true;
        }

        public bool OnViewportMouseLeftDown(Point viewportPoint)
        {
            if (disposed || !isEyedropperActive || viewport == null || !viewport.HasImage)
            {
                return false;
            }

            if (UpdateOverlay(viewportPoint))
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

            // Swallow click while eyedropper is active so the canvas does not start panning.
            return true;
        }

        public void OnViewportMouseLeave()
        {
            DetachOverlay();
        }

        public bool OnViewportEscape()
        {
            if (!isEyedropperActive)
            {
                return false;
            }

            DeactivateEyedropper();
            return true;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            DeactivateEyedropper();
        }

        public static string FormatHexColor(Color color) =>
            $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        private void RotateCounterClockwise()
        {
            if (viewport == null || !viewport.HasImage)
            {
                return;
            }
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns - 1, current.FlipHorizontal, current.FlipVertical));
        }

        private void RotateClockwise()
        {
            if (viewport == null || !viewport.HasImage)
            {
                return;
            }
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns + 1, current.FlipHorizontal, current.FlipVertical));
        }

        private void FlipHorizontal()
        {
            if (viewport == null || !viewport.HasImage)
            {
                return;
            }
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns, !current.FlipHorizontal, current.FlipVertical));
        }

        private void FlipVertical()
        {
            if (viewport == null || !viewport.HasImage)
            {
                return;
            }
            ViewTransformState current = viewport.ViewTransform;
            viewport.SetViewTransform(new ViewTransformState(
                current.QuarterTurns, current.FlipHorizontal, !current.FlipVertical));
        }

        private void ResetTransform()
        {
            if (viewport == null || !viewport.HasImage || viewport.ViewTransform.IsIdentity)
            {
                return;
            }
            viewport.ResetViewTransform();
        }

        private void ToggleEyedropper()
        {
            if (isEyedropperActive)
            {
                DeactivateEyedropper();
                return;
            }

            if (viewport == null || !viewport.HasImage)
            {
                host?.ShowNotice("当前未打开图片");
                return;
            }

            isEyedropperActive = true;
            if (eyedropperAction != null)
            {
                eyedropperAction.IsChecked = true;
            }
            viewport.SetPointerToolActive(EyedropperToolId, true, Cursors.Cross);
        }

        private void DeactivateEyedropper()
        {
            bool wasActive = isEyedropperActive;
            isEyedropperActive = false;
            if (eyedropperAction != null)
            {
                eyedropperAction.IsChecked = false;
            }
            DetachOverlay();
            if (wasActive && viewport != null)
            {
                viewport.SetPointerToolActive(EyedropperToolId, false, null);
            }
        }

        private void EnsureOverlayAttached()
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

        private void DetachOverlay()
        {
            if (overlayAttached && viewport != null)
            {
                overlay.ResetFeedback();
                viewport.RemoveOverlayElement(EyedropperOverlayKey);
                overlayAttached = false;
            }
        }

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
