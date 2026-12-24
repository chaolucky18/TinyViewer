using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace TinyViewer
{
    internal enum SettingsLocation
    {
        AppDirectory = 0,  // <TinyViewer.exe 所在目录>\settings.json（便携模式）
        UserProfile = 1    // %APPDATA%\TinyViewer\settings.json（用户家目录）
    }

    internal sealed class AppSettings
    {
        internal const int CurrentSchemaVersion = 2;
        private const long MaxSettingsBytes = 262144;

        private static string appDirectoryOverride;
        private static string userProfileDirectoryOverride;
        private static string explicitFilePath;
        private static SettingsLocation? activeLocation;
        private static AppSettings current;

        internal bool HasWindowPlacement { get; set; }
        internal int NormalLeft { get; set; }
        internal int NormalTop { get; set; }
        internal int NormalRight { get; set; }
        internal int NormalBottom { get; set; }
        internal bool Maximized { get; set; }

        internal ShortcutBinding[] Shortcuts { get; private set; } = ShortcutCatalog.CreateDefaults();
        internal bool EnableAnimations { get; set; } = true;
        internal bool EnableImageTransition { get; set; } = true;
        internal CheckerboardTheme CheckerboardTheme { get; set; } = CheckerboardTheme.Dark;
        internal Dictionary<string, bool> PluginStates { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

        internal static string AppDirectoryOverride
        {
            get => appDirectoryOverride;
            set
            {
                appDirectoryOverride = string.IsNullOrWhiteSpace(value) ? null : value;
                if (string.IsNullOrEmpty(explicitFilePath))
                {
                    activeLocation = null;
                    current = null;
                }
            }
        }

        internal static string UserProfileDirectoryOverride
        {
            get => userProfileDirectoryOverride;
            set
            {
                userProfileDirectoryOverride = string.IsNullOrWhiteSpace(value) ? null : value;
                if (string.IsNullOrEmpty(explicitFilePath))
                {
                    activeLocation = null;
                    current = null;
                }
            }
        }

        internal static SettingsLocation ActiveLocation
        {
            get
            {
                if (!activeLocation.HasValue)
                {
                    activeLocation = ResolveStartupLocation();
                }
                return activeLocation.Value;
            }
        }

        internal static string FilePath
        {
            get => !string.IsNullOrEmpty(explicitFilePath)
                ? explicitFilePath
                : GetPathForLocation(ActiveLocation);
            set
            {
                explicitFilePath = string.IsNullOrWhiteSpace(value) ? null : value;
                activeLocation = explicitFilePath != null ? InferLocationFromPath(explicitFilePath) : null;
                current = null;
            }
        }

        internal static AppSettings Current => current ??= Load();

        internal static void Reload()
        {
            if (string.IsNullOrEmpty(explicitFilePath))
            {
                activeLocation = ResolveStartupLocation();
            }
            current = Load();
        }

        internal static string GetDirectoryForLocation(SettingsLocation location) =>
            location == SettingsLocation.UserProfile
                ? GetUserProfileDirectory()
                : GetAppDirectory();

        internal static string GetPathForLocation(SettingsLocation location) =>
            Path.Combine(GetDirectoryForLocation(location), "settings.json");

        internal static SettingsLocation ResolveStartupLocation()
        {
            if (!string.IsNullOrEmpty(explicitFilePath))
            {
                return InferLocationFromPath(explicitFilePath);
            }

            if (FileExistsSafe(GetPathForLocation(SettingsLocation.AppDirectory)))
            {
                return SettingsLocation.AppDirectory;
            }

            if (FileExistsSafe(GetPathForLocation(SettingsLocation.UserProfile)))
            {
                return SettingsLocation.UserProfile;
            }

            return SettingsLocation.AppDirectory;
        }

        internal ShortcutBinding[] CloneShortcuts() => (ShortcutBinding[])Shortcuts.Clone();

        internal void ApplyShortcuts(ShortcutBinding[] updated)
        {
            if (updated == null || updated.Length != ShortcutCatalog.Count) return;
            Shortcuts = (ShortcutBinding[])updated.Clone();
        }

        internal ShortcutBinding GetShortcut(ShortcutAction action) => Shortcuts[(int)action];

        internal Dictionary<string, bool> ClonePluginStates()
        {
            var copy = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, bool> pair in PluginStates)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                {
                    copy[pair.Key.Trim().ToLowerInvariant()] = pair.Value;
                }
            }
            return copy;
        }

        internal void ApplyPluginStates(IDictionary<string, bool> updated)
        {
            if (updated == null) return;
            foreach (KeyValuePair<string, bool> pair in updated)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                PluginStates[pair.Key.Trim().ToLowerInvariant()] = pair.Value;
            }
        }

        internal bool TryGetPluginState(string pluginId, out bool enabled)
        {
            enabled = false;
            if (string.IsNullOrWhiteSpace(pluginId)) return false;
            return PluginStates.TryGetValue(pluginId.Trim(), out enabled);
        }

        internal void SetPluginState(string pluginId, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(pluginId)) return;
            PluginStates[pluginId.Trim().ToLowerInvariant()] = enabled;
        }

        internal bool TryMatchShortcut(System.Windows.Input.Key key, System.Windows.Input.ModifierKeys modifiers, out ShortcutAction action)
        {
            var probe = new ShortcutBinding(key, modifiers);
            if (!probe.IsEmpty)
            {
                for (int i = 0; i < Shortcuts.Length; i++)
                {
                    if (Shortcuts[i] == probe)
                    {
                        action = (ShortcutAction)i;
                        return true;
                    }
                }
            }
            action = default;
            return false;
        }

        internal static bool CanWrite() => CanWritePath(FilePath);

        internal static bool CanWrite(SettingsLocation location) => CanWritePath(GetPathForLocation(location));

        private static bool CanWritePath(string targetPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(targetPath)) return false;
                string accessTarget = ImageFiles.Access(targetPath);
                if (File.Exists(accessTarget))
                {
                    if ((File.GetAttributes(accessTarget) & FileAttributes.ReadOnly) != 0)
                    {
                        return false;
                    }
                }

                string dir = Path.GetDirectoryName(targetPath);
                if (string.IsNullOrEmpty(dir)) return false;

                string probeDir = dir;
                while (!string.IsNullOrEmpty(probeDir))
                {
                    string accessDir = ImageFiles.Access(probeDir);
                    if (Directory.Exists(accessDir))
                    {
                        break;
                    }
                    if (File.Exists(accessDir))
                    {
                        return false;
                    }
                    string parent = Path.GetDirectoryName(probeDir);
                    if (string.Equals(parent, probeDir, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                    probeDir = parent;
                }

                if (string.IsNullOrEmpty(probeDir)) return false;
                string probe = ImageFiles.Access(Path.Combine(probeDir, $".tv-write-{Guid.NewGuid():N}.tmp"));
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64, FileOptions.DeleteOnClose))
                {
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static AppSettings Load()
        {
            var result = new AppSettings();
            try
            {
                string access = ImageFiles.Access(FilePath);
                if (!File.Exists(access)) return result;
                var info = new FileInfo(access);
                if (info.Length == 0 || info.Length > MaxSettingsBytes) return result;
                string text = File.ReadAllText(access, Encoding.UTF8);
                if (JsonUtil.Parse(text) is not Dictionary<string, object> root) return result;

                if (root.TryGetValue("EnableAnimations", out object motion) && motion is bool enabledMotion)
                    result.EnableAnimations = enabledMotion;
                if (root.TryGetValue("EnableImageTransition", out object transition) && transition is bool enabledTransition)
                    result.EnableImageTransition = enabledTransition;
                if (root.TryGetValue("CheckerboardTheme", out object theme) &&
                    string.Equals(theme as string, nameof(CheckerboardTheme.Light), StringComparison.OrdinalIgnoreCase))
                    result.CheckerboardTheme = CheckerboardTheme.Light;

                if (root.TryGetValue("Window", out object winObj) && winObj is Dictionary<string, object> win)
                {
                    if (TryInt(win, "NormalLeft", out int l) &&
                        TryInt(win, "NormalTop", out int t) &&
                        TryInt(win, "NormalRight", out int r) &&
                        TryInt(win, "NormalBottom", out int b))
                    {
                        result.HasWindowPlacement = true;
                        result.NormalLeft = l;
                        result.NormalTop = t;
                        result.NormalRight = r;
                        result.NormalBottom = b;
                        result.Maximized = TryBool(win, "Maximized", out bool max) && max;
                    }
                }
                else if (TryDouble(root, "Left", out double left) &&
                         TryDouble(root, "Top", out double top) &&
                         TryDouble(root, "Width", out double width) &&
                         TryDouble(root, "Height", out double height))
                {
                    // Smooth migration from legacy M2-M5 settings.json.
                    double scale = TryDouble(root, "Scale", out double s) && s is >= 0.5 and <= 8 ? s : 1.0;
                    int l = (int)Math.Round(left * scale);
                    int t = (int)Math.Round(top * scale);
                    int r = (int)Math.Round((left + width) * scale);
                    int b = (int)Math.Round((top + height) * scale);
                    result.HasWindowPlacement = true;
                    result.NormalLeft = l;
                    result.NormalTop = t;
                    result.NormalRight = r;
                    result.NormalBottom = b;
                    result.Maximized = false;
                }

                if (root.TryGetValue("Shortcuts", out object scObj) && scObj is Dictionary<string, object> sc)
                {
                    var loaded = ShortcutCatalog.CreateDefaults();
                    // Legacy partial maps may already assign Ctrl+O to another action.
                    loaded[(int)ShortcutAction.Open] = ShortcutBinding.None;
                    var used = new HashSet<ShortcutBinding>();
                    for (int i = 0; i < ShortcutCatalog.Count; i++)
                    {
                        string keyName = ShortcutCatalog.Keys[i];
                        if (sc.TryGetValue(keyName, out object rawVal))
                        {
                            loaded[i] = rawVal is string str ? ShortcutBinding.Parse(str) : ShortcutBinding.None;
                        }
                    }
                    // Deduplicate any hand-edited conflicts on load.
                    for (int i = 0; i < loaded.Length; i++)
                    {
                        if (!loaded[i].IsEmpty && !used.Add(loaded[i]))
                        {
                            loaded[i] = ShortcutBinding.None;
                        }
                    }
                    result.Shortcuts = loaded;
                }

                if (root.TryGetValue("Plugins", out object pluginsObj) && pluginsObj is Dictionary<string, object> plugins &&
                    plugins.TryGetValue("States", out object statesObj) && statesObj is Dictionary<string, object> states)
                {
                    foreach (KeyValuePair<string, object> entry in states)
                    {
                        if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value is bool enabled)
                        {
                            result.PluginStates[entry.Key.Trim().ToLowerInvariant()] = enabled;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Missing, unreadable or malformed settings fall back to defaults.
            }
            return result;
        }

        internal static bool Save()
        {
            AppSettings data = Current;
            string targetPath = FilePath;
            bool createDirectory = string.IsNullOrEmpty(explicitFilePath) && ActiveLocation == SettingsLocation.UserProfile;
            return WriteAtomic(targetPath, data, createDirectory);
        }

        internal static bool MigrateAndSave(SettingsLocation targetLocation, out string warningOrError)
        {
            warningOrError = null;
            AppSettings data = Current;
            SettingsLocation oldLocation = ActiveLocation;
            string oldPath = FilePath;
            string targetPath = GetPathForLocation(targetLocation);
            bool samePath = PathsEqual(oldPath, targetPath);

            if (targetLocation == oldLocation && samePath)
            {
                bool ok = WriteAtomic(targetPath, data, createDirectory: targetLocation == SettingsLocation.UserProfile);
                if (!ok)
                {
                    warningOrError = targetLocation == SettingsLocation.AppDirectory
                        ? "无法写入软件同级目录，设置仅本次运行生效。"
                        : "无法写入用户家目录，设置仅本次运行生效。";
                }
                return ok;
            }

            // Step 1 & 2: Prepare target directory and atomically write full v2 settings.json.
            bool createDirectory = targetLocation == SettingsLocation.UserProfile;
            if (!WriteAtomic(targetPath, data, createDirectory))
            {
                // Roll back: leave ActiveLocation, FilePath, and the old settings.json untouched.
                warningOrError = "无法写入目标配置目录，已保留原配置位置。";
                return false;
            }

            // Step 3: Commit active location in memory and remove the old settings.json if present.
            explicitFilePath = null;
            activeLocation = targetLocation;

            if (!samePath && FileExistsSafe(oldPath))
            {
                try
                {
                    File.Delete(ImageFiles.Access(oldPath));
                }
                catch (Exception)
                {
                    warningOrError = oldLocation == SettingsLocation.AppDirectory
                        ? "配置已保存至用户家目录，但软件同级目录的旧 settings.json 无法自动删除（可能为只读）。因启动时优先读取同级目录，请手动删除旧文件以免下次启动读取旧配置。"
                        : "配置已保存至软件同级目录，但未能删除用户家目录的旧 settings.json，您可按需手动清理。";
                }
            }

            return true;
        }

        private static bool WriteAtomic(string targetPath, AppSettings data, bool createDirectory)
        {
            if (string.IsNullOrWhiteSpace(targetPath)) return false;
            string dir = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrEmpty(dir)) return false;

            string accessDir = ImageFiles.Access(dir);
            try
            {
                if (createDirectory)
                {
                    if (!Directory.Exists(accessDir))
                    {
                        Directory.CreateDirectory(accessDir);
                    }
                }
                else if (!Directory.Exists(accessDir))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }

            string json = Serialize(data);
            string tempPath = Path.Combine(dir, $"settings.{Guid.NewGuid():N}.tmp");
            string accessTemp = ImageFiles.Access(tempPath);
            string accessTarget = ImageFiles.Access(targetPath);
            try
            {
                byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
                using (var fs = new FileStream(accessTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                const uint ReplaceExisting = 0x1;
                const uint WriteThrough = 0x8;
                if (!MoveFileEx(accessTemp, accessTarget, ReplaceExisting | WriteThrough))
                {
                    return false;
                }
                tempPath = null;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (tempPath != null)
                {
                    try { File.Delete(accessTemp); } catch (Exception) { }
                }
            }
        }

        private static string Serialize(AppSettings data)
        {
            var sb = new StringBuilder(768);
            sb.Append("{\n");
            sb.Append("  \"SchemaVersion\": ").Append(CurrentSchemaVersion).Append(",\n");
            sb.Append("  \"EnableAnimations\": ").Append(data.EnableAnimations ? "true" : "false").Append(",\n");
            sb.Append("  \"EnableImageTransition\": ").Append(data.EnableImageTransition ? "true" : "false").Append(",\n");
            sb.Append("  \"CheckerboardTheme\": \"").Append(data.CheckerboardTheme).Append("\",\n");
            if (data.HasWindowPlacement)
            {
                sb.Append("  \"Window\": {\n");
                sb.Append("    \"NormalLeft\": ").Append(data.NormalLeft).Append(",\n");
                sb.Append("    \"NormalTop\": ").Append(data.NormalTop).Append(",\n");
                sb.Append("    \"NormalRight\": ").Append(data.NormalRight).Append(",\n");
                sb.Append("    \"NormalBottom\": ").Append(data.NormalBottom).Append(",\n");
                sb.Append("    \"Maximized\": ").Append(data.Maximized ? "true" : "false").Append('\n');
                sb.Append("  },\n");
            }
            sb.Append("  \"Shortcuts\": {\n");
            for (int i = 0; i < ShortcutCatalog.Count; i++)
            {
                sb.Append("    \"").Append(ShortcutCatalog.Keys[i]).Append("\": \"");
                sb.Append(JsonUtil.EscapeJson(data.Shortcuts[i].Serialize()));
                sb.Append(i == ShortcutCatalog.Count - 1 ? "\"\n" : "\",\n");
            }
            sb.Append("  },\n");
            sb.Append("  \"Plugins\": {\n");
            var sortedStates = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, bool> pair in data.PluginStates)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                {
                    sortedStates[pair.Key.Trim().ToLowerInvariant()] = pair.Value;
                }
            }
            if (sortedStates.Count == 0)
            {
                sb.Append("    \"States\": {}\n");
            }
            else
            {
                sb.Append("    \"States\": {\n");
                int index = 0;
                int last = sortedStates.Count - 1;
                foreach (KeyValuePair<string, bool> pair in sortedStates)
                {
                    sb.Append("      \"").Append(JsonUtil.EscapeJson(pair.Key)).Append("\": ");
                    sb.Append(pair.Value ? "true" : "false");
                    sb.Append(index == last ? "\n" : ",\n");
                    index++;
                }
                sb.Append("    }\n");
            }
            sb.Append("  }\n}\n");
            return sb.ToString();
        }

        private static string GetAppDirectory() =>
            !string.IsNullOrEmpty(appDirectoryOverride)
                ? appDirectoryOverride
                : AppDomain.CurrentDomain.BaseDirectory;

        private static string GetUserProfileDirectory() =>
            !string.IsNullOrEmpty(userProfileDirectoryOverride)
                ? userProfileDirectoryOverride
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyViewer");

        private static SettingsLocation InferLocationFromPath(string path) =>
            PathsEqual(path, GetPathForLocation(SettingsLocation.UserProfile))
                ? SettingsLocation.UserProfile
                : SettingsLocation.AppDirectory;

        private static bool FileExistsSafe(string path)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(path) && File.Exists(ImageFiles.Access(path));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool PathsEqual(string pathA, string pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB)) return false;
            try
            {
                return string.Equals(
                    Path.GetFullPath(pathA).TrimEnd('\\', '/'),
                    Path.GetFullPath(pathB).TrimEnd('\\', '/'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return string.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool TryInt(Dictionary<string, object> map, string key, out int value)
        {
            value = 0;
            if (!map.TryGetValue(key, out object obj) || obj is not double d || double.IsNaN(d) || double.IsInfinity(d))
                return false;
            if (d < -1000000 || d > 1000000) return false;
            value = (int)Math.Round(d);
            return true;
        }

        private static bool TryDouble(Dictionary<string, object> map, string key, out double value)
        {
            value = 0;
            if (!map.TryGetValue(key, out object obj) || obj is not double d || double.IsNaN(d) || double.IsInfinity(d))
                return false;
            value = d;
            return true;
        }

        private static bool TryBool(Dictionary<string, object> map, string key, out bool value)
        {
            value = false;
            if (!map.TryGetValue(key, out object obj) || obj is not bool b) return false;
            value = b;
            return true;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);
    }

    internal static class WindowSettings
    {
        private const int SwShowNormal = 1;
        private const int SwShowMinimized = 2;
        private const int SwShowMaximized = 3;
        private const uint WpfRestoreToMaximized = 0x0002;
        private const uint MonitorDefaultToPrimary = 1;
        private const int MinTitleVisibleWidth = 80;
        private const int MinTitleVisibleHeight = 20;
        private const int TitleBarProbeHeight = 36;

        internal static void Restore(Window window, IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            AppSettings saved = AppSettings.Current;
            RectInt primaryWork = GetPrimaryWorkArea();
            DpiScale dpi = VisualTreeHelper.GetDpi(window);

            int minW = Math.Max(320, (int)Math.Round(window.MinWidth * dpi.DpiScaleX));
            int minH = Math.Max(240, (int)Math.Round(window.MinHeight * dpi.DpiScaleY));
            int defaultW = (int)Math.Round(960 * dpi.DpiScaleX);
            int defaultH = (int)Math.Round(640 * dpi.DpiScaleY);

            RectInt targetNormal;
            bool maximize = false;

            if (saved.HasWindowPlacement)
            {
                int w = saved.NormalRight - saved.NormalLeft;
                int h = saved.NormalBottom - saved.NormalTop;
                bool validSize = w >= minW && w <= 32768 && h >= minH && h <= 32768 &&
                                 Math.Abs(saved.NormalLeft) < 100000 && Math.Abs(saved.NormalTop) < 100000;
                if (validSize)
                {
                    maximize = saved.Maximized;
                    var candidate = new RectInt
                    {
                        Left = saved.NormalLeft,
                        Top = saved.NormalTop,
                        Right = saved.NormalRight,
                        Bottom = saved.NormalBottom
                    };
                    if (IsTitleBarVisible(candidate, primaryWork))
                    {
                        targetNormal = candidate;
                    }
                    else
                    {
                        targetNormal = CenterOnPrimary(primaryWork, w, h);
                    }
                }
                else
                {
                    targetNormal = CenterOnPrimary(primaryWork, defaultW, defaultH);
                }
            }
            else
            {
                targetNormal = CenterOnPrimary(primaryWork, defaultW, defaultH);
            }

            var placement = new WindowPlacement
            {
                Length = Marshal.SizeOf<WindowPlacement>(),
                Flags = 0,
                ShowCmd = maximize ? SwShowMaximized : SwShowNormal,
                MinPosition = new PointInt { X = -1, Y = -1 },
                MaxPosition = new PointInt { X = -1, Y = -1 },
                NormalPosition = targetNormal
            };
            SetWindowPlacement(handle, ref placement);
        }

        internal static void Save(Window window, IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(handle, ref placement)) return;

            RectInt normal = placement.NormalPosition;
            if (normal.Right <= normal.Left || normal.Bottom <= normal.Top) return;

            AppSettings settings = AppSettings.Current;
            settings.HasWindowPlacement = true;
            settings.NormalLeft = normal.Left;
            settings.NormalTop = normal.Top;
            settings.NormalRight = normal.Right;
            settings.NormalBottom = normal.Bottom;
            settings.Maximized = placement.ShowCmd == SwShowMaximized ||
                                 (placement.ShowCmd == SwShowMinimized && (placement.Flags & WpfRestoreToMaximized) != 0);
            AppSettings.Save();
        }

        internal static bool IsTitleBarVisible(RectInt normalWorkCoords, RectInt primaryWork)
        {
            // WINDOWPLACEMENT.rcNormalPosition uses workspace coordinates relative to the primary monitor's work area origin.
            int screenLeft = normalWorkCoords.Left + primaryWork.Left;
            int screenTop = normalWorkCoords.Top + primaryWork.Top;
            int screenRight = normalWorkCoords.Right + primaryWork.Left;
            var title = new RectInt
            {
                Left = screenLeft,
                Top = screenTop,
                Right = screenRight,
                Bottom = screenTop + TitleBarProbeHeight
            };

            bool visible = false;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RectInt rect, IntPtr data) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    int interLeft = Math.Max(title.Left, info.WorkArea.Left);
                    int interTop = Math.Max(title.Top, info.WorkArea.Top);
                    int interRight = Math.Min(title.Right, info.WorkArea.Right);
                    int interBottom = Math.Min(title.Bottom, info.WorkArea.Bottom);
                    if (interRight - interLeft >= MinTitleVisibleWidth &&
                        interBottom - interTop >= MinTitleVisibleHeight)
                    {
                        visible = true;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return visible;
        }

        private static RectInt CenterOnPrimary(RectInt primaryWork, int width, int height)
        {
            int workW = Math.Max(1, primaryWork.Right - primaryWork.Left);
            int workH = Math.Max(1, primaryWork.Bottom - primaryWork.Top);
            int clampedW = Math.Min(width, workW);
            int clampedH = Math.Min(height, workH);
            int left = (workW - clampedW) / 2;
            int top = (workH - clampedH) / 2;
            return new RectInt
            {
                Left = left,
                Top = top,
                Right = left + clampedW,
                Bottom = top + clampedH
            };
        }

        private static RectInt GetPrimaryWorkArea()
        {
            IntPtr primary = MonitorFromPoint(new PointInt { X = 0, Y = 0 }, MonitorDefaultToPrimary);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (primary != IntPtr.Zero && GetMonitorInfo(primary, ref info))
            {
                return info.WorkArea;
            }
            return new RectInt { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PointInt { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RectInt { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPlacement
        {
            public int Length;
            public uint Flags;
            public int ShowCmd;
            public PointInt MinPosition;
            public PointInt MaxPosition;
            public RectInt NormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public RectInt MonitorArea;
            public RectInt WorkArea;
            public uint Flags;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RectInt lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPlacement(IntPtr hWnd, [In] ref WindowPlacement lpwndpl);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(PointInt pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
    }
}
