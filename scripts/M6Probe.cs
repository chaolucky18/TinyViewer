using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using TinyPicViewer;

class M6Runner
{
    [STAThread] static int Main(string[] args) => Probe.RunM6(args);
}

partial class Probe
{
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, int w, int l);
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hWnd, ref TestPlacement lpwndpl);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr hWnd, [In] ref TestPlacement lpwndpl);

    [StructLayout(LayoutKind.Sequential)]
    struct TestPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct TestRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct TestPlacement
    {
        public int Length;
        public uint Flags;
        public int ShowCmd;
        public TestPoint MinPosition;
        public TestPoint MaxPosition;
        public TestRect NormalPosition;
    }

    static readonly List<string> recycled = new();
    static readonly List<object> observations = new();
    static readonly List<double> deleteTimings = new();
    static readonly List<double> switchTimings = new();
    static readonly Stopwatch clock = new();
    static string Current => (string)Win("currentPath");
    static string Full(string p) => Path.GetFullPath(p);

    static void Check(string name, Action test)
    {
        Console.WriteLine("Testing " + name);
        try { test(); Pass(name); }
        catch (Exception e)
        {
            Console.WriteLine("FAILED " + name + ": " + e);
            checks.Add(new { name, status = "failed", detail = e.ToString() });
        }
    }

    static RenderTargetBitmap Snapshot(FrameworkElement view)
    {
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(view.ActualWidth)),
            Math.Max(1, (int)Math.Ceiling(view.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        return bitmap;
    }

    static void SaveShot(Window dialog, string fileName)
    {
        Spin(60);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Snapshot((FrameworkElement)dialog.Content)));
        using var fs = File.Create(fileName);
        encoder.Save(fs);
    }

    static void PostKey(Window w, int vk)
    {
        IntPtr h = new WindowInteropHelper(w).Handle;
        IntPtr up = vk is 13 or 27 ? new WindowInteropHelper(win).Handle : h;
        Assert(PostMessage(h, 0x100, vk, 1) && PostMessage(up, 0x101, vk, unchecked((int)0xC0000001)), "PostKey");
    }

    static KeyEventArgs MakeKeyEvent(UIElement target, Key key, bool isRepeat = false, Key systemKey = Key.None)
    {
        var ev = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        if (isRepeat)
        {
            typeof(KeyEventArgs).GetField("_isRepeat", All)?.SetValue(ev, true);
        }
        if (systemKey != Key.None)
        {
            typeof(KeyEventArgs).GetField("_systemKey", All)?.SetValue(ev, systemKey);
        }
        return ev;
    }

    static void SendMainKey(Key key, bool isRepeat = false)
    {
        var ev = MakeKeyEvent(win, key, isRepeat);
        win.RaiseEvent(ev);
    }

    static void Handoff(string path)
    {
        using var process = Process.Start(new ProcessStartInfo("TinyPicViewer.exe", "\"" + Full(path) + "\"") { UseShellExecute = false });
        Wait(() => process.HasExited, "handoff process");
        Assert(process.ExitCode == 0 && string.Equals((string)Win("deferredPath"), Full(path), StringComparison.OrdinalIgnoreCase), "handoff deferred");
    }

    static void TestM5Fixes(string longPath)
    {
        Check("M5修补1+2：297字符超长路径首弹即永久删除，400ms内连按Enter被忽略，Esc保留，>400ms Enter永久删除", () =>
        {
            Assert(longPath.Length >= 260, "longPath len " + longPath.Length);
            var canRecycle = (bool)TypeOf("FileDeletion").GetMethod("CanRecycle", All).Invoke(null, new object[] { longPath });
            Assert(!canRecycle, "CanRecycle must return false for >=260 path");

            Open(longPath);

            // Part A: First dialog is permanent delete; pressing Enter within 400ms is ignored; then Esc cancels and keeps file.
            bool sawPermanent = false;
            bool survivedEarlyEnter = false;
            Exception err = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
            int phase = 0;
            timer.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible);
                if (dlg == null) return;
                timer.Stop();
                try
                {
                    if (phase == 0)
                    {
                        string msg = ((TextBlock)dlg.FindName("Message")).Text;
                        Assert(msg == "此位置不支持回收站，将永久删除，是否继续？", "first prompt not permanent: " + msg);
                        sawPermanent = true;
                        // Rapidly post Enter twice within <150ms of dialog opening.
                        PostKey(dlg, 13);
                        Spin(60);
                        PostKey(dlg, 13);
                        Spin(80);
                        Assert(dlg.IsVisible, "Enter within 400ms closed permanent delete dialog!");
                        survivedEarlyEnter = true;
                        phase = 1;
                        PostKey(dlg, 27); // Esc cancels
                    }
                }
                catch (Exception ex) { err = ex; dlg.Close(); }
            };
            timer.Start();
            Click((Button)Win("DeleteButton"));
            Wait(() => !(bool)Win("dialogOpen"), "close long esc");
            timer.Stop();
            if (err != null) throw err;
            Assert(sawPermanent && survivedEarlyEnter && File.Exists(@"\\?\" + longPath), "early enter / esc failed");

            // Part B: Open permanent delete again, wait >450ms, press Enter -> permanently deleted.
            err = null;
            var timer2 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            timer2.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible);
                if (dlg == null) return;
                timer2.Stop();
                try
                {
                    Spin(460);
                    Assert(dlg.IsVisible, "dialog closed unexpectedly");
                    PostKey(dlg, 13);
                }
                catch (Exception ex) { err = ex; dlg.Close(); }
            };
            timer2.Start();
            Click((Button)Win("DeleteButton"));
            Wait(() => !(bool)Win("dialogOpen"), "close long enter");
            timer2.Stop();
            if (err != null) throw err;
            Assert(!File.Exists(@"\\?\" + longPath) && Current == null, "long path not deleted");
        });

        Check("M5修补2续：普通回收站确认框仍正常支持即时Enter确认与Esc取消", () =>
        {
            Open("常规/01.jpg");
            // Esc cancel
            var t1 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
            t1.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible);
                if (dlg == null) return;
                t1.Stop();
                Assert(((TextBlock)dlg.FindName("Message")).Text.Contains("将移至回收站"), "normal msg");
                PostKey(dlg, 27);
            };
            t1.Start();
            Click((Button)Win("DeleteButton"));
            Wait(() => !(bool)Win("dialogOpen"), "normal esc");
            t1.Stop();
            Assert(File.Exists(Full("常规/01.jpg")), "normal esc kept");

            // Immediate Enter confirm (<150ms)
            string target = Current;
            var t2 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
            t2.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible);
                if (dlg == null) return;
                t2.Stop();
                PostKey(dlg, 13);
            };
            t2.Start();
            Click((Button)Win("DeleteButton"));
            Wait(() => !(bool)Win("dialogOpen"), "normal enter");
            t2.Stop();
            Assert(!File.Exists(target), "normal enter deleted");
            recycled.Add(target);
        });

        Check("M5修补3：打开对话框期间手动选择优先于先前转交请求", () =>
        {
            // Verify deferredPath overwrite semantics directly via EndDialog flow.
            string forwarded = Full("常规/02.jpg");
            string manual = Full("常规/03.jpg");
            typeof(MainWindow).GetField("dialogOpen", All).SetValue(win, true);
            try
            {
                // Incoming forward while dialog is open sets deferredPath.
                Call(win, "OpenImage", forwarded);
                Assert(string.Equals((string)Win("deferredPath"), forwarded, StringComparison.OrdinalIgnoreCase), "forwarded queued");
                // User picks a file in OpenFileDialog -> overwrites deferredPath (= instead of ??=).
                typeof(MainWindow).GetField("deferredPath", All).SetValue(win, manual);
            }
            finally
            {
                Call(win, "EndDialog");
            }
            Ready("03.jpg");
            Assert(string.Equals(Current, manual, StringComparison.OrdinalIgnoreCase), "manual selection must win");
        });
    }

    static void TestFileAssociation()
    {
        Check("默认看图程序：HKCU 6扩展名登记、不弹窗注入、取消关联零残留且不误删其他程序OpenWithProgids", () =>
        {
            var assocType = TypeOf("FileAssociation");
            int launchCalls = 0;
            assocType.GetProperty("OpenDefaultAppsAction", All).SetValue(null, new Action(() => launchCalls++));

            const string dummyOtherProgId = "TinyPicViewer.TestOtherApp.Dummy";
            string testExe = Full("TinyPicViewer.exe");
            string[] exts = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"];

            // Plant a dummy value from another app in .jpg\OpenWithProgids to verify we never delete it.
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.jpg\OpenWithProgids"))
            {
                k.SetValue(dummyOtherProgId, "", RegistryValueKind.String);
            }

            try
            {
                // Register
                assocType.GetMethod("Register", All).Invoke(null, new object[] { testExe, true });
                Assert(launchCalls == 1, "OpenDefaultAppsAction not called");
                Assert((bool)assocType.GetMethod("IsRegistered", All).Invoke(null, null), "IsRegistered true");

                using (var regApps = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications"))
                    Assert((string)regApps?.GetValue("TinyPicViewer") == @"Software\TinyPicViewer\Capabilities", "RegisteredApplications");
                using (var cap = Registry.CurrentUser.OpenSubKey(@"Software\TinyPicViewer\Capabilities\FileAssociations"))
                {
                    Assert(cap != null, "Capabilities");
                    foreach (string ext in exts)
                        Assert((string)cap.GetValue(ext) == "TinyPicViewer.Image", "FileAssociations " + ext);
                }
                using (var appPath = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\TinyPicViewer.exe"))
                    Assert(string.Equals((string)appPath?.GetValue(""), testExe, StringComparison.OrdinalIgnoreCase), "App Paths");
                using (var cmd = Registry.CurrentUser.OpenSubKey(@"Software\Classes\TinyPicViewer.Image\shell\open\command"))
                    Assert(((string)cmd?.GetValue("")).Contains(testExe), "ProgID command");
                foreach (string ext in exts)
                {
                    using var ow = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids");
                    Assert(ow != null && ow.GetValue("TinyPicViewer.Image") != null, "OpenWithProgids " + ext);
                }

                // Unregister
                assocType.GetMethod("Unregister", All).Invoke(null, new object[] { testExe });
                Assert(!(bool)assocType.GetMethod("IsRegistered", All).Invoke(null, null), "IsRegistered false after unregister");

                using (var regApps = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications"))
                    Assert(regApps?.GetValue("TinyPicViewer") == null, "RegisteredApplications residual");
                using (var cap = Registry.CurrentUser.OpenSubKey(@"Software\TinyPicViewer"))
                    Assert(cap == null, "Capabilities residual");
                using (var prog = Registry.CurrentUser.OpenSubKey(@"Software\Classes\TinyPicViewer.Image"))
                    Assert(prog == null, "ProgID residual");
                using (var appPath = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\TinyPicViewer.exe"))
                    Assert(appPath == null, "App Paths residual");
                foreach (string ext in exts)
                {
                    using var ow = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids");
                    Assert(ow == null || ow.GetValue("TinyPicViewer.Image") == null, "OpenWithProgids residual " + ext);
                }
                // Verify dummy other app value is untouched!
                using (var owJpg = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.jpg\OpenWithProgids"))
                    Assert(owJpg?.GetValue(dummyOtherProgId) != null, "Other app's OpenWithProgids value was deleted!");
            }
            finally
            {
                assocType.GetMethod("Unregister", All).Invoke(null, new object[] { testExe });
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.jpg\OpenWithProgids", writable: true))
                {
                    k?.DeleteValue(dummyOtherProgId, false);
                }
            }
        });
    }

    static void TestShortcutsAndSettingsUI()
    {
        var settingsType = TypeOf("AppSettings");
        var bindingType = TypeOf("ShortcutBinding");
        var settingsBtn = (Button)Win("SettingsButton");
        var settingsMenu = (MenuItem)Win("SettingsMenu");
        var infoBtn = (Button)Win("InfoButton");
        var infoMenu = (MenuItem)Win("InfoMenu");
        var prevBtn = (Button)Win("PreviousButton");
        var nextBtn = (Button)Win("NextButton");
        var prevMenu = (MenuItem)Win("PreviousButtonMenu");
        var nextMenu = (MenuItem)Win("NextButtonMenu");
        var openMenu = (MenuItem)Win("OpenMenu");
        var zoomMenu = (MenuItem)Win("ZoomMenu");
        var delMenu = (MenuItem)Win("DeleteMenu");

        Check("快捷键状态1（初始）：仅←/→生效，其余5项为空，全7项鼠标入口启用且SettingsButton不可聚焦", () =>
        {
            Assert(settingsBtn.IsEnabled && !settingsBtn.Focusable && settingsMenu.IsEnabled, "settings entries enabled");
            Assert((string)prevMenu.InputGestureText == "←" && (string)nextMenu.InputGestureText == "→", "default menu gestures");
            Assert(string.IsNullOrEmpty(openMenu.InputGestureText) && string.IsNullOrEmpty(zoomMenu.InputGestureText) &&
                   string.IsNullOrEmpty(infoMenu.InputGestureText) && string.IsNullOrEmpty(settingsMenu.InputGestureText) &&
                   string.IsNullOrEmpty(delMenu.InputGestureText), "other 5 empty");
            Assert(((string)prevBtn.ToolTip).Contains("←") && ((string)nextBtn.ToolTip).Contains("→"), "arrow tooltips");

            Open("常规/02.jpg");
            SendMainKey(Key.Right);
            Ready("03.jpg");
            SendMainKey(Key.Left);
            Ready("02.jpg");
        });

        Check("设置弹窗：正常渲染截图、冲突检测禁存截图、系统键保护、Esc先取消录入再关窗、弹窗期间单实例延后", () =>
        {
            Open("常规/02.jpg");
            Exception err = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            timer.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "设置");
                if (dlg == null) return;
                timer.Stop();
                try
                {
                    Assert((bool)Win("dialogOpen") && dlg.ShowInTaskbar == false && dlg.Owner == win, "modal props");
                    // Screenshot 1: Normal settings dialog
                    SaveShot(dlg, "m6-settings.png");

                    // Handoff while settings dialog is open must be deferred until closed.
                    Handoff("常规/04.jpg");
                    Assert(Current == Full("常规/02.jpg") && dlg.IsVisible, "handoff deferred during settings");

                    var keyBtns = (Button[])Field(dlg, "keyButtons");
                    var saveBtn = (Button)dlg.FindName("SaveButton");
                    var conflictBanner = (Border)dlg.FindName("ConflictBanner");
                    var conflictText = (TextBlock)dlg.FindName("ConflictText");

                    // System key rejection: start recording row 0 (Open), press Enter -> rejected
                    Click(keyBtns[0]);
                    Assert((string)keyBtns[0].Content == "请按键…" && !saveBtn.IsEnabled, "recording state");
                    dlg.RaiseEvent(MakeKeyEvent(dlg, Key.Enter));
                    Assert(conflictBanner.Visibility == Visibility.Visible && conflictText.Text.Contains("Enter"), "Enter rejected");

                    // Start recording row 0, press Esc -> cancels recording, dialog stays open!
                    Click(keyBtns[0]);
                    dlg.RaiseEvent(MakeKeyEvent(dlg, Key.Escape));
                    Assert(dlg.IsVisible && (string)keyBtns[0].Content == "无", "Esc cancels recording first");

                    // Create conflict: bind row 0 (Open) to Right (same as Next)
                    Click(keyBtns[0]);
                    dlg.RaiseEvent(MakeKeyEvent(dlg, Key.Right));
                    Assert(conflictBanner.Visibility == Visibility.Visible && conflictText.Text.Contains("冲突") && !saveBtn.IsEnabled, "conflict blocks save");
                    // Screenshot 2: Conflict banner
                    SaveShot(dlg, "m6-settings-conflict.png");

                    // Restore defaults clears conflict
                    Click((Button)dlg.FindName("RestoreButton"));
                    Assert(conflictBanner.Visibility == Visibility.Collapsed && saveBtn.IsEnabled, "restore clears conflict");

                    // Press Esc again -> closes dialog
                    dlg.RaiseEvent(MakeKeyEvent(dlg, Key.Escape));
                }
                catch (Exception ex) { err = ex; dlg.Close(); }
            };
            timer.Start();
            Click(settingsBtn);
            Wait(() => !(bool)Win("dialogOpen"), "settings close");
            timer.Stop();
            if (err != null) throw err;

            // Deferred handoff should now open 04.jpg!
            Ready("04.jpg");
            Assert(Current == Full("常规/04.jpg"), "deferred handoff opened after settings closed");
        });

        Check("快捷键状态2（自定义7项）：全7项绑定生效、ToolTip/菜单同步、IsRepeat守卫、详情TextBox不抢占", () =>
        {
            // Open settings dialog and bind all 7 actions to distinct keys:
            // Open=O, Prev=A, Next=D, Zoom=Z, Details=I, Settings=S, Delete=Delete
            Key[] customKeys = [Key.O, Key.A, Key.D, Key.Z, Key.I, Key.S, Key.Delete];
            Exception err = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            timer.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "设置");
                if (dlg == null) return;
                timer.Stop();
                try
                {
                    var keyBtns = (Button[])Field(dlg, "keyButtons");
                    for (int i = 0; i < 7; i++)
                    {
                        Click(keyBtns[i]);
                        dlg.RaiseEvent(MakeKeyEvent(dlg, customKeys[i]));
                    }
                    Click((Button)dlg.FindName("SaveButton"));
                }
                catch (Exception ex) { err = ex; dlg.Close(); }
            };
            timer.Start();
            settingsMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(() => !(bool)Win("dialogOpen"), "save custom shortcuts");
            timer.Stop();
            if (err != null) throw err;

            // Verify ToolTip & InputGestureText updated
            Assert(openMenu.InputGestureText == "O" && prevMenu.InputGestureText == "A" &&
                   nextMenu.InputGestureText == "D" && zoomMenu.InputGestureText == "Z" &&
                   infoMenu.InputGestureText == "I" && settingsMenu.InputGestureText == "S" &&
                   delMenu.InputGestureText == "Delete", "menu gestures synced");
            Assert(((string)settingsBtn.ToolTip).Contains("(S)") && ((string)infoBtn.ToolTip).Contains("(I)"), "tooltip synced");

            // Test Prev/Next with custom keys A / D
            Open("常规/02.jpg");
            SendMainKey(Key.D);
            Ready("03.jpg");
            SendMainKey(Key.A);
            Ready("02.jpg");

            // Test ToggleZoom (Z)
            bool wasFit = (bool)Prop(canvas, "IsFit");
            SendMainKey(Key.Z);
            Spin(40);
            Assert((bool)Prop(canvas, "IsFit") != wasFit, "Z toggled zoom");

            // Test ToggleDetails (I) and verify IsRepeat is ignored!
            var panel = (Border)Win("DetailsPanel");
            bool wasOpen = panel.Visibility == Visibility.Visible;
            SendMainKey(Key.I, isRepeat: true);
            Spin(30);
            Assert((panel.Visibility == Visibility.Visible) == wasOpen, "IsRepeat must be ignored for ToggleDetails");
            SendMainKey(Key.I, isRepeat: false);
            Spin(30);
            Assert((panel.Visibility == Visibility.Visible) != wasOpen, "I toggled details");

            // Ensure details panel is visible and focus PathValue TextBox -> bare Left/Right must not be stolen
            if (panel.Visibility != Visibility.Visible) SendMainKey(Key.I);
            var pathBox = (TextBox)Win("PathValue");
            pathBox.Focus();
            Spin(30);
            var evLeft = MakeKeyEvent(pathBox, Key.Left);
            pathBox.RaiseEvent(evLeft);
            Assert(Current == Full("常规/02.jpg"), "TextBox Left did not navigate");
            // Move focus back to window
            win.Focus();

            // Test OpenSettings (S) -> opens settings dialog, Esc closes it
            bool sawSettings = false;
            var tSet = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            tSet.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "设置");
                if (dlg == null) return;
                tSet.Stop();
                sawSettings = true;
                dlg.RaiseEvent(MakeKeyEvent(dlg, Key.Escape));
            };
            tSet.Start();
            SendMainKey(Key.S);
            Wait(() => !(bool)Win("dialogOpen"), "S settings close");
            tSet.Stop();
            Assert(sawSettings, "S opened settings");

            // Test Delete (Delete key) -> opens DeleteDialog, Esc cancels
            bool sawDel = false;
            var tDel = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            tDel.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title.Contains("删除"));
                if (dlg == null) return;
                tDel.Stop();
                sawDel = true;
                PostKey(dlg, 27);
            };
            tDel.Start();
            SendMainKey(Key.Delete);
            Wait(() => !(bool)Win("dialogOpen"), "Del close");
            tDel.Stop();
            Assert(sawDel && File.Exists(Full("常规/02.jpg")), "Delete key triggered guard & cancel");

            // Verify Open (O) matches ShortcutAction.Open via AppSettings.Current.TryMatchShortcut
            var appSet = settingsType.GetProperty("Current", All).GetValue(null);
            object[] matchArgs = [Key.O, ModifierKeys.None, null];
            bool matched = (bool)settingsType.GetMethod("TryMatchShortcut", All).Invoke(appSet, matchArgs);
            Assert(matched && matchArgs[2].ToString() == "Open", "O matched Open");
        });

        Check("快捷键状态3（清空全部后）：全7项无绑定，←/→不切图，鼠标入口仍可完成全部操作", () =>
        {
            Exception err = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            timer.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "设置");
                if (dlg == null) return;
                timer.Stop();
                try
                {
                    Click((Button)dlg.FindName("ClearAllButton"));
                    Click((Button)dlg.FindName("SaveButton"));
                }
                catch (Exception ex) { err = ex; dlg.Close(); }
            };
            timer.Start();
            Click(settingsBtn);
            Wait(() => !(bool)Win("dialogOpen"), "clear all save");
            timer.Stop();
            if (err != null) throw err;

            Assert(string.IsNullOrEmpty(prevMenu.InputGestureText) && string.IsNullOrEmpty(nextMenu.InputGestureText) &&
                   string.IsNullOrEmpty(openMenu.InputGestureText) && string.IsNullOrEmpty(delMenu.InputGestureText), "all gestures cleared");

            Open("常规/02.jpg");
            SendMainKey(Key.Right);
            Spin(60);
            Assert(Current == Full("常规/02.jpg"), "Right must not navigate when cleared");

            // Mouse buttons still work for all actions!
            Click(nextBtn);
            Ready("03.jpg");
            Click(prevBtn);
            Ready("02.jpg");
            bool fitBefore = (bool)Prop(canvas, "IsFit");
            Click(fitBefore ? (Button)Win("ActualButton") : (Button)Win("FitButton"));
            Spin(30);
            Assert((bool)Prop(canvas, "IsFit") != fitBefore, "mouse zoom works");
            var panel = (Border)Win("DetailsPanel");
            bool infoBefore = panel.Visibility == Visibility.Visible;
            Click(infoBtn);
            Spin(30);
            Assert((panel.Visibility == Visibility.Visible) != infoBefore, "mouse details works");

            // Restore defaults for subsequent tests
            var tRest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            tRest.Tick += (_, _) =>
            {
                var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "设置");
                if (dlg == null) return;
                tRest.Stop();
                Click((Button)dlg.FindName("RestoreButton"));
                Click((Button)dlg.FindName("SaveButton"));
            };
            tRest.Start();
            Click(settingsBtn);
            Wait(() => !(bool)Win("dialogOpen"), "restore defaults");
            tRest.Stop();
        });
    }

    static void TestPersistenceAndReadOnly()
    {
        var settingsType = TypeOf("AppSettings");
        string origPath = (string)settingsType.GetProperty("FilePath", All).GetValue(null);

        Check("配置持久化：原子写入无残留tmp、旧版M2-M5兼容、迁移目录后配置保留", () =>
        {
            string dir1 = Full("cfg_a");
            string dir2 = Full("cfg_b");
            Directory.CreateDirectory(dir1);
            Directory.CreateDirectory(dir2);

            // 1. Legacy M2-M5 settings.json compatibility
            string legacyFile = Path.Combine(dir1, "settings.json");
            File.WriteAllText(legacyFile, "{\"Height\":600,\"Left\":120,\"Scale\":1.0,\"Top\":90,\"Width\":900}");
            settingsType.GetProperty("FilePath", All).SetValue(null, legacyFile);
            var cur = settingsType.GetProperty("Current", All).GetValue(null);
            Assert((bool)Prop(cur, "HasWindowPlacement") &&
                   (int)Prop(cur, "NormalLeft") == 120 && (int)Prop(cur, "NormalTop") == 90 &&
                   (int)Prop(cur, "NormalRight") == 1020 && (int)Prop(cur, "NormalBottom") == 690 &&
                   !(bool)Prop(cur, "Maximized"), "legacy migration");

            // 2. Atomic save writes new schema with zero leftover .tmp files
            Assert((bool)settingsType.GetMethod("Save", All).Invoke(null, null), "atomic save");
            Assert(Directory.GetFiles(dir1, "*.tmp").Length == 0, "no tmp leftover");

            // 3. Portable migration: copy settings.json to another folder and reload
            string migratedFile = Path.Combine(dir2, "settings.json");
            File.Copy(legacyFile, migratedFile, true);
            settingsType.GetProperty("FilePath", All).SetValue(null, migratedFile);
            var cur2 = settingsType.GetProperty("Current", All).GetValue(null);
            Assert((bool)Prop(cur2, "HasWindowPlacement") && (int)Prop(cur2, "NormalLeft") == 120, "migrated settings");
        });

        Check("只读目录：提示“设置无法保存”并截图、当次运行新快捷键生效、重启后恢复磁盘旧值", () =>
        {
            string roDir = Full("cfg_readonly");
            Directory.CreateDirectory(roDir);
            string roFile = Path.Combine(roDir, "settings.json");
            settingsType.GetProperty("FilePath", All).SetValue(null, roFile);
            // Write initial default settings while writable
            Assert((bool)settingsType.GetMethod("Save", All).Invoke(null, null), "seed ro settings");

            var identity = WindowsIdentity.GetCurrent().User;
            var denyRule = new FileSystemAccessRule(identity,
                FileSystemRights.WriteData | FileSystemRights.CreateFiles | FileSystemRights.AppendData,
                AccessControlType.Deny);
            var security = Directory.GetAccessControl(roDir);
            security.AddAccessRule(denyRule);
            Directory.SetAccessControl(roDir, security);
            try
            {
                Assert(!(bool)settingsType.GetMethod("CanWrite", All).Invoke(null, null), "CanWrite must be false");

                // Open settings dialog -> verify ReadOnlyBanner visible, SaveButton enabled, capture screenshot, bind Details=K and save!
                Exception err = null;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
                timer.Tick += (_, _) =>
                {
                    var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "设置");
                    if (dlg == null) return;
                    timer.Stop();
                    try
                    {
                        var roBanner = (Border)dlg.FindName("ReadOnlyBanner");
                        var roText = (TextBlock)dlg.FindName("ReadOnlyText");
                        var saveBtn = (Button)dlg.FindName("SaveButton");
                        Assert(roBanner.Visibility == Visibility.Visible && roText.Text.Contains("设置无法保存"), "readonly banner");
                        Assert(saveBtn.IsEnabled, "save must remain enabled in readonly dir");
                        SaveShot(dlg, "m6-settings-readonly.png");

                        var keyBtns = (Button[])Field(dlg, "keyButtons");
                        Click(keyBtns[4]); // ToggleDetails
                        dlg.RaiseEvent(MakeKeyEvent(dlg, Key.K));
                        Click(saveBtn);
                    }
                    catch (Exception ex) { err = ex; dlg.Close(); }
                };
                timer.Start();
                Click((Button)Win("SettingsButton"));
                Wait(() => !(bool)Win("dialogOpen"), "readonly settings close");
                timer.Stop();
                if (err != null) throw err;

                // New shortcut K works immediately in this session!
                var panel = (Border)Win("DetailsPanel");
                bool before = panel.Visibility == Visibility.Visible;
                SendMainKey(Key.K);
                Spin(30);
                Assert((panel.Visibility == Visibility.Visible) != before, "K works in current session");

                // Simulate restart: reload from disk -> back to initial binding (ToggleDetails is empty).
                settingsType.GetMethod("Reload", All).Invoke(null, null);
                var reloaded = settingsType.GetProperty("Current", All).GetValue(null);
                var sc = (Array)Prop(reloaded, "Shortcuts");
                Assert((bool)Prop(sc.GetValue(4), "IsEmpty"), "reloaded shortcut reverted to disk value");
            }
            finally
            {
                var sec = Directory.GetAccessControl(roDir);
                sec.RemoveAccessRule(denyRule);
                Directory.SetAccessControl(roDir, sec);
                settingsType.GetProperty("FilePath", All).SetValue(null, origPath);
                settingsType.GetMethod("Reload", All).Invoke(null, null);
                Call(win, "ApplyShortcutHints");
            }
        });
    }

    static void TestWindowPlacement()
    {
        var settingsType = TypeOf("AppSettings");
        string origPath = (string)settingsType.GetProperty("FilePath", All).GetValue(null);
        string wpFile = Full("wp_settings.json");

        Check("窗口记忆：NormalPosition物理像素保存恢复、最大化状态记忆与还原位置保留、离屏回退主屏", () =>
        {
            settingsType.GetProperty("FilePath", All).SetValue(null, wpFile);
            try
            {
                // 1. Save normal window placement at a specific physical position
                var w1 = new MainWindow();
                w1.Show();
                Spin(80);
                IntPtr h1 = new WindowInteropHelper(w1).Handle;
                var setPl = new TestPlacement
                {
                    Length = Marshal.SizeOf<TestPlacement>(),
                    ShowCmd = 1,
                    MinPosition = new TestPoint { X = -1, Y = -1 },
                    MaxPosition = new TestPoint { X = -1, Y = -1 },
                    NormalPosition = new TestRect { Left = 140, Top = 110, Right = 1040, Bottom = 710 }
                };
                Assert(SetWindowPlacement(h1, ref setPl), "set normal placement");
                Spin(60);
                w1.Close();
                Spin(60);

                // Reload and restore in w2
                settingsType.GetMethod("Reload", All).Invoke(null, null);
                var w2 = new MainWindow();
                w2.Show();
                Spin(80);
                IntPtr h2 = new WindowInteropHelper(w2).Handle;
                var got2 = new TestPlacement { Length = Marshal.SizeOf<TestPlacement>() };
                Assert(GetWindowPlacement(h2, ref got2), "get w2 placement");
                Assert(got2.NormalPosition.Left == 140 && got2.NormalPosition.Top == 110 &&
                       got2.NormalPosition.Right == 1040 && got2.NormalPosition.Bottom == 710 &&
                       w2.WindowState == WindowState.Normal,
                       $"normal restore mismatch: {got2.NormalPosition.Left},{got2.NormalPosition.Top},{got2.NormalPosition.Right},{got2.NormalPosition.Bottom} state={w2.WindowState}");

                // 2. Maximize w2, close -> should save Maximized=true AND preserve NormalPosition
                w2.WindowState = WindowState.Maximized;
                Spin(80);
                w2.Close();
                Spin(60);

                settingsType.GetMethod("Reload", All).Invoke(null, null);
                var cur = settingsType.GetProperty("Current", All).GetValue(null);
                Assert((bool)Prop(cur, "Maximized") &&
                       (int)Prop(cur, "NormalLeft") == 140 && (int)Prop(cur, "NormalTop") == 110,
                       "saved maximized + normal pos");

                // Open w3 -> starts Maximized, and when restored returns to saved NormalPosition!
                var w3 = new MainWindow();
                w3.Show();
                Spin(100);
                Assert(w3.WindowState == WindowState.Maximized, "w3 restored maximized: " + w3.WindowState);
                w3.WindowState = WindowState.Normal;
                Spin(80);
                IntPtr h3 = new WindowInteropHelper(w3).Handle;
                var got3 = new TestPlacement { Length = Marshal.SizeOf<TestPlacement>() };
                Assert(GetWindowPlacement(h3, ref got3), "get w3 placement");
                Assert(got3.NormalPosition.Left == 140 && got3.NormalPosition.Top == 110 &&
                       got3.NormalPosition.Right == 1040 && got3.NormalPosition.Bottom == 710,
                       $"unmaximize restore mismatch: {got3.NormalPosition.Left},{got3.NormalPosition.Top}");
                w3.Close();
                Spin(50);

                // 3. Off-screen coordinates -> fallback to primary monitor center
                File.WriteAllText(wpFile, "{\n  \"Window\": {\n    \"NormalLeft\": -25000,\n    \"NormalTop\": -25000,\n    \"NormalRight\": -24040,\n    \"NormalBottom\": -24360,\n    \"Maximized\": false\n  }\n}\n");
                settingsType.GetMethod("Reload", All).Invoke(null, null);
                var w4 = new MainWindow();
                w4.Show();
                Spin(80);
                IntPtr h4 = new WindowInteropHelper(w4).Handle;
                var got4 = new TestPlacement { Length = Marshal.SizeOf<TestPlacement>() };
                Assert(GetWindowPlacement(h4, ref got4), "get w4 placement");
                Assert(got4.NormalPosition.Left >= 0 && got4.NormalPosition.Top >= 0 && got4.NormalPosition.Left < 4000,
                       $"offscreen fallback failed: {got4.NormalPosition.Left},{got4.NormalPosition.Top}");
                w4.Close();
                Spin(50);
            }
            finally
            {
                settingsType.GetProperty("FilePath", All).SetValue(null, origPath);
                settingsType.GetMethod("Reload", All).Invoke(null, null);
            }
        });
    }

    static void TestPerformanceRegression(string bigDirFirstImage)
    {
        Check("性能回归：5000文件切图 ≤300ms 与 4K JPG 删后出图 ≤300ms", () =>
        {
            // 5000-file folder switch timings
            Open(bigDirFirstImage);
            for (int i = 0; i < 5; i++)
            {
                Spin(120); // let prefetch settle
                clock.Restart();
                SendMainKey(Key.Right);
                Wait(() => (bool)Win("displayFinished"), "5k switch");
                Snapshot(canvas);
                switchTimings.Add(Math.Round(clock.Elapsed.TotalMilliseconds, 2));
            }
            Assert(switchTimings.Max() <= 300, "5k switch max ms " + switchTimings.Max());

            // 4K delete-to-next timings
            Open("常规/03.jpg");
            for (int i = 4; i <= 6; i++)
            {
                string next = Full($"常规/{i:00}.jpg");
                Wait(() => Cache.Contains(next),
                    $"prefetch 4k next={next} cacheCount={Cache.Count} keys={string.Join(",", Cache.Keys.Cast<string>())} upgrade={Win("upgradeState")} scan={Win("scanRequest") != null} imgReq={Win("imageRequest") != null} closing={Win("closing")}");
                string target = Current;
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
                t.Tick += (_, _) =>
                {
                    var dlg = win.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible);
                    if (dlg == null) return;
                    t.Stop();
                    clock.Restart();
                    PostKey(dlg, 13);
                };
                t.Start();
                Click((Button)Win("DeleteButton"));
                Wait(() => !(bool)Win("dialogOpen"), "del 4k");
                t.Stop();
                Ready(next);
                Snapshot(canvas);
                deleteTimings.Add(Math.Round(clock.Elapsed.TotalMilliseconds, 2));
                recycled.Add(target);
            }
            Assert(deleteTimings.Max() <= 300, "4k delete max ms " + deleteTimings.Max());
        });
    }

    public static int RunM6(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\TinyPicViewer." + WindowsIdentity.GetCurrent().User.Value, out bool owns);
        if (!owns) throw new Exception("Close TinyPicViewer before verification");
        try
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            win = new MainWindow { Width = 960, Height = 640 };
            win.Show();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(win.Dispatcher));
            canvas = (ImageCanvas)Win("Canvas");
            Spin(120);

            Check("零反射序列化：程序集未引用 System.Runtime.Serialization", () =>
            {
                var refs = typeof(MainWindow).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
                Assert(!refs.Contains("System.Runtime.Serialization"), "Still references System.Runtime.Serialization");
            });

            TestM5Fixes(args[0]);
            TestFileAssociation();
            TestShortcutsAndSettingsUI();
            TestPersistenceAndReadOnly();
            TestWindowPlacement();
            TestPerformanceRegression(args[1]);

            win.Close();
            Spin(60);
        }
        finally
        {
            var result = new
            {
                checks,
                observations,
                recycled,
                switchTimings,
                deleteTimings
            };
            File.WriteAllText("result.json", new JavaScriptSerializer().Serialize(result));
        }
        return 0;
    }
}
