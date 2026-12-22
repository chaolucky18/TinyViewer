using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace TinyPicViewer
{
    internal sealed class AppSettings
    {
        private static string settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
        private static AppSettings current;

        internal bool HasWindowPlacement { get; set; }
        internal int NormalLeft { get; set; }
        internal int NormalTop { get; set; }
        internal int NormalRight { get; set; }
        internal int NormalBottom { get; set; }
        internal bool Maximized { get; set; }

        internal ShortcutBinding[] Shortcuts { get; private set; } = ShortcutCatalog.CreateDefaults();

        internal static string FilePath
        {
            get => settingsPath;
            set
            {
                settingsPath = value;
                current = null;
            }
        }

        internal static AppSettings Current => current ??= Load();

        internal static void Reload() => current = Load();

        internal ShortcutBinding[] CloneShortcuts() => (ShortcutBinding[])Shortcuts.Clone();

        internal void ApplyShortcuts(ShortcutBinding[] updated)
        {
            if (updated == null || updated.Length != ShortcutCatalog.Count) return;
            Shortcuts = (ShortcutBinding[])updated.Clone();
        }

        internal ShortcutBinding GetShortcut(ShortcutAction action) => Shortcuts[(int)action];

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

        internal static bool CanWrite()
        {
            try
            {
                string dir = Path.GetDirectoryName(settingsPath);
                if (string.IsNullOrEmpty(dir)) return false;
                string probe = ImageFiles.Access(Path.Combine(dir, $".tpv-write-{Guid.NewGuid():N}.tmp"));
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
                string access = ImageFiles.Access(settingsPath);
                if (!File.Exists(access)) return result;
                var info = new FileInfo(access);
                if (info.Length == 0 || info.Length > 131072) return result;
                string text = File.ReadAllText(access, Encoding.UTF8);
                if (SimpleJson.Parse(text) is not Dictionary<string, object> root) return result;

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
            string dir = Path.GetDirectoryName(settingsPath);
            if (string.IsNullOrEmpty(dir)) return false;

            string json = Serialize(data);
            string tempPath = Path.Combine(dir, $"settings.{Guid.NewGuid():N}.tmp");
            string accessTemp = ImageFiles.Access(tempPath);
            string accessTarget = ImageFiles.Access(settingsPath);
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
            var sb = new StringBuilder(512);
            sb.Append("{\n");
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
                sb.Append(EscapeJson(data.Shortcuts[i].Serialize()));
                sb.Append(i == ShortcutCatalog.Count - 1 ? "\"\n" : "\",\n");
            }
            sb.Append("  }\n}\n");
            return sb.ToString();
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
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

        // Minimal, zero-reflection JSON parser for settings.json.
        private ref struct SimpleJson
        {
            private readonly string text;
            private int pos;

            private SimpleJson(string text)
            {
                this.text = text;
                pos = 0;
            }

            internal static object Parse(string text)
            {
                if (string.IsNullOrEmpty(text)) return null;
                var parser = new SimpleJson(text);
                return parser.ReadValue(0);
            }

            private void SkipWs()
            {
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
            }

            private object ReadValue(int depth)
            {
                SkipWs();
                if (pos >= text.Length) return null;
                char c = text[pos];
                if (depth >= 32 && (c == '{' || c == '[')) throw new FormatException();
                if (c == '{') return ReadObject(depth + 1);
                if (c == '[') return ReadArray(depth + 1);
                if (c == '"') return ReadString();
                if (c == 't' && Match("true")) return true;
                if (c == 'f' && Match("false")) return false;
                if (c == 'n' && Match("null")) return null;
                if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                return null;
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                pos++; // '{'
                SkipWs();
                if (pos < text.Length && text[pos] == '}') { pos++; return dict; }
                while (pos < text.Length)
                {
                    SkipWs();
                    if (pos >= text.Length || text[pos] != '"') return null;
                    string key = ReadString();
                    if (key == null) return null;
                    SkipWs();
                    if (pos >= text.Length || text[pos] != ':') return null;
                    pos++;
                    object value = ReadValue(depth);
                    dict[key] = value;
                    SkipWs();
                    if (pos < text.Length && text[pos] == ',') { pos++; continue; }
                    if (pos < text.Length && text[pos] == '}') { pos++; return dict; }
                    return null;
                }
                return null;
            }

            private List<object> ReadArray(int depth)
            {
                var list = new List<object>();
                pos++; // '['
                SkipWs();
                if (pos < text.Length && text[pos] == ']') { pos++; return list; }
                while (pos < text.Length)
                {
                    list.Add(ReadValue(depth));
                    SkipWs();
                    if (pos < text.Length && text[pos] == ',') { pos++; continue; }
                    if (pos < text.Length && text[pos] == ']') { pos++; return list; }
                    return null;
                }
                return null;
            }

            private string ReadString()
            {
                pos++; // '"'
                var sb = new StringBuilder();
                while (pos < text.Length)
                {
                    char c = text[pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (pos >= text.Length) return null;
                        char esc = text[pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (pos + 4 > text.Length) return null;
                                if (!ushort.TryParse(text.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                                    return null;
                                sb.Append((char)code);
                                pos += 4;
                                break;
                            default: return null;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return null;
            }

            private object ReadNumber()
            {
                int start = pos;
                if (text[pos] == '-') pos++;
                while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                if (pos < text.Length && text[pos] == '.')
                {
                    pos++;
                    while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                }
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    pos++;
                    if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                    while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                }
                string slice = text.Substring(start, pos - start);
                return double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
            }

            private bool Match(string literal)
            {
                if (pos + literal.Length > text.Length) return false;
                for (int i = 0; i < literal.Length; i++)
                {
                    if (text[pos + i] != literal[i]) return false;
                }
                pos += literal.Length;
                return true;
            }
        }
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
