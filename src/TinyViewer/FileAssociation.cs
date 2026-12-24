using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TinyViewer
{
    internal static class FileAssociation
    {
        internal const string ProgId = "TinyViewer.Image";
        internal const string AppRegistryName = "TinyViewer";
        internal const string CapabilitiesSubKey = @"Software\TinyViewer\Capabilities";
        internal const string RegisteredApplicationsSubKey = @"Software\RegisteredApplications";
        internal static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"];
        private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw"
        };

        internal static string GetProgIdForExtension(string extension)
        {
            string trimmed = (extension ?? "").Trim().TrimStart('.').ToLowerInvariant();
            return string.IsNullOrEmpty(trimmed) ? ProgId : ProgId + "." + trimmed;
        }

        internal static string GetFileTypeDescription(string extension)
        {
            string norm = NormalizeExtension(extension);
            if (string.IsNullOrEmpty(norm)) return "图像文件";
            if (norm == ".webp") return "WebP 文件";
            if (norm == ".ico") return "ICO 图标";
            string upper = norm.Substring(1).ToUpperInvariant();
            if (RawExtensions.Contains(norm)) return upper + " 原始图像";
            return upper + " 文件";
        }

        private static string NormalizeExtension(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string ext = raw.Trim().ToLowerInvariant();
            return ext.StartsWith(".", StringComparison.Ordinal) ? ext : "." + ext;
        }

        private static bool IsOwnProgId(string progId) =>
            !string.IsNullOrEmpty(progId) &&
            (string.Equals(progId, ProgId, StringComparison.OrdinalIgnoreCase) ||
             progId.StartsWith(ProgId + ".", StringComparison.OrdinalIgnoreCase));

        internal static string[] GetRegistrableExtensions()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>();
            foreach (string ext in Extensions)
            {
                if (seen.Add(ext)) ordered.Add(ext);
            }
            var extras = new List<string>();
            foreach (string raw in ImageFiles.ActiveExtensions)
            {
                string ext = NormalizeExtension(raw);
                if (ext.Length > 1 && seen.Add(ext)) extras.Add(ext);
            }
            extras.Sort(StringComparer.OrdinalIgnoreCase);
            ordered.AddRange(extras);
            return ordered.ToArray();
        }

        internal static bool HasExtensionChanges()
        {
            string[] desired = GetRegistrableExtensions();
            Dictionary<string, string> registered = GetRegisteredAssociations();
            if (registered.Count != desired.Length) return true;
            foreach (string ext in desired)
            {
                if (!registered.TryGetValue(ext, out string progId) ||
                    !string.Equals(progId, GetProgIdForExtension(ext), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static Dictionary<string, string> GetRegisteredAssociations()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var assocKey = Root.OpenSubKey(CapabilitiesSubKey + @"\FileAssociations");
                if (assocKey == null) return result;
                foreach (string name in assocKey.GetValueNames())
                {
                    string progId = assocKey.GetValue(name) as string;
                    if (!string.IsNullOrEmpty(name) && name.StartsWith(".", StringComparison.Ordinal) &&
                        IsOwnProgId(progId))
                    {
                        result[name.ToLowerInvariant()] = progId;
                    }
                }
            }
            catch (Exception)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            return result;
        }

        private static string[] GetOwnExtensionProgIds()
        {
            var result = new List<string>();
            string prefix = ProgId + ".";
            try
            {
                using var classesKey = Root.OpenSubKey(@"Software\Classes");
                if (classesKey == null) return Array.Empty<string>();
                foreach (string name in classesKey.GetSubKeyNames())
                {
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length)
                    {
                        result.Add(name);
                    }
                }
            }
            catch (Exception)
            {
                return Array.Empty<string>();
            }
            return result.ToArray();
        }

        // Injectable for automated verification so tests do not pop up Windows Settings.
        internal static Action OpenDefaultAppsAction { get; set; } = OpenSystemDefaultApps;

        internal static string GetExecutablePath() =>
            ImageFiles.Display(Process.GetCurrentProcess().MainModule?.FileName
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TinyViewer.exe"));

        internal static RegistryKey Root { get; set; } = Registry.CurrentUser;

        internal static bool IsRegistered(out bool moved)
        {
            moved = false;
            try
            {
                using var regApps = Root.OpenSubKey(RegisteredApplicationsSubKey);
                using var progId = Root.OpenSubKey(@"Software\Classes\" + ProgId);
                if (!string.Equals(regApps?.GetValue(AppRegistryName) as string, CapabilitiesSubKey,
                                   StringComparison.OrdinalIgnoreCase) || progId == null) return false;
                using var key = progId.OpenSubKey(@"shell\open\command");
                string command = (key?.GetValue("") as string)?.Trim() ?? "";
                string path = command;
                if (command.StartsWith("\""))
                {
                    int end = command.IndexOf('"', 1);
                    path = end < 0 ? "" : command.Substring(1, end - 1);
                }
                else if (command.EndsWith(" \"%1\""))
                {
                    path = command.Substring(0, command.Length - 5).TrimEnd();
                }
                moved = !string.Equals(path, GetExecutablePath(), StringComparison.OrdinalIgnoreCase);
                return !moved;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static void Register(string executablePath = null, bool launchSettings = true)
        {
            string exePath = string.IsNullOrEmpty(executablePath) ? GetExecutablePath() : ImageFiles.Display(executablePath);
            string exeName = Path.GetFileName(exePath);
            string exeDir = Path.GetDirectoryName(exePath) ?? "";

            using (var existing = Root.OpenSubKey(RegisteredApplicationsSubKey))
            {
                if (existing?.GetValue(AppRegistryName) is object value &&
                    !string.Equals(value as string, CapabilitiesSubKey, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("登记名称已被其他程序占用。");
            }

            string[] activeExtensions = GetRegistrableExtensions();
            var activeSet = new HashSet<string>(activeExtensions, StringComparer.OrdinalIgnoreCase);
            var activeProgIds = new HashSet<string>(activeExtensions.Select(GetProgIdForExtension), StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> previousAssociations = GetRegisteredAssociations();
            string[] staleExtensions = previousAssociations.Keys
                .Where(ext => !activeSet.Contains(ext))
                .ToArray();

            // 1. Base ProgID (retained for compatibility & legacy UserChoice) + per-extension ProgIDs
            WriteProgIdKey(ProgId, "图像文件", exePath);
            foreach (string ext in activeExtensions)
            {
                WriteProgIdKey(GetProgIdForExtension(ext), GetFileTypeDescription(ext), exePath);
            }

            // 2. Capabilities + FileAssociations
            using (var capKey = Root.CreateSubKey(CapabilitiesSubKey))
            {
                capKey.SetValue("ApplicationName", "TinyViewer", RegistryValueKind.String);
                capKey.SetValue("ApplicationDescription", "TinyViewer", RegistryValueKind.String);
                using (var assocKey = capKey.CreateSubKey("FileAssociations"))
                {
                    foreach (string stale in staleExtensions)
                    {
                        assocKey.DeleteValue(stale, false);
                    }
                    foreach (string ext in activeExtensions)
                    {
                        assocKey.SetValue(ext, GetProgIdForExtension(ext), RegistryValueKind.String);
                    }
                }
            }

            // 3. RegisteredApplications
            using (var regApps = Root.CreateSubKey(RegisteredApplicationsSubKey))
            {
                regApps.SetValue(AppRegistryName, CapabilitiesSubKey, RegistryValueKind.String);
            }

            // 4. App Paths
            using (var appPaths = Root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exeName))
            {
                appPaths.SetValue("", exePath, RegistryValueKind.String);
                appPaths.SetValue("Path", exeDir, RegistryValueKind.String);
            }

            // 5. OpenWithProgids for core + enabled plugin decoder extensions (clean up stale & legacy ProgIDs)
            foreach (string stale in staleExtensions)
            {
                string staleProgId = previousAssociations.TryGetValue(stale, out string recorded)
                    ? recorded
                    : GetProgIdForExtension(stale);
                RemoveOpenWithProgids(stale, ProgId, GetProgIdForExtension(stale), staleProgId);
            }
            foreach (string ext in activeExtensions)
            {
                string extProgId = GetProgIdForExtension(ext);
                using var openWith = Root.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids");
                openWith.DeleteValue(ProgId, false);
                openWith.SetValue(extProgId, "", RegistryValueKind.String);
            }
            foreach (string existingProgId in GetOwnExtensionProgIds())
            {
                if (!activeProgIds.Contains(existingProgId))
                {
                    string ext = "." + existingProgId.Substring(ProgId.Length + 1);
                    RemoveOpenWithProgids(ext, ProgId, existingProgId);
                    RemoveProgIdKey(existingProgId);
                }
            }

            if (string.IsNullOrEmpty(executablePath)) CleanupLegacyTinyPicViewer();
            else CleanupLegacyRegistration(exePath);
            NotifyShell();
            if (launchSettings)
            {
                OpenDefaultAppsAction?.Invoke();
            }
        }

        internal static void Unregister(string executablePath = null)
        {
            string exePath = string.IsNullOrEmpty(executablePath) ? GetExecutablePath() : ImageFiles.Display(executablePath);
            string exeName = Path.GetFileName(exePath);

            string prog = @"Software\Classes\" + ProgId;
            string appPath = @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
            // The installation may have moved. Match the M6 path against the saved icon too.
            using (var app = Root.OpenSubKey(appPath))
            using (var icon = Root.OpenSubKey(prog + @"\DefaultIcon"))
            {
                string saved = app?.GetValue("") as string;
                if (!string.IsNullOrEmpty(saved) &&
                    (string.Equals(saved, exePath, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(icon?.GetValue("") as string, $"\"{saved}\",0", StringComparison.OrdinalIgnoreCase)))
                {
                    bool ownDir = string.Equals(app.GetValue("Path") as string, Path.GetDirectoryName(saved),
                                                StringComparison.OrdinalIgnoreCase);
                    RemoveValues(appPath, ownDir ? new[] { "", "Path" } : new[] { "" });
                }
            }

            var allExtensions = new HashSet<string>(Extensions, StringComparer.OrdinalIgnoreCase);
            foreach (string ext in GetRegistrableExtensions()) allExtensions.Add(ext);
            Dictionary<string, string> registeredAssociations = GetRegisteredAssociations();
            foreach (string ext in registeredAssociations.Keys) allExtensions.Add(ext);
            string[] existingExtProgIds = GetOwnExtensionProgIds();
            foreach (string extProgId in existingExtProgIds)
            {
                allExtensions.Add("." + extProgId.Substring(ProgId.Length + 1));
            }
            string[] extensionsToClean = allExtensions.ToArray();

            var progIdsToClean = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ProgId };
            foreach (string ext in extensionsToClean) progIdsToClean.Add(GetProgIdForExtension(ext));
            foreach (string recorded in registeredAssociations.Values) progIdsToClean.Add(recorded);
            foreach (string existing in existingExtProgIds) progIdsToClean.Add(existing);

            // 1. RegisteredApplications value only
            using (var regApps = Root.OpenSubKey(RegisteredApplicationsSubKey, writable: true))
            {
                if (string.Equals(regApps?.GetValue(AppRegistryName) as string, CapabilitiesSubKey,
                                  StringComparison.OrdinalIgnoreCase))
                    regApps.DeleteValue(AppRegistryName, false);
            }

            RemoveValues(CapabilitiesSubKey + @"\FileAssociations", extensionsToClean);
            RemoveValues(CapabilitiesSubKey, "ApplicationName", "ApplicationDescription");
            RemoveValues(@"Software\TinyViewer");
            foreach (string progId in progIdsToClean)
            {
                RemoveProgIdKey(progId);
            }
            foreach (string ext in extensionsToClean)
            {
                string extProgId = GetProgIdForExtension(ext);
                string recorded = registeredAssociations.TryGetValue(ext, out string r) ? r : extProgId;
                RemoveOpenWithProgids(ext, ProgId, extProgId, recorded);
            }
            if (string.IsNullOrEmpty(executablePath)) CleanupLegacyTinyPicViewer();
            else CleanupLegacyRegistration(exePath);
            NotifyShell();
        }

        internal static void CleanupLegacyTinyPicViewer() => CleanupLegacyRegistration(GetExecutablePath());

        private static void CleanupLegacyRegistration(string exePath)
        {
            const string name = "TinyPicViewer";
            const string id = name + ".Image";
            const string baseKey = @"Software\" + name;
            const string capabilities = baseKey + @"\Capabilities";
            const string associations = capabilities + @"\FileAssociations";
            const string prog = @"Software\Classes\" + id;
            const string appPath = @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name + ".exe";

            static void TryCleanup(string path, Action action)
            {
                try { action(); }
                catch (Exception ex) { Trace.TraceWarning("Legacy cleanup failed for {0}: {1}", path, ex); }
            }

            void Remove(string path, params string[] values) =>
                TryCleanup(path, () => RemoveValues(path, values));

            TryCleanup(RegisteredApplicationsSubKey, () =>
            {
                using var apps = Root.OpenSubKey(RegisteredApplicationsSubKey, writable: true);
                if (string.Equals(apps?.GetValue(name) as string, capabilities, StringComparison.OrdinalIgnoreCase))
                    apps.DeleteValue(name, false);
            });

            foreach (string ext in Extensions)
            {
                Remove(associations, ext);
                string openWith = @"Software\Classes\" + ext + @"\OpenWithProgids";
                TryCleanup(openWith, () =>
                {
                    using var key = Root.OpenSubKey(openWith);
                    if (key?.GetValue(id) != null) RemoveValues(openWith, id);
                });
            }
            foreach (string field in new[] { "ApplicationName", "ApplicationDescription" })
            {
                TryCleanup(capabilities, () =>
                {
                    using var key = Root.OpenSubKey(capabilities);
                    string value = key?.GetValue(field) as string;
                    if (value == name || value == AppRegistryName) RemoveValues(capabilities, field);
                });
            }
            Remove(capabilities);
            Remove(baseKey);

            // Check the v1 icon before removing it, even if the portable app moved.
            TryCleanup(appPath, () =>
            {
                using var app = Root.OpenSubKey(appPath);
                if (app?.GetValue("") is not string saved || saved.Length == 0) return;
                string adjacent = Path.Combine(Path.GetDirectoryName(exePath) ?? "", name + ".exe");
                using var icon = Root.OpenSubKey(prog + @"\DefaultIcon");
                if (string.Equals(saved, adjacent, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(icon?.GetValue("") as string, $"\"{saved}\",0", StringComparison.OrdinalIgnoreCase))
                    RemoveValues(appPath, "", "Path");
            });

            Remove(prog + @"\DefaultIcon", "");
            Remove(prog + @"\shell\open\command", "");
            Remove(prog + @"\shell\open");
            Remove(prog + @"\shell");
            Remove(prog, "");
        }

        private static void WriteProgIdKey(string progId, string friendlyTypeName, string exePath)
        {
            using var progKey = Root.CreateSubKey(@"Software\Classes\" + progId);
            progKey.SetValue("", friendlyTypeName, RegistryValueKind.String);
            using (var iconKey = progKey.CreateSubKey("DefaultIcon"))
            {
                iconKey.SetValue("", $"\"{exePath}\",0", RegistryValueKind.String);
            }
            using (var openKey = progKey.CreateSubKey(@"shell\open"))
            {
                openKey.SetValue("FriendlyAppName", AppRegistryName, RegistryValueKind.String);
                using var cmdKey = openKey.CreateSubKey("command");
                cmdKey.SetValue("", $"\"{exePath}\" \"%1\"", RegistryValueKind.String);
            }
        }

        private static void RemoveProgIdKey(string progId)
        {
            string prog = @"Software\Classes\" + progId;
            RemoveValues(prog + @"\DefaultIcon", "");
            RemoveValues(prog + @"\shell\open\command", "");
            RemoveValues(prog + @"\shell\open", "FriendlyAppName");
            RemoveValues(prog + @"\shell");
            RemoveValues(prog, "");
        }

        private static void RemoveOpenWithProgids(string ext, params string[] progIds)
        {
            string path = @"Software\Classes\" + ext;
            string openWithPath = path + @"\OpenWithProgids";
            string[] unique = progIds.Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (unique.Length == 0) return;
            using (var key = Root.OpenSubKey(openWithPath))
            {
                if (key == null || !unique.Any(id => key.GetValue(id) != null)) return;
            }
            RemoveValues(openWithPath, unique);
            RemoveValues(path);
        }

        private static void RemoveValues(string path, params string[] names)
        {
            using (var key = Root.OpenSubKey(path, writable: true))
            {
                if (key == null) return;
                foreach (string name in names) key.DeleteValue(name, false);
                if (key.ValueCount != 0 || key.SubKeyCount != 0) return;
            }
            Root.DeleteSubKey(path, false);
        }

        private static void OpenSystemDefaultApps()
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }

        private static void NotifyShell()
        {
            if (Root != Registry.CurrentUser) return;
            const int ShcneAssocChanged = 0x08000000;
            SHChangeNotify(ShcneAssocChanged, 0, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    }
}
