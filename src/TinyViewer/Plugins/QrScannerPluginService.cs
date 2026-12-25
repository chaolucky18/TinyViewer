using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;

namespace TinyViewer.Plugins
{
    internal enum QrPluginAvailability
    {
        Available = 0,
        NotInstalled = 1,
        Disabled = 2,
        Faulted = 3
    }

    internal sealed class QrScanServiceResult
    {
        internal QrPluginAvailability Availability { get; set; }
        internal bool Succeeded { get; set; }
        internal string ErrorMessage { get; set; }
        internal string InstallHint { get; set; }
        internal IReadOnlyList<QrCodeItem> Items { get; set; } = Array.Empty<QrCodeItem>();
    }

    /// <summary>
    /// 宿主侧二维码识别可选插件桥接服务（B01）。
    /// 严格遵守：
    /// 1) 首图前零提前加载插件 DLL，仅在用户触发识别时按需加载 tinyviewer.qr-scanner；
    /// 2) 卸下或禁用可选包时优雅提示安装路径，不影响核心看图；
    /// 3) 严禁将识别出的二维码正文写入日志，严禁联网或自动打开链接。
    /// </summary>
    internal static class QrScannerPluginService
    {
        internal const string QrScannerPluginId = "tinyviewer.qr-scanner";

        internal const string InstallPathHint =
            "请将独立扩展包文件夹放入以下任一位置后重启：\n" +
            "• TinyViewer.exe 所在目录\\plugins\\tinyviewer.qr-scanner\\\n" +
            "• %APPDATA%\\TinyViewer\\plugins\\tinyviewer.qr-scanner\\";

        internal static QrPluginAvailability GetAvailability(
            PluginManager manager,
            out string statusMessage,
            out string installHint)
        {
            PluginManager target = manager ?? PluginManager.Current;
            IReadOnlyList<PluginDescriptor> all = target.GetAllPlugins();
            PluginDescriptor descriptor = all.FirstOrDefault(p =>
                string.Equals(p.Id, QrScannerPluginId, StringComparison.OrdinalIgnoreCase));

            if (descriptor == null)
            {
                statusMessage = "未安装二维码识别扩展包（tinyviewer.qr-scanner）。";
                installHint = InstallPathHint;
                return QrPluginAvailability.NotInstalled;
            }

            if (descriptor.Status == PluginStatus.Faulted)
            {
                statusMessage = string.IsNullOrWhiteSpace(descriptor.ErrorMessage)
                    ? "二维码识别扩展包当前异常，已自动隔离。"
                    : $"二维码识别扩展包不可用：{descriptor.ErrorMessage}";
                installHint = InstallPathHint;
                return QrPluginAvailability.Faulted;
            }

            if (!descriptor.Enabled || descriptor.Status == PluginStatus.Disabled)
            {
                statusMessage = "二维码识别扩展包已禁用，请在「设置 → 插件管理」中重新启用。";
                installHint = "";
                return QrPluginAvailability.Disabled;
            }

            statusMessage = "本地离线按需识别，结果仅以纯文本展示。";
            installHint = "";
            return QrPluginAvailability.Available;
        }

        internal static QrScanServiceResult Decode(
            BitmapSource bitmap,
            CancellationToken cancellationToken = default,
            PluginManager manager = null)
        {
            PluginManager target = manager ?? PluginManager.Current;
            QrPluginAvailability availability = GetAvailability(target, out string statusMsg, out string installHint);
            if (availability != QrPluginAvailability.Available)
            {
                return new QrScanServiceResult
                {
                    Availability = availability,
                    Succeeded = false,
                    ErrorMessage = statusMsg,
                    InstallHint = installHint
                };
            }

            if (bitmap == null)
            {
                return new QrScanServiceResult
                {
                    Availability = QrPluginAvailability.Available,
                    Succeeded = false,
                    ErrorMessage = "当前没有可供识别的图像。"
                };
            }

            PluginEntry entry = target.GetEnabledEntries(PluginKind.DetailPanel)
                .FirstOrDefault(e => string.Equals(e.Id, QrScannerPluginId, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                return new QrScanServiceResult
                {
                    Availability = QrPluginAvailability.Disabled,
                    Succeeded = false,
                    ErrorMessage = "二维码识别扩展包当前未启用。",
                    InstallHint = InstallPathHint
                };
            }

            if (!target.TryGetOrLoadPlugin(entry, out IQrDecoderPlugin plugin))
            {
                return new QrScanServiceResult
                {
                    Availability = QrPluginAvailability.Faulted,
                    Succeeded = false,
                    ErrorMessage = string.IsNullOrWhiteSpace(entry.ErrorMessage)
                        ? "二维码识别扩展包加载失败。"
                        : $"二维码识别扩展包不可用：{entry.ErrorMessage}",
                    InstallHint = InstallPathHint
                };
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                QrDecodeResult raw = plugin.Decode(bitmap, cancellationToken);
                if (raw == null)
                {
                    return new QrScanServiceResult
                    {
                        Availability = QrPluginAvailability.Available,
                        Succeeded = false,
                        ErrorMessage = "二维码识别未返回有效结果。"
                    };
                }

                return new QrScanServiceResult
                {
                    Availability = QrPluginAvailability.Available,
                    Succeeded = raw.Succeeded,
                    ErrorMessage = raw.ErrorMessage,
                    Items = raw.Items ?? Array.Empty<QrCodeItem>()
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Never log QR text; isolate plugin fault with exception type only.
                target.MarkFaulted(entry, $"二维码识别异常：{ex.GetType().Name}");
                return new QrScanServiceResult
                {
                    Availability = QrPluginAvailability.Faulted,
                    Succeeded = false,
                    ErrorMessage = $"二维码识别异常，已自动隔离：{ex.GetType().Name}",
                    InstallHint = InstallPathHint
                };
            }
        }
    }
}
