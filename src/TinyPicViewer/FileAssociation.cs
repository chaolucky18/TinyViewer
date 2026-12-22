using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TinyPicViewer
{
    internal static class FileAssociation
    {
        internal const string ProgId = "TinyPicViewer.Image";
        // Keep the M6 registration identifier stable across display name changes.
        internal const string AppRegistryName = "TinyPicViewer";
        internal const string CapabilitiesSubKey = @"Software\TinyPicViewer\Capabilities";
        internal const string RegisteredApplicationsSubKey = @"Software\RegisteredApplications";
        internal static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"];

        // Injectable for automated verification so tests do not pop up Windows Settings.
        internal static Action OpenDefaultAppsAction { get; set; } = OpenSystemDefaultApps;

        internal static string GetExecutablePath() =>
            ImageFiles.Display(Process.GetCurrentProcess().MainModule?.FileName
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TinyPicViewer.exe"));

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
            RemoveValues(@"Software\TinyPicViewer");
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
            NotifyShell();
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
