using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TinyViewer.Plugins
{
    internal sealed class CliCommandManifest
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Executable { get; set; }
        public string[] Args { get; set; } = Array.Empty<string>();
        public string RunMode { get; set; } = "detached";
        public bool RequireImage { get; set; } = true;
        public int TimeoutMs { get; set; } = 15000;
    }

    internal sealed class CliDecoderManifest
    {
        public string Executable { get; set; }
        public string[] Args { get; set; } = Array.Empty<string>();
        public string FormatLabel { get; set; }
        public int TimeoutMs { get; set; } = 15000;
    }

    internal sealed class CanvasToolUiEntryManifest
    {
        public string ActionId { get; set; }
        public string Label { get; set; }
        public string ToolTip { get; set; }
        public string IconPathData { get; set; }
        public bool IsToggle { get; set; }
        public bool ShowInToolbar { get; set; } = true;
        public bool DefaultChecked { get; set; }
        public CanvasToolUiEntryManifest[] Children { get; set; } = Array.Empty<CanvasToolUiEntryManifest>();
    }

    internal sealed class PluginManifest
    {
        public int ManifestVersion { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Description { get; set; } = "";
        public string Author { get; set; } = "";
        public PluginKind Kind { get; set; }
        public string Mode { get; set; }
        public bool DefaultEnabled { get; set; } = true;
        public string EntryAssembly { get; set; }
        public string EntryAssemblyFullPath { get; set; }
        public string EntryType { get; set; }
        public Version MinHostVersion { get; set; }
        public string NativeSubdir { get; set; }
        public string NativeSubdirFullPath { get; set; }
        public string[] DeclaredExtensions { get; set; } = Array.Empty<string>();
        public string[] EffectiveExtensions { get; set; } = Array.Empty<string>();
        public string[] IgnoredCoreExtensions { get; set; } = Array.Empty<string>();
        public CliCommandManifest[] Commands { get; set; } = Array.Empty<CliCommandManifest>();
        public CliDecoderManifest CliDecoder { get; set; }
        public CanvasToolUiEntryManifest[] UiEntries { get; set; } = Array.Empty<CanvasToolUiEntryManifest>();
    }

    internal sealed class PluginManifestParseResult
    {
        public bool IsValid { get; set; }
        public PluginManifest Manifest { get; set; }
        public string FallbackId { get; set; }
        public string FallbackName { get; set; }
        public string FallbackVersion { get; set; }
        public string FallbackDescription { get; set; }
        public string FallbackAuthor { get; set; }
        public PluginKind FallbackKind { get; set; }
        public string FallbackMode { get; set; }
        public string ErrorMessage { get; set; }
    }

    internal static class PluginManifestValidator
    {
        internal const int MaxManifestBytes = 65536;
        internal const int SupportedManifestVersion = 1;
        internal const int MinTimeoutMs = 1000;
        internal const int MaxTimeoutMs = 60000;
        internal const int DefaultTimeoutMs = 15000;

        internal static PluginManifestParseResult LoadAndValidate(
            string manifestPath, string pluginDirectory, Version hostVersion)
        {
            string folderName = Path.GetFileName(pluginDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var result = new PluginManifestParseResult
            {
                FallbackId = "invalid:" + folderName,
                FallbackName = folderName,
                FallbackVersion = "",
                FallbackDescription = "",
                FallbackAuthor = "",
                FallbackKind = PluginKind.Command,
                FallbackMode = ""
            };

            string text;
            try
            {
                string access = ImageFiles.Access(manifestPath);
                var info = new FileInfo(access);
                if (!info.Exists)
                {
                    result.ErrorMessage = "缺少 plugin.json 清单文件。";
                    return result;
                }
                if (info.Length == 0)
                {
                    result.ErrorMessage = "plugin.json 清单文件为空。";
                    return result;
                }
                if (info.Length > MaxManifestBytes)
                {
                    result.ErrorMessage = $"plugin.json 超过大小上限（{MaxManifestBytes / 1024} KB）。";
                    return result;
                }
                text = File.ReadAllText(access, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result.ErrorMessage = $"无法读取 plugin.json：{ex.Message}";
                return result;
            }

            object parsed;
            try
            {
                parsed = JsonUtil.Parse(text);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result.ErrorMessage = $"plugin.json 格式无效：{ex.Message}";
                return result;
            }

            if (parsed is not Dictionary<string, object> root)
            {
                result.ErrorMessage = "plugin.json 根节点必须是合法 JSON 对象。";
                return result;
            }

            PopulateFallbackMetadata(root, result);
            return ValidateRoot(root, pluginDirectory, hostVersion, result);
        }

        private static void PopulateFallbackMetadata(Dictionary<string, object> root, PluginManifestParseResult result)
        {
            if (TryGetString(root, "id", out string rawId) && !string.IsNullOrWhiteSpace(rawId))
            {
                result.FallbackId = rawId.Trim();
            }
            if (TryGetString(root, "name", out string rawName) && !string.IsNullOrWhiteSpace(rawName))
            {
                result.FallbackName = rawName.Trim();
            }
            if (TryGetString(root, "version", out string rawVer) && !string.IsNullOrWhiteSpace(rawVer))
            {
                result.FallbackVersion = rawVer.Trim();
            }
            if (TryGetString(root, "description", out string rawDesc) && rawDesc != null)
            {
                result.FallbackDescription = rawDesc.Trim();
            }
            if (TryGetString(root, "author", out string rawAuthor) && rawAuthor != null)
            {
                result.FallbackAuthor = rawAuthor.Trim();
            }
            if (TryGetString(root, "mode", out string rawMode) && rawMode != null)
            {
                result.FallbackMode = rawMode.Trim().ToLowerInvariant();
            }
            if (TryGetString(root, "kind", out string rawKind) && TryParseKind(rawKind, out PluginKind kind))
            {
                result.FallbackKind = kind;
            }
        }

        private static PluginManifestParseResult ValidateRoot(
            Dictionary<string, object> root,
            string pluginDirectory,
            Version hostVersion,
            PluginManifestParseResult result)
        {
            if (!TryGetInt(root, "manifestVersion", out int manifestVersion) || manifestVersion != SupportedManifestVersion)
            {
                result.ErrorMessage = $"不支持的 manifestVersion（必须为 {SupportedManifestVersion}）。";
                return result;
            }

            if (!TryGetString(root, "id", out string id) || !IsValidPluginId(id))
            {
                result.ErrorMessage = "插件 id 无效（需 3–64 位，仅允许字母、数字及 . _ -）。";
                return result;
            }

            if (!TryGetString(root, "name", out string name) || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64)
            {
                result.ErrorMessage = "插件 name 无效（需 1–64 个字符）。";
                return result;
            }
            name = name.Trim();

            if (!TryGetString(root, "version", out string version) || !IsValidSemVer(version))
            {
                result.ErrorMessage = "插件 version 无效（必须为 Major.Minor.Patch 格式）。";
                return result;
            }
            version = version.Trim();

            if (!TryGetString(root, "kind", out string kindStr) || !TryParseKind(kindStr, out PluginKind kind))
            {
                result.ErrorMessage = "插件 kind 无效（仅支持 decoder / detail-panel / canvas-tool / command）。";
                return result;
            }

            if (!TryGetString(root, "mode", out string modeStr))
            {
                result.ErrorMessage = "缺少插件 mode 字段（仅支持 dll / cli）。";
                return result;
            }
            string mode = modeStr.Trim().ToLowerInvariant();
            if (mode != "dll" && mode != "cli")
            {
                result.ErrorMessage = $"不支持的插件 mode：{modeStr}（仅支持 dll / cli）。";
                return result;
            }

            if (!IsModeAllowedForKind(kind, mode))
            {
                result.ErrorMessage = $"插件类型 {kindStr} 不支持运行模式 {mode}。";
                return result;
            }

            bool defaultEnabled = true;
            if (root.TryGetValue("defaultEnabled", out object defaultEnabledObj))
            {
                if (defaultEnabledObj is not bool b)
                {
                    result.ErrorMessage = "defaultEnabled 必须为布尔值。";
                    return result;
                }
                defaultEnabled = b;
            }

            Version minHostVersion = null;
            if (root.TryGetValue("minHostVersion", out object minVerObj) && minVerObj != null)
            {
                if (minVerObj is not string minVerStr || !TryParseSemVer(minVerStr, out minHostVersion))
                {
                    result.ErrorMessage = "minHostVersion 格式无效（应为 Major.Minor.Patch）。";
                    return result;
                }
                if (hostVersion != null && minHostVersion > hostVersion)
                {
                    result.ErrorMessage = $"插件要求主程序版本不低于 {minHostVersion}（当前 {hostVersion}）。";
                    return result;
                }
            }

            TryGetString(root, "description", out string description);
            TryGetString(root, "author", out string author);

            var manifest = new PluginManifest
            {
                ManifestVersion = manifestVersion,
                Id = id,
                Name = name,
                Version = version,
                Description = description?.Trim() ?? "",
                Author = author?.Trim() ?? "",
                Kind = kind,
                Mode = mode,
                DefaultEnabled = defaultEnabled,
                MinHostVersion = minHostVersion
            };

            if (root.TryGetValue("nativeSubdir", out object nativeObj) && nativeObj != null)
            {
                if (nativeObj is not string nativeSubdir || string.IsNullOrWhiteSpace(nativeSubdir))
                {
                    result.ErrorMessage = "nativeSubdir 必须为非空相对路径。";
                    return result;
                }
                if (!TryResolveContainedPath(pluginDirectory, nativeSubdir.Trim(), out string nativeFull))
                {
                    result.ErrorMessage = "nativeSubdir 不允许包含父目录越界或绝对路径。";
                    return result;
                }
                manifest.NativeSubdir = nativeSubdir.Trim();
                manifest.NativeSubdirFullPath = nativeFull;
            }

            if (mode == "dll")
            {
                if (!TryGetString(root, "entryAssembly", out string entryAssembly) || string.IsNullOrWhiteSpace(entryAssembly))
                {
                    result.ErrorMessage = "DLL 插件缺少 entryAssembly 字段。";
                    return result;
                }
                entryAssembly = entryAssembly.Trim();
                if (!TryResolveContainedPath(pluginDirectory, entryAssembly, out string assemblyFull))
                {
                    result.ErrorMessage = "entryAssembly 不允许包含父目录越界或绝对路径。";
                    return result;
                }
                if (!File.Exists(ImageFiles.Access(assemblyFull)))
                {
                    result.ErrorMessage = $"未找到插件入口程序集：{entryAssembly}。";
                    return result;
                }

                if (!TryGetString(root, "entryType", out string entryType) || string.IsNullOrWhiteSpace(entryType) ||
                    entryType.Any(char.IsWhiteSpace))
                {
                    result.ErrorMessage = "DLL 插件缺少有效的 entryType 字段。";
                    return result;
                }

                manifest.EntryAssembly = entryAssembly;
                manifest.EntryAssemblyFullPath = assemblyFull;
                manifest.EntryType = entryType.Trim();
            }

            if (kind == PluginKind.Decoder)
            {
                if (!ValidateExtensions(root, out string[] declared, out string[] effective, out string[] ignoredCore, out string extError))
                {
                    result.ErrorMessage = extError;
                    return result;
                }
                manifest.DeclaredExtensions = declared;
                manifest.EffectiveExtensions = effective;
                manifest.IgnoredCoreExtensions = ignoredCore;

                if (mode == "cli")
                {
                    if (!ValidateCliDecoder(root, out CliDecoderManifest cliDecoder, out string cliDecErr))
                    {
                        result.ErrorMessage = cliDecErr;
                        return result;
                    }
                    manifest.CliDecoder = cliDecoder;
                }
            }

            if (kind == PluginKind.Command)
            {
                if (!ValidateCommands(root, out CliCommandManifest[] commands, out string cmdErr))
                {
                    result.ErrorMessage = cmdErr;
                    return result;
                }
                manifest.Commands = commands;
            }

            if (kind == PluginKind.CanvasTool && root.TryGetValue("uiEntries", out object entriesObj) && entriesObj != null)
            {
                if (!ValidateUiEntries(entriesObj, out CanvasToolUiEntryManifest[] entries, out string uiErr))
                {
                    result.ErrorMessage = uiErr;
                    return result;
                }
                manifest.UiEntries = entries;
            }

            result.IsValid = true;
            result.Manifest = manifest;
            return result;
        }

        private static bool ValidateExtensions(
            Dictionary<string, object> root,
            out string[] declared,
            out string[] effective,
            out string[] ignoredCore,
            out string error)
        {
            declared = Array.Empty<string>();
            effective = Array.Empty<string>();
            ignoredCore = Array.Empty<string>();
            error = null;

            if (!root.TryGetValue("extensions", out object extObj) || extObj is not List<object> list || list.Count == 0)
            {
                error = "解码插件必须声明非空的 extensions 数组。";
                return false;
            }

            var declaredList = new List<string>();
            var effectiveList = new List<string>();
            var ignoredList = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (object item in list)
            {
                if (item is not string raw)
                {
                    error = "extensions 数组项必须为字符串。";
                    return false;
                }
                string ext = raw.Trim().ToLowerInvariant();
                if (!IsValidExtension(ext))
                {
                    error = $"扩展名格式无效：{raw}（须以 . 开头，长度 2–16，仅含字母数字）。";
                    return false;
                }
                if (!seen.Add(ext))
                {
                    continue;
                }
                declaredList.Add(ext);
                if (ImageFiles.IsCoreExtension(ext))
                {
                    ignoredList.Add(ext);
                }
                else
                {
                    effectiveList.Add(ext);
                }
            }

            declared = declaredList.ToArray();
            effective = effectiveList.ToArray();
            ignoredCore = ignoredList.ToArray();
            return true;
        }

        private static bool ValidateCliDecoder(
            Dictionary<string, object> root,
            out CliDecoderManifest decoder,
            out string error)
        {
            decoder = null;
            error = null;

            if (!root.TryGetValue("cliDecoder", out object obj) || obj is not Dictionary<string, object> map)
            {
                error = "CLI 解码插件缺少 cliDecoder 配置对象。";
                return false;
            }
            if (!TryGetString(map, "executable", out string executable) || string.IsNullOrWhiteSpace(executable))
            {
                error = "cliDecoder.executable 不能为空。";
                return false;
            }
            if (!TryGetStringArray(map, "args", out string[] args) || args.Length == 0)
            {
                error = "cliDecoder.args 必须为非空字符串数组。";
                return false;
            }

            int timeout = DefaultTimeoutMs;
            if (map.TryGetValue("timeoutMs", out object timeoutObj) && timeoutObj != null)
            {
                if (!TryConvertInt(timeoutObj, out timeout) || timeout < MinTimeoutMs || timeout > MaxTimeoutMs)
                {
                    error = $"cliDecoder.timeoutMs 须在 {MinTimeoutMs}–{MaxTimeoutMs} 毫秒范围内。";
                    return false;
                }
            }

            TryGetString(map, "formatLabel", out string formatLabel);
            decoder = new CliDecoderManifest
            {
                Executable = executable.Trim(),
                Args = args,
                FormatLabel = formatLabel?.Trim(),
                TimeoutMs = timeout
            };
            return true;
        }

        private static bool ValidateCommands(
            Dictionary<string, object> root,
            out CliCommandManifest[] commands,
            out string error)
        {
            commands = Array.Empty<CliCommandManifest>();
            error = null;

            if (!root.TryGetValue("commands", out object cmdObj) || cmdObj is not List<object> list || list.Count == 0)
            {
                error = "外部命令插件必须声明非空的 commands 数组。";
                return false;
            }

            var result = new List<CliCommandManifest>(list.Count);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (object item in list)
            {
                if (item is not Dictionary<string, object> map)
                {
                    error = "commands 数组项必须为 JSON 对象。";
                    return false;
                }
                if (!TryGetString(map, "id", out string cmdId) || string.IsNullOrWhiteSpace(cmdId))
                {
                    error = "命令项缺少有效 id。";
                    return false;
                }
                cmdId = cmdId.Trim();
                if (!ids.Add(cmdId))
                {
                    error = $"命令项存在重复 id：{cmdId}。";
                    return false;
                }
                if (!TryGetString(map, "label", out string label) || string.IsNullOrWhiteSpace(label))
                {
                    error = $"命令 {cmdId} 缺少有效 label。";
                    return false;
                }
                if (!TryGetString(map, "executable", out string executable) || string.IsNullOrWhiteSpace(executable))
                {
                    error = $"命令 {cmdId} 缺少有效 executable。";
                    return false;
                }
                if (!TryGetStringArray(map, "args", out string[] args))
                {
                    error = $"命令 {cmdId} 的 args 必须为字符串数组。";
                    return false;
                }

                string runMode = "detached";
                if (map.TryGetValue("runMode", out object rmObj) && rmObj != null)
                {
                    if (rmObj is not string rmStr)
                    {
                        error = $"命令 {cmdId} 的 runMode 必须为字符串。";
                        return false;
                    }
                    runMode = rmStr.Trim().ToLowerInvariant();
                    if (runMode != "detached" && runMode != "background")
                    {
                        error = $"命令 {cmdId} 的 runMode 无效（仅支持 detached / background）。";
                        return false;
                    }
                }

                bool requireImage = true;
                if (map.TryGetValue("requireImage", out object reqObj) && reqObj != null)
                {
                    if (reqObj is not bool reqBool)
                    {
                        error = $"命令 {cmdId} 的 requireImage 必须为布尔值。";
                        return false;
                    }
                    requireImage = reqBool;
                }

                int timeout = DefaultTimeoutMs;
                if (map.TryGetValue("timeoutMs", out object toObj) && toObj != null)
                {
                    if (!TryConvertInt(toObj, out timeout) || timeout < MinTimeoutMs || timeout > MaxTimeoutMs)
                    {
                        error = $"命令 {cmdId} 的 timeoutMs 须在 {MinTimeoutMs}–{MaxTimeoutMs} 毫秒范围内。";
                        return false;
                    }
                }

                result.Add(new CliCommandManifest
                {
                    Id = cmdId,
                    Label = label.Trim(),
                    Executable = executable.Trim(),
                    Args = args,
                    RunMode = runMode,
                    RequireImage = requireImage,
                    TimeoutMs = timeout
                });
            }

            commands = result.ToArray();
            return true;
        }

        private static bool ValidateUiEntries(
            object entriesObj,
            out CanvasToolUiEntryManifest[] entries,
            out string error)
        {
            entries = Array.Empty<CanvasToolUiEntryManifest>();
            error = null;

            if (entriesObj is not List<object> list)
            {
                error = "uiEntries 必须为数组。";
                return false;
            }

            var result = new List<CanvasToolUiEntryManifest>(list.Count);
            foreach (object item in list)
            {
                if (item is not Dictionary<string, object> map)
                {
                    error = "uiEntries 数组项必须为 JSON 对象。";
                    return false;
                }
                string actionId = null;
                if (!TryGetString(map, "actionId", out actionId) || string.IsNullOrWhiteSpace(actionId))
                {
                    TryGetString(map, "id", out actionId);
                }
                if (string.IsNullOrWhiteSpace(actionId))
                {
                    error = "uiEntries 项缺少 actionId。";
                    return false;
                }
                if (!TryGetString(map, "label", out string label) || string.IsNullOrWhiteSpace(label))
                {
                    error = $"uiEntries 项 {actionId} 缺少 label。";
                    return false;
                }
                TryGetString(map, "toolTip", out string toolTip);
                TryGetString(map, "iconPathData", out string iconPathData);
                bool isToggle = map.TryGetValue("isToggle", out object toggleObj) && toggleObj is bool tb && tb;
                bool showInToolbar = !map.TryGetValue("showInToolbar", out object toolbarObj) || toolbarObj is not bool stb || stb;
                bool defaultChecked = map.TryGetValue("defaultChecked", out object checkedObj) && checkedObj is bool dcb && dcb;
                CanvasToolUiEntryManifest[] children = Array.Empty<CanvasToolUiEntryManifest>();
                if (map.TryGetValue("children", out object childrenObj) && childrenObj != null)
                {
                    if (!ValidateUiEntries(childrenObj, out children, out string childErr))
                    {
                        error = childErr;
                        return false;
                    }
                }
                result.Add(new CanvasToolUiEntryManifest
                {
                    ActionId = actionId.Trim(),
                    Label = label.Trim(),
                    ToolTip = string.IsNullOrWhiteSpace(toolTip) ? label.Trim() : toolTip.Trim(),
                    IconPathData = iconPathData?.Trim(),
                    IsToggle = isToggle,
                    ShowInToolbar = showInToolbar,
                    DefaultChecked = defaultChecked,
                    Children = children
                });
            }
            entries = result.ToArray();
            return true;
        }

        internal static bool IsValidPluginId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length < 3 || id.Length > 64)
            {
                return false;
            }
            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') ||
                          (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') ||
                          c == '.' || c == '_' || c == '-';
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool IsValidSemVer(string version) => TryParseSemVer(version, out _);

        internal static bool TryParseSemVer(string raw, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }
            string[] parts = raw.Trim().Split('.');
            if (parts.Length != 3)
            {
                return false;
            }
            int[] nums = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (parts[i].Length == 0 || parts[i].Any(c => c < '0' || c > '9') ||
                    !int.TryParse(parts[i], out nums[i]) || nums[i] < 0)
                {
                    return false;
                }
            }
            version = new Version(nums[0], nums[1], nums[2]);
            return true;
        }

        internal static bool IsValidExtension(string ext)
        {
            if (string.IsNullOrEmpty(ext) || ext.Length < 2 || ext.Length > 16 || ext[0] != '.')
            {
                return false;
            }
            for (int i = 1; i < ext.Length; i++)
            {
                char c = ext[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool TryResolveContainedPath(string baseDirectory, string relativePath, out string fullPath)
        {
            fullPath = null;
            if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }
            if (Path.IsPathRooted(relativePath) || relativePath.IndexOf(':') >= 0 ||
                relativePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                return false;
            }
            string[] segments = relativePath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string segment in segments)
            {
                if (segment == "..")
                {
                    return false;
                }
            }
            try
            {
                string normalizedBase = Path.GetFullPath(baseDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string candidate = Path.GetFullPath(Path.Combine(normalizedBase, relativePath));
                if (!candidate.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                fullPath = candidate;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryParseKind(string raw, out PluginKind kind)
        {
            kind = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "decoder": kind = PluginKind.Decoder; return true;
                case "detail-panel": kind = PluginKind.DetailPanel; return true;
                case "canvas-tool": kind = PluginKind.CanvasTool; return true;
                case "command": kind = PluginKind.Command; return true;
                default: return false;
            }
        }

        private static bool IsModeAllowedForKind(PluginKind kind, string mode) => kind switch
        {
            PluginKind.Decoder => mode == "dll" || mode == "cli",
            PluginKind.DetailPanel => mode == "dll",
            PluginKind.CanvasTool => mode == "dll",
            PluginKind.Command => mode == "cli",
            _ => false
        };

        private static bool TryGetString(Dictionary<string, object> map, string key, out string value)
        {
            value = null;
            if (!map.TryGetValue(key, out object obj) || obj is not string s)
            {
                return false;
            }
            value = s;
            return true;
        }

        private static bool TryGetInt(Dictionary<string, object> map, string key, out int value)
        {
            value = 0;
            return map.TryGetValue(key, out object obj) && TryConvertInt(obj, out value);
        }

        private static bool TryConvertInt(object obj, out int value)
        {
            value = 0;
            if (obj is not double d || double.IsNaN(d) || double.IsInfinity(d) ||
                Math.Floor(d) != d || d < int.MinValue || d > int.MaxValue)
            {
                return false;
            }
            value = (int)d;
            return true;
        }

        private static bool TryGetStringArray(Dictionary<string, object> map, string key, out string[] values)
        {
            values = Array.Empty<string>();
            if (!map.TryGetValue(key, out object obj) || obj is not List<object> list)
            {
                return false;
            }
            var result = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is not string s)
                {
                    return false;
                }
                result[i] = s;
            }
            values = result;
            return true;
        }
    }
}
