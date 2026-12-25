using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Media.Imaging;

namespace TinyViewer.Plugins
{
    internal sealed class PaletteColorSummary
    {
        internal byte R { get; set; }
        internal byte G { get; set; }
        internal byte B { get; set; }
        internal string Hex { get; set; }
        internal string Rgb { get; set; }
        internal double Ratio { get; set; }
        internal double Percent { get; set; }
        internal long PixelCount { get; set; }
    }

    internal sealed class PaletteServiceResult
    {
        internal bool IsAvailable { get; set; }
        internal string UnavailableReason { get; set; }
        internal IReadOnlyList<PaletteColorSummary> Colors { get; set; } = Array.Empty<PaletteColorSummary>();
        internal string EmptyReason { get; set; }
        internal long ValidSampledPixels { get; set; }
    }

    /// <summary>
    /// 宿主侧主色提取桥接服务（供 M4.4 A06 选区提色等调用）。
    /// 严格遵守：1) 首图前零提前加载插件 DLL；2) 关闭或故障隔离 tinyviewer.palette 时给出清晰降级结果而不影响其他功能。
    /// </summary>
    internal static class PalettePluginService
    {
        internal const string PalettePluginId = "tinyviewer.palette";

        internal static bool IsPalettePluginEnabled(PluginManager manager = null)
        {
            PluginManager target = manager ?? PluginManager.Current;
            IReadOnlyList<PluginEntry> entries = target.GetEnabledEntries(PluginKind.DetailPanel);
            return entries.Any(e => string.Equals(e.Id, PalettePluginId, StringComparison.OrdinalIgnoreCase));
        }

        internal static PaletteServiceResult ExtractFromBitmap(
            BitmapSource bitmap,
            int maxColors = 6,
            bool ignoreNearBlack = false,
            bool ignoreNearWhite = false,
            CancellationToken cancellationToken = default,
            PluginManager manager = null)
        {
            if (bitmap == null)
            {
                return new PaletteServiceResult
                {
                    IsAvailable = true,
                    EmptyReason = "NoImage"
                };
            }

            PluginManager target = manager ?? PluginManager.Current;
            PluginEntry entry = target.GetEnabledEntries(PluginKind.DetailPanel)
                .FirstOrDefault(e => string.Equals(e.Id, PalettePluginId, StringComparison.OrdinalIgnoreCase));

            if (entry == null)
            {
                return new PaletteServiceResult
                {
                    IsAvailable = false,
                    UnavailableReason = "主色提取插件已禁用或未安装，请在「设置 → 插件管理」中启用“图片主色提取”后重试。"
                };
            }

            if (!target.TryGetOrLoadPlugin(entry, out IDetailPanelPlugin plugin))
            {
                return new PaletteServiceResult
                {
                    IsAvailable = false,
                    UnavailableReason = string.IsNullOrWhiteSpace(entry.ErrorMessage)
                        ? "主色提取插件当前不可用。"
                        : $"主色提取插件不可用：{entry.ErrorMessage}"
                };
            }

            try
            {
                MethodInfo method = plugin.GetType().GetMethod(
                    "ExtractPalette",
                    BindingFlags.Public | BindingFlags.Instance);
                if (method == null)
                {
                    return new PaletteServiceResult
                    {
                        IsAvailable = false,
                        UnavailableReason = "当前版本的主色提取插件不支持直接提取指定区域。"
                    };
                }

                object rawResult = method.Invoke(plugin, new object[]
                {
                    bitmap, maxColors, ignoreNearBlack, ignoreNearWhite, cancellationToken
                });

                if (rawResult == null)
                {
                    return new PaletteServiceResult { IsAvailable = true, EmptyReason = "NoImage" };
                }

                Type resultType = rawResult.GetType();
                var colorsList = new List<PaletteColorSummary>();
                if (resultType.GetProperty("Colors")?.GetValue(rawResult) is IEnumerable rawColors)
                {
                    foreach (object item in rawColors)
                    {
                        if (item == null) continue;
                        Type itemType = item.GetType();
                        colorsList.Add(new PaletteColorSummary
                        {
                            R = Convert.ToByte(itemType.GetProperty("R")?.GetValue(item) ?? (byte)0),
                            G = Convert.ToByte(itemType.GetProperty("G")?.GetValue(item) ?? (byte)0),
                            B = Convert.ToByte(itemType.GetProperty("B")?.GetValue(item) ?? (byte)0),
                            Hex = itemType.GetProperty("Hex")?.GetValue(item)?.ToString() ?? "",
                            Rgb = itemType.GetProperty("Rgb")?.GetValue(item)?.ToString() ?? "",
                            Ratio = Convert.ToDouble(itemType.GetProperty("Ratio")?.GetValue(item) ?? 0.0),
                            Percent = Convert.ToDouble(itemType.GetProperty("Percent")?.GetValue(item) ?? 0.0),
                            PixelCount = Convert.ToInt64(itemType.GetProperty("PixelCount")?.GetValue(item) ?? 0L)
                        });
                    }
                }

                string emptyReason = resultType.GetProperty("EmptyReason")?.GetValue(rawResult)?.ToString() ?? "None";
                long validSampled = Convert.ToInt64(resultType.GetProperty("ValidSampledPixels")?.GetValue(rawResult) ?? 0L);

                return new PaletteServiceResult
                {
                    IsAvailable = true,
                    Colors = colorsList,
                    EmptyReason = emptyReason,
                    ValidSampledPixels = validSampled
                };
            }
            catch (TargetInvocationException tie) when (tie.InnerException is OperationCanceledException oce)
            {
                throw oce;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                target.MarkFaulted(entry, $"主色提取执行异常：{inner.Message}");
                return new PaletteServiceResult
                {
                    IsAvailable = false,
                    UnavailableReason = $"主色提取异常，已自动隔离：{inner.Message}"
                };
            }
        }
    }
}
