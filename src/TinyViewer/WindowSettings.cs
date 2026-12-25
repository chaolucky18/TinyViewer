using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace TinyViewer
{
    internal enum SettingsLocation
    {
        AppDirectory = 0,  // <TinyViewer.exe 所在目录>\settings.json（便携模式）
        UserProfile = 1    // %APPDATA%\TinyViewer\settings.json（用户家目录）
    }

    // ==================== 第四阶段配置枚举（S01 / S02 / S03 / S05 / S06） ====================

    internal enum OpenViewMode
    {
        FitWindow = 0,
        ActualSize = 1,
        FitWidth = 2,
        FitHeight = 3,
        LastUsed = 4
    }

    internal enum ImageSortField
    {
        NameNatural = 0,
        ModifiedTime = 1,
        CreatedTime = 2,
        FileSize = 3,
        FileType = 4
    }

    internal enum MouseWheelAction
    {
        Zoom = 0,
        Navigate = 1,
        ScrollVertical = 2,
        None = 3
    }

    internal enum MouseCtrlWheelAction
    {
        Navigate = 0,
        Zoom = 1,
        ScrollHorizontal = 2,
        None = 3
    }

    internal enum MouseDoubleClickAction
    {
        ToggleFitZoom = 0,
        ToggleFullscreen = 1,
        ActualSize = 2,
        CloseWindow = 3,
        None = 4
    }

    internal enum MouseMiddleClickAction
    {
        FitWindow = 0,
        ToggleFullscreen = 1,
        CloseWindow = 2,
        ToggleDetails = 3,
        None = 4
    }

    internal enum MouseSideButtonAction
    {
        Previous = 0,
        Next = 1,
        None = 2
    }

    internal enum ZoomAnchorMode
    {
        Cursor = 0,
        ImageCenter = 1
    }

    internal enum CanvasBackgroundPreset
    {
        DefaultDark = 0,
        Darker = 1,
        Light = 2,
        Black = 3,
        White = 4,
        Custom = 5
    }

    internal enum TransparencyBackgroundMode
    {
        DarkCheckerboard = 0,
        LightCheckerboard = 1,
        White = 2,
        Black = 3,
        CustomSolid = 4,
        FollowCanvas = 5
    }

    internal enum ZoomInterpolationMode
    {
        Auto = 0,
        Smooth = 1,
        NearestNeighbor = 2
    }

    internal enum WindowStartupMode
    {
        RememberLast = 0,
        AlwaysCenter = 1,
        AlwaysMaximize = 2,
        FitToImage = 3
    }

    internal enum WindowEscapeBehavior
    {
        ExitModeOnly = 0,
        CloseImage = 1,
        CloseWindow = 2,
        None = 3
    }

    internal enum WindowTitleBarFormat
    {
        FileNameAndApp = 0,
        FileNameOnly = 1,
        FullPath = 2,
        FileNameAndDimensions = 3,
        Hidden = 4
    }

    internal enum AfterDeleteNavigation
    {
        PreferNext = 0,
        PreferPrevious = 1
    }

    internal enum LastImageDeleteBehavior
    {
        ReturnToEmpty = 0,
        CloseWindow = 1
    }

    internal sealed class AppSettings
    {
        internal const int CurrentSchemaVersion = 3;
        internal const string DefaultCanvasBackgroundHex = "#272B32";
        internal static readonly int[] AllowedMaxZoomPercents = [800, 1200, 1600, 3200, 6400];
        private const long MaxSettingsBytes = 262144;

        private static string appDirectoryOverride;
        private static string userProfileDirectoryOverride;
        private static string explicitFilePath;
        private static SettingsLocation? activeLocation;
        private static AppSettings current;
        private static AppSettings baseline;

        private CheckerboardTheme checkerboardTheme = CheckerboardTheme.Dark;
        private TransparencyBackgroundMode transparencyMode = TransparencyBackgroundMode.DarkCheckerboard;
        private OpenViewMode lastUsedOpenMode = OpenViewMode.FitWindow;
        private int zoomStepPercent = 15;
        private string canvasBackgroundCustomColor = DefaultCanvasBackgroundHex;
        private string transparencyCustomColor = DefaultCanvasBackgroundHex;
        private int checkerboardCellSizeDip = 12;
        private int maxZoomPercent = 1200;
        private int noticeDurationMs = 2500;
        private int recentHistoryLimit = 20;

        internal bool HasWindowPlacement { get; set; }
        internal int NormalLeft { get; set; }
        internal int NormalTop { get; set; }
        internal int NormalRight { get; set; }
        internal int NormalBottom { get; set; }
        internal bool Maximized { get; set; }

        internal ShortcutBinding[] Shortcuts { get; private set; } = ShortcutCatalog.CreateDefaults();
        internal bool EnableAnimations { get; set; } = true;
        internal bool EnableImageTransition { get; set; } = true;

        internal CheckerboardTheme CheckerboardTheme
        {
            get => checkerboardTheme;
            set
            {
                checkerboardTheme = value;
                transparencyMode = value == CheckerboardTheme.Light
                    ? TransparencyBackgroundMode.LightCheckerboard
                    : TransparencyBackgroundMode.DarkCheckerboard;
            }
        }

        internal Dictionary<string, bool> PluginStates { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

        // S01 浏览行为
        internal OpenViewMode InitialOpenMode { get; set; } = OpenViewMode.FitWindow;
        internal OpenViewMode LastUsedOpenMode
        {
            get => lastUsedOpenMode;
            set => lastUsedOpenMode = value == OpenViewMode.LastUsed ? OpenViewMode.FitWindow : value;
        }
        internal bool UpscaleSmallImages { get; set; }
        internal bool KeepViewOnNavigate { get; set; }
        internal bool LoopNavigation { get; set; } = true;
        internal ImageSortField SortBy { get; set; } = ImageSortField.NameNatural;
        internal bool SortDescending { get; set; }
        internal bool IncludeHiddenFiles { get; set; }
        internal bool RememberLastImage { get; set; }

        // S02 鼠标操作
        internal MouseWheelAction WheelAction { get; set; } = MouseWheelAction.Zoom;
        internal MouseCtrlWheelAction CtrlWheelAction { get; set; } = MouseCtrlWheelAction.Navigate;
        internal MouseDoubleClickAction DoubleClickAction { get; set; } = MouseDoubleClickAction.ToggleFitZoom;
        internal MouseMiddleClickAction MiddleClickAction { get; set; } = MouseMiddleClickAction.FitWindow;
        internal MouseSideButtonAction XButton1Action { get; set; } = MouseSideButtonAction.Previous;
        internal MouseSideButtonAction XButton2Action { get; set; } = MouseSideButtonAction.Next;
        internal int ZoomStepPercent
        {
            get => zoomStepPercent;
            set => zoomStepPercent = IsValidZoomStepPercent(value) ? value : 15;
        }
        internal ZoomAnchorMode ZoomAnchor { get; set; } = ZoomAnchorMode.Cursor;
        internal bool InvertWheelDirection { get; set; }
        internal bool EnableDragInertia { get; set; } = true;

        // S03 画布与外观
        internal CanvasBackgroundPreset CanvasBackgroundPreset { get; set; } = CanvasBackgroundPreset.DefaultDark;
        internal string CanvasBackgroundCustomColor
        {
            get => canvasBackgroundCustomColor;
            set => canvasBackgroundCustomColor = NormalizeHexColor(value, DefaultCanvasBackgroundHex);
        }
        internal TransparencyBackgroundMode TransparencyMode
        {
            get => transparencyMode;
            set
            {
                transparencyMode = value;
                if (value == TransparencyBackgroundMode.LightCheckerboard)
                {
                    checkerboardTheme = CheckerboardTheme.Light;
                }
                else if (value == TransparencyBackgroundMode.DarkCheckerboard)
                {
                    checkerboardTheme = CheckerboardTheme.Dark;
                }
            }
        }
        internal string TransparencyCustomColor
        {
            get => transparencyCustomColor;
            set => transparencyCustomColor = NormalizeHexColor(value, DefaultCanvasBackgroundHex);
        }
        internal int CheckerboardCellSizeDip
        {
            get => checkerboardCellSizeDip;
            set => checkerboardCellSizeDip = value is >= 4 and <= 32 ? value : 12;
        }
        internal ZoomInterpolationMode ZoomInterpolation { get; set; } = ZoomInterpolationMode.Auto;
        internal int MaxZoomPercent
        {
            get => maxZoomPercent;
            set => maxZoomPercent = IsValidMaxZoomPercent(value) ? value : 1200;
        }
        internal bool ShowToolbar { get; set; } = true;
        internal bool ShowStatusBar { get; set; } = true;
        internal int NoticeDurationMs
        {
            get => noticeDurationMs;
            set => noticeDurationMs = IsValidNoticeDurationMs(value) ? value : 2500;
        }

        // S05 窗口行为
        internal WindowStartupMode WindowStartupMode { get; set; } = WindowStartupMode.RememberLast;
        internal bool SingleInstance { get; set; } = true;
        internal bool AlwaysOnTop { get; set; }
        internal bool RememberDetailsPanelState { get; set; }
        internal bool LastDetailsPanelOpen { get; set; }
        internal WindowEscapeBehavior EscapeBehavior { get; set; } = WindowEscapeBehavior.ExitModeOnly;
        internal WindowTitleBarFormat TitleBarFormat { get; set; } = WindowTitleBarFormat.FileNameAndApp;

        // S06 文件与删除
        internal AfterDeleteNavigation AfterDeleteTarget { get; set; } = AfterDeleteNavigation.PreferNext;
        internal LastImageDeleteBehavior AfterDeleteLastImage { get; set; } = LastImageDeleteBehavior.ReturnToEmpty;
        internal bool ConfirmRecycleDelete { get; set; } = true;
        internal bool ExpandDeleteFailureDetails { get; set; }
        internal bool EnableRecentHistory { get; set; }
        internal int RecentHistoryLimit
        {
            get => recentHistoryLimit;
            set => recentHistoryLimit = value is >= 5 and <= 100 ? value : 20;
        }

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
                    baseline = null;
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
                    baseline = null;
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
                baseline = null;
            }
        }

        internal static AppSettings Current
        {
            get
            {
                if (current == null)
                {
                    current = Load();
                    baseline = current.Clone();
                }
                return current;
            }
        }

        internal static void Reload()
        {
            if (string.IsNullOrEmpty(explicitFilePath))
            {
                activeLocation = ResolveStartupLocation();
            }
            current = Load();
            baseline = current.Clone();
        }

        internal Color ResolveCanvasBackgroundColor() => CanvasBackgroundPreset switch
        {
            CanvasBackgroundPreset.Darker => Color.FromRgb(0x12, 0x14, 0x18),
            CanvasBackgroundPreset.Light => Color.FromRgb(0xE6, 0xE9, 0xEE),
            CanvasBackgroundPreset.Black => Color.FromRgb(0x00, 0x00, 0x00),
            CanvasBackgroundPreset.White => Color.FromRgb(0xFF, 0xFF, 0xFF),
            CanvasBackgroundPreset.Custom => ParseHexColor(CanvasBackgroundCustomColor, Color.FromRgb(0x27, 0x2B, 0x32)),
            _ => Color.FromRgb(0x27, 0x2B, 0x32)
        };

        internal static Color ParseHexColor(string hex, Color fallback)
        {
            if (!TryParseHexColor(hex, out string normalized))
            {
                return fallback;
            }
            byte r = Convert.ToByte(normalized.Substring(1, 2), 16);
            byte g = Convert.ToByte(normalized.Substring(3, 2), 16);
            byte b = Convert.ToByte(normalized.Substring(5, 2), 16);
            return Color.FromRgb(r, g, b);
        }

        internal AppSettings Clone()
        {
            var copy = new AppSettings();
            CopyFrom(copy, this);
            return copy;
        }

        private static void CopyFrom(AppSettings dest, AppSettings src)
        {
            dest.HasWindowPlacement = src.HasWindowPlacement;
            dest.NormalLeft = src.NormalLeft;
            dest.NormalTop = src.NormalTop;
            dest.NormalRight = src.NormalRight;
            dest.NormalBottom = src.NormalBottom;
            dest.Maximized = src.Maximized;
            dest.Shortcuts = src.CloneShortcuts();
            dest.EnableAnimations = src.EnableAnimations;
            dest.EnableImageTransition = src.EnableImageTransition;
            dest.checkerboardTheme = src.checkerboardTheme;
            dest.transparencyMode = src.transparencyMode;
            dest.PluginStates = src.ClonePluginStates();

            dest.InitialOpenMode = src.InitialOpenMode;
            dest.LastUsedOpenMode = src.LastUsedOpenMode;
            dest.UpscaleSmallImages = src.UpscaleSmallImages;
            dest.KeepViewOnNavigate = src.KeepViewOnNavigate;
            dest.LoopNavigation = src.LoopNavigation;
            dest.SortBy = src.SortBy;
            dest.SortDescending = src.SortDescending;
            dest.IncludeHiddenFiles = src.IncludeHiddenFiles;
            dest.RememberLastImage = src.RememberLastImage;

            dest.WheelAction = src.WheelAction;
            dest.CtrlWheelAction = src.CtrlWheelAction;
            dest.DoubleClickAction = src.DoubleClickAction;
            dest.MiddleClickAction = src.MiddleClickAction;
            dest.XButton1Action = src.XButton1Action;
            dest.XButton2Action = src.XButton2Action;
            dest.ZoomStepPercent = src.ZoomStepPercent;
            dest.ZoomAnchor = src.ZoomAnchor;
            dest.InvertWheelDirection = src.InvertWheelDirection;
            dest.EnableDragInertia = src.EnableDragInertia;

            dest.CanvasBackgroundPreset = src.CanvasBackgroundPreset;
            dest.CanvasBackgroundCustomColor = src.CanvasBackgroundCustomColor;
            dest.TransparencyCustomColor = src.TransparencyCustomColor;
            dest.CheckerboardCellSizeDip = src.CheckerboardCellSizeDip;
            dest.ZoomInterpolation = src.ZoomInterpolation;
            dest.MaxZoomPercent = src.MaxZoomPercent;
            dest.ShowToolbar = src.ShowToolbar;
            dest.ShowStatusBar = src.ShowStatusBar;
            dest.NoticeDurationMs = src.NoticeDurationMs;

            dest.WindowStartupMode = src.WindowStartupMode;
            dest.SingleInstance = src.SingleInstance;
            dest.AlwaysOnTop = src.AlwaysOnTop;
            dest.RememberDetailsPanelState = src.RememberDetailsPanelState;
            dest.LastDetailsPanelOpen = src.LastDetailsPanelOpen;
            dest.EscapeBehavior = src.EscapeBehavior;
            dest.TitleBarFormat = src.TitleBarFormat;

            dest.AfterDeleteTarget = src.AfterDeleteTarget;
            dest.AfterDeleteLastImage = src.AfterDeleteLastImage;
            dest.ConfirmRecycleDelete = src.ConfirmRecycleDelete;
            dest.ExpandDeleteFailureDetails = src.ExpandDeleteFailureDetails;
            dest.EnableRecentHistory = src.EnableRecentHistory;
            dest.RecentHistoryLimit = src.RecentHistoryLimit;
        }

        private static void MergeChanges(AppSettings target, AppSettings local, AppSettings baseSnap)
        {
            if (baseSnap == null)
            {
                CopyFrom(target, local);
                return;
            }

            bool windowChanged =
                local.HasWindowPlacement != baseSnap.HasWindowPlacement ||
                local.NormalLeft != baseSnap.NormalLeft ||
                local.NormalTop != baseSnap.NormalTop ||
                local.NormalRight != baseSnap.NormalRight ||
                local.NormalBottom != baseSnap.NormalBottom ||
                local.Maximized != baseSnap.Maximized;
            if (windowChanged)
            {
                target.HasWindowPlacement = local.HasWindowPlacement;
                target.NormalLeft = local.NormalLeft;
                target.NormalTop = local.NormalTop;
                target.NormalRight = local.NormalRight;
                target.NormalBottom = local.NormalBottom;
                target.Maximized = local.Maximized;
            }

            if (local.EnableAnimations != baseSnap.EnableAnimations) target.EnableAnimations = local.EnableAnimations;
            if (local.EnableImageTransition != baseSnap.EnableImageTransition) target.EnableImageTransition = local.EnableImageTransition;
            if (local.TransparencyMode != baseSnap.TransparencyMode) target.TransparencyMode = local.TransparencyMode;
            else if (local.CheckerboardTheme != baseSnap.CheckerboardTheme) target.CheckerboardTheme = local.CheckerboardTheme;

            // S01
            if (local.InitialOpenMode != baseSnap.InitialOpenMode) target.InitialOpenMode = local.InitialOpenMode;
            if (local.LastUsedOpenMode != baseSnap.LastUsedOpenMode) target.LastUsedOpenMode = local.LastUsedOpenMode;
            if (local.UpscaleSmallImages != baseSnap.UpscaleSmallImages) target.UpscaleSmallImages = local.UpscaleSmallImages;
            if (local.KeepViewOnNavigate != baseSnap.KeepViewOnNavigate) target.KeepViewOnNavigate = local.KeepViewOnNavigate;
            if (local.LoopNavigation != baseSnap.LoopNavigation) target.LoopNavigation = local.LoopNavigation;
            if (local.SortBy != baseSnap.SortBy) target.SortBy = local.SortBy;
            if (local.SortDescending != baseSnap.SortDescending) target.SortDescending = local.SortDescending;
            if (local.IncludeHiddenFiles != baseSnap.IncludeHiddenFiles) target.IncludeHiddenFiles = local.IncludeHiddenFiles;
            if (local.RememberLastImage != baseSnap.RememberLastImage) target.RememberLastImage = local.RememberLastImage;

            // S02
            if (local.WheelAction != baseSnap.WheelAction) target.WheelAction = local.WheelAction;
            if (local.CtrlWheelAction != baseSnap.CtrlWheelAction) target.CtrlWheelAction = local.CtrlWheelAction;
            if (local.DoubleClickAction != baseSnap.DoubleClickAction) target.DoubleClickAction = local.DoubleClickAction;
            if (local.MiddleClickAction != baseSnap.MiddleClickAction) target.MiddleClickAction = local.MiddleClickAction;
            if (local.XButton1Action != baseSnap.XButton1Action) target.XButton1Action = local.XButton1Action;
            if (local.XButton2Action != baseSnap.XButton2Action) target.XButton2Action = local.XButton2Action;
            if (local.ZoomStepPercent != baseSnap.ZoomStepPercent) target.ZoomStepPercent = local.ZoomStepPercent;
            if (local.ZoomAnchor != baseSnap.ZoomAnchor) target.ZoomAnchor = local.ZoomAnchor;
            if (local.InvertWheelDirection != baseSnap.InvertWheelDirection) target.InvertWheelDirection = local.InvertWheelDirection;
            if (local.EnableDragInertia != baseSnap.EnableDragInertia) target.EnableDragInertia = local.EnableDragInertia;

            // S03
            if (local.CanvasBackgroundPreset != baseSnap.CanvasBackgroundPreset) target.CanvasBackgroundPreset = local.CanvasBackgroundPreset;
            if (!string.Equals(local.CanvasBackgroundCustomColor, baseSnap.CanvasBackgroundCustomColor, StringComparison.OrdinalIgnoreCase))
                target.CanvasBackgroundCustomColor = local.CanvasBackgroundCustomColor;
            if (!string.Equals(local.TransparencyCustomColor, baseSnap.TransparencyCustomColor, StringComparison.OrdinalIgnoreCase))
                target.TransparencyCustomColor = local.TransparencyCustomColor;
            if (local.CheckerboardCellSizeDip != baseSnap.CheckerboardCellSizeDip) target.CheckerboardCellSizeDip = local.CheckerboardCellSizeDip;
            if (local.ZoomInterpolation != baseSnap.ZoomInterpolation) target.ZoomInterpolation = local.ZoomInterpolation;
            if (local.MaxZoomPercent != baseSnap.MaxZoomPercent) target.MaxZoomPercent = local.MaxZoomPercent;
            if (local.ShowToolbar != baseSnap.ShowToolbar) target.ShowToolbar = local.ShowToolbar;
            if (local.ShowStatusBar != baseSnap.ShowStatusBar) target.ShowStatusBar = local.ShowStatusBar;
            if (local.NoticeDurationMs != baseSnap.NoticeDurationMs) target.NoticeDurationMs = local.NoticeDurationMs;

            // S05
            if (local.WindowStartupMode != baseSnap.WindowStartupMode) target.WindowStartupMode = local.WindowStartupMode;
            if (local.SingleInstance != baseSnap.SingleInstance) target.SingleInstance = local.SingleInstance;
            if (local.AlwaysOnTop != baseSnap.AlwaysOnTop) target.AlwaysOnTop = local.AlwaysOnTop;
            if (local.RememberDetailsPanelState != baseSnap.RememberDetailsPanelState) target.RememberDetailsPanelState = local.RememberDetailsPanelState;
            if (local.LastDetailsPanelOpen != baseSnap.LastDetailsPanelOpen) target.LastDetailsPanelOpen = local.LastDetailsPanelOpen;
            if (local.EscapeBehavior != baseSnap.EscapeBehavior) target.EscapeBehavior = local.EscapeBehavior;
            if (local.TitleBarFormat != baseSnap.TitleBarFormat) target.TitleBarFormat = local.TitleBarFormat;

            // S06
            if (local.AfterDeleteTarget != baseSnap.AfterDeleteTarget) target.AfterDeleteTarget = local.AfterDeleteTarget;
            if (local.AfterDeleteLastImage != baseSnap.AfterDeleteLastImage) target.AfterDeleteLastImage = local.AfterDeleteLastImage;
            if (local.ConfirmRecycleDelete != baseSnap.ConfirmRecycleDelete) target.ConfirmRecycleDelete = local.ConfirmRecycleDelete;
            if (local.ExpandDeleteFailureDetails != baseSnap.ExpandDeleteFailureDetails) target.ExpandDeleteFailureDetails = local.ExpandDeleteFailureDetails;
            if (local.EnableRecentHistory != baseSnap.EnableRecentHistory) target.EnableRecentHistory = local.EnableRecentHistory;
            if (local.RecentHistoryLimit != baseSnap.RecentHistoryLimit) target.RecentHistoryLimit = local.RecentHistoryLimit;

            // Shortcuts: apply per-action local edits, resolving cross-process duplicate bindings in favor of local edits.
            var locallyEdited = new bool[ShortcutCatalog.Count];
            for (int i = 0; i < ShortcutCatalog.Count; i++)
            {
                if (local.Shortcuts[i] != baseSnap.Shortcuts[i])
                {
                    target.Shortcuts[i] = local.Shortcuts[i];
                    locallyEdited[i] = true;
                }
            }
            for (int i = 0; i < ShortcutCatalog.Count; i++)
            {
                if (!locallyEdited[i] || target.Shortcuts[i].IsEmpty) continue;
                for (int j = 0; j < ShortcutCatalog.Count; j++)
                {
                    if (j != i && !locallyEdited[j] && target.Shortcuts[j] == target.Shortcuts[i])
                    {
                        target.Shortcuts[j] = ShortcutBinding.None;
                    }
                }
            }

            // PluginStates: apply only keys modified or added/removed by this process.
            var allPluginKeys = new HashSet<string>(local.PluginStates.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (string key in baseSnap.PluginStates.Keys) allPluginKeys.Add(key);
            foreach (string key in allPluginKeys)
            {
                bool inLocal = local.PluginStates.TryGetValue(key, out bool localVal);
                bool inBase = baseSnap.PluginStates.TryGetValue(key, out bool baseVal);
                if (inLocal && (!inBase || localVal != baseVal))
                {
                    target.PluginStates[key.Trim().ToLowerInvariant()] = localVal;
                }
                else if (!inLocal && inBase)
                {
                    target.PluginStates.Remove(key);
                }
            }
        }

        internal static string GetDirectoryForLocation(SettingsLocation location) =>
            location == SettingsLocation.UserProfile
                ? GetUserProfileDirectory()
                : GetAppDirectory();

        internal static string GetActiveDataDirectory()
        {
            if (!string.IsNullOrEmpty(explicitFilePath))
            {
                string dir = Path.GetDirectoryName(explicitFilePath);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return GetDirectoryForLocation(ActiveLocation);
        }

        internal static string GetPathForLocation(SettingsLocation location) =>
            Path.Combine(GetDirectoryForLocation(location), "settings.json");

        internal static T RunWithDirectoryLock<T>(string directory, Func<T> action)
        {
            string mutexName = BuildDirectoryMutexName(directory);
            Mutex mutex = null;
            bool acquired = false;
            try
            {
                mutex = new Mutex(false, mutexName);
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(3));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
                return action();
            }
            catch (Exception) when (mutex == null)
            {
                return action();
            }
            finally
            {
                if (acquired && mutex != null)
                {
                    try { mutex.ReleaseMutex(); } catch (Exception) { }
                }
                mutex?.Dispose();
            }
        }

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

        internal static AppSettings Load() => LoadFromPath(FilePath);

        private static AppSettings LoadFromPath(string filePath)
        {
            var result = new AppSettings();
            try
            {
                string access = ImageFiles.Access(filePath);
                if (!File.Exists(access)) return result;
                var info = new FileInfo(access);
                if (info.Length == 0 || info.Length > MaxSettingsBytes) return result;
                string text = File.ReadAllText(access, Encoding.UTF8);
                if (JsonUtil.Parse(text) is not Dictionary<string, object> root) return result;

                int loadedSchemaVersion = TryInt(root, "SchemaVersion", out int parsedSchema) && parsedSchema > 0
                    ? parsedSchema
                    : 1;

                if (root.TryGetValue("EnableAnimations", out object motion) && motion is bool enabledMotion)
                    result.EnableAnimations = enabledMotion;
                if (root.TryGetValue("EnableImageTransition", out object transition) && transition is bool enabledTransition)
                    result.EnableImageTransition = enabledTransition;
                if (root.TryGetValue("CheckerboardTheme", out object theme) &&
                    string.Equals(theme as string, nameof(CheckerboardTheme.Light), StringComparison.OrdinalIgnoreCase))
                    result.CheckerboardTheme = CheckerboardTheme.Light;

                LoadBrowseSettings(root, result);
                LoadMouseSettings(root, result, isLegacySchema: loadedSchemaVersion <= 2);
                LoadCanvasSettings(root, result);
                LoadWindowBehaviorSettings(root, result);
                LoadFileAndDeleteSettings(root, result);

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

        internal static bool Save() => SaveInternal(mutator: null);

        internal static bool SavePartial(Action<AppSettings> mutator) => SaveInternal(mutator);

        private static bool SaveInternal(Action<AppSettings> mutator)
        {
            AppSettings data = Current;
            mutator?.Invoke(data);
            string targetPath = FilePath;
            bool createDirectory = string.IsNullOrEmpty(explicitFilePath) && ActiveLocation == SettingsLocation.UserProfile;
            return RunWithDirectoryLock(Path.GetDirectoryName(targetPath), () =>
            {
                AppSettings toWrite = data;
                if (FileExistsSafe(targetPath))
                {
                    AppSettings latest = LoadFromPath(targetPath);
                    MergeChanges(latest, data, baseline);
                    mutator?.Invoke(latest);
                    toWrite = latest;
                }
                if (!WriteAtomic(targetPath, toWrite, createDirectory))
                {
                    return false;
                }
                if (!ReferenceEquals(toWrite, data))
                {
                    CopyFrom(data, toWrite);
                }
                baseline = data.Clone();
                return true;
            });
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
                bool ok = SaveInternal(mutator: null);
                if (!ok)
                {
                    warningOrError = targetLocation == SettingsLocation.AppDirectory
                        ? "无法写入软件同级目录，设置仅本次运行生效。"
                        : "无法写入用户家目录，设置仅本次运行生效。";
                }
                return ok;
            }

            string oldDir = Path.GetDirectoryName(oldPath);
            string targetDir = Path.GetDirectoryName(targetPath);
            bool createDirectory = targetLocation == SettingsLocation.UserProfile;
            var migratedCompanions = new List<(string OldFile, string TargetFile, bool ExistedAtTarget, byte[] PreviousTargetBytes)>();
            string localWarning = null;

            bool migrated = RunWithDirectoryLock(targetDir, () =>
            {
                // Merge any concurrent edits made by another process at oldPath before migrating.
                AppSettings toWrite = data;
                if (FileExistsSafe(oldPath))
                {
                    AppSettings latest = LoadFromPath(oldPath);
                    MergeChanges(latest, data, baseline);
                    toWrite = latest;
                }

                // Step 1: Migrate existing companion data files (favorites / history / classify-targets) atomically.
                if (!string.IsNullOrEmpty(oldDir) && !string.IsNullOrEmpty(targetDir) && !PathsEqual(oldDir, targetDir))
                {
                    if (!TryCopyCompanionFiles(oldDir, targetDir, createDirectory, migratedCompanions))
                    {
                        RollbackMigratedCompanions(migratedCompanions);
                        localWarning = "无法迁移附属数据至目标配置目录，已保留原配置位置。";
                        return false;
                    }
                }

                // Step 2: Atomically write full settings.json to target directory.
                if (!WriteAtomic(targetPath, toWrite, createDirectory))
                {
                    RollbackMigratedCompanions(migratedCompanions);
                    localWarning = "无法写入目标配置目录，已保留原配置位置。";
                    return false;
                }

                if (!ReferenceEquals(toWrite, data))
                {
                    CopyFrom(data, toWrite);
                }
                baseline = data.Clone();

                // Step 3: Commit active location in memory and remove old settings.json + migrated companion files.
                explicitFilePath = null;
                activeLocation = targetLocation;

                bool failedOldCleanup = false;
                if (!samePath && FileExistsSafe(oldPath))
                {
                    try
                    {
                        File.Delete(ImageFiles.Access(oldPath));
                    }
                    catch (Exception)
                    {
                        failedOldCleanup = true;
                    }
                }

                foreach (var item in migratedCompanions)
                {
                    if (FileExistsSafe(item.OldFile))
                    {
                        try
                        {
                            File.Delete(ImageFiles.Access(item.OldFile));
                        }
                        catch (Exception)
                        {
                            failedOldCleanup = true;
                        }
                    }
                }

                if (failedOldCleanup)
                {
                    localWarning = oldLocation == SettingsLocation.AppDirectory
                        ? "配置已保存至用户家目录，但软件同级目录的旧 settings.json 或附属数据无法自动删除（可能为只读）。因启动时优先读取同级目录，请手动删除旧文件以免下次启动读取旧配置。"
                        : "配置已保存至软件同级目录，但未能删除用户家目录的旧配置文件，您可按需手动清理。";
                }

                return true;
            });

            warningOrError = localWarning;
            return migrated;
        }

        private static bool TryCopyCompanionFiles(
            string oldDir,
            string targetDir,
            bool createDirectory,
            List<(string OldFile, string TargetFile, bool ExistedAtTarget, byte[] PreviousTargetBytes)> migrated)
        {
            foreach (string fileName in CompanionDataStore.AllCompanionFileNames)
            {
                string oldFile = Path.Combine(oldDir, fileName);
                if (!FileExistsSafe(oldFile))
                {
                    continue;
                }

                string targetFile = Path.Combine(targetDir, fileName);
                bool existed = FileExistsSafe(targetFile);
                byte[] previousBytes = null;
                if (existed)
                {
                    try { previousBytes = File.ReadAllBytes(ImageFiles.Access(targetFile)); }
                    catch (Exception) { previousBytes = null; }
                }

                try
                {
                    byte[] payload = File.ReadAllBytes(ImageFiles.Access(oldFile));
                    SafeFileWriter.WriteAtomic(
                        targetFile,
                        stream => stream.Write(payload, 0, payload.Length),
                        validator: null,
                        protectedSourcePaths: new[] { oldFile },
                        allowOverwriteExisting: true,
                        createDirectory: createDirectory);
                    migrated.Add((oldFile, targetFile, existed, previousBytes));
                }
                catch (Exception)
                {
                    return false;
                }
            }
            return true;
        }

        private static void RollbackMigratedCompanions(
            List<(string OldFile, string TargetFile, bool ExistedAtTarget, byte[] PreviousTargetBytes)> migrated)
        {
            for (int i = migrated.Count - 1; i >= 0; i--)
            {
                var item = migrated[i];
                try
                {
                    if (item.ExistedAtTarget && item.PreviousTargetBytes != null)
                    {
                        SafeFileWriter.WriteAtomic(
                            item.TargetFile,
                            stream => stream.Write(item.PreviousTargetBytes, 0, item.PreviousTargetBytes.Length),
                            allowOverwriteExisting: true);
                    }
                    else if (!item.ExistedAtTarget && FileExistsSafe(item.TargetFile))
                    {
                        File.Delete(ImageFiles.Access(item.TargetFile));
                    }
                }
                catch (Exception)
                {
                }
            }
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
            var sb = new StringBuilder(2048);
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
            sb.Append("  \"Browse\": {\n");
            sb.Append("    \"InitialOpenMode\": \"").Append(data.InitialOpenMode).Append("\",\n");
            sb.Append("    \"LastUsedOpenMode\": \"").Append(data.LastUsedOpenMode).Append("\",\n");
            sb.Append("    \"UpscaleSmallImages\": ").Append(data.UpscaleSmallImages ? "true" : "false").Append(",\n");
            sb.Append("    \"KeepViewOnNavigate\": ").Append(data.KeepViewOnNavigate ? "true" : "false").Append(",\n");
            sb.Append("    \"LoopNavigation\": ").Append(data.LoopNavigation ? "true" : "false").Append(",\n");
            sb.Append("    \"SortBy\": \"").Append(data.SortBy).Append("\",\n");
            sb.Append("    \"SortDescending\": ").Append(data.SortDescending ? "true" : "false").Append(",\n");
            sb.Append("    \"IncludeHiddenFiles\": ").Append(data.IncludeHiddenFiles ? "true" : "false").Append(",\n");
            sb.Append("    \"RememberLastImage\": ").Append(data.RememberLastImage ? "true" : "false").Append('\n');
            sb.Append("  },\n");
            sb.Append("  \"Mouse\": {\n");
            sb.Append("    \"WheelAction\": \"").Append(data.WheelAction).Append("\",\n");
            sb.Append("    \"CtrlWheelAction\": \"").Append(data.CtrlWheelAction).Append("\",\n");
            sb.Append("    \"DoubleClickAction\": \"").Append(data.DoubleClickAction).Append("\",\n");
            sb.Append("    \"MiddleClickAction\": \"").Append(data.MiddleClickAction).Append("\",\n");
            sb.Append("    \"XButton1Action\": \"").Append(data.XButton1Action).Append("\",\n");
            sb.Append("    \"XButton2Action\": \"").Append(data.XButton2Action).Append("\",\n");
            sb.Append("    \"ZoomStepPercent\": ").Append(data.ZoomStepPercent).Append(",\n");
            sb.Append("    \"ZoomAnchor\": \"").Append(data.ZoomAnchor).Append("\",\n");
            sb.Append("    \"InvertWheelDirection\": ").Append(data.InvertWheelDirection ? "true" : "false").Append(",\n");
            sb.Append("    \"EnableDragInertia\": ").Append(data.EnableDragInertia ? "true" : "false").Append('\n');
            sb.Append("  },\n");
            sb.Append("  \"Canvas\": {\n");
            sb.Append("    \"BackgroundPreset\": \"").Append(data.CanvasBackgroundPreset).Append("\",\n");
            sb.Append("    \"BackgroundCustomColor\": \"").Append(JsonUtil.EscapeJson(data.CanvasBackgroundCustomColor)).Append("\",\n");
            sb.Append("    \"TransparencyMode\": \"").Append(data.TransparencyMode).Append("\",\n");
            sb.Append("    \"TransparencyCustomColor\": \"").Append(JsonUtil.EscapeJson(data.TransparencyCustomColor)).Append("\",\n");
            sb.Append("    \"CheckerboardCellSizeDip\": ").Append(data.CheckerboardCellSizeDip).Append(",\n");
            sb.Append("    \"ZoomInterpolation\": \"").Append(data.ZoomInterpolation).Append("\",\n");
            sb.Append("    \"MaxZoomPercent\": ").Append(data.MaxZoomPercent).Append(",\n");
            sb.Append("    \"ShowToolbar\": ").Append(data.ShowToolbar ? "true" : "false").Append(",\n");
            sb.Append("    \"ShowStatusBar\": ").Append(data.ShowStatusBar ? "true" : "false").Append(",\n");
            sb.Append("    \"NoticeDurationMs\": ").Append(data.NoticeDurationMs).Append('\n');
            sb.Append("  },\n");
            sb.Append("  \"WindowBehavior\": {\n");
            sb.Append("    \"StartupMode\": \"").Append(data.WindowStartupMode).Append("\",\n");
            sb.Append("    \"SingleInstance\": ").Append(data.SingleInstance ? "true" : "false").Append(",\n");
            sb.Append("    \"AlwaysOnTop\": ").Append(data.AlwaysOnTop ? "true" : "false").Append(",\n");
            sb.Append("    \"RememberDetailsPanelState\": ").Append(data.RememberDetailsPanelState ? "true" : "false").Append(",\n");
            sb.Append("    \"LastDetailsPanelOpen\": ").Append(data.LastDetailsPanelOpen ? "true" : "false").Append(",\n");
            sb.Append("    \"EscapeBehavior\": \"").Append(data.EscapeBehavior).Append("\",\n");
            sb.Append("    \"TitleBarFormat\": \"").Append(data.TitleBarFormat).Append("\"\n");
            sb.Append("  },\n");
            sb.Append("  \"FileAndDelete\": {\n");
            sb.Append("    \"AfterDeleteTarget\": \"").Append(data.AfterDeleteTarget).Append("\",\n");
            sb.Append("    \"AfterDeleteLastImage\": \"").Append(data.AfterDeleteLastImage).Append("\",\n");
            sb.Append("    \"ConfirmRecycleDelete\": ").Append(data.ConfirmRecycleDelete ? "true" : "false").Append(",\n");
            sb.Append("    \"ExpandDeleteFailureDetails\": ").Append(data.ExpandDeleteFailureDetails ? "true" : "false").Append(",\n");
            sb.Append("    \"EnableRecentHistory\": ").Append(data.EnableRecentHistory ? "true" : "false").Append(",\n");
            sb.Append("    \"RecentHistoryLimit\": ").Append(data.RecentHistoryLimit).Append('\n');
            sb.Append("  },\n");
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

        private static void LoadBrowseSettings(Dictionary<string, object> root, AppSettings result)
        {
            if (!TrySection(root, "Browse", out Dictionary<string, object> section)) return;
            if (TryEnum(section, "InitialOpenMode", out OpenViewMode openMode))
                result.InitialOpenMode = openMode;
            if (TryEnum(section, "LastUsedOpenMode", out OpenViewMode lastUsed) && lastUsed != OpenViewMode.LastUsed)
                result.LastUsedOpenMode = lastUsed;
            if (TryBool(section, "UpscaleSmallImages", out bool upscale))
                result.UpscaleSmallImages = upscale;
            if (TryBool(section, "KeepViewOnNavigate", out bool keepView))
                result.KeepViewOnNavigate = keepView;
            if (TryBool(section, "LoopNavigation", out bool loopNav))
                result.LoopNavigation = loopNav;
            if (TryEnum(section, "SortBy", out ImageSortField sortBy))
                result.SortBy = sortBy;
            if (TryBool(section, "SortDescending", out bool sortDesc))
                result.SortDescending = sortDesc;
            if (TryBool(section, "IncludeHiddenFiles", out bool includeHidden))
                result.IncludeHiddenFiles = includeHidden;
            if (TryBool(section, "RememberLastImage", out bool rememberLast))
                result.RememberLastImage = rememberLast;
        }

        private static void LoadMouseSettings(Dictionary<string, object> root, AppSettings result, bool isLegacySchema)
        {
            // S02 兼容约定：旧配置（schema <= 2）若未声明 CtrlWheelAction，则保留历史缩放手势；
            // 新配置或 schema >= 3 缺省/非法时采用新建议默认（切图）。
            bool hasExplicitCtrlWheel = false;
            if (TrySection(root, "Mouse", out Dictionary<string, object> section))
            {
                if (TryEnum(section, "WheelAction", out MouseWheelAction wheel))
                    result.WheelAction = wheel;
                if (section.ContainsKey("CtrlWheelAction"))
                {
                    hasExplicitCtrlWheel = true;
                    if (TryEnum(section, "CtrlWheelAction", out MouseCtrlWheelAction ctrlWheel))
                        result.CtrlWheelAction = ctrlWheel;
                }
                if (TryEnum(section, "DoubleClickAction", out MouseDoubleClickAction dblClick))
                    result.DoubleClickAction = dblClick;
                if (TryEnum(section, "MiddleClickAction", out MouseMiddleClickAction midClick))
                    result.MiddleClickAction = midClick;
                if (TryEnum(section, "XButton1Action", out MouseSideButtonAction x1))
                    result.XButton1Action = x1;
                if (TryEnum(section, "XButton2Action", out MouseSideButtonAction x2))
                    result.XButton2Action = x2;
                if (TryExactInt(section, "ZoomStepPercent", out int zoomStep) && IsValidZoomStepPercent(zoomStep))
                    result.ZoomStepPercent = zoomStep;
                if (TryEnum(section, "ZoomAnchor", out ZoomAnchorMode anchor))
                    result.ZoomAnchor = anchor;
                if (TryBool(section, "InvertWheelDirection", out bool invert))
                    result.InvertWheelDirection = invert;
                if (TryBool(section, "EnableDragInertia", out bool inertia))
                    result.EnableDragInertia = inertia;
            }

            if (isLegacySchema && !hasExplicitCtrlWheel)
            {
                result.CtrlWheelAction = MouseCtrlWheelAction.Zoom;
            }
        }

        private static void LoadCanvasSettings(Dictionary<string, object> root, AppSettings result)
        {
            if (!TrySection(root, "Canvas", out Dictionary<string, object> section)) return;
            if (TryEnum(section, "BackgroundPreset", out CanvasBackgroundPreset bgPreset))
                result.CanvasBackgroundPreset = bgPreset;
            if (TryHexColor(section, "BackgroundCustomColor", out string bgCustom))
                result.CanvasBackgroundCustomColor = bgCustom;
            if (TryEnum(section, "TransparencyMode", out TransparencyBackgroundMode transMode))
                result.TransparencyMode = transMode;
            if (TryHexColor(section, "TransparencyCustomColor", out string transCustom))
                result.TransparencyCustomColor = transCustom;
            if (TryExactInt(section, "CheckerboardCellSizeDip", out int cellSize) && cellSize is >= 4 and <= 32)
                result.CheckerboardCellSizeDip = cellSize;
            if (TryEnum(section, "ZoomInterpolation", out ZoomInterpolationMode interp))
                result.ZoomInterpolation = interp;
            if (TryExactInt(section, "MaxZoomPercent", out int maxZoom) && IsValidMaxZoomPercent(maxZoom))
                result.MaxZoomPercent = maxZoom;
            if (TryBool(section, "ShowToolbar", out bool showToolbar))
                result.ShowToolbar = showToolbar;
            if (TryBool(section, "ShowStatusBar", out bool showStatusBar))
                result.ShowStatusBar = showStatusBar;
            if (TryExactInt(section, "NoticeDurationMs", out int noticeMs) && IsValidNoticeDurationMs(noticeMs))
                result.NoticeDurationMs = noticeMs;
        }

        private static void LoadWindowBehaviorSettings(Dictionary<string, object> root, AppSettings result)
        {
            if (!TrySection(root, "WindowBehavior", out Dictionary<string, object> section)) return;
            if (TryEnum(section, "StartupMode", out WindowStartupMode startupMode))
                result.WindowStartupMode = startupMode;
            if (TryBool(section, "SingleInstance", out bool singleInstance))
                result.SingleInstance = singleInstance;
            if (TryBool(section, "AlwaysOnTop", out bool alwaysOnTop))
                result.AlwaysOnTop = alwaysOnTop;
            if (TryBool(section, "RememberDetailsPanelState", out bool rememberDetails))
                result.RememberDetailsPanelState = rememberDetails;
            if (TryBool(section, "LastDetailsPanelOpen", out bool lastDetails))
                result.LastDetailsPanelOpen = lastDetails;
            if (TryEnum(section, "EscapeBehavior", out WindowEscapeBehavior esc))
                result.EscapeBehavior = esc;
            if (TryEnum(section, "TitleBarFormat", out WindowTitleBarFormat titleFmt))
                result.TitleBarFormat = titleFmt;
        }

        private static void LoadFileAndDeleteSettings(Dictionary<string, object> root, AppSettings result)
        {
            if (!TrySection(root, "FileAndDelete", out Dictionary<string, object> section)) return;
            if (TryEnum(section, "AfterDeleteTarget", out AfterDeleteNavigation afterDelete))
                result.AfterDeleteTarget = afterDelete;
            if (TryEnum(section, "AfterDeleteLastImage", out LastImageDeleteBehavior lastImg))
                result.AfterDeleteLastImage = lastImg;
            if (TryBool(section, "ConfirmRecycleDelete", out bool confirmRecycle))
                result.ConfirmRecycleDelete = confirmRecycle;
            if (TryBool(section, "ExpandDeleteFailureDetails", out bool expandDetails))
                result.ExpandDeleteFailureDetails = expandDetails;
            if (TryBool(section, "EnableRecentHistory", out bool enableRecent))
                result.EnableRecentHistory = enableRecent;
            if (TryExactInt(section, "RecentHistoryLimit", out int limit) && limit is >= 5 and <= 100)
                result.RecentHistoryLimit = limit;
        }

        internal static bool IsValidZoomStepPercent(int value) =>
            value is >= 5 and <= 50 && value % 5 == 0;

        internal static bool IsValidMaxZoomPercent(int value) =>
            Array.IndexOf(AllowedMaxZoomPercents, value) >= 0;

        internal static bool IsValidNoticeDurationMs(int value) =>
            value is >= 500 and <= 5000 && value % 500 == 0;

        internal static string NormalizeHexColor(string raw, string fallback)
        {
            if (TryParseHexColor(raw, out string normalized))
            {
                return normalized;
            }
            return fallback;
        }

        internal static bool TryParseHexColor(string raw, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (s.Length != 7 || s[0] != '#') return false;
            for (int i = 1; i < 7; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            normalized = s.ToUpperInvariant();
            return true;
        }

        private static bool TrySection(Dictionary<string, object> root, string key, out Dictionary<string, object> section)
        {
            section = null;
            if (root.TryGetValue(key, out object obj) && obj is Dictionary<string, object> dict)
            {
                section = dict;
                return true;
            }
            return false;
        }

        private static bool TryEnum<TEnum>(Dictionary<string, object> map, string key, out TEnum value)
            where TEnum : struct
        {
            value = default;
            if (!map.TryGetValue(key, out object obj) || obj is not string raw || string.IsNullOrWhiteSpace(raw))
                return false;
            string trimmed = raw.Trim();
            // Reject numeric strings such as "999" so out-of-range enum integers safely fall back to defaults.
            if (char.IsDigit(trimmed[0]) || trimmed[0] == '-' || trimmed[0] == '+')
                return false;
            return Enum.TryParse(trimmed, ignoreCase: true, out value) && Enum.IsDefined(typeof(TEnum), value);
        }

        private static bool TryExactInt(Dictionary<string, object> map, string key, out int value)
        {
            value = 0;
            if (!map.TryGetValue(key, out object obj) || obj is not double d || double.IsNaN(d) || double.IsInfinity(d))
                return false;
            double rounded = Math.Round(d);
            if (Math.Abs(d - rounded) > 1e-9 || rounded < int.MinValue || rounded > int.MaxValue)
                return false;
            value = (int)rounded;
            return true;
        }

        private static bool TryHexColor(Dictionary<string, object> map, string key, out string normalized)
        {
            normalized = null;
            if (!map.TryGetValue(key, out object obj) || obj is not string raw)
                return false;
            return TryParseHexColor(raw, out normalized);
        }

        private static string BuildDirectoryMutexName(string directory)
        {
            string norm = string.IsNullOrWhiteSpace(directory) ? "" : directory.Trim();
            try
            {
                if (!string.IsNullOrEmpty(norm))
                {
                    norm = Path.GetFullPath(norm).TrimEnd('\\', '/').ToUpperInvariant();
                }
            }
            catch (Exception)
            {
                norm = norm.ToUpperInvariant();
            }
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(norm));
            var sb = new StringBuilder("Local\\TinyViewer.Settings.", 48);
            for (int i = 0; i < 8; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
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
        private const uint MonitorDefaultToNearest = 2;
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

            switch (saved.WindowStartupMode)
            {
                case WindowStartupMode.AlwaysCenter:
                case WindowStartupMode.FitToImage:
                    targetNormal = CenterOnPrimary(primaryWork, defaultW, defaultH);
                    maximize = false;
                    break;

                case WindowStartupMode.AlwaysMaximize:
                    targetNormal = TryResolveSavedNormalRect(saved, primaryWork, minW, minH, out RectInt validNormal)
                        ? validNormal
                        : CenterOnPrimary(primaryWork, defaultW, defaultH);
                    maximize = true;
                    break;

                default: // RememberLast
                    if (TryResolveSavedNormalRect(saved, primaryWork, minW, minH, out RectInt restoredNormal))
                    {
                        targetNormal = restoredNormal;
                        maximize = saved.Maximized;
                    }
                    else
                    {
                        targetNormal = CenterOnPrimary(primaryWork, defaultW, defaultH);
                    }
                    break;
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

        private static bool TryResolveSavedNormalRect(
            AppSettings saved,
            RectInt primaryWork,
            int minW,
            int minH,
            out RectInt resolved)
        {
            resolved = default;
            if (!saved.HasWindowPlacement) return false;
            int w = saved.NormalRight - saved.NormalLeft;
            int h = saved.NormalBottom - saved.NormalTop;
            bool validSize = w >= minW && w <= 32768 && h >= minH && h <= 32768 &&
                             Math.Abs(saved.NormalLeft) < 100000 && Math.Abs(saved.NormalTop) < 100000;
            if (!validSize) return false;
            var candidate = new RectInt
            {
                Left = saved.NormalLeft,
                Top = saved.NormalTop,
                Right = saved.NormalRight,
                Bottom = saved.NormalBottom
            };
            resolved = IsTitleBarVisible(candidate, primaryWork)
                ? candidate
                : CenterOnPrimary(primaryWork, w, h);
            return true;
        }

        internal static bool FitWindowToImage(Window window, IntPtr handle, double desiredWidthDip, double desiredHeightDip)
        {
            if (handle == IntPtr.Zero || window == null || desiredWidthDip <= 0 || desiredHeightDip <= 0)
            {
                return false;
            }

            RectInt primaryWork = GetPrimaryWorkArea();
            RectInt monitorWork = GetWindowMonitorWorkArea(handle, primaryWork);
            DpiScale dpi = VisualTreeHelper.GetDpi(window);

            int workW = Math.Max(1, monitorWork.Right - monitorWork.Left);
            int workH = Math.Max(1, monitorWork.Bottom - monitorWork.Top);
            int minW = Math.Min(workW, Math.Max(320, (int)Math.Round(window.MinWidth * dpi.DpiScaleX)));
            int minH = Math.Min(workH, Math.Max(240, (int)Math.Round(window.MinHeight * dpi.DpiScaleY)));
            int targetW = Math.Max(minW, Math.Min(workW, (int)Math.Round(desiredWidthDip * dpi.DpiScaleX)));
            int targetH = Math.Max(minH, Math.Min(workH, (int)Math.Round(desiredHeightDip * dpi.DpiScaleY)));

            int screenLeft = monitorWork.Left + (workW - targetW) / 2;
            int screenTop = monitorWork.Top + (workH - targetH) / 2;
            var normal = new RectInt
            {
                Left = screenLeft - primaryWork.Left,
                Top = screenTop - primaryWork.Top,
                Right = screenLeft - primaryWork.Left + targetW,
                Bottom = screenTop - primaryWork.Top + targetH
            };
            if (!IsTitleBarVisible(normal, primaryWork))
            {
                normal = CenterOnPrimary(primaryWork, targetW, targetH);
            }

            var placement = new WindowPlacement
            {
                Length = Marshal.SizeOf<WindowPlacement>(),
                Flags = 0,
                ShowCmd = SwShowNormal,
                MinPosition = new PointInt { X = -1, Y = -1 },
                MaxPosition = new PointInt { X = -1, Y = -1 },
                NormalPosition = normal
            };
            return SetWindowPlacement(handle, ref placement);
        }

        internal static bool CapturePlacement(IntPtr handle, out WindowPlacement placement)
        {
            placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
            if (handle == IntPtr.Zero) return false;
            return GetWindowPlacement(handle, ref placement);
        }

        internal static bool RestorePlacement(IntPtr handle, WindowPlacement placement)
        {
            if (handle == IntPtr.Zero || placement.Length == 0) return false;
            RectInt primaryWork = GetPrimaryWorkArea();
            if (!IsTitleBarVisible(placement.NormalPosition, primaryWork))
            {
                int w = Math.Max(420, placement.NormalPosition.Right - placement.NormalPosition.Left);
                int h = Math.Max(300, placement.NormalPosition.Bottom - placement.NormalPosition.Top);
                placement.NormalPosition = CenterOnPrimary(primaryWork, w, h);
            }
            return SetWindowPlacement(handle, ref placement);
        }

        internal static void Save(Window window, IntPtr handle) => Save(window, handle, overridePlacement: null);

        internal static void Save(Window window, IntPtr handle, WindowPlacement? overridePlacement)
        {
            WindowPlacement placement;
            if (overridePlacement.HasValue)
            {
                placement = overridePlacement.Value;
            }
            else
            {
                if (handle == IntPtr.Zero) return;
                placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
                if (!GetWindowPlacement(handle, ref placement)) return;
            }

            RectInt normal = placement.NormalPosition;
            if (normal.Right <= normal.Left || normal.Bottom <= normal.Top) return;

            bool maximized = placement.ShowCmd == SwShowMaximized ||
                             (placement.ShowCmd == SwShowMinimized && (placement.Flags & WpfRestoreToMaximized) != 0);
            AppSettings.SavePartial(settings =>
            {
                settings.HasWindowPlacement = true;
                settings.NormalLeft = normal.Left;
                settings.NormalTop = normal.Top;
                settings.NormalRight = normal.Right;
                settings.NormalBottom = normal.Bottom;
                settings.Maximized = maximized;
            });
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

        private static RectInt GetWindowMonitorWorkArea(IntPtr handle, RectInt fallback)
        {
            IntPtr monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                return info.WorkArea;
            }
            return fallback;
        }

        internal static Rect GetMonitorWorkAreaDip(Window referenceWindow)
        {
            RectInt primary = GetPrimaryWorkArea();
            RectInt area = primary;
            double dpiX = 1.0, dpiY = 1.0;
            if (referenceWindow != null)
            {
                try
                {
                    IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(referenceWindow).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        area = GetWindowMonitorWorkArea(hwnd, primary);
                    }
                    DpiScale dpi = VisualTreeHelper.GetDpi(referenceWindow);
                    if (dpi.DpiScaleX > 0) dpiX = dpi.DpiScaleX;
                    if (dpi.DpiScaleY > 0) dpiY = dpi.DpiScaleY;
                }
                catch (Exception)
                {
                }
            }
            return new Rect(
                area.Left / dpiX,
                area.Top / dpiY,
                Math.Max(1.0, (area.Right - area.Left) / dpiX),
                Math.Max(1.0, (area.Bottom - area.Top) / dpiY));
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
        internal struct WindowPlacement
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

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
    }
}
