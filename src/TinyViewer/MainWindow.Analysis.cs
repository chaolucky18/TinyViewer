using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TinyViewer.Plugins;

namespace TinyViewer
{
    public partial class MainWindow
    {
        private CancellationTokenSource hashCts;
        private long hashGeneration;
        private FileHashResult currentHashResult;
        private FileSystemWatcher hashFileWatcher;
        private CancellationTokenSource privacyCts;
        private long privacyGeneration;
        private PrivacyInspectionReport currentPrivacyReport;
        private ImageDetails currentImageDetails;
        private bool revealSensitivePrivacy;

        internal PrivacyInspectionReport CurrentPrivacyReport => currentPrivacyReport;
        internal ImageDetails CurrentImageDetails => currentImageDetails;
        internal FileHashResult CurrentHashResult => currentHashResult;
        internal bool RevealSensitivePrivacy => revealSensitivePrivacy;

        private void RegisterPrivacyActions()
        {
            RegisterHostMenuActions("host.privacy", new[]
            {
                new HostMenuAction
                {
                    Group = ContextMenuGroup.SaveAndExport,
                    ActionId = "PrivacyStripCopy",
                    Order = 250,
                    Label = "清除隐私并生成副本…",
                    ToolTip = "清除 EXIF / GPS / XMP / IPTC 等隐私信息并另存为新副本",
                    RequiresImage = true,
                    Execute = OpenPrivacyCopyDialog
                }
            });
        }

        private void ResetAnalysisDetails()
        {
            CancelHashWork(clearDisplay: true);
            CancelPrivacyWork();
            currentImageDetails = null;
            currentPrivacyReport = null;
            revealSensitivePrivacy = false;

            if (!detailsOpen)
            {
                return;
            }

            FormatMismatchBanner.Visibility = Visibility.Collapsed;
            FormatMismatchText.Text = "";
            OriginalFileRows.ItemsSource = null;
            PixelEstimateRows.ItemsSource = null;
            ApplyPrivacyUiEmpty();
            UpdateHashUiIdle();
        }

        private void ApplyEnhancedDetails(ImageDetails details)
        {
            currentImageDetails = details;
            if (details == null)
            {
                FormatMismatchBanner.Visibility = Visibility.Collapsed;
                OriginalFileRows.ItemsSource = null;
                PixelEstimateRows.ItemsSource = null;
                return;
            }

            if (details.FormatInfo?.IsMismatch == true)
            {
                FormatMismatchText.Text = details.FormatInfo.WarningText;
                FormatMismatchBanner.Visibility = Visibility.Visible;
            }
            else
            {
                FormatMismatchText.Text = "";
                FormatMismatchBanner.Visibility = Visibility.Collapsed;
            }

            OriginalFileRows.ItemsSource = details.OriginalFile;
            PixelEstimateRows.ItemsSource = details.PixelEstimates;
            ApplyGpsRowsWithMasking(details.Location);
            UpdateHashUiIdle();
        }

        private void ApplyGpsRowsWithMasking(Dictionary<string, string> location)
        {
            if (location == null)
            {
                GpsRows.ItemsSource = null;
                return;
            }

            var display = new Dictionary<string, string>(location.Count);
            foreach (KeyValuePair<string, string> pair in location)
            {
                string val = pair.Value;
                if (!revealSensitivePrivacy && !string.IsNullOrWhiteSpace(val) && val != "无")
                {
                    display[pair.Key] = PrivacyInspector.MaskSensitiveValue(PrivacyCategory.GpsLocation, val);
                }
                else
                {
                    display[pair.Key] = val;
                }
            }
            GpsRows.ItemsSource = display;
        }

        // ==================== A07 On-Demand Streaming Hash ====================

        private void ComputeHashClicked(object sender, RoutedEventArgs e)
        {
            _ = StartHashComputationAsync();
        }

        private void CancelHashClicked(object sender, RoutedEventArgs e)
        {
            CancelHashWork(clearDisplay: false);
            HashStatusText.Text = "已取消计算";
            UpdateHashButtons(running: false);
        }

        private void CopyMd5Clicked(object sender, RoutedEventArgs e)
        {
            CopyValidatedHash(isSha256: false);
        }

        private void CopySha256Clicked(object sender, RoutedEventArgs e)
        {
            CopyValidatedHash(isSha256: true);
        }

