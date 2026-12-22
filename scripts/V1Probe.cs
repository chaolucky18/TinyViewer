using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using TinyPicViewer;

class V1Runner
{
    [STAThread] static int Main(string[] args) => Probe.RunV1(args[0]);
}

partial class Probe
{
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, int w, int l);
    static object Invoke(string type, string method, params object[] args) =>
        TypeOf(type).GetMethod(method, All).Invoke(null, args);
    static Window Dialog(string type, params object[] args) =>
        (Window)Activator.CreateInstance(TypeOf(type), All, null, args, null);
    static Window Settings() => Dialog("SettingsDialog", win, null, true);
    static KeyEventArgs Send(UIElement target, Key key, bool repeat=false, bool ime=false)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target),
                                 Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        if (repeat) typeof(KeyEventArgs).GetMethod("SetRepeat", All).Invoke(e, new object[]{true});
        if (ime) typeof(KeyEventArgs).GetMethod("MarkImeProcessed", All).Invoke(e, null);
        Assert(e.IsRepeat == repeat && (!ime || e.Key == Key.ImeProcessed), "constructed key");
        target.RaiseEvent(e);
        return e;
    }

    static void JsonTests()
    {
        foreach (int depth in new[]{32,33,131072})
        {
            string data = depth == 131072 ? new string('[', depth) :
                "{\"Left\":1,\"Top\":1,\"Width\":960,\"Height\":640,\"extra\":" +
                new string('[', depth-1) + "0" + new string(']', depth-1) + "}";
            File.WriteAllText("settings.json", data);
            var result = Invoke("AppSettings","Load");
            Assert((bool)Prop(result,"HasWindowPlacement") == (depth == 32), "limits " + depth);
            Assert(Prop(((Array)Prop(result,"Shortcuts")).GetValue(1),"Key").Equals(Key.Left), "defaults");
            Pass("JSON depth / bytes " + depth);
        }
        File.Delete("settings.json");
    }

    static void RegistryTests(RegistryKey root)
    {
        const string prog = @"Software\Classes\TinyPicViewer.Image";
        const string cmd = prog + @"\shell\open\command";
        const string caps = @"Software\TinyPicViewer\Capabilities";
        const string apps = @"Software\RegisteredApplications";
        const string appPath = @"Software\Microsoft\Windows\CurrentVersion\App Paths\Probe.exe";
        var extensions = new[]{".jpg",".jpeg",".png",".gif",".bmp",".webp"};
        string Value(string path,string name="")
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue(name) as string;
        }
        bool Registered() => (bool)Invoke("FileAssociation","IsRegistered",new object[]{false});
        Invoke("FileAssociation","Register",null,false);
        Assert(Registered() && Value(caps,"ApplicationName")=="TinyViewer" &&
               Value(caps,"ApplicationDescription")=="TinyViewer" && Value(prog)=="TinyViewer" &&
               Value(apps,"TinyPicViewer")==caps && Value(appPath)!=null, "registration");
        Assert(Value(prog+@"\DefaultIcon")=="\""+Process.GetCurrentProcess().MainModule.FileName+"\",0","DefaultIcon");
        Pass("DefaultIcon points to running executable index 0");
        foreach (string ext in extensions)
            Assert(Value(caps+@"\FileAssociations",ext)=="TinyPicViewer.Image" &&
                Value(@"Software\Classes\"+ext+@"\OpenWithProgids","TinyPicViewer.Image")=="", ext);
        using (var key = root.OpenSubKey(cmd,true))
        {
            key.SetValue("", Process.GetCurrentProcess().MainModule.FileName.ToUpperInvariant()+" \"%1\"");
            Assert(Registered(),"unquoted uppercase");
            key.SetValue("", "\"D:\\Moved\\Probe.exe\" \"%1\"");
        }
        var dialog = Settings();
        Assert(!Registered() && ((TextBlock)dialog.FindName("AssociationStatus")).Text.Contains("路径已变更"), "moved");
        dialog.Close();
        Pass("TinyViewer registration and moved path warning");
        using (var key=root.CreateSubKey(@"Software\Classes\.jpg\OpenWithProgids")) key.SetValue("Other","keep");
        using (var key=root.CreateSubKey(@"Software\TinyPicViewer")) key.SetValue("Other","keep");
        Invoke("FileAssociation","Unregister",new object[]{null});
        Assert(Value(apps,"TinyPicViewer")==null && Value(@"Software\TinyPicViewer","Other")=="keep" &&
               Value(@"Software\Classes\.jpg\OpenWithProgids","Other")=="keep","other values");
        foreach (string path in new[]{caps,prog,appPath})
            Assert(root.OpenSubKey(path)==null,path);
        foreach (string ext in extensions)
            Assert(Value(@"Software\Classes\"+ext+@"\OpenWithProgids","TinyPicViewer.Image")==null,ext);
        Pass("M6 identifiers removed, unrelated values retained");
    }

    static void Keys()
    {
        Open("pics/2501.jpg");
        Click((Button)Win("InfoButton"));
        Spin(100);
        var box=(TextBox)Win("PathValue");
        win.Activate();
        box.Focus();
        Spin(40);
        Assert(box.IsKeyboardFocused,"path focus");
        foreach(var key in new[]{Key.Left,Key.Right})
        {
            Assert(!Send(box,key).Handled,"text navigation");
            Ready("2501.jpg");
        }
        Click((Button)Win("InfoButton"));
        win.Focus();
        Spin(60);
        foreach(int i in new[]{2502,2503,2502,2501})
        {
            Send(win, i>int.Parse(Path.GetFileNameWithoutExtension((string)Win("currentPath"))) ? Key.Right : Key.Left,true);
            Ready(i+".jpg");
        }
        Pass("Default arrows respect TextBox focus and repeat in both directions");
        var d=Settings();
        d.Show();
        Spin(50);
        Assert(win.Title=="TinyViewer" && d.Title.Contains("TinyViewer") &&
            !InputMethod.GetIsInputMethodEnabled(win) && !InputMethod.GetIsInputMethodEnabled(d),"IME disabled");
        var buttons=(Button[])Field(d,"keyButtons");
        Click(buttons[1]);
        Assert(!Send(d,Key.Tab).Handled && !Send(win,Key.Tab).Handled,"Tab");
        var system = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(d),
            Environment.TickCount,Key.F4);
        typeof(KeyEventArgs).GetMethod("MarkSystem",All).Invoke(system,null);
        Assert(system.Key==Key.System && (bool)Invoke("ShortcutBinding","IsSystemClose",
            Invoke("ShortcutBinding","ResolveKey",system),ModifierKeys.Alt),"Alt+F4 system route");
        foreach (string token in new[]{"Tab","Alt+F4"})
            Assert((bool)Prop(Invoke("ShortcutBinding","Parse",token),"IsEmpty"),token);
        Pass("Tab passes through and Tab / Alt+F4 cannot be bound");
        var keys=new[]{Key.O,Key.A,Key.D,Key.Z,Key.I,Key.S,Key.X};
        for(int i=0;i<keys.Length;i++)
        {
            Click(buttons[i]);
            Assert(Send(d,keys[i],ime:true).Handled && buttons[i].Content.ToString()==keys[i].ToString(),"IME "+keys[i]);
        }
        var current=TypeOf("AppSettings").GetProperty("Current",All).GetValue(null);
        Call(current,"ApplyShortcuts",Field(d,"draft"));
        d.Close();
        win.Focus();
        Send(win,Key.A,ime:true);
        Ready("2500.jpg");
        Pass("ImeProcessed settings capture and main window dispatch");
        var fit=(bool)Prop(canvas,"IsFit");
        var panel=((TextBox)Win("PathValue")).IsVisible;
        foreach(int i in new[]{0,3,4,5,6})
        {
            Assert(Send(win,keys[i],true).Handled,"bound repeat "+i);
            Spin(30);
            Assert((bool)Prop(canvas,"IsFit")==fit && box.IsVisible==panel && !(bool)Win("dialogOpen") &&
                Application.Current.Windows.Count==1,"ignored "+i);
        }
        Pass("All five other bound actions ignore repeat");
    }

    static void Guard(bool permanent)
    {
        var d=Dialog("DeleteDialog",win,"test.jpg",permanent,null);
        var b=(Button)d.FindName("Confirm");
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(30)};
        var clock=new Stopwatch();
        Exception error=null;
        bool attempted=false, sent=false;
        d.Loaded+=(_,_)=>{clock.Start();timer.Start();};
        timer.Tick+=(_,_)=>{
            try
            {
                long ms=clock.ElapsedMilliseconds;
                var h=new WindowInteropHelper(d).Handle;
                Assert(ms<2000,"dialog timeout "+Keyboard.FocusedElement+" active="+d.IsActive+" sent="+sent);
                if(permanent && ms<400)
                {
                    Assert(!b.IsEnabled,"early enabled");
                    if(!attempted)
                    {
                        Assert(Send(d,Key.Enter).Handled && Send(d,Key.Space).Handled,"early keys");
                        foreach (int vk in new[]{13,32})
                        {
                            PostMessage(h,256,vk,1);
                            PostMessage(h,257,vk,unchecked((int)0xc0000001));
                        }
                        Point p=b.TransformToAncestor(d).Transform(new Point(b.ActualWidth/2,b.ActualHeight/2));
                        var px=PresentationSource.FromVisual(d).CompositionTarget.TransformToDevice.Transform(p);
                        int pos=((int)px.Y<<16)|(int)px.X;
                        Assert(PostMessage(h,513,1,pos) && PostMessage(h,514,0,pos),"mouse");
                        Click(b);
                        attempted=true;
                    }
                    return;
                }
                if(permanent && ms<460 || sent) return;
                Assert(b.IsEnabled && (!permanent || attempted),"enabled");
                sent=true;
                PostMessage(h,256,13,1);

            }
            catch(Exception e){ error=e; d.Close(); }
        };
        bool? result=d.ShowDialog();
        timer.Stop();
        // Enter closes the modal on key-down. The owner receives the real key-up.
        PostMessage(new WindowInteropHelper(win).Handle,257,13,unchecked((int)0xc0000001));
        Spin(60);
        if(error!=null) throw error;
        Assert(result==true && sent,"confirm Enter");
        Pass(permanent ? "400ms Enter Space mouse guard, later Enter confirms" : "Recycle immediate Enter");
    }

    public static int RunV1(string key)
    {
        try
        {
            using var root=Registry.CurrentUser.CreateSubKey(key);
            TypeOf("FileAssociation").GetProperty("Root",All).SetValue(null,root);
            var app=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.InitializeComponent();
            win=new MainWindow {Width=960,Height=640};
            win.Show();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(win.Dispatcher));
            canvas=(ImageCanvas)Win("Canvas");
            Spin(120);
            var version=FileVersionInfo.GetVersionInfo("TinyPicViewer.exe");
            Assert(version.ProductName=="TinyViewer" && version.FileDescription=="TinyViewer" &&
                version.Comments=="TinyViewer","version");
            Pass("TinyViewer EXE metadata");
            JsonTests();
            RegistryTests(root);
            Keys();
            Guard(false);
            Guard(true);
            win.Close();
            return 0;
        }
        catch(Exception e){checks.Add(new{name="V1Probe",status="failed",detail=e.ToString()});return 1;}
        finally{File.WriteAllText("v1.json",new JavaScriptSerializer().Serialize(checks));}
    }
}
