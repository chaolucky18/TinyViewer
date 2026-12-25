using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public partial class MainWindow
    {
        private const string QrIconPath = "M3 3h7v7H3ZM5 5v3h3V5ZM14 3h7v7h-7ZM16 5v3h3V5ZM3 14h7v7H3ZM5 16v3h3v-3ZM14 14h3v3h-3ZM18 14h3v2h-3ZM14 18h2v3h-2ZM18 18h3v3h-3Z";

        private CancellationTokenSource qrScanCts;
        private long qrScanGeneration;
        private bool qrScanning;
        private bool lastQrScanWasSelection;
        private QrScanServiceResult lastQrScanResult;
        private string lastQrScanScopeLabel = "";

        internal QrScanServiceResult LastQrScanResult => lastQrScanResult;
        internal string LastQrScanScopeLabel => lastQrScanScopeLabel;

        private void RegisterQrScannerActions()
        {
            RegisterHostMenuActions("host.qrscanner", new[]
            {
                new HostMenuAction
                {
                    Group = ContextMenuGroup.ViewTools,
                    ActionId = "QrScanFull",
                    Order = 210,
                    Label = "识别二维码（整图）",
                    ToolTip = "本地离线识别整张图片中的二维码（纯文本展示，不自动打开链接）",
                    IconPathData = QrIconPath,
                    RequiresImage = true,
                    Execute = () => _ = TriggerQrScanFromMenuAsync(selectionOnly: false)
                },
                new HostMenuAction
                {
                    Group = ContextMenuGroup.ViewTools,
                    ActionId = "QrScanSelection",
                    Order = 211,
                    Label = "识别选区二维码",
                    ToolTip = "按原分辨率裁剪当前选区并离线识别二维码",
                    IconPathData = QrIconPath,
                    RequiresImage = true,
                    IsVisiblePredicate = _ => ActiveSelectionRect.HasValue,
                    IsEnabledPredicate = _ => ActiveSelectionRect.HasValue,
                    Execute = () => _ = TriggerQrScanFromMenuAsync(selectionOnly: true)
                }
            });
        }

        private async Task TriggerQrScanFromMenuAsync(bool selectionOnly)
        {
            if (closing || currentImage == null)
            {
                return;
            }
            if (!detailsOpen)
            {
                SetDetailsPanelOpen(true, animate: true, allowPluginMount: true, persistState: true);
            }
            QrScannerCard?.BringIntoView();
            await RunQrScanAsync(selectionOnly);
        }

        private void QrScanFullClicked(object sender, RoutedEventArgs e) =>
            _ = RunQrScanAsync(selectionOnly: false);

        private void QrScanSelectionClicked(object sender, RoutedEventArgs e) =>
            _ = RunQrScanAsync(selectionOnly: true);

        private void QrScanCancelClicked(object sender, RoutedEventArgs e)
        {
            CancelQrScanWork();
            QrStatusText.Foreground = (Brush)FindResource("MutedTextBrush");
            QrStatusText.Text = "已取消二维码识别";
            UpdateQrActionButtons();
        }

        private void ResetQrScanner()
        {
            CancelQrScanWork();
            lastQrScanResult = null;
            lastQrScanScopeLabel = "";
            if (QrResultsHost != null)
            {
                QrResultsHost.Children.Clear();
            }
            RefreshQrScannerUiState();
        }

        private void RefreshQrScannerAvailability()
        {
            if (closing)
            {
                return;
            }
            RefreshQrScannerUiState();
        }

        private void RefreshQrScannerSelectionState()
        {
            if (closing)
            {
                return;
            }
            UpdateQrActionButtons();
            RefreshPluginInteractiveStates();
        }

        private void RefreshQrScannerUiState()
        {
            if (QrScannerCard == null)
            {
                return;
            }

            // Never scan plugin catalog eagerly before first core image is shown (preserves PluginLoader zero-load redline).
            if (pluginManager != null && pluginManager.IsCatalogScanned)
            {
                QrPluginAvailability availability = QrScannerPluginService.GetAvailability(
                    pluginManager, out string statusMsg, out string installHint);

                if (availability != QrPluginAvailability.Available)
                {
                    QrPluginNoticeBanner.Visibility = Visibility.Visible;
                    QrPluginNoticeTitle.Text = statusMsg;
                    QrPluginNoticeDetail.Text = installHint;
                    QrPluginNoticeDetail.Visibility = string.IsNullOrWhiteSpace(installHint)
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                }
                else
                {
                    QrPluginNoticeBanner.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                QrPluginNoticeBanner.Visibility = Visibility.Collapsed;
            }

            if (lastQrScanResult == null && !qrScanning)
            {
                if (QrPluginNoticeBanner.Visibility == Visibility.Visible)
                {
                    QrStatusText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    QrStatusText.Visibility = Visibility.Visible;
                    QrStatusText.Foreground = (Brush)FindResource("MutedTextBrush");
                    QrStatusText.Text = currentImage != null
                        ? "按需本地离线识别，内容按纯文本展示，不会自动打开链接。"
                        : "未打开图片";
                }
            }
            else
            {
                QrStatusText.Visibility = Visibility.Visible;
            }

            UpdateQrActionButtons();
        }

        private void UpdateQrActionButtons()
        {
            if (QrScanFullButton == null || QrScanSelectionButton == null || QrScanCancelButton == null)
            {
                return;
            }

            bool hasImage = currentImage != null;
            PixelSelectionRect? sel = ActiveSelectionRect;
            bool hasSelection = hasImage && sel.HasValue && sel.Value.IsValid;

            QrScanFullButton.IsEnabled = hasImage && !qrScanning;
            QrScanSelectionButton.IsEnabled = hasSelection && !qrScanning;
            QrScanSelectionButton.Content = hasSelection
                ? $"识别选区 ({sel.Value.Width}×{sel.Value.Height})"
                : "识别选区";
            QrScanSelectionButton.ToolTip = hasSelection
                ? $"按原分辨率裁剪选区 {sel.Value.Width} × {sel.Value.Height} px 进行离线二维码识别"
                : "请先使用「视图工具 → 选区截图」框选区域";
            QrScanCancelButton.Visibility = qrScanning ? Visibility.Visible : Visibility.Collapsed;
        }

        internal async Task<QrScanServiceResult> RunQrScanAsync(bool selectionOnly)
        {
            if (closing || currentImage == null)
            {
                return null;
            }

            PixelSelectionRect? cropRect = null;
            if (selectionOnly)
            {
                PixelSelectionRect? active = ActiveSelectionRect;
                if (!active.HasValue || !active.Value.IsValid)
                {
                    ShowTransientNotice("当前没有有效选区，请先使用选区工具框选区域");
                    return null;
                }
                cropRect = active.Value;
            }

            // Ensure plugin catalog is scanned (safe here: user explicitly requested QR scan after image load).
            pluginManager.EnsureCatalogScanned();
            QrPluginAvailability avail = QrScannerPluginService.GetAvailability(
                pluginManager, out string availMsg, out string installHint);

            if (avail != QrPluginAvailability.Available)
            {
                RefreshQrScannerUiState();
                lastQrScanResult = new QrScanServiceResult
                {
                    Availability = avail,
                    Succeeded = false,
                    ErrorMessage = availMsg,
                    InstallHint = installHint
                };
                QrResultsHost.Children.Clear();
                QrStatusText.Foreground = (Brush)FindResource("DangerBrush");
                QrStatusText.Text = availMsg;
                ShowPluginNotice(avail == QrPluginAvailability.NotInstalled
                    ? "未安装二维码识别扩展包，请查看右侧详情面板的安装路径说明"
                    : availMsg, 3500);
                return lastQrScanResult;
            }

            CancelQrScanWork();
            long myGen = Interlocked.Increment(ref qrScanGeneration);
            var cts = new CancellationTokenSource();
            qrScanCts = cts;
            CancellationToken token = cts.Token;

            ImageOutputSnapshot snapshot = CreateCurrentOutputSnapshot();
            if (snapshot == null)
            {
                return null;
            }

            BitmapSource fallbackPreview = Canvas.ActiveFrame;
            if (fallbackPreview != null && !fallbackPreview.IsFrozen)
            {
                fallbackPreview = (BitmapSource)fallbackPreview.GetAsFrozen();
            }

            lastQrScanWasSelection = cropRect.HasValue;
            string scopeLabel = cropRect.HasValue
                ? $"选区 ({cropRect.Value.Width} × {cropRect.Value.Height} px)"
                : (snapshot.IsAnimated ? $"整图（第 {snapshot.FrameIndex + 1} 帧）" : "整图");
            lastQrScanScopeLabel = scopeLabel;

            qrScanning = true;
            QrPluginNoticeBanner.Visibility = Visibility.Collapsed;
            QrResultsHost.Children.Clear();
            QrStatusText.Visibility = Visibility.Visible;
            QrStatusText.Foreground = (Brush)FindResource("AccentBrush");
            QrStatusText.Text = $"正在本地离线识别{scopeLabel}…";
            UpdateQrActionButtons();

            try
            {
                QrScanServiceResult serviceResult = await Task.Run(async () =>
                {
                    OutputImageResult decoded = await ImageOutputService.DecodeFullResolutionAsync(
                        snapshot,
                        new OutputDecodeOptions
                        {
                            ApplyExifOrientation = true,
                            ApplyViewTransform = true,
                            CropRect = cropRect,
                            MaxOutputPixels = OutputOptions.PixelLimit,
                            AllowPreviewFallback = fallbackPreview != null,
                            PreviewFallbackBitmap = fallbackPreview
                        },
                        token).ConfigureAwait(false);

                    token.ThrowIfCancellationRequested();
                    return QrScannerPluginService.Decode(decoded.Bitmap, token, pluginManager);
                }, token);

                if (token.IsCancellationRequested || closing || myGen != Volatile.Read(ref qrScanGeneration))
                {
                    return null;
                }

                lastQrScanResult = serviceResult;
                RenderQrScanResult(serviceResult, scopeLabel);
                return serviceResult;
            }
            catch (OperationCanceledException)
            {
                if (!closing && myGen == Volatile.Read(ref qrScanGeneration))
                {
                    QrStatusText.Foreground = (Brush)FindResource("MutedTextBrush");
                    QrStatusText.Text = "已取消二维码识别";
                }
                return null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Never log sensitive content or paths; display user-friendly message only.
                var fail = new QrScanServiceResult
                {
                    Availability = QrPluginAvailability.Available,
                    Succeeded = false,
                    ErrorMessage = $"识别失败：{ex.Message}"
                };
                if (!closing && myGen == Volatile.Read(ref qrScanGeneration))
                {
                    lastQrScanResult = fail;
                    RenderQrScanResult(fail, scopeLabel);
                }
                return fail;
            }
            finally
            {
                if (ReferenceEquals(qrScanCts, cts))
                {
                    qrScanCts = null;
                    cts.Dispose();
                }
                if (!closing && myGen == Volatile.Read(ref qrScanGeneration))
                {
                    qrScanning = false;
                    UpdateQrActionButtons();
                }
            }
        }

        private void RenderQrScanResult(QrScanServiceResult result, string scopeLabel)
        {
            QrResultsHost.Children.Clear();
            RefreshQrScannerUiState();

            if (result == null)
            {
                return;
            }

            if (result.Availability != QrPluginAvailability.Available || !result.Succeeded)
            {
                QrStatusText.Visibility = QrPluginNoticeBanner.Visibility == Visibility.Visible
                    ? Visibility.Collapsed : Visibility.Visible;
                QrStatusText.Foreground = (Brush)FindResource("DangerBrush");
                QrStatusText.Text = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? $"未能完成{scopeLabel}识别。"
                    : result.ErrorMessage;
                AddQrRetryRow();
                return;
            }

            QrStatusText.Visibility = Visibility.Visible;
            int count = result.Items?.Count ?? 0;
            if (count == 0)
            {
                QrStatusText.Foreground = (Brush)FindResource("MutedTextBrush");
                QrStatusText.Text = $"未在{scopeLabel}中识别到二维码。";
                AddQrRetryRow();
                return;
            }

            QrStatusText.Foreground = (Brush)FindResource("SuccessBrush");
            QrStatusText.Text = $"已在{scopeLabel}中识别到 {count} 个二维码（纯文本展示，不自动打开链接）";

            Brush mutedBrush = (Brush)FindResource("MutedTextBrush");
            Brush textBrush = (Brush)FindResource("TextBrush");
            Brush accentBrush = (Brush)FindResource("AccentBrush");
            Style btnStyle = (Style)FindResource("ToolbarButton");

            for (int i = 0; i < count; i++)
            {
                QrCodeItem item = result.Items[i];
                string text = item?.Text ?? "";
                int displayIndex = i + 1;

                var card = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 6, 8, 7),
                    Margin = new Thickness(0, 6, 0, 0)
                };

                var body = new StackPanel();

                var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var copyBtn = new Button
                {
                    Style = btnStyle,
                    Content = "复制",
                    Height = 22,
                    MinWidth = 38,
                    FontSize = 11,
                    Padding = new Thickness(6, 0, 6, 0),
                    Foreground = accentBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = $"复制第 {displayIndex} 条二维码纯文本内容"
                };
                AutomationProperties.SetName(copyBtn, $"复制第 {displayIndex} 条二维码内容");
                string capturedText = text;
                int capturedIdx = displayIndex;
                copyBtn.Click += (_, _) => _ = CopyQrItemTextAsync(capturedText, capturedIdx);
                DockPanel.SetDock(copyBtn, Dock.Right);
                headerDock.Children.Add(copyBtn);

                var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                headerLeft.Children.Add(new TextBlock
                {
                    Text = $"#{displayIndex}",
                    Foreground = accentBrush,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });

                if (LooksLikeUrl(text))
                {
                    headerLeft.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x28, 0x75, 0xCA, 0xFF)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x75, 0xCA, 0xFF)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 1, 5, 1),
                        Margin = new Thickness(6, 0, 0, 0),
                        Child = new TextBlock
                        {
                            Text = "网址 · 纯文本",
                            Foreground = accentBrush,
                            FontSize = 10.5
                        }
                    });
                }
                else
                {
                    headerLeft.Children.Add(new TextBlock
                    {
                        Text = "纯文本",
                        Foreground = mutedBrush,
                        FontSize = 11,
                        Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                headerDock.Children.Add(headerLeft);
                body.Children.Add(headerDock);

                // Strictly plain read-only selectable TextBox; NEVER a clickable Hyperlink or process launcher.
                var textBox = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = textBrush,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Padding = new Thickness(0),
                    SelectionBrush = accentBrush
                };
                AutomationProperties.SetName(textBox, $"第 {displayIndex} 条二维码纯文本");
                body.Children.Add(textBox);

                card.Child = body;
                QrResultsHost.Children.Add(card);
            }
        }

        private void AddQrRetryRow()
        {
            var retryBtn = new Button
            {
                Style = (Style)FindResource("ToolbarButton"),
                Content = "重试识别",
                Height = 24,
                FontSize = 11.5,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromRgb(0x26, 0x2C, 0x36)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
            };
            bool retrySelection = lastQrScanWasSelection && ActiveSelectionRect.HasValue;
            retryBtn.Click += (_, _) => _ = RunQrScanAsync(retrySelection);
            QrResultsHost.Children.Add(retryBtn);
        }

        private async Task CopyQrItemTextAsync(string text, int indexNumber)
        {
            if (closing)
            {
                return;
            }
            try
            {
                var formats = new Dictionary<uint, byte[]>
                {
                    [13] = Encoding.Unicode.GetBytes((text ?? "") + "\0")
                };
                await OutputClipboard.WriteAsync(new WindowInteropHelper(this).Handle, formats);
                ShowTransientNotice($"已复制第 {indexNumber} 条二维码内容");
            }
            catch (Exception)
            {
                ShowTransientNotice("无法复制，剪贴板正忙");
            }
        }

        private static bool LooksLikeUrl(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            string trimmed = text.TrimStart();
            return trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase);
        }

        private void CancelQrScanWork()
        {
            Interlocked.Increment(ref qrScanGeneration);
            Cancel(ref qrScanCts);
            qrScanning = false;
        }

        private void DisposeQrScanner()
        {
            CancelQrScanWork();
            lastQrScanResult = null;
        }
    }
}