        private void CopyValidatedHash(bool isSha256)
        {
            if (!VerifyHashFreshness())
            {
                ShowTransientNotice("原文件已变化，校验结果已失效");
                return;
            }
            string value = isSha256 ? currentHashResult?.Sha256 : currentHashResult?.Md5;
            if (string.IsNullOrWhiteSpace(value)) return;
            try
            {
                Clipboard.SetText(value);
                ShowTransientNotice(isSha256 ? "已复制 SHA-256" : "已复制 MD5");
            }
            catch (Exception)
            {
                ShowTransientNotice("无法复制，剪贴板正忙");
            }
        }

        internal async Task StartHashComputationAsync()
        {
            if (closing || !detailsOpen || string.IsNullOrEmpty(currentPath))
            {
                return;
            }

            string targetPath = currentPath;
            CancelHashWork(clearDisplay: false);

            long myGen = Interlocked.Increment(ref hashGeneration);
            var cts = new CancellationTokenSource();
            hashCts = cts;
            CancellationToken token = cts.Token;

            UpdateHashButtons(running: true);
            HashStatusText.Foreground = (Brush)FindResource("AccentBrush");
            HashStatusText.Text = "正在流式计算原文件校验值…";
            HashValuesPanel.Visibility = Visibility.Collapsed;

            var progress = new Progress<double>(ratio =>
            {
                if (myGen != Volatile.Read(ref hashGeneration) || closing || !detailsOpen) return;
                HashStatusText.Text = $"正在计算… {(ratio * 100.0).ToString("0", CultureInfo.InvariantCulture)}%";
            });

            try
            {
                FileIdentitySnapshot.TryCapture(targetPath, out FileIdentitySnapshot startId);
                FileHashResult result = await ImageDetails.ComputeHashesAsync(targetPath, startId, progress, token);

                if (token.IsCancellationRequested || closing || !detailsOpen ||
                    myGen != Volatile.Read(ref hashGeneration) ||
                    !string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (!result.IsValid)
                {
                    currentHashResult = result;
                    HashValuesPanel.Visibility = Visibility.Collapsed;
                    HashStatusText.Foreground = (Brush)FindResource("DangerBrush");
                    HashStatusText.Text = result.InvalidReason ?? "原文件已变化，结果已失效";
                    return;
                }

                currentHashResult = result;
                Md5ValueBox.Text = result.Md5;
                Sha256ValueBox.Text = result.Sha256;
                HashValuesPanel.Visibility = Visibility.Visible;
                HashStatusText.Foreground = (Brush)FindResource("SuccessBrush");
                HashStatusText.Text = "已完成（针对当前原文件）";
                AttachHashWatcher(targetPath, myGen);
            }
            catch (OperationCanceledException)
            {
                if (!closing && myGen == Volatile.Read(ref hashGeneration))
                {
                    HashStatusText.Foreground = (Brush)FindResource("MutedTextBrush");
                    HashStatusText.Text = "已取消计算";
                }
            }
            catch (Exception)
            {
                if (!closing && myGen == Volatile.Read(ref hashGeneration))
                {
                    HashValuesPanel.Visibility = Visibility.Collapsed;
                    HashStatusText.Foreground = (Brush)FindResource("DangerBrush");
                    HashStatusText.Text = "无法读取原文件以计算校验值";
                }
            }
            finally
            {
                if (ReferenceEquals(hashCts, cts))
                {
                    hashCts = null;
                    cts.Dispose();
                }
                if (!closing && myGen == Volatile.Read(ref hashGeneration))
                {
                    UpdateHashButtons(running: false);
                }
            }
        }

        internal bool VerifyHashFreshness()
        {
            FileHashResult result = currentHashResult;
            if (result == null || !result.IsValid || result.Identity == null)
            {
                return false;
            }

            if (result.Identity.VerifyUnchanged() != FileIdentityStatus.Unchanged)
            {
                InvalidateCurrentHash("原文件已变化，校验结果已失效，请重新计算");
                return false;
            }
            return true;
        }

        private void InvalidateCurrentHash(string reason)
        {
            if (currentHashResult != null)
            {
                currentHashResult.IsValid = false;
                currentHashResult.InvalidReason = reason;
            }
            DisposeHashWatcher();
            if (!closing)
            {
                HashValuesPanel.Visibility = Visibility.Collapsed;
                HashStatusText.Foreground = (Brush)FindResource("DangerBrush");
                HashStatusText.Text = reason;
                CopyMd5Button.IsEnabled = false;
                CopySha256Button.IsEnabled = false;
            }
        }

        private void AttachHashWatcher(string targetPath, long generationId)
        {
            DisposeHashWatcher();
            try
            {
                string display = ImageFiles.Display(targetPath);
                string dir = Path.GetDirectoryName(display);
                string name = Path.GetFileName(display);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name) || !Directory.Exists(dir))
                {
                    return;
                }

                var watcher = new FileSystemWatcher(dir, name)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };

