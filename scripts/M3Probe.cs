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
using TinyPicViewer;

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
    static Type TypeOf(string name) => typeof(MainWindow).Assembly.GetType("TinyPicViewer." + name);
    static object Win(string name) => Field(win, name);
    static object Image => Win("currentImage");
    static object Animation => Prop(Image, "Animation");
    static string Text(string name) => ((TextBlock)win.FindName(name)).Text;
    static string FileName => Text("FileStatus");
    static string Count => Text("CountStatus");
    static IDictionary Cache => (IDictionary)Win("previews");
    static void Assert(bool ok, string label)
    {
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
    static void Step(int delta) => Call(win, "Navigate", delta);
    static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void KeyRight()
    {
        var ev = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win), Environment.TickCount, Key.Right)
            { RoutedEvent=Keyboard.PreviewKeyDownEvent };
        win.RaiseEvent(ev);
        Assert(ev.Handled, "key");
    }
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

    static void StaticTests()
    {
        foreach (string ext in new[]{"gif","webp"})
        {
            foreach (bool alpha in new[]{true,false})
            {
                Open("still/" + (alpha ? "alpha." : "solid.") + ext);
                Assert((bool)Prop(Image,"HasAlpha")==alpha && Animation==null &&
                    (string)Prop(Image,"Format")== (ext=="gif" ? "GIF" : "WebP"), "alpha");
                if (alpha)
                {
                    var target=Render();
                    Assert(Pixel(target,-68,-68)[0] is 197 or 233, "checkerboard");
                    canvas.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 2400)
                        { RoutedEvent=Mouse.MouseWheelEvent });
                    Assert((double)Prop(canvas,"Zoom")>8, "wheel");
                    canvas.GetType().GetField("offset",All).SetValue(canvas,new Vector(35,20));
                    Call(canvas,"UpdateView");
                    var moved=(Rect)Call(canvas,"ImageBounds");
                    Assert(Math.Abs(moved.X+moved.Width/2-canvas.ActualWidth/2-35)<1, "pan");
                    Click((Button)Win("FitButton"));
                    Assert((bool)Prop(canvas,"IsFit") && ((Vector)Field(canvas,"offset")).Length==0, "fit");
                }
            }
            Begin("bad/broken."+ext);
            Wait(()=>(bool)Win("displayFinished"), "bad");
            Assert(Image==null && Text("Notice").StartsWith("无法打开") && Text("DetailStatus")=="无", "corruption");
            Pass(ext+" 静态透明与不透明、棋盘格像素、滚轮缩放和平移边界、坏图提示",Text("Notice"));
        }
        Open("still/rotate.webp");
        var rotated=Render();
        Assert((int)Prop(Image,"Orientation")==6 && (int)Prop(Image,"Width")==90 &&
            Pixel(rotated,0,-30)[2]>240 && Pixel(rotated,0,30)[0]>240,"rotation");
        Pass("WebP EXIF 6 旋转后上下红蓝像素");
        int metadataErrors=0;
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> count=(_,e)=>
        {
            if ((e.Exception.StackTrace??"").Contains("GetOrientation")) Interlocked.Increment(ref metadataErrors);
        };
        AppDomain.CurrentDomain.FirstChanceException += count;
        Open("still/sample.BMP");
        AppDomain.CurrentDomain.FirstChanceException -= count;
        Assert(metadataErrors==0 && (int)Prop(Image,"Orientation")==1, "bmp");
        var data=new DataObject(DataFormats.FileDrop,new[]{"skip.txt",Path.GetFullPath("anim/play.WeBp")});
        var path=(string)typeof(MainWindow).GetMethod("GetDropPath", All).Invoke(null,new object[]{data});
        string filter=(string)TypeOf("ImageFiles").GetProperty("Filter",All).GetValue(null);
        Assert(path.EndsWith("WeBp") && filter.Contains("*.gif;*.webp"), "filter/drop");
        Pass("BMP 方向读取无异常、拖放路径选择与对话框筛选器");
    }

    static void AnimationTests()
    {
        foreach (string ext in new[]{"GIF","WeBp"})
        {
            var file="anim/play."+ext;
            Open(file);
            var anim=Animation;
            var frames=(BitmapSource[])Field(anim,"cache");
            Wait(()=>frames.All(f=>f!=null),"progressive fill");
            int[] delays=(int[])Field(anim,"delays");
            Assert(frames.Length==(ext=="GIF"?5:4) && (bool)Prop(anim,"HasAlpha") && (int)Prop(anim,"LoopCount")==2 &&
                delays.SequenceEqual(ext=="GIF" ? new[]{100,100,180,220,160} : new[]{100,100,180,220}) &&
                Text("DetailStatus").Contains(ext=="GIF"?"GIF（动图）":"WebP（动图）"), "metadata "+string.Join(",",delays));
            for(int i=0;i<frames.Length;i++)
            {
                var expected=File.ReadAllBytes(file+i+".raw");
                var actual=new byte[expected.Length];
                Assert(frames[i].IsFrozen && frames[i].PixelWidth==480 && frames[i].PixelHeight==240, "canvas");
                frames[i].CopyPixels(actual,480*4,0);
                for(int p=0;p<actual.Length;p+=4)
                {
                    if(actual[p+3]!=expected[p+3] || (expected[p+3]!=0 &&
                        (actual[p]!=expected[p] || actual[p+1]!=expected[p+1] || actual[p+2]!=expected[p+2])))
                        throw new Exception($"{ext} frame {i} pixel {p/4%480},{p/4/480}: {BitConverter.ToString(actual,p,4)} expected {BitConverter.ToString(expected,p,4)}");
                }
            }
            win.WindowState=WindowState.Minimized;
            Spin(80);
            var frozen=Field(canvas,"activeFrame");
            Spin(230);
            Assert((bool)Win("animationPaused") && frozen==Field(canvas,"activeFrame"), "pause");
            win.WindowState=WindowState.Normal;
            Wait(()=>frozen!=Field(canvas,"activeFrame"), "resume");
            Wait(()=>(int)Win("animationPlaysCompleted")==1, "loop");
            Wait(()=>Win("animationTimer")==null, "end");
            Assert(Field(canvas,"activeFrame")==frames.Last() && Win("upgradeState").ToString()=="Ready", "last frame");
            Pass(ext+" 局部帧逐像素对照 Pillow、延时钳制、暂停恢复、两轮后停留末帧",string.Join(",",delays));
        }
        Open("anim/play.GIF");
        Wait(()=>Cache.Contains(Path.GetFullPath("anim/play.WeBp")), "animated prefetch");
        var hit=Prop(Cache[Path.GetFullPath("anim/play.WeBp")],"Image");
        Step(1);
        Ready("play.WeBp");
        Assert(Image==hit && Win("animationTimer")!=null, "animation hit");
        Wait(()=>(int)Win("animationFrame")>0,"animation hit tick");
        Pass("预取动图命中后缓存仍可播放");
        Open("anim/once.gif");
        Assert((int)Prop(Animation,"LoopCount")==1,"default");
        Wait(()=>Win("animationTimer")==null,"once");
        Open("anim/clip.gif");
        Assert((int)Prop(Animation,"FrameCount")==6 && (int)Prop(Image,"Width")==480,"clip");
        Pass("GIF 缺省一轮、越界局部帧 disposal 3 裁剪");
        foreach (string ext in new[]{"gif","webp"})
        {
            string file="large/stream."+ext;
            Open(file);
            var anim=Animation;
            var stream=(FileStream)Prop(Field(anim,"source"),"Stream");
            Assert(!(bool)Prop(anim,"IsCached") && (int)Prop(anim,"LoopCount")==0 &&
                (int)Prop(Image,"DecodedWidth")<1280 && Text("DetailStatus").StartsWith("1280 × 800"),"stream");
            Wait(()=>(int)Win("animationFrame")==9,"stream advancing");
            var frame=(BitmapSource)Field(canvas,"activeFrame");
            Assert(frame.PixelWidth==(int)Prop(Image,"DecodedWidth") && frame.PixelHeight==(int)Prop(Image,"DecodedHeight")
                && Math.Abs(Pixel(frame,0,0)[2]-108)<=2, "scaled pixels");
            Wait(()=>(int)Win("animationPlaysCompleted")>0 && (int)Win("animationFrame")==0,"rewind");
            Assert(Pixel((BitmapSource)Field(canvas,"activeFrame"),0,0)[2]<2, "rewound pixel");
            // Start a real asynchronous tick without pumping the dispatcher until after cancellation.
            Call(win,"OnAnimationTick",Win("animationTimer"),EventArgs.Empty);
            Step(1);
            Assert(Win("animationTimer")==null,"timer stop");
            Wait(()=>!stream.CanRead,"stream release");
            Open("single/one.jpg");
            Pass(ext+" 超过 60 MiB 按帧解码、缩小、回绕像素、切换释放",new {frame.PixelWidth, frame.PixelHeight});
        }
    }

    static void Navigation(string shortPath)
    {
        Begin("sort/2.jpg");
        Assert(Count=="– / –","scanning");
        Ready("2.jpg");
        Assert(Count=="1 / 3" && Text("DetailStatus").Contains("3840 × 2160") &&
            Text("DetailStatus").Contains("修改于") && Text("ZoomStatus").Contains("%"),"status");
        foreach(string name in new[]{"OpenButton","PreviousButton","NextButton","InfoButton","SettingsButton","DeleteButton","FitButton","ActualButton"})
            Assert(!((Button)Win(name)).Focusable,"focus "+name);
        foreach(string name in new[]{"InfoButton","SettingsButton","DeleteButton"})
            Assert(!((Button)Win(name)).IsEnabled, name);
        Assert(((Button)Win("EmptyOpen")).Focusable,"empty focus");
        Click((Button)Win("PreviousButton"));
        Ready("中文 照片.jPeG");
        var arrows=((Grid)Win("Viewport")).Children.OfType<Button>().Where(b=>b!=(Button)Win("EmptyOpen")).ToArray();
        Assert(arrows.Length==2 && arrows.All(b=>!b.Focusable), "arrows");
        Click(arrows[1]);
        Ready("2.jpg");
        var menu=(ContextMenu)Win("PictureMenu");
        menu.IsOpen=true;
        Pump();
        ((MenuItem)menu.Items[3]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen=false;
        Ready("10.JPG");
        Assert(Count=="2 / 3","sort");
        Pass("扫描占位、自然排序、隐藏和系统过滤、状态栏、工具栏及悬停箭头点击、右键菜单、焦点和禁用项");
        Open("sort/hidden.jpg");
        Assert(Count.EndsWith("/ 4"),"explicit hidden");
        Begin(shortPath);
        Ready("Long file name.jpg");
        Assert(FileName=="Long file name.jpg" && Count=="1 / 2","short");
        Open(File.ReadAllText("long.txt"));
        Step(1);
        Ready("2.jpg");
        Pass("显式隐藏文件保留、真实 8.3 短路径展开、超过 260 字符路径浏览");
        Open("changes/2.jpg");
        File.Move("changes/2.jpg","changes/2.old"+Guid.NewGuid());
        File.Move("changes/3.jpg","changes/3.old"+Guid.NewGuid());
        Step(1);
        Ready("4.jpg");
        Assert(Count=="2 / 3","skip");
        Open("single/one.jpg");
        object request=Win("imageRequest");
        KeyRight();
        Assert(request==Win("imageRequest"),"singleton");
        File.Move("single/one.jpg","single/one.old"+Guid.NewGuid());
        Step(1);
        Assert(Image==null && Field(canvas,"activeFrame")==null && Count=="","empty");
        Pass("失效文件跳过、单图无重解、全部失效清空");
        Open("sort/2.jpg");
        win.WindowState=WindowState.Maximized;
        Spin(250);
        Wait(()=>Cache.Count==2 && Win("upgradeState").ToString()=="Ready","max cache");
        var size=(Size)Prop(canvas,"PreviewSize");
        long used=(long)Prop(Image,"MemoryBytes");
        long budget=Math.Min(60L*1024*1024-used,Math.Max(12582912,(long)size.Width*(long)size.Height*8));
        long bytes=Cache.Values.Cast<object>().Sum(v=>(long)Prop(Prop(v,"Image"),"MemoryBytes"));
        object cached=Prop(Cache[Path.GetFullPath("sort/10.JPG")],"Image");
        KeyRight();
        Ready("10.JPG");
        Assert(cached==Image && bytes<=budget && bytes>0, "hit");
        Wait(()=>Cache.Count==2,"max reverse");
        var reverse=Prop(Cache[Path.GetFullPath("sort/2.jpg")],"Image");
        Step(-1);
        Ready("2.jpg");
        Assert(reverse==Image,"reverse hit");
        Pass("最大化 4K 两侧预取、正反向缓存对象命中",new {size.Width,size.Height,used,budget,bytes});
        Step(1);
        Ready("10.JPG");
        Click((Button)Win("ActualButton"));
        Wait(()=>(int)Prop(Image,"DecodedWidth")==3840,"upgrade");
        win.WindowState=WindowState.Normal;
        Spin(150);
        Pass("JPG 100% 原图升级");
    }

    static void Lane(bool background)
    {
        object lane=TypeOf("ImagePreview").GetField(background?"BackgroundLane":"ForegroundLane",All).GetValue(null);
        var run=lane.GetType().GetMethod("Run",All).MakeGenericMethod(typeof(int));
        Task<int> Queue(Func<int> job) => (Task<int>)run.Invoke(lane,new object[]{job,CancellationToken.None,null});
        var release=new ManualResetEventSlim();
        int active=0, peak=0, started=0;
        int Job(int id)
        {
            Interlocked.Increment(ref started);
            int now=Interlocked.Increment(ref active);
            peak=Math.Max(now,peak);
            if (background && Thread.CurrentThread.Priority!=ThreadPriority.BelowNormal) throw new Exception("priority");
            if (id==0) release.Wait(3000);
            Interlocked.Decrement(ref active);
            return id;
        }
        var first=Queue(()=>Job(0));
        Wait(()=>active==1,"worker");
        var tasks=Enumerable.Range(1,15).Select(i=>Queue(()=>Job(i))).ToArray();
        Assert(tasks.Take(14).All(t=>t.IsFaulted && t.Exception.InnerException.GetType()==TypeOf("DecodeSupersededException")) && !tasks.Last().IsCompleted,"pending");
        release.Set();
        Assert(first.Result==0 && tasks.Last().Result==15 && peak==1 && started==2, "bounded");
        Pass((background?"低优先级后台":"前台")+" 16 个任务只执行首尾、至多一个运行",new {peak,started});
        if(background) return;
        Wait(()=>Cache.Count==2,"previews");
        var old=Field(canvas,"activeFrame");
        release.Reset();
        var blocked=Queue(()=>Job(0));
        Wait(()=>active==1,"block");
        KeyRight();
        Spin(85);
        Assert(old==Field(canvas,"activeFrame") && !((Border)Win("NoticeHost")).IsVisible, "old retained");
        Wait(()=>((Border)Win("NoticeHost")).IsVisible,"loading");
        Assert(Text("Notice")=="加载中" && old==Field(canvas,"activeFrame"),"capsule");
        var clock=Stopwatch.StartNew();
        for(int i=0;i<12;i++)
        {
            KeyRight();
            Wait(()=>clock.ElapsedMilliseconds>=(i+1)*33,"key delay");
            Assert(Field(lane,"pending")!=null && Field(canvas,"activeFrame")==old,"pending newest");
        }
        release.Set();
        Ready("中文 照片.jPeG");
        Assert(!((Border)Win("NoticeHost")).IsVisible && Count=="3 / 3","last");
        Pass("阻塞前台，缓存命中等待保留旧画面、延迟提示、33 ms 连发方向键只展示末项", clock.ElapsedMilliseconds);
    }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            var app=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.InitializeComponent();
            win=new MainWindow {Width=960,Height=640};
            win.Show();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(win.Dispatcher));
            canvas=(ImageCanvas)Win("Canvas");
            Spin(100);
