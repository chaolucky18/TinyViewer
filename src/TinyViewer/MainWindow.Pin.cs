using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public partial class MainWindow
    {
        private const string PinIconPath = "M15 3l6 6-2 2-3-1-4 4 1 4-2 2-4-4-4 4v-1l4-4-4-4 2-2 4 1 4-4-1-3 2-2Z";

        private readonly List<PinWindow> openPinWindows = new();
        private bool pinningImage;

        internal IReadOnlyList<PinWindow> OpenPinWindows => openPinWindows;

        /// <summary>可选关闭确认委托（默认弹出确认框，供自动化验证精确覆盖取消与确认分支）。</summary>
        internal Func<int, bool> ConfirmCloseWithPinsOverride { get; set; }

        private void RegisterPinActions()
        {
            RegisterHostMenuActions("host.pin", new[]
            {
                new HostMenuAction
                {
                    Group = ContextMenuGroup.ViewTools,
                    ActionId = "PinCurrentImage",
                    Order = 220,
                    Label = "贴到桌面",
                    ToolTip = "以原分辨率静态快照贴到桌面（独立置顶，可缩放与调透明度）",
                    IconPathData = PinIconPath,
                    RequiresImage = true,
                    Execute = () => _ = PinCurrentImageAsync(selectionOnly: false)
                },
                new HostMenuAction
                {
                    Group = ContextMenuGroup.ViewTools,
                    ActionId = "PinSelection",
                    Order = 221,
                    Label = "将选区贴到桌面",
                    ToolTip = "按原分辨率裁剪当前选区并贴到桌面",
                    IconPathData = PinIconPath,
                    RequiresImage = true,
                    IsVisiblePredicate = _ => ActiveSelectionRect.HasValue,
                    IsEnabledPredicate = _ => ActiveSelectionRect.HasValue,
                    Execute = () => _ = PinCurrentImageAsync(selectionOnly: true)
                }
            });
        }

        internal async Task<PinWindow> PinCurrentImageAsync(
            bool selectionOnly = false,
            CancellationToken cancellationToken = default)
        {
            if (closing || currentImage == null || pinningImage)
            {
                return null;
            }

            PixelSelectionRect? cropRect = null;
            if (selectionOnly)
            {
                PixelSelectionRect? active = ActiveSelectionRect;
                if (!active.HasValue || !active.Value.IsValid)
                {
                    ShowTransientNotice("当前没有有效选区，请先框选区域");
                    return null;
                }
                cropRect = active.Value;
            }

            ImageOutputSnapshot snapshot = CreateCurrentOutputSnapshot();
            if (snapshot == null)
            {
                return null;
            }

            pinningImage = true;
            try
            {
                OutputImageResult decoded = await Task.Run(async () =>
                {
                    OutputEncoder.Verify(snapshot);
                    return await ImageOutputService.DecodeFullResolutionAsync(
                        snapshot,
                        new OutputDecodeOptions
                        {
                            ApplyExifOrientation = true,
                            ApplyViewTransform = true,
                            CropRect = cropRect,
                            MaxOutputPixels = OutputOptions.PixelLimit,
                            AllowPreviewFallback = false
                        },
                        cancellationToken).ConfigureAwait(false);
                }, cancellationToken);

                if (closing || decoded?.Bitmap == null)
                {
                    return null;
                }

                string fileName = Path.GetFileName(snapshot.FilePath);
                string label = cropRect.HasValue
                    ? (snapshot.IsAnimated ? $"{fileName}（选区·第 {snapshot.FrameIndex + 1} 帧）" : $"{fileName}（选区）")
                    : (snapshot.IsAnimated ? $"{fileName}（第 {snapshot.FrameIndex + 1} 帧）" : fileName);

                Rect workArea = WindowSettings.GetMonitorWorkAreaDip(this);
                int cascade = openPinWindows.Count;
                var pin = new PinWindow(
                    decoded.Bitmap,
                    label,
                    workArea,
                    cascade,
                    onClosedCallback: OnPinWindowClosed,
                    onCloseAllRequested: CloseAllPinWindows,
                    openPinCountProvider: () => openPinWindows.Count);

                openPinWindows.Add(pin);
                pin.Show();
                ShowTransientNotice(snapshot.IsAnimated
                    ? $"已贴到桌面（第 {snapshot.FrameIndex + 1} 帧，{decoded.Width} × {decoded.Height}）"
                    : $"已贴到桌面（{decoded.Width} × {decoded.Height}）");
                return pin;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!closing)
                {
                    ShowPluginNotice("贴到桌面失败：" + ex.Message, 3600);
                }
                return null;
            }
            finally
            {
                pinningImage = false;
            }
        }

        private void OnPinWindowClosed(PinWindow pin)
        {
            openPinWindows.Remove(pin);
        }

        internal void CloseAllPinWindows()
        {
            foreach (PinWindow pin in openPinWindows.ToArray())
            {
                try
                {
                    pin.Close();
                }
                catch (Exception)
                {
                }
            }
            openPinWindows.Clear();
        }

        private bool ConfirmCloseWhenPinsOpen()
        {
            int count = openPinWindows.Count;
            if (count == 0)
            {
                return true;
            }

            bool confirmed;
            if (ConfirmCloseWithPinsOverride != null)
            {
                confirmed = ConfirmCloseWithPinsOverride(count);
            }
            else
            {
                MessageBoxResult result = MessageBox.Show(
                    this,
                    $"当前仍有 {count} 张桌面贴图处于打开状态。\n退出主窗口将会一并关闭所有桌面贴图，是否确认退出？",
                    "退出 TinyViewer",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);
                confirmed = result == MessageBoxResult.Yes;
            }

            if (confirmed)
            {
                CloseAllPinWindows();
            }
            return confirmed;
        }
    }
}