                void OnChanged(object s, FileSystemEventArgs e)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (closing || generationId != Volatile.Read(ref hashGeneration)) return;
                        VerifyHashFreshness();
                    }));
                }

                watcher.Changed += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Renamed += (s, e) => OnChanged(s, e);
                hashFileWatcher = watcher;
            }
            catch (Exception)
            {
                // Watcher is best-effort; VerifyHashFreshness still validates on copy/read.
            }
        }

        private void DisposeHashWatcher()
        {
            FileSystemWatcher watcher = hashFileWatcher;
            hashFileWatcher = null;
            if (watcher != null)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }

        private void CancelHashWork(bool clearDisplay)
        {
            Interlocked.Increment(ref hashGeneration);
            Cancel(ref hashCts);
            DisposeHashWatcher();
            if (clearDisplay)
            {
                currentHashResult = null;
            }
        }

        private void UpdateHashUiIdle()
        {
            bool hasFile = !string.IsNullOrEmpty(currentPath);
            ComputeHashButton.IsEnabled = hasFile;
            CancelHashButton.Visibility = Visibility.Collapsed;
            HashValuesPanel.Visibility = Visibility.Collapsed;
            CopyMd5Button.IsEnabled = false;
            CopySha256Button.IsEnabled = false;
            HashStatusText.Foreground = (Brush)FindResource("MutedTextBrush");
            HashStatusText.Text = hasFile ? "按需点击计算原文件 MD5 / SHA-256" : "未打开图片";
        }

        private void UpdateHashButtons(bool running)
        {
            bool hasFile = !string.IsNullOrEmpty(currentPath);
            ComputeHashButton.IsEnabled = hasFile && !running;
            CancelHashButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            bool validHash = currentHashResult?.IsValid == true;
            CopyMd5Button.IsEnabled = validHash && !running;
            CopySha256Button.IsEnabled = validHash && !running;
        }

        // ==================== B05 Privacy Inspection ====================

        private async Task ReadPrivacyDetailsAsync(string path)
        {
            if (closing || !detailsOpen || string.IsNullOrEmpty(path))
            {
                return;
            }

            CancelPrivacyWork();
            long myGen = Interlocked.Increment(ref privacyGeneration);
            var cts = new CancellationTokenSource();
            privacyCts = cts;
            CancellationToken token = cts.Token;

            try
            {
                PrivacyInspectionReport report = await detailsLane.Run(
                    () => PrivacyInspector.Inspect(path, token), token);

                if (token.IsCancellationRequested || closing || !detailsOpen ||
                    myGen != Volatile.Read(ref privacyGeneration) ||
                    !string.Equals(currentPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                currentPrivacyReport = report;
                RenderPrivacyReport(report);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // Never log file paths, GPS, or sensitive metadata values.
                if (!token.IsCancellationRequested && !closing && detailsOpen &&
                    myGen == Volatile.Read(ref privacyGeneration))
                {
                    currentPrivacyReport = new PrivacyInspectionReport
                    {
                        Status = PrivacyInspectionStatus.UnavailableOrLimited,
                        StatusTitle = "格式或字段无法检查",
                        StatusDetail = "本地隐私检查未能完成，请勿默认视为无隐私信息。"
                    };
                    RenderPrivacyReport(currentPrivacyReport);
                }
            }
            finally
            {
                if (ReferenceEquals(privacyCts, cts))
                {
                    privacyCts = null;
                    cts.Dispose();
                }
            }
        }

        private void CancelPrivacyWork()
        {
            Interlocked.Increment(ref privacyGeneration);
            Cancel(ref privacyCts);
        }

        private void ApplyPrivacyUiEmpty()
        {
            PrivacyStatusBadge.Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20));
            PrivacyStatusBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
            PrivacyStatusTitle.Foreground = (Brush)FindResource("MutedTextBrush");
            PrivacyStatusTitle.Text = string.IsNullOrEmpty(currentPath) ? "未打开图片" : "正在检查…";
            PrivacyStatusDetail.Text = string.IsNullOrEmpty(currentPath)
                ? "打开图片后在本地离线检查 EXIF / GPS / XMP / IPTC 等隐私字段。"
                : "";
            PrivacyRevealButton.Visibility = Visibility.Collapsed;
            OpenPrivacyCopyButton.IsEnabled = currentImage != null;
            PrivacyItemsHost.Children.Clear();
        }

        private void RenderPrivacyReport(PrivacyInspectionReport report)
        {
            PrivacyItemsHost.Children.Clear();
            if (report == null)
            {
                ApplyPrivacyUiEmpty();
                return;
            }

            switch (report.Status)
            {
                case PrivacyInspectionStatus.Detected:
                    PrivacyStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xAB, 0xA3));
                    PrivacyStatusBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xAB, 0xA3));
                    PrivacyStatusTitle.Foreground = (Brush)FindResource("DangerBrush");
                    break;
                case PrivacyInspectionStatus.CleanChecked:
                    PrivacyStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0x81, 0xD8, 0xAE));
                    PrivacyStatusBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x81, 0xD8, 0xAE));
                    PrivacyStatusTitle.Foreground = (Brush)FindResource("SuccessBrush");
                    break;
                default:
                    PrivacyStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xF6, 0xC8, 0x7E));
                    PrivacyStatusBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xF6, 0xC8, 0x7E));
                    PrivacyStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xC8, 0x7E));
                    break;
            }

            PrivacyStatusTitle.Text = report.StatusTitle;
            PrivacyStatusDetail.Text = report.StatusDetail;
            OpenPrivacyCopyButton.IsEnabled = currentImage != null;

            bool hasSensitive = report.HasSensitiveItems ||
                (currentImageDetails?.Location.Values.Any(v => !string.IsNullOrWhiteSpace(v) && v != "无") == true);
            PrivacyRevealButton.Visibility = hasSensitive ? Visibility.Visible : Visibility.Collapsed;
            PrivacyRevealButton.Content = revealSensitivePrivacy ? "隐藏敏感值" : "显示敏感值";

            if (report.Items.Count == 0)
            {
                return;
            }

            Brush mutedBrush = (Brush)FindResource("MutedTextBrush");
            Brush textBrush = (Brush)FindResource("TextBrush");
            Brush accentBrush = (Brush)FindResource("AccentBrush");
            Style copyBtnStyle = (Style)FindResource("ToolbarButton");

            foreach (IGrouping<PrivacyCategory, PrivacyFieldItem> group in report.Items.GroupBy(i => i.Category))
            {
                PrivacyItemsHost.Children.Add(new TextBlock
                {
                    Text = PrivacyInspectionReport.GetCategoryDisplayName(group.Key),
                    Foreground = accentBrush,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 7, 0, 3)
                });

                foreach (PrivacyFieldItem item in group)
                {
                    var row = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(7, 5, 5, 5),
                        Margin = new Thickness(0, 0, 0, 4)
                    };

                    var dock = new DockPanel();
                    var copyBtn = new Button
                    {
                        Style = copyBtnStyle,
                        Content = "复制",
                        Height = 22,
                        MinWidth = 36,
                        FontSize = 11,
                        Padding = new Thickness(5, 0, 5, 0),
                        Foreground = accentBrush,
                        VerticalAlignment = VerticalAlignment.Top,
                        ToolTip = $"复制 {item.Label}"
                    };
                    AutomationProperties.SetName(copyBtn, "复制" + item.Label);
                    PrivacyFieldItem captured = item;
                    copyBtn.Click += (_, _) => CopyPrivacyField(captured);
                    DockPanel.SetDock(copyBtn, Dock.Right);
                    dock.Children.Add(copyBtn);

                    var stack = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
                    stack.Children.Add(new TextBlock
                    {
                        Text = $"{item.Label}  [{item.Source}]",
                        Foreground = mutedBrush,
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap
                    });
                    stack.Children.Add(new TextBlock
                    {
                        Text = item.GetDisplayValue(revealSensitivePrivacy),
                        Foreground = item.IsSensitive && !revealSensitivePrivacy ? mutedBrush : textBrush,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0)
                    });

                    dock.Children.Add(stack);
                    row.Child = dock;
                    PrivacyItemsHost.Children.Add(row);
                }
            }
        }

        private void CopyPrivacyField(PrivacyFieldItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.RawValue)) return;
            try
            {
                Clipboard.SetText(item.RawValue);
                ShowTransientNotice($"已复制 {item.Label}");
            }
            catch (Exception)
            {
                ShowTransientNotice("无法复制，剪贴板正忙");
            }
        }

        private void ToggleRevealPrivacyClicked(object sender, RoutedEventArgs e)
        {
            SetRevealSensitivePrivacy(!revealSensitivePrivacy);
        }

        internal void SetRevealSensitivePrivacy(bool reveal)
        {
            revealSensitivePrivacy = reveal;
            if (currentPrivacyReport != null)
            {
                RenderPrivacyReport(currentPrivacyReport);
            }
            if (currentImageDetails != null)
            {
                ApplyGpsRowsWithMasking(currentImageDetails.Location);
            }
        }

        // ==================== B06 Privacy Copy Dialog & Execution ====================

        private void OpenPrivacyCopyClicked(object sender, RoutedEventArgs e) => OpenPrivacyCopyDialog();

        internal async void OpenPrivacyCopyDialog()
        {
            if (outputJob != null)
            {
                outputJob.Activate();
                return;
            }
            if (currentImage == null || closing || dialogOpen)
            {
                return;
            }

            ImageOutputSnapshot source = CreateCurrentOutputSnapshot();
            if (source == null) return;

            PrivacyInspectionReport report = currentPrivacyReport;
            if (report == null)
            {
                try
                {
                    report = await Task.Run(() => PrivacyInspector.Inspect(source.FilePath));
                }
                catch (Exception)
                {
                    report = null;
                }
                if (closing) return;
            }

            var dialog = new PrivacyCopyDialog(source, report, currentImageDetails?.FormatInfo?.ActualFormat)
            {
                Owner = this
            };

            dialogOpen = true;
            bool? accepted;
            try
            {
                accepted = ShowModal(dialog);
            }
            finally
            {
                EndDialog();
            }

            if (accepted != true || closing)
            {
                return;
            }

            PrivacyCleanOptions options = dialog.Options;
            using var cancel = new CancellationTokenSource();
            outputJob = new OutputProgress(cancel, 3) { Owner = this, Title = "正在生成隐私副本" };
            PrivacyCleanResult cleanResult = null;
            try
            {
                outputJob.Show();
                IProgress<int> progress = outputJob.Progress;
                progress.Report(1);
                cleanResult = await Task.Run(() => PrivacyStripper.CreatePrivacyCopy(source, options, cancel.Token), cancel.Token);
                progress.Report(3);
            }
            catch (OperationCanceledException)
            {
                ShowTransientNotice("已取消生成隐私副本");
                return;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "隐私副本生成失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            finally
            {
                outputJob.Finish();
                outputJob = null;
            }

            if (closing || cleanResult == null) return;

            string reportBody =
                $"验证结论：{cleanResult.VerificationTitle}\n" +
                $"{cleanResult.VerificationSummary}\n\n" +
                $"颜色信息：{cleanResult.ColorProfileNote}\n" +
                $"编码说明：{cleanResult.ReencodeNote}\n" +
                $"输出文件：{cleanResult.TargetPath}";

            MessageBoxImage icon = cleanResult.VerificationStatus == PrivacyVerificationStatus.VerifiedClean
                ? MessageBoxImage.Information
                : MessageBoxImage.Warning;

            MessageBox.Show(this, reportBody, "隐私副本验证报告", MessageBoxButton.OK, icon);

            if (cleanResult.Success)
            {
                ShowTransientNotice("已生成并验证隐私副本：" + Path.GetFileName(cleanResult.TargetPath));
            }
        }

        private void DisposeAnalysis()
        {
            CancelHashWork(clearDisplay: true);
            CancelPrivacyWork();
        }
    }
}
