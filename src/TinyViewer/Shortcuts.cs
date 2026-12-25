using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace TinyViewer
{
    internal enum ShortcutAction
    {
        Open = 0,
        Previous = 1,
        Next = 2,
        ToggleZoom = 3,
        ToggleDetails = 4,
        OpenSettings = 5,
        Delete = 6,
        ToggleAnimationPlayback = 7,
        CycleTransparencyBackground = 8,
        CopyImage = 9,
        CopyFile = 10,
        CopyName = 11,
        CopyPath = 12,
        CopyDirectory = 13,
        CopyDimensions = 14,
        CopyMarkdown = 15,
        CopyBase64 = 16
    }

    internal readonly struct ShortcutBinding(Key key, ModifierKeys modifiers = ModifierKeys.None)
        : IEquatable<ShortcutBinding>
    {
        internal static readonly ShortcutBinding None = new(Key.None, ModifierKeys.None);
        internal const ModifierKeys AllowedModifiers = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;

        internal Key Key { get; } = key;
        internal ModifierKeys Modifiers { get; } = key == Key.None ? ModifierKeys.None : modifiers & AllowedModifiers;
        internal bool IsEmpty => Key == Key.None;

        public bool Equals(ShortcutBinding other) => Key == other.Key && Modifiers == other.Modifiers;
        public override bool Equals(object obj) => obj is ShortcutBinding other && Equals(other);
        public override int GetHashCode() => ((int)Key << 4) | (int)Modifiers;
        public static bool operator ==(ShortcutBinding a, ShortcutBinding b) => a.Equals(b);
        public static bool operator !=(ShortcutBinding a, ShortcutBinding b) => !a.Equals(b);

        internal string Serialize()
        {
            if (IsEmpty) return "";
            var parts = new List<string>(4);
            if ((Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
            parts.Add(Key.ToString());
            return string.Join("+", parts);
        }

        internal static ShortcutBinding Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return None;
            ModifierKeys modifiers = ModifierKeys.None;
            Key key = Key.None;
            foreach (string raw in text.Split('+'))
            {
                string token = raw.Trim();
                if (token.Length == 0) continue;
                if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("Control", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModifierKeys.Control;
                }
                else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModifierKeys.Alt;
                }
                else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModifierKeys.Shift;
                }
                else if (key == Key.None && Enum.TryParse(token, true, out Key parsed) && parsed != Key.None)
                {
                    key = parsed;
                }
                else
                {
                    return None;
                }
            }
            if (key == Key.None || IsDisallowed(key, modifiers, out _)) return None;
            return new ShortcutBinding(key, modifiers);
        }

        internal string Format()
        {
            if (IsEmpty) return "";
            var parts = new List<string>(4);
            if ((Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
            parts.Add(FormatKey(Key));
            return string.Join("+", parts);
        }

        internal static bool IsSystemClose(Key key, ModifierKeys modifiers) =>
            key == Key.F4 && (modifiers & ModifierKeys.Alt) != 0;

        internal static Key ResolveKey(KeyEventArgs e) => e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key
        };

        internal static bool IsModifierKey(Key key) => key is
            Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or
            Key.LWin or Key.RWin or
            Key.System or Key.ImeProcessed or Key.DeadCharProcessed or Key.None;

        internal static bool IsDisallowed(Key key, ModifierKeys modifiers, out string reason)
        {
            if (key == Key.Escape)
            {
                reason = "Esc 为系统取消键，不可绑定。";
                return true;
            }
            if (key is Key.Enter or Key.Return)
            {
                reason = "Enter 为系统确认键，不可绑定，请选择其他快捷键。";
                return true;
            }
            if (key == Key.Tab)
            {
                reason = "Tab 为系统焦点切换键，不可绑定，请选择其他快捷键。";
                return true;
            }
            if (IsSystemClose(key, modifiers))
            {
                reason = "Alt+F4 为系统关闭窗口键，不可绑定。";
                return true;
            }
            if ((modifiers & ModifierKeys.Windows) != 0)
            {
                reason = "不支持使用 Win 键组合，请选择其他快捷键。";
                return true;
            }
            if (key is Key.Apps or Key.Snapshot or Key.Sleep)
            {
                reason = "该系统功能键不可绑定，请选择其他快捷键。";
                return true;
            }
            reason = null;
            return false;
        }

        internal static bool TryCapture(KeyEventArgs e, out ShortcutBinding binding, out string rejection)
        {
            binding = None;
            rejection = null;
            Key key = ResolveKey(e);
            if (IsModifierKey(key)) return false;

            ModifierKeys modifiers = Keyboard.Modifiers;
            if (IsDisallowed(key, modifiers, out rejection)) return false;

            binding = new ShortcutBinding(key, modifiers & AllowedModifiers);
            return true;
        }

        private static string FormatKey(Key key) => key switch
        {
            Key.Left => "←",
            Key.Right => "→",
            Key.Up => "↑",
            Key.Down => "↓",
            Key.Space => "空格",
            Key.Back => "Backspace",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.MediaPlayPause => "播放/暂停",
            Key.MediaNextTrack => "下一曲",
            Key.MediaPreviousTrack => "上一曲",
            Key.MediaStop => "停止播放",
            Key.VolumeMute => "静音",
            Key.VolumeUp => "提高音量",
            Key.VolumeDown => "降低音量",
            Key.Delete => "Delete",
            Key.Return => "Enter",
            Key.Escape => "Esc",
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (key - Key.NumPad0),
            Key.OemPlus => "+",
            Key.OemMinus => "-",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.Oem1 => ";",
            Key.OemQuotes => "'",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.Oem5 => "\\",
            Key.Oem3 => "`",
            Key.Add => "Num+",
            Key.Subtract => "Num-",
            Key.Multiply => "Num*",
            Key.Divide => "Num/",
            Key.Decimal => "Num.",
            _ => key.ToString()
        };
    }

    internal static class ShortcutCatalog
    {
        internal const int Count = 17;

        internal static readonly ShortcutAction[] Actions =
        [
            ShortcutAction.Open,
            ShortcutAction.Previous,
            ShortcutAction.Next,
            ShortcutAction.ToggleZoom,
            ShortcutAction.ToggleDetails,
            ShortcutAction.OpenSettings,
            ShortcutAction.Delete,
            ShortcutAction.ToggleAnimationPlayback,
            ShortcutAction.CycleTransparencyBackground,
            ShortcutAction.CopyImage,
            ShortcutAction.CopyFile,
            ShortcutAction.CopyName,
            ShortcutAction.CopyPath,
            ShortcutAction.CopyDirectory,
            ShortcutAction.CopyDimensions,
            ShortcutAction.CopyMarkdown,
            ShortcutAction.CopyBase64
        ];

        internal static readonly string[] Keys =
        [
            "Open",
            "Previous",
            "Next",
            "ToggleZoom",
            "ToggleDetails",
            "OpenSettings",
            "Delete",
            "ToggleAnimationPlayback",
            "CycleTransparencyBackground",
            "CopyImage",
            "CopyFile",
            "CopyName",
            "CopyPath",
            "CopyDirectory",
            "CopyDimensions",
            "CopyMarkdown",
            "CopyBase64"
        ];

        internal static readonly string[] Labels =
        [
            "打开图片",
            "上一张",
            "下一张",
            "适应窗口 / 100% 原始尺寸切换",
            "打开 / 关闭详细信息面板",
            "进入设置",
            "删除当前图片",
            "动图暂停 / 继续",
            "切换透明背景",
            "复制图片",
            "复制文件",
            "复制文件名",
            "复制完整路径",
            "复制所在目录",
            "复制图片尺寸",
            "复制 Markdown 图片引用",
            "复制 Base64"
        ];

        internal static ShortcutBinding[] CreateDefaults() =>
        [
            new ShortcutBinding(Key.O, ModifierKeys.Control),
            new ShortcutBinding(Key.Left),
            new ShortcutBinding(Key.Right),
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None,
            ShortcutBinding.None
        ];

        internal static ShortcutBinding[] CreateEmpty() => new ShortcutBinding[Count];

        internal static HashSet<ShortcutBinding> FindDuplicates(ShortcutBinding[] bindings)
        {
            var seen = new HashSet<ShortcutBinding>();
            var duplicates = new HashSet<ShortcutBinding>();
            if (bindings == null) return duplicates;
            foreach (ShortcutBinding binding in bindings)
            {
                if (!binding.IsEmpty && !seen.Add(binding))
                {
                    duplicates.Add(binding);
                }
            }
            return duplicates;
        }

        internal static string FormatConflictMessage(HashSet<ShortcutBinding> duplicates)
        {
            if (duplicates == null || duplicates.Count == 0) return "";
            string list = string.Join("、", duplicates.Select(b => b.Format()));
            return $"快捷键冲突：{list} 已重复绑定，请修改后再保存。";
        }
    }
}
