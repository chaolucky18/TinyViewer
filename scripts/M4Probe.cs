using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyPicViewer;

class M4Runner
{
    [STAThread] static int Main(string[] args) => Probe.RunM4(args);
}

partial class Probe
{
    static void Save(string name, object data) =>
        File.WriteAllText(name+".json", new JavaScriptSerializer().Serialize(data));

    public static int RunM4(string[] args)
    {
        try
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            win = new MainWindow { Width=960, Height=640 };
            win.Show();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(win.Dispatcher));
            canvas = (ImageCanvas)Win("Canvas");
            Spin(100);
            if (args[0]=="release") ReleaseTest();
            else if (args[0]=="details") Details(args[1]);
            else if (args[0]=="motion") Motion();
            else MemoryCurve(args[0]);
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            checks.Add(new {name=args[0],status="failed",detail=e.ToString()});
            return 1;
        }
        finally
        {
            win?.Close();
            Save("checks",checks);
        }
    }

    static void MemoryCurve(string test)
    {
        var baseline=Sample(0);
        bool gif=test=="gif";
        var watch=Stopwatch.StartNew();
        Begin(gif ? "near/b.gif" : "color/0.webp");
        Wait(()=>Image!=null && Field(canvas,"activeFrame")!=null,"first frame");
        long firstMs=watch.ElapsedMilliseconds;
        watch.Restart();
        var anim=Animation;
        Assert((bool)Prop(anim,"IsCached") && (int)Prop(anim,"FrameCount")==120 &&
               (long)Prop(Image,"MemoryBytes")==60L*1024*1024,"cache mode");
        var samples=new List<object>();
        var active=canvas.GetType().GetField("activeFrame",All);
        object last=active.GetValue(canvas);
        int changes=0;
        for(int i=1;i<=30;i++)
        {
            int before=changes;
            Wait(()=>
            {
                object next=active.GetValue(canvas);
                if (next!=last && next!=null) { changes++; last=next; }
                return watch.ElapsedMilliseconds>=i*1000;
            },"sample");
            samples.Add(Sample(watch.ElapsedMilliseconds,changes));
            Assert(changes>before && Win("animationTimer")!=null,"stalled at "+i);
        }
        Assert(Cache.Count==0 && Win("prefetchRequest")==null,"cache budget");
        Assert(Field(anim,"source")==null && (int)Win("animationPlaysCompleted")>=2,"completed loops");
        Array cache=(Array)Field(anim,"cache");
        if (cache is not BitmapSource[])
        {
            int indexed=cache.Cast<object>().Count(f=>Field(f,"Palette")!=null);
            Assert(indexed==(gif ? 119 : 0),"palette count "+indexed);
            Assert(((WriteableBitmap[])Field(anim,"surfaces")).All(b=>b!=null),"two textures");
        }
        Save(test,new {firstMs,baseline,samples,changes,loops=Win("animationPlaysCompleted")});
    }

    static WeakReference PlaySet(string path)
    {
        Open(path);
        Wait(()=>Field(Animation,"source")==null && (int)Win("animationPlaysCompleted")>=1,"full playback",15000);
        Assert((bool)Prop(Animation,"IsCached"),"full cache");
        return new WeakReference(Field(Animation,"cache"));
    }

    static void ReleaseTest()
    {
        var baseline=Sample(0);
        var history=new List<object>();
        var refs=new List<WeakReference>();
        var timer=Stopwatch.StartNew();
        foreach(string path in new[]{"color/0.webp","near/b.gif","color/1.webp","color/2.webp"})
        {
            refs.Add(PlaySet(path));
            history.Add(new {path,sample=Sample(timer.ElapsedMilliseconds)});
        }
        Open("single/one.jpg");
        canvas.InvalidateVisual();
        win.UpdateLayout();
        Spin(150);
        var jpg=Sample(timer.ElapsedMilliseconds);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Spin(2000);
        var afterGc=Sample(timer.ElapsedMilliseconds);
        int live=refs.Count(r=>r.IsAlive);
        Save("release",new {baseline,history,jpg,afterGc,live});
        Assert(live==0 && Animation==null && Win("animationTimer")==null,"cache retained");
    }

    static partial void Details(string shortPath);
    static partial void Motion();
}
