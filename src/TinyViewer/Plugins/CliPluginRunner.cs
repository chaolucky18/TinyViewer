using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyViewer.Plugins
{
    internal sealed class CliCommandResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
    }

    internal static class CliPluginRunner
    {
        private const int MaxCapturedChars = 4096;

        internal static async Task<CliCommandResult> RunCommandAsync(
            string pluginDirectory,
            CliCommandManifest command,
            string currentFilePath,
            CancellationToken cancellationToken)
        {
            if (command == null)
            {
                return new CliCommandResult { Success = false, Message = "命令配置无效。" };
            }
            if (command.RequireImage && string.IsNullOrEmpty(currentFilePath))
            {
                return new CliCommandResult { Success = false, Message = "请先打开一张图片。" };
            }

            string executable = ResolveExecutable(command.Executable, pluginDirectory);
            string arguments = CommandLineEscaper.BuildCommandArguments(command.Args, currentFilePath);
            string workingDir = ResolveWorkingDirectory(currentFilePath, pluginDirectory);

            bool isBackground = string.Equals(command.RunMode, "background", StringComparison.OrdinalIgnoreCase);

            var psi = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = isBackground,
                RedirectStandardOutput = isBackground,
                RedirectStandardError = isBackground
            };

            if (!isBackground)
            {
                try
                {
                    using Process proc = Process.Start(psi);
                    if (proc == null)
                    {
                        return new CliCommandResult { Success = false, Message = $"无法启动外部程序：{command.Executable}" };
                    }
                    return new CliCommandResult { Success = true };
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning("CLI detached command '{0}' failed: {1}", command.Id, ex.Message);
                    return new CliCommandResult { Success = false, Message = $"启动外部程序失败：{ex.Message}" };
                }
            }

            return await Task.Run(() => ExecuteBackgroundCommand(psi, command, cancellationToken), cancellationToken);
        }

        private static CliCommandResult ExecuteBackgroundCommand(
            ProcessStartInfo psi,
            CliCommandManifest command,
            CancellationToken cancellationToken)
        {
            var stderr = new StringBuilder();
            var stdout = new StringBuilder();
            using var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) => AppendCapped(stdout, e.Data);
            proc.ErrorDataReceived += (_, e) => AppendCapped(stderr, e.Data);

            try
            {
                if (!proc.Start())
                {
                    return new CliCommandResult { Success = false, Message = $"无法启动外部命令：{command.Executable}" };
                }
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                using CancellationTokenRegistration cancelReg = cancellationToken.Register(() => KillSafe(proc));
                int timeoutMs = Math.Max(PluginManifestValidator.MinTimeoutMs,
                    Math.Min(PluginManifestValidator.MaxTimeoutMs, command.TimeoutMs));
                bool exited = proc.WaitForExit(timeoutMs);
                if (!exited)
                {
                    KillSafe(proc);
                    return new CliCommandResult
                    {
                        Success = false,
                        Message = cancellationToken.IsCancellationRequested
                            ? "外部命令已取消。"
                            : $"外部命令执行超时（>{timeoutMs / 1000} 秒），已强制结束。"
                    };
                }

                // Flush async redirected streams.
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                {
                    string detail = FirstLine(stderr.ToString()) ?? FirstLine(stdout.ToString());
                    string msg = string.IsNullOrEmpty(detail)
                        ? $"外部命令执行失败（退出码 {proc.ExitCode}）。"
                        : $"外部命令执行失败（退出码 {proc.ExitCode}）：{detail}";
                    return new CliCommandResult { Success = false, Message = msg };
                }

                return new CliCommandResult { Success = true, Message = $"已完成：{command.Label}" };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                KillSafe(proc);
                Trace.TraceWarning("CLI background command '{0}' failed: {1}", command.Id, ex.Message);
                return new CliCommandResult { Success = false, Message = $"外部命令执行异常：{ex.Message}" };
            }
        }

        internal static DecodedImageResult DecodeViaCli(
            string pluginDirectory,
            CliDecoderManifest decoder,
            ImageDecodeRequest request)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            string tempOut = Path.Combine(Path.GetTempPath(), $"tinyviewer-cli-{Guid.NewGuid():N}.png");
            try
            {
                var placeholders = CommandLineEscaper.CreateFilePlaceholders(request.FilePath);
                placeholders["outPng"] = tempOut;
                placeholders["maxWidth"] = Math.Max(1, request.TargetMaxWidth).ToString(CultureInfo.InvariantCulture);
                placeholders["maxHeight"] = Math.Max(1, request.TargetMaxHeight).ToString(CultureInfo.InvariantCulture);

                string executable = ResolveExecutable(decoder.Executable, pluginDirectory);
                string arguments = CommandLineEscaper.BuildArguments(decoder.Args, placeholders);

                var psi = new ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = arguments,
                    WorkingDirectory = ResolveWorkingDirectory(request.FilePath, pluginDirectory),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                var stderr = new StringBuilder();
                using var proc = new Process { StartInfo = psi };
                proc.OutputDataReceived += (_, _) => { };
                proc.ErrorDataReceived += (_, e) => AppendCapped(stderr, e.Data);

                if (!proc.Start())
                {
                    throw new InvalidOperationException($"无法启动 CLI 解码器：{decoder.Executable}");
                }
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                using CancellationTokenRegistration cancelReg = request.CancellationToken.Register(() => KillSafe(proc));
                int timeoutMs = Math.Max(PluginManifestValidator.MinTimeoutMs,
                    Math.Min(PluginManifestValidator.MaxTimeoutMs, decoder.TimeoutMs));
                bool exited = proc.WaitForExit(timeoutMs);
                if (!exited)
                {
                    KillSafe(proc);
                    request.CancellationToken.ThrowIfCancellationRequested();
                    throw new TimeoutException($"CLI 解码器超时（>{timeoutMs} ms），已强制终止。");
                }
                proc.WaitForExit();
                request.CancellationToken.ThrowIfCancellationRequested();

                if (proc.ExitCode != 0)
                {
                    string detail = FirstLine(stderr.ToString());
                    throw new InvalidDataException(string.IsNullOrEmpty(detail)
                        ? $"CLI 解码器退出码 {proc.ExitCode}。"
                        : $"CLI 解码器错误：{detail}");
                }

                if (!File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
                {
                    throw new InvalidDataException("CLI 解码器未生成有效输出图片。");
                }

                using var fs = new FileStream(tempOut, FileMode.Open, FileAccess.Read, FileShare.Read);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = fs;
                bitmap.EndInit();
                bitmap.Freeze();

                string label = !string.IsNullOrWhiteSpace(decoder.FormatLabel)
                    ? decoder.FormatLabel
                    : (request.Extension ?? "").TrimStart('.').ToUpperInvariant();

                PixelFormat pf = bitmap.Format;
                bool hasAlpha = pf == PixelFormats.Bgra32 || pf == PixelFormats.Pbgra32
                    || pf == PixelFormats.Rgba64 || pf == PixelFormats.Prgba64;

                return new DecodedImageResult
                {
                    Bitmap = bitmap,
                    OriginalWidth = bitmap.PixelWidth,
                    OriginalHeight = bitmap.PixelHeight,
                    Orientation = 1,
                    FormatDisplayName = string.IsNullOrEmpty(label) ? "IMAGE" : label,
                    HasAlpha = hasAlpha
                };
            }
            finally
            {
                try
                {
                    if (File.Exists(tempOut))
                    {
                        File.Delete(tempOut);
                    }
                }
                catch (Exception)
                {
                    // Best-effort temp cleanup.
                }
            }
        }

        internal static string ResolveExecutable(string executable, string pluginDirectory)
        {
            if (string.IsNullOrWhiteSpace(executable))
            {
                return executable;
            }
            string trimmed = executable.Trim();
            if (!Path.IsPathRooted(trimmed) &&
                !string.IsNullOrEmpty(pluginDirectory) &&
                PluginManifestValidator.TryResolveContainedPath(pluginDirectory, trimmed, out string bundled) &&
                File.Exists(ImageFiles.Access(bundled)))
            {
                return bundled;
            }
            return trimmed;
        }

        private static string ResolveWorkingDirectory(string currentFilePath, string pluginDirectory)
        {
            try
            {
                if (!string.IsNullOrEmpty(currentFilePath))
                {
                    string dir = Path.GetDirectoryName(ImageFiles.Display(currentFilePath));
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(ImageFiles.Access(dir)))
                    {
                        return dir;
                    }
                }
            }
            catch (Exception)
            {
            }
            if (!string.IsNullOrEmpty(pluginDirectory) && Directory.Exists(ImageFiles.Access(pluginDirectory)))
            {
                return pluginDirectory;
            }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private static void AppendCapped(StringBuilder sb, string line)
        {
            if (line == null) return;
            lock (sb)
            {
                if (sb.Length >= MaxCapturedChars) return;
                if (sb.Length > 0) sb.Append('\n');
                int remaining = MaxCapturedChars - sb.Length;
                sb.Append(line.Length <= remaining ? line : line.Substring(0, remaining));
            }
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string trimmed = text.Trim();
            int nl = trimmed.IndexOfAny(new[] { '\r', '\n' });
            string line = nl >= 0 ? trimmed.Substring(0, nl).Trim() : trimmed;
            return line.Length > 160 ? line.Substring(0, 160) + "…" : line;
        }

        private static void KillSafe(Process proc)
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill();
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