#if M3R
            if (args[0]=="curve") return Curve(args[1]);
            RevisionTests();
#endif
            StaticTests();
            AnimationTests();
            Navigation(args[0]);
            Lane(false);
            Lane(true);
            var decode=TypeOf("StaticImage").GetMethod("Decode",All);
            using (var cancel=new CancellationTokenSource())
            {
                var decoded=decode.Invoke(null,new object[]{Path.GetFullPath("large/stream.gif"),800d,480d,cancel.Token,long.MaxValue,true});
                var handle=(FileStream)Prop(Field(Prop(decoded,"Animation"),"source"),"Stream");
                cancel.Cancel();
                Assert(handle.CanRead,"premature close");
                ((IDisposable)decoded).Dispose();
                Assert(!handle.CanRead,"release");
                Pass("流式首帧移交后取消不关流，持有方释放时关流");
            }
            Open("large/stream.gif");
            var stream=(FileStream)Prop(Field(Animation,"source"),"Stream");
            win.Close();
            Wait(()=>!stream.CanRead, "release on close");
            Assert(!stream.CanRead && Win("animationTimer")==null && Cache.Count==0,"close");
            Pass("窗口关闭释放流、计时器和预取缓存");
            return 0;
        }
        catch(Exception e)
        {
            Console.WriteLine(e);
            checks.Add(new { name="probe",status="failed",detail=e.ToString() });
            return 1;
        }
        finally
        {
            File.WriteAllText("probe.json",new JavaScriptSerializer().Serialize(checks));
        }
    }
}
