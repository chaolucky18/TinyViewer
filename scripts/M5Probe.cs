using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyPicViewer;

class M5Runner
{
    [STAThread] static int Main(string[] args) => Probe.RunM5(args);
}

partial class Probe
{
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, int w, int l);
    static readonly List<double> timings = new();
    static readonly List<string> recycled = new();
    static readonly List<object> observations = new();
    static readonly StringWriter log = new();
    static readonly Stopwatch duration = new();
    static string Current => (string)Win("currentPath");
    static Button Remove => (Button)Win("DeleteButton");
    static MenuItem Menu => (MenuItem)Win("DeleteMenu");
    static string Full(string path) => Path.GetFullPath(path);
    static void Check(string name, Action test)
    {
        Console.WriteLine("Testing " + name);
        try { test(); Pass(name); }
        catch (Exception e)
        {
            Console.WriteLine(e);
            checks.Add(new { name,status="failed",detail=e.ToString() });
        }
    }

    static void KeyTo(Window dialog, int key)
    {
        IntPtr h = new WindowInteropHelper(dialog).Handle;
        // Enter/Esc close the modal HWND on key-down. Route key-up to the surviving owner.
        var up=key is 13 or 27 ? new WindowInteropHelper(win).Handle : h;
        Assert(PostMessage(h,0x100,key,1) && PostMessage(up,0x101,key,unchecked((int)0xC0000001)), "WM_KEY");
    }

    static RenderTargetBitmap Snapshot(FrameworkElement view)
    {
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(view);
        return bitmap;
    }

    static void Capture(Window dialog,string name)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Snapshot((FrameworkElement)dialog.Content)));
        using var file=File.Create("m5-delete-"+name+".png");
        encoder.Save(file);
    }

    static void Handoff(string path)
    {
        using var process=Process.Start(new ProcessStartInfo("TinyPicViewer.exe","\""+Full(path)+"\""){UseShellExecute=false});
        Wait(()=>process.HasExited,"second process");
        Assert(process.ExitCode==0 && (string)Win("deferredPath")==Full(path),"forward");
    }

    // Test the actual modal loop and WPF key handling without sending keys to unrelated apps.
    static string Delete(bool accept=true,bool menu=false,bool unsupported=false,bool handoff=false,
        string shot=null,string error=null,bool mayFail=false,Action duringError=null,bool fallback=false)
    {
        string path=Current;
        Assert(path.StartsWith(Environment.CurrentDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),
            "target outside test folder");
        string warning=null;
        int policyQueries=0;
        bool permanentShown=false;
        Window last=null;
        Exception problem=null;
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(45) };
        var timeout=Stopwatch.StartNew();
        timer.Tick+=(_,_)=>{
            var dialog=win.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            if(dialog==null) return;
            if(dialog==last && timeout.ElapsedMilliseconds<4000) return;
            timer.Stop();
            try
            {
                Assert(dialog!=last && (bool)Win("dialogOpen") && Current==path,"dialog target/key timeout");
                string message=((TextBlock)dialog.FindName("Message")).Text;
                Assert(((TextBlock)dialog.FindName("Target")).Text==Path.GetFileName(path),"filename");
                if(dialog.Title=="删除失败")
                {
                    warning=message;
                    if(shot=="error") Capture(dialog,shot);
                    duringError?.Invoke();
                    Assert(error!=null || mayFail,"unexpected: "+message);
                    KeyTo(dialog,27);
                }
                else
                {
                    Assert(last==null || (fallback && !permanentShown),"unexpected second prompt");
                    permanentShown=unsupported || (fallback && last!=null);
                    Assert(permanentShown ? message=="此位置不支持回收站，将永久删除，是否继续？" :
                        message.Contains("将移至回收站"),"prompt "+message);
                    Assert(File.Exists(path),"file lost before decision");
                    Assert(((Button)dialog.FindName("Confirm")).IsDefault && ((Button)dialog.FindName("Cancel")).IsCancel,"keys");
                    if(shot!=null && shot!="error") Capture(dialog,shot);
                    if(handoff)
                    {
                        foreach(var key in new[]{Key.Left,Key.Right})
                        {
                            KeyTo(dialog,KeyInterop.VirtualKeyFromKey(key));
                            win.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(win),0,key)
                                { RoutedEvent=Keyboard.PreviewKeyDownEvent });
                            Spin(35);
                            Assert(Current==path,"arrow changed target");
                        }
                        Handoff("照片 组/06.jpg");
                        Handoff("照片 组/03.jpg");
                        Assert(Current==path && dialog.IsVisible,"handoff changed target");
                    }
                    duration.Restart();
                    KeyTo(dialog,accept || (fallback && !permanentShown) ? 13 : 27);
                }
                last=dialog;
                timer.Start();
            }
            catch(Exception ex) { problem=ex; dialog.Close(); timer.Start(); }
        };
        timer.Start();
        try
        {
            if(unsupported || fallback)
                Call(win,"DeleteCurrentAsync",new Func<string,bool>(_=>fallback && ++policyQueries==1));
            else if(menu)
                Menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            else Click(Remove);
            Wait(()=>!(bool)Win("dialogOpen"),"close");
            if(problem!=null) throw problem;
            if(fallback) Assert(permanentShown && policyQueries==2,"second consent");
            Assert(last!=null && (error==null || warning?.Contains(error)==true),"missing dialog "+error+" "+warning);
            if(!accept || warning!=null)
                Assert(File.Exists(path) && (handoff || Current==path),"must retain");
            else
            {
                Assert(!File.Exists(path),"still exists");
                if(!permanentShown) recycled.Add(path);
            }
            return warning;
        }
        finally { timer.Stop(); }
    }

    static void Metadata()
    {
        var path=(TextBox)Win("PathValue");
        Assert(path.AllowDrop && path.IsReadOnly,"sidebar");
        var data=new DataObject(DataFormats.FileDrop,new[]{Full("照片 组/01.jpg")});
        var drop=(DragEventArgs)typeof(DragEventArgs).GetConstructors(All).Single(c=>c.GetParameters().Length==5)
            .Invoke(new object[]{data,DragDropKeyStates.None,DragDropEffects.Copy,path,new Point(5,5)});
        drop.RoutedEvent=DragDrop.PreviewDropEvent;
        path.RaiseEvent(drop);
        Ready("01.jpg");
        Wait(()=>Win("detailsRequest")==null,"EXIF");
        Assert(drop.Handled && path.Text==Current,"file drop");
        var camera=(IDictionary)((ItemsControl)Win("CameraRows")).ItemsSource;
        var gps=(IDictionary)((ItemsControl)Win("GpsRows")).ItemsSource;
        Assert((string)camera["相机型号"]=="NIKON Z 8" && (string)gps["纬度"]=="北纬 31.000000°",
            "EXIF "+camera["相机型号"]+" "+gps["纬度"]);
        string G(object raw,string direction="N") => (string)TypeOf("ImageDetails").GetMethod("Coordinate",All)
            .Invoke(null,new object[]{raw,direction,true});
        Assert(G(new uint[]{20,1,0,0,0,0})=="北纬 20.000000°" &&
            G(new ulong[]{0,0,0})=="无" && G(new uint[]{20,1,1,0,0,1})=="无" &&
            G(new ulong[]{1UL<<32,0,0},null)=="无","GPS invalid");
    }

    static void Measure()
    {
        Open("照片 组/03.jpg");
        for(int n=4;n<=8;n++)
        {
            string next=Full($"照片 组/{n:00}.jpg");
            Wait(()=>Cache.Contains(next),"prefetch");
            var cached=Prop(Cache[next],"Image");
            string old=Current;
            Delete();
            Ready(next);
            var pixel=Pixel(Snapshot(canvas),0,0);
            double elapsed=duration.Elapsed.TotalMilliseconds;
            timings.Add(elapsed);
            Assert(Current==next && Image==cached && !Cache.Contains(old) && Count=="3 / "+(13-n)
                && (int)Prop(Image,"Width")==3840 && Math.Abs(pixel[2]-n*22)<8,"successor/cache/pixel "+pixel[2]);
        }
        Assert(timings.Max()<=300,"maximum ms "+timings.Max());
    }

    static void MotionDelete()
    {
        Open("动画/play.gif");
        Wait(()=>(int)Win("animationFrame")>0,"play");
        var anim=Animation;
        var stream=(FileStream)Prop(Field(anim,"source"),"Stream");
        Assert(!(bool)Prop(anim,"IsCached") && stream.CanRead && (long)anim.GetType().GetField("CacheBudgetBytes",All).GetRawConstantValue()==60L*1024*1024,"stream");
        var frame=Field(canvas,"activeFrame");
        Call(canvas,"SetImage",Image,false);
        Assert(Field(canvas,"activeFrame")==frame && Call(anim,"ShowFirstFrame")==frame,"idempotent");
        using(var file=File.Open(Current,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            Delete(error:"占用",duringError:()=>Assert(!stream.CanRead && Win("animationTimer")==null,"release"));
            Wait(()=>Image!=null && Animation!=anim && (int)Win("animationFrame")>0,"resume");
        }
        stream=(FileStream)Prop(Field(Animation,"source"),"Stream");
        Delete();
        Assert(!stream.CanRead && Current==null,"closed");
    }

    public static int RunM5(string[] args)
    {
        using var mutex=new Mutex(true,@"Local\TinyPicViewer."+WindowsIdentity.GetCurrent().User.Value,out bool owns);
        if(!owns) throw new Exception("Close TinyPicViewer before verification");
        Trace.Listeners.Add(new TextWriterTraceListener(log));
        try
        {
            var app=new App { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            win=new MainWindow { Width=960, Height=640 };
            win.Show();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(win.Dispatcher));
            canvas=(ImageCanvas)Win("Canvas");
            Spin(120);
            Check("空状态和设置入口禁用",()=>{
                Assert(!Menu.IsEnabled && !Remove.IsEnabled && !Remove.Focusable &&
                    !((MenuItem)Win("SettingsMenu")).IsEnabled && !((Button)Win("SettingsButton")).IsEnabled,"empty");
                Click((Button)Win("InfoButton"));
            });
            Check("侧栏只读文本框拖放、WIC 相机去重、GPS 0/0 与无效值",Metadata);
            Check("右键与工具栏、Esc 保留原图、箭头屏蔽与两个真实进程转交",()=>{
                Open("照片 组/02.jpg");
                var image=Image;
                Assert(Menu.IsEnabled && Remove.IsEnabled && !Remove.Focusable && !Menu.Focusable && (string)Menu.Header=="删除当前图片"
                    && !((MenuItem)Win("SettingsMenu")).IsEnabled && !((Button)Win("SettingsButton")).IsEnabled,"enabled");
                Delete(false,menu:true,shot:"confirm");
                Assert(image==Image && Count=="2 / 10","Esc");
                Delete(false,handoff:true);
                Ready("03.jpg");
                Assert(Current==Full("照片 组/03.jpg"),"latest");
            });
            Check("Enter 删除中间图 3 / 10 → 3 / 9，五次预取命中与 4K 渲染 ≤300 ms",Measure);
            Check("最后一张循环至 1 / N",()=>{
                Open("照片 组/10.jpg");
                int count=((IList)Win("paths")).Count;
                Delete(menu:true);
                Ready("01.jpg");
                Assert(Count=="1 / "+(count-1),"wrap");
            });
            Check("仅剩一张回空、面板十项无残留",()=>{
                Open("单张/山景.jpg");
                Delete();
                var empty=(Button)Win("EmptyOpen");
                Assert(Current==null && Count=="" && Image==null && Cache.Count==0 && empty.IsVisible &&
                    (string)empty.Content=="拖入图片，或点击这里打开" && ((TextBox)Win("PathValue")).Text=="无"
                    && new[]{"CameraRows","GpsRows"}.SelectMany(k=>((IDictionary)((ItemsControl)Win(k)).ItemsSource)
                        .Values.Cast<string>()).Count(x=>x=="无")==9 && !Remove.IsEnabled && !Menu.IsEnabled,"empty");
            });
            Check("坏图仍可回收",()=>{
                Begin("损坏/bad.jpg");
                Wait(()=>Win("scanRequest")==null && (bool)Win("displayFinished"),"bad");
                Assert(Image==null && Remove.IsEnabled && Menu.IsEnabled,"bad menu");
                Delete();
                Assert(Current==null,"bad empty");
            });
            Check("模拟确认后回收能力变化，二次永久删除提示取消保留原图",()=>{
                Open("无回收站/海边.jpg");
                var original=Image;
                Delete(false,fallback:true);
                Assert(Image==original && Count=="1 / 1","second cancellation");
            });
            Check("UNC 判定和模拟无回收站取消、确认永久删除",()=>{
                var test=TypeOf("FileDeletion").GetMethod("CanRecycle",All);
                Assert(!(bool)test.Invoke(null,new object[]{@"\\server\share\file.jpg"}),"UNC");
                Open("无回收站/海边.jpg");
                var original=Image;
                Delete(false,unsupported:true,shot:"permanent");
                Assert(Image==original,"cancel");
                Delete(unsupported:true);
                Assert(Current==null,"permanent");
            });
            Check("独占锁失败原因、保留原图、释放后重试",()=>{
                Open("锁定/日落.jpg");
                var old=Image;
                using(var file=File.Open(Current,FileMode.Open,FileAccess.Read,FileShare.None))
                {
                    observations.Add(new { locked=Delete(error:"占用",shot:"error") });
                    Assert(Image==old && Count=="1 / 1","retained");
                }
                Delete();
                Assert(Current==null,"retry");
            });
            Check("流式 GIF 幂等、释放句柄、失败恢复及重试",MotionDelete);
            Check("全帧 GIF 独占锁阻止重读时保留画面",()=>{
                Open("缓存/small.gif");
                Wait(()=>Field(Animation,"source")==null && (int)Win("animationFrame")>0,"cached playback");
                object visible=null;
                using(var file=File.Open(Current,FileMode.Open,FileAccess.Read,FileShare.None))
                {
                    Delete(error:"占用",duringError:()=>visible=Field(canvas,"activeFrame"));
                    Wait(()=>((Task)Win("displayTask")).IsCompleted,"read denied");
                    Assert(visible!=null && Field(canvas,"activeFrame")==visible && Text("Notice").Contains("保留当前帧")
                        && Image!=null && Count=="1 / 1","keep visible");
                }
                Delete();
                Assert(Current==null,"cached retry");
            });
            Check("超长路径真实 Shell 结果",()=>{
                Open(args[0]);
                string path=Current;
                Assert(path.Length>260,"length");
                string reason=Delete(mayFail:true);
                observations.Add(new {longPathLength=path.Length,reason,recycled=reason==null});
                Assert(reason==null ? Current==null : reason.Contains("路径") && Image!=null,"long path");
            });
            Check("只读文件回收及永久删除属性保护",()=>{
                Open("只读/保留.jpg");
                string reason=Delete(unsupported:true,error:"只读");
                Assert(new FileInfo(Current).IsReadOnly,"readonly");
                Open("只读/照片.jpg");
                string shell=Delete(mayFail:true);
                observations.Add(new {readOnlyPermanent=reason,readOnlyRecycle=shell??"已移至回收站"});
                Assert(shell==null || shell.Contains("只读"),"read-only result");
            });
            Check("外部已删除时安全跳过",()=>{
                Open("外部/1.jpg");
                Assert(Current==Full("外部/1.jpg"),"external fixture");
                File.Delete(Current);
                Click(Remove);
                Ready("2.jpg");
                Assert(Count=="1 / 1","external");
            });
            return 0;
        }
        finally
        {
            win?.Close();
            File.WriteAllText("result.json",new JavaScriptSerializer().Serialize(new {
                checks, observations, timings, recycled, trace=log.ToString()
            }));
        }
    }
}
