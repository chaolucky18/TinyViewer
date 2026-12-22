using System;
using System.Diagnostics;
using System.IO;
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

            // 1. ProgID under HKCU\Software\Classes
            using (var progKey = Root.CreateSubKey(@"Software\Classes\" + ProgId))
            {
                progKey.SetValue("", "TinyViewer", RegistryValueKind.String);
                using (var iconKey = progKey.CreateSubKey("DefaultIcon"))
                {
                    iconKey.SetValue("", $"\"{exePath}\",0", RegistryValueKind.String);
                }
                using (var cmdKey = progKey.CreateSubKey(@"shell\open\command"))
                {
                    cmdKey.SetValue("", $"\"{exePath}\" \"%1\"", RegistryValueKind.String);
                }
            }

            // 2. Capabilities + FileAssociations
            using (var capKey = Root.CreateSubKey(CapabilitiesSubKey))
            {
                capKey.SetValue("ApplicationName", "TinyViewer", RegistryValueKind.String);
                capKey.SetValue("ApplicationDescription", "TinyViewer", RegistryValueKind.String);
                using (var assocKey = capKey.CreateSubKey("FileAssociations"))
                {
                    foreach (string ext in Extensions)
                    {
                        assocKey.SetValue(ext, ProgId, RegistryValueKind.String);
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

            // 5. OpenWithProgids for all 6 extensions
            foreach (string ext in Extensions)
            {
                using var openWith = Root.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids");
                openWith.SetValue(ProgId, "", RegistryValueKind.String);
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

            // 1. RegisteredApplications value only
            using (var regApps = Root.OpenSubKey(RegisteredApplicationsSubKey, writable: true))
            {
                if (string.Equals(regApps?.GetValue(AppRegistryName) as string, CapabilitiesSubKey,
                                  StringComparison.OrdinalIgnoreCase))
                    regApps.DeleteValue(AppRegistryName, false);
            }

            RemoveValues(CapabilitiesSubKey + @"\FileAssociations", Extensions);
            RemoveValues(CapabilitiesSubKey, "ApplicationName", "ApplicationDescription");
            RemoveValues(@"Software\TinyViewer");
            RemoveValues(prog + @"\DefaultIcon", "");
            RemoveValues(prog + @"\shell\open\command", "");
            RemoveValues(prog + @"\shell\open");
            RemoveValues(prog + @"\shell");
            RemoveValues(prog, "");
            foreach (string ext in Extensions)
            {
                string path = @"Software\Classes\" + ext;
                using (var key = Root.OpenSubKey(path + @"\OpenWithProgids"))
                    if (key?.GetValue(ProgId) == null) continue;
                RemoveValues(path + @"\OpenWithProgids", ProgId);
                RemoveValues(path);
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
