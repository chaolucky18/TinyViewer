using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyViewer;
using TinyViewer.Plugins;
using Microsoft.Win32;
using System.Security.AccessControl;
using System.Security.Principal;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// Load the shipped EXE unchanged, in a separate directory with its own settings.
partial class Probe
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    static readonly List<object> checks = new();
    static MainWindow win;
    static ImageCanvas canvas;
    static object Field(object obj, string name) => obj.GetType().GetField(name, All).GetValue(obj);
    static object Prop(object obj, string name) => obj.GetType().GetProperty(name, All).GetValue(obj);
    static object Call(object obj, string name, params object[] args) =>
        obj.GetType().GetMethod(name, All).Invoke(obj, args);
    static Type TypeOf(string name) => typeof(MainWindow).Assembly.GetType("TinyViewer." + name);
    static object Win(string name) => Field(win, name);
    static object Image => Win("currentImage");
    static object Animation => Prop(Image, "Animation");
    static string Text(string name) => ((TextBlock)win.FindName(name)).Text;
    static string FileName => Text("FileStatus");
    static string Count => Text("CountStatus");
    static void Assert(bool ok, string label)
    {
        if (!ok && win==null) throw new Exception(label);
        if (!ok) throw new Exception(label + " | " + FileName + " " + Text("DetailStatus") + " " + Count + " " + Text("Notice"));
    }
    static void Pass(string name, object detail=null)
    {
        Console.WriteLine(name + " " + detail);
        checks.Add(new { name, status="passed", detail });
    }
    static void Pump()
    {
        var frame = new DispatcherFrame();
        win.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        Thread.Sleep(3);
    }
    static void Wait(Func<bool> fn, string label, int timeout=6000)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Pump();
            if (fn()) return;
        } while (clock.ElapsedMilliseconds < timeout);
        Assert(false, label);
    }
    static void Spin(int ms)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < ms) Pump();
    }
    static void Begin(string path) => Call(win, "OpenImage", Path.GetFullPath(path));
    static void Ready(string path)
    {
        Wait(() => Win("scanRequest") == null && (bool)Win("displayFinished"), "load " + path);
        Assert(FileName == Path.GetFileName(path) && Image != null, "expected " + path);
    }
    static void Open(string path) { Begin(path); Ready(path); }
    static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static RenderTargetBitmap Render()
    {
        Spin(35);
        var target = new RenderTargetBitmap((int)canvas.ActualWidth,(int)canvas.ActualHeight,96,96,PixelFormats.Pbgra32);
        target.Render(canvas);
        return target;
    }
    static byte[] Pixel(BitmapSource bitmap, int x, int y)
    {
        byte[] bytes = new byte[4];
        bitmap.CopyPixels(new Int32Rect(bitmap.PixelWidth/2+x, bitmap.PixelHeight/2+y,1,1),bytes,4,0);
        return bytes;
    }


    static Type Settings => TypeOf("AppSettings");
    static object Static(Type t,string name,params object[] args) => t.GetMethod(name,All).Invoke(null,args);
    static object Current => Settings.GetProperty("Current",All).GetValue(null);
    static object Location => Settings.GetProperty("ActiveLocation",All).GetValue(null);
    static void SetPath(string name,string value) => Settings.GetProperty(name,All).SetValue(null,Path.GetFullPath(value));
    static string[] Keys() => ((Array)Prop(Current,"Shortcuts")).Cast<object>().Select(k=>(string)Call(k,"Serialize")).ToArray();
    static void Check(bool ok,string name,object detail=null) { Assert(ok,name); Pass(name,detail); }

    static void RegistryTests(RegistryKey root)
    {
        var assoc=TypeOf("FileAssociation");
        assoc.GetProperty("Root",All).SetValue(null,root);
        const string classes=@"Software\Classes\";
        const string open=classes+@".jpg\OpenWithProgids";
        using(var third=root.CreateSubKey(classes+"OtherViewer.Image")) third.SetValue("","third");
        foreach(bool register in new[]{true,false}) {
            using(var old=root.CreateSubKey(classes+"TinyPicViewer.Image")) old.SetValue("","TinyPicViewer");
            using(var k=root.CreateSubKey(open)) {
                k.SetValue("TinyPicViewer.Image","");
                k.SetValue("OtherViewer.Image","keep");
            }
            if(register) Static(assoc,"Register",null,false);
            else Static(assoc,"Unregister",(object)null);
            using(var k=root.OpenSubKey(open))
            using(var old=root.OpenSubKey(classes+"TinyPicViewer.Image"))
            using(var current=root.OpenSubKey(classes+@"TinyViewer.Image\shell\open\command"))
            using(var third=root.OpenSubKey(classes+"OtherViewer.Image"))
                Check(old==null && (current!=null)==register && (!register || ((string)current.GetValue("")).EndsWith("\"%1\""))
                    && k.GetValue("TinyPicViewer.Image")==null && (string)k.GetValue("OtherViewer.Image")=="keep"
                    && (string)third.GetValue("")=="third","A isolated association "+register);
        }
    }

    static void Configure()
    {
        string local="settings.json", home="profile/settings.json";
        Directory.CreateDirectory("profile");
        File.Delete(local);
        File.Delete(home);
        Static(Settings,"Reload");
        Check(Location.ToString()=="AppDirectory","C default portable");
        var dir=Directory.CreateDirectory("readonly");
        var original=dir.GetAccessControl();
        var acl=dir.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,
            FileSystemRights.CreateFiles,AccessControlType.Deny));
        try {
            dir.SetAccessControl(acl);
            SetPath("AppDirectoryOverride",dir.FullName);
            Assert(!(bool)Static(Settings,"Save"),"read-only directory");
            Move(true);
            Check(File.Exists(home),"C non-writable portable directory escape");
        } finally {
            dir.SetAccessControl(original);
            SetPath("AppDirectoryOverride",".");
        }
        File.WriteAllText(home,"{}");
        Static(Settings,"Reload");
        Check(Location.ToString()=="UserProfile","C profile fallback");
        File.WriteAllText(local,"{\"Shortcuts\":{\"Open\":\"F1\",\"Previous\":\"F2\",\"Next\":\"F3\",\"ToggleZoom\":\"F4\",\"ToggleDetails\":\"F5\",\"OpenSettings\":\"F6\",\"Delete\":\"F7\"}}");
        Static(Settings,"Reload");
        Check(Location.ToString()=="AppDirectory" && Keys().Length==17 && Keys().Take(7).SequenceEqual(Enumerable.Range(1,7).Select(i=>"F"+i)) && Keys().Skip(7).All(string.IsNullOrEmpty),"C portable priority and v1 bindings",string.Join(",",Keys()));
        string Move(bool profile) {
            object[] args={Enum.ToObject(Location.GetType(),profile?1:0),null};
            Assert((bool)Static(Settings,"MigrateAndSave",args) && Equals(Location,args[0]),"migration");
            return (string)args[1];
        }
        Move(true);
        Assert(!File.Exists(local) && File.ReadAllText(home).Contains("SchemaVersion"),"forward");
        Move(false);
        Check(!File.Exists(home) && File.Exists(local) && !Directory.GetFiles(".","*.tmp").Any(),"C bidirectional migration");
        File.SetAttributes(local,FileAttributes.ReadOnly);
        try {
            Assert(!(bool)Static(Settings,"Save"),"readonly save");
            Check(!string.IsNullOrEmpty(Move(true)) && File.Exists(local) && File.Exists(home),"C read-only escape and old-file warning");
        } finally { File.SetAttributes(local,FileAttributes.Normal); }
        File.Delete(local);
        File.WriteAllText(home,"{\"Shortcuts\":{\"ToggleAnimationPlayback\":\"F8\"},\"Plugins\":{\"States\":{\"tinyviewer.system-commands\":false}}}");
        Static(Settings,"Reload");
    }

    static IReadOnlyList<PluginDescriptor> Entries => (IReadOnlyList<PluginDescriptor>)Call(Prop(win,"PluginSettingsHost"),"GetAllPlugins");
    static object Plugin(string dict,string id) => Prop(((IDictionary)Win(dict))["tinyviewer."+id],"Plugin");
    static void ButtonClick(string name) => Click((Button)Win(name));
    static void Menu(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    static bool KeyDown(Key key) {
        var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(win),Environment.TickCount,key)
            { RoutedEvent=Keyboard.PreviewKeyDownEvent };
        win.RaiseEvent(e);
        return e.Handled;
    }
    static void EditSettings(bool clear) {
        Exception error=null;
        win.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=Application.Current.Windows.OfType<Window>().Single(w=>w.Owner==win);
            try {
                ((RadioButton)Field(dialog,"NavShortcutsRadio")).IsChecked=true;
                var buttons=(Button[])Field(dialog,"keyButtons");
                Click(buttons[7]);
                var esc=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(dialog),Environment.TickCount,Key.Escape)
                    { RoutedEvent=Keyboard.PreviewKeyDownEvent };
                dialog.RaiseEvent(esc);
                Assert(esc.Handled && (int)Field(dialog,"recordingIndex")==-1 && dialog.IsVisible && !KeyDown(Key.F8),"recording priority");
                if(clear) {
                    Click(buttons[0]);
                    dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(dialog),Environment.TickCount,Key.F8)
                        { RoutedEvent=Keyboard.PreviewKeyDownEvent });
                    var banner=(FrameworkElement)Field(dialog,"ConflictBanner");
                    var scroll=(ScrollViewer)Field(dialog,"ContentScrollViewer");
                    Assert(banner.IsVisible && !scroll.IsAncestorOf(banner) && !((Button)Field(dialog,"SaveButton")).IsEnabled,
                        "conflict stays outside scroll area");
                    Click((Button)Field(dialog,"ClearAllButton"));
                    Assert(!banner.IsVisible && ((Button[])Field(dialog,"clearButtons")).All(b=>!b.IsVisible),"clear empty keys");
                    var current=(TextBlock)Field(dialog,"AboutConfigPathText");
                    string previous=current.Text;
                    ((RadioButton)Field(dialog,"AppDirectoryRadio")).IsChecked=true;
                    Check(current.Text==previous && current.Text!=((TextBox)Field(dialog,"ConfigPathText")).Text,
                        "C pinned conflict and active vs pending config path");
                } else {
                    var boxes=(IDictionary)Field(dialog,"pluginCheckBoxes");
                    Assert(boxes.Count==7,"plugin rows "+boxes.Count);
                    ((RadioButton)Field(dialog,"NavPluginsRadio")).IsChecked=true;
                    dialog.UpdateLayout();
                    var scroll=(ScrollViewer)Field(dialog,"ContentScrollViewer");
                    double extent=scroll.ExtentHeight;
                    var box=(CheckBox)boxes["tinyviewer.system-commands"];
                    box.IsChecked=true;
                    dialog.UpdateLayout();
                    Check(scroll.ExtentHeight==extent && ((TextBlock)Field(dialog,"FooterHintText")).Text.Contains("1"),
                        "E plugin edit does not resize list");
                }
                Click((Button)Field(dialog,"SaveButton"));
                Assert(!dialog.IsVisible,"settings save");
            } catch(Exception ex) { error=ex; dialog.Close(); }
        }));
        ButtonClick("SettingsButton");
        if(error!=null) throw error;
    }

    static void Plugins()
    {
        var entries=Entries;
        Check(entries.Count==7 && entries.Count(e=>e.Id=="tinyviewer.histogram" && !e.IsFromConfigDirectory)==1
            && entries.Count(e=>e.Id=="tinyviewer.palette" && !e.IsFromConfigDirectory && e.Enabled)==1
            && !entries.Single(e=>e.Id=="tinyviewer.system-commands").Enabled,"E dedup and persisted states");
        ButtonClick("InfoButton");
        var hist=Plugin("loadedDetailPanels","histogram");
        int CountOf(string key)=>(int)Prop(hist,key+"Computations");
        Wait(()=>CountOf("Completed")>0,"histogram");
        Check(((FrameworkElement)Prop(hist,"View")).IsVisible && Entries.Count(e=>e.Status==PluginStatus.Faulted && !string.IsNullOrEmpty(e.ErrorMessage))==2,
            "E visible histogram and fault isolation");
        ButtonClick("InfoButton");
        int n=CountOf("Started");
        Open("pics/a.ico");
        Assert((string)Prop(Image,"Format")=="ICO" && Render().PixelWidth>0,"ico render");
        Wait(()=>((Button)Win("NextButton")).IsEnabled,"tiff in directory");
        ButtonClick("NextButton");
        Ready("pics/b.tiff");
        Assert((string)Prop(Image,"Format")=="TIFF" && Pixel(Render(),24,24)[2]==18,"tiff render");
        Spin(180);
        Check(CountOf("Started")==n,"E ICO/TIFF navigation and hidden histogram idle");
        EditSettings(false);
        Check(((MenuItem)Win("ExternalToolsMenu")).Items.Count==2 && File.ReadAllText("profile/settings.json").Contains("\"tinyviewer.system-commands\": true"),"E settings enable live CLI");
        ButtonClick("InfoButton");
        Open("play.gif");
        Wait(()=> (int)Field(hist,"lastScheduledFrame")==0 && (long)Field(hist,"lastScheduledVersion")== (long)Win("imageVersionCounter"),"first histogram frame");
        n=CountOf("Started");
        Spin(720);
        Check(CountOf("Started")==n && (int)Win("animationFrame")>0,"E playing skips recomputation");
        Assert(KeyDown(Key.F8) && !(bool)Prop(win,"Playing"),"F8 pause");
        Wait(()=>(int)Field(hist,"lastScheduledFrame")== (int)Win("animationFrame"),"paused histogram");
        int completed=CountOf("Completed");
        Seek(6);
        Wait(()=>(int)Field(hist,"lastScheduledFrame")==6 && CountOf("Completed")>completed,"seek histogram");
        var snap=(ImageContextSnapshot)Call(win,"BuildImageContextSnapshot");
        Check(snap.IsAnimated && !snap.IsAnimationPlaying && snap.FrameCount==8 && snap.CurrentFrameIndex==6 &&
            snap.DisplayBitmap==Prop(canvas,"ActiveFrame"),"E paused frame snapshot");
        ButtonClick("InfoButton");
    }

    static AnimationControlBar Bar => (AnimationControlBar)Win("AnimationBar");
    static void BarClick(string name) => Click((Button)Field(Bar,name+"Button"));
    static void Seek(int index) {
        var slider=(Slider)Field(Bar,"ProgressSlider");
        Call(win,"SetScrubbing",true);
        slider.Value=index;
        Call(win,"SetScrubbing",false);
        Wait(()=>(int)Win("animationFrame")==index && !(bool)Win("framePumpRunning"),"seek "+index);
        var bitmap=(BitmapSource)Prop(canvas,"ActiveFrame");
        foreach(int x in new[]{-1,0,1})
        foreach(int y in new[]{-1,0,1}) {
            var pixel=Pixel(bitmap,x*bitmap.PixelWidth/3,y*bitmap.PixelHeight/3);
            Assert(Math.Abs(pixel[2]-20-index*6)<=2 && Math.Abs(pixel[1]-70)<=2 && Math.Abs(pixel[0]-150)<=2,"frame color "+index);
        }
    }
    static void AnimationTests() {
        foreach(string ext in new[]{"gif","webp"}) {
            Open("play."+ext);
            var menu=(MenuItem)Win("AnimationMenu");
            Assert(Bar.IsVisible && (bool)Prop(Animation,"IsCached") && menu.InputGestureText=="F8" &&
                Field(Bar,"PlayPauseButton") is Button b && b.ToolTip.ToString().Contains("F8"),"bar + hints");
            Spin(1500);
            Assert(Bar.Opacity>0.9,"early fade");
            Wait(()=>!Bar.IsHitTestVisible && Bar.Opacity==0,"fade",1500);
            Menu(menu);
            Spin(2280);
            Assert(Bar.IsHitTestVisible && !(bool)Prop(win,"Playing"),"paused pinned");
            Seek(2);
            BarClick("NextFrame");
            Wait(()=>(int)Win("animationFrame")==3,"next frame");
            BarClick("PrevFrame");
            Wait(()=>(int)Win("animationFrame")==2,"prev frame");
            var text=((TextBlock)Field(Bar,"ReadoutText")).Text;
            Assert(text=="3/8 · 0.4s/1.6s","readout "+text);
            var speeds=((ContextMenu)Prop(Bar,"SpeedMenu")).Items.Cast<MenuItem>().ToArray();
            Assert(speeds.Select(i=>(double)i.Tag).SequenceEqual(new[]{.25,.5,1,2,4}),"speeds");
            foreach(var item in speeds) {
                Menu(item);
                Assert((double)Win("playbackSpeed")== (double)item.Tag,"speed selection");
            }
            BarClick("PlayPause");
            Check((bool)Prop(win,"Playing"),"D "+ext+" fade, steps, seek, pinned, speed, readout");
            Open("sample.png");
            Check(!Bar.IsVisible && !menu.IsVisible && (double)Win("playbackSpeed")==1,"D static reset "+ext);
        }
        Open("once.gif");
        Wait(()=>(bool)Prop(win,"Completed"),"loop complete");
        BarClick("PlayPause");
        Wait(()=>(bool)Prop(win,"Playing") && (int)Win("animationFrame")==0,"replay");
        Check((int)Prop(Animation,"LoopCount")==1,"D finite loop replay");
        Open("large.gif");
        Assert(!(bool)Prop(Animation,"IsCached"),"stream");
        var random=new Random(2026);
        for(int i=0;i<20;i++) Seek(random.Next(16)+16*(1-i%2));
        for(int i=0;i<20;i++) {
            Call(win,"SetScrubbing",true);
            ((Slider)Field(Bar,"ProgressSlider")).Value=random.Next(16)+16*(1-i%2);
            Call(win,"SetScrubbing",false);
            Pump();
        }
        Seek(17);
        Pass("D 20 verified streaming seeks and 20 rapid seeks");
    }

    static void Tools() {
        EditSettings(true);
        Check(Keys().Length==17 && Keys().All(string.IsNullOrEmpty) && File.Exists("settings.json") && !File.Exists("profile/settings.json")
            && Entries.Count==5 && Entries.All(e=>e.Enabled),"C live migration, all keys cleared");
        ButtonClick("InfoButton");
        Wait(()=>(int)Prop(Plugin("loadedDetailPanels","histogram"),"CompletedComputations")>0,"remounted histogram");
        ButtonClick("InfoButton");
        Open("play.gif");
        Assert(!KeyDown(Key.F8) && ((MenuItem)Win("AnimationMenu")).InputGestureText=="","cleared hint");
        BarClick("PlayPause");
        Assert(!(bool)Prop(win,"Playing"),"mouse pause");
        foreach(int width in new[]{420,640,920,960}) {
            win.Width=width;
            Spin(100);
            foreach(string control in new[]{"OpenButton","PreviousButton","NextButton","FitButton","ActualButton","InfoButton","SettingsButton","DeleteButton"}) {
                var button=(Button)Win(control);
                var center=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),win);
                var hit=win.InputHitTest(center) as DependencyObject;
                Assert(button.IsVisible && hit!=null && (hit==button || button.IsAncestorOf(hit)),"hit "+control+" "+width);
            }
            Assert(((FrameworkElement)Win("CanvasToolOverflowButton")).IsVisible==(width<920),"fold "+width);
            if(width==420) {
                ButtonClick("InfoButton");
                Spin(120);
                var play=(Button)Field(Bar,"PlayPauseButton");
                var rect=play.TransformToAncestor(win).TransformBounds(new Rect(play.RenderSize));
                var slider=(Slider)Field(Bar,"ProgressSlider");
                Check(rect.Width>=28 && slider.ActualWidth>=48 && slider.TranslatePoint(new Point(),Bar).Y>play.TranslatePoint(new Point(),Bar).Y,
                    "D narrow playback controls with details open");
                ButtonClick("InfoButton");
            }
        }
        Pass("D cleared shortcuts toolbar hit tests");
        var popup=(ContextMenu)Win("PictureMenu");
        popup.IsOpen=true;
        Spin(100);
        foreach(string name in new[]{"OpenMenu","NextButtonMenu","PreviousButtonMenu","ZoomMenu","InfoMenu","SettingsMenu","DeleteMenu","AnimationMenu","ViewToolsMenu","ExternalToolsMenu"}) {
            var item=(MenuItem)Win(name);
            Assert(item.IsVisible && item.IsHitTestVisible && item.ActualHeight>0,name);
            if(item.HasItems) {
                item.IsSubmenuOpen=true;
                Spin(100);
                Assert(((MenuItem)item.Items[0]).IsVisible,name+" submenu");
                item.IsSubmenuOpen=false;
            }
        }
        popup.IsOpen=false;
        Open("sample.png");
        var menu=(MenuItem)Win("ViewToolsMenu");
        void Tool(string name) {
            var binding=((IEnumerable)Win("toolbarActionBindings")).Cast<object>().Single(o=>(string)Prop(o,"ActionId")==name);
            var item=(MenuItem)Prop(binding,"MenuItem");
            Assert(item.IsEnabled && menu.Items.Contains(item),name);
            Menu(item);
        }
        Tool("rotate-cw");
        Tool("flip-horizontal");
        Tool("eyedropper");
        var tools=Plugin("loadedCanvasTools","canvas-tools");
        var point=new Point(canvas.ActualWidth/2+24,canvas.ActualHeight/2+24);
        Call(win,"OnCanvasPointerToolMouseMove",point);
        string hex=(string)Prop(Prop(tools,"Overlay"),"CurrentHex");
        Assert(hex=="#FFA010","transformed sample "+hex);
        Call(win,"OnCanvasPointerToolMouseMove",new Point(point.X-48,point.Y-48));
        hex=(string)Prop(Prop(tools,"Overlay"),"CurrentHex");
        Check(hex=="#123456" && KeyDown(Key.Escape) && !(bool)Prop(canvas,"HasActivePointerTool"),"E transform and picker Esc "+hex);
        Tool("reset-transform");
        Open("transparent.png");
        Tool("rotate-cw");
        Tool("flip-vertical");
        Wait(()=>(bool)Prop(canvas,"IsAnimating")==false,"transform settle");
        var rendered=Render();
        var shades=Enumerable.Range(-40,80).Select(x=>Pixel(rendered,x,5)[0]).ToArray();
        Check(shades.Contains((byte)44) && shades.Contains((byte)55),"E transformed checkerboard");
        string path=Path.GetFullPath(@"中文 & 100% (file) !.png");
        var args=(string)Static(TypeOf("Plugins.CommandLineEscaper"),"BuildCommandArguments",new[]{"{file}"},path);
        using(var child=Process.Start(new ProcessStartInfo("Probe.exe","echo "+args){ UseShellExecute=false })) {
            Assert(child.WaitForExit(4000) && child.ExitCode==0 && File.ReadAllText("echo.txt")==path,"argv "+args);
        }
        Pass("D/E mouse entries and CLI argument roundtrip");
    }

    static void Decode(bool installed) {
        foreach(string ext in installed?new[]{"svg","heic","avif","dng"}:new[]{"svg","heic"}) {
            string path="sample."+ext;
            if(!installed) {
                Begin(path);
                Wait(()=>Text("Notice").Contains("未安装") && Text("Notice").Contains("TinyViewer-ExtraDecoders"),"missing "+ext);
                Check(Image==null,"F missing "+ext);
            } else {
                Open(path);
                var bitmap=Render();
                byte[] px=Pixel(bitmap,24,0);
                var rss=Process.GetCurrentProcess().WorkingSet64;
                Check(ext=="dng"?px[1]>Pixel(bitmap,-24,0)[1]+10:
                    Math.Abs(px[2]-18)<12 && Math.Abs(px[1]-52)<12 && Math.Abs(px[0]-86)<12,
                    "F rendered "+ext,new {rgb=string.Join(",",px.Reverse()),rss});
            }
        }
    }

    [STAThread] static int Main(string[] args) {
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        if(args[0]=="echo") { File.WriteAllText("echo.txt",args[1]); return args.Length==2?0:1; }
        bool extra=args[1]=="extra";
        try {
            SetPath("AppDirectoryOverride",".");
            SetPath("UserProfileDirectoryOverride","profile");
            using(var root=Registry.CurrentUser.CreateSubKey(args[0])) {
                if(!extra) { RegistryTests(root); Configure(); }
                else TypeOf("FileAssociation").GetProperty("Root",All).SetValue(null,root);
                var app=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
                app.InitializeComponent();
                app.DispatcherUnhandledException += (_,e)=> { Console.WriteLine(e.Exception); Environment.Exit(2); };

                win=new MainWindow {Width=960,Height=640};
                win.Show();
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(win.Dispatcher));
                canvas=(ImageCanvas)Win("Canvas");
                Open("sample.png");
                Render();
                Check((long)TypeOf("Plugins.PluginLoader").GetProperty("AssemblyLoadCount",All).GetValue(null)==0 &&
                    !AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name.StartsWith("TinyViewer.Plugin.")) && !Bar.IsVisible,"E lazy first render "+args[1]);
                if(!extra) { Plugins(); AnimationTests(); Tools(); }
                Decode(extra);
                win.Close();
                Spin(200);
            }
            return 0;
        } catch(Exception ex) { Console.WriteLine(ex);
            if(win!=null) foreach(var entry in Entries) Console.WriteLine(entry.Id+" "+entry.Status+" "+entry.ErrorMessage);
            return 1; }
        finally { File.WriteAllText(args[1]+".json",new JavaScriptSerializer().Serialize(checks)); }
    }
}

namespace Bad {
    public class Plugin : IDetailPanelPlugin {
        public string Id => "test.throw";
        public void Initialize(IPluginHostContext host) {}
        public DetailPanelSection CreateSection() => throw new InvalidOperationException("WP6 fault");
        public void OnImageContextChanged(ImageContextSnapshot snapshot,bool visible) {}
        public void Dispose() {}
    }
}
