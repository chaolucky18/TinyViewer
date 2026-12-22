using TinyPicViewer;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media.Imaging;

partial class Probe
{
    static readonly Process self = Process.GetCurrentProcess();
    static object Sample(long elapsedMs, int displayedChanges=0)
    {
        self.Refresh();
        return new {
            elapsedMs, displayedChanges, rss=self.WorkingSet64, privateBytes=self.PrivateMemorySize64,
            gen0=GC.CollectionCount(0), gen1=GC.CollectionCount(1), gen2=GC.CollectionCount(2),
            frame=(int)Win("animationFrame"), loops=(int)Win("animationPlaysCompleted")
        };
    }

    static int Curve(string ext)
    {
        var baseline=Sample(0);
        bool near=ext=="near";
        var start=Stopwatch.StartNew();
        Begin(near ? "near/b.gif" : "large/stream."+ext);
        Wait(()=>Image!=null && Field(canvas,"activeFrame")!=null,"first");
        long firstMs=start.ElapsedMilliseconds;
        var timer=Stopwatch.StartNew();
        int width=(int)Prop(Image,"DecodedWidth"), height=(int)Prop(Image,"DecodedHeight");
        int count=(int)Prop(Animation,"FrameCount");
        long estimated=(long)Prop(Image,"MemoryBytes");
        Assert((bool)Prop(Animation,"IsCached")==near && count==(near?120:18),"mode");
        var samples=new List<object>();
        // The loop count advances before the asynchronous rewind completes.
        // Count changes of the actual UI surface instead of combining counters.
        var active=canvas.GetType().GetField("activeFrame",All);
        object previous=active.GetValue(canvas);
        int changes=0;
        for(int i=1;i<=30;i++)
        {
            int last=changes;
            Wait(()=>
            {
                object next=active.GetValue(canvas);
                if (next!=null && next!=previous)
                {
                    changes++;
                    previous=next;
                }
                return timer.ElapsedMilliseconds>=i*1000;
            },"sample");
            samples.Add(Sample(timer.ElapsedMilliseconds,changes));
            Assert(Win("animationTimer")!=null && changes>last,$"playback stalled at {i}s, changes={changes}");
            if(i%5==0) Console.WriteLine(ext+" "+i+"s "+self.WorkingSet64+" changes "+changes);
        }
        previous=null;
        int previews=Cache.Count;
        if(near) Assert(previews==0 && Win("prefetchRequest")==null,"budget exhausted");
        Open("return/one.jpg");
        var switched=Stopwatch.StartNew();
        Spin(5000);
        var jpg5=Sample(switched.ElapsedMilliseconds);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Spin(500);
        var afterGc=Sample(switched.ElapsedMilliseconds);
        var data=new {ext, pid=self.Id, width,height,count,estimated,firstMs,previews,baseline,samples,jpg5,afterGc};
        File.WriteAllText(ext+".json",new JavaScriptSerializer().Serialize(data));
        win.Close();
        return 0;
    }

    static ManualResetEventSlim Block(Type type, string name)
    {
        var lane=type.GetField(name,All).GetValue(null);
        var run=lane.GetType().GetMethod("Run",All).MakeGenericMethod(typeof(int));
        var release=new ManualResetEventSlim();
        var started=new ManualResetEventSlim();
        Func<int> work=()=>{started.Set(); release.Wait(6000); return 0;};
        run.Invoke(lane,new object[]{work,CancellationToken.None,null});
        Wait(()=>started.IsSet,"block "+name);
        return release;
    }

    static void RevisionTests()
    {
        foreach (bool accepted in new[]{false,true})
        {
            using var cancel=new CancellationTokenSource();
            var preview=TypeOf("ImagePreview");
            var load=preview.GetMethod("Load",All);
            var pending=(Task)load.Invoke(null,new object[]{Path.GetFullPath("large/stream.gif"),
                new Size(800,480),cancel.Token,null,true,long.MaxValue,true});
            var registration=(CancellationTokenRegistration)preview.GetMethod("ReleaseIfAbandoned",All)
                .Invoke(null,new object[]{pending,cancel.Token});
            Wait(()=>pending.IsCompleted,"lane result");
            var decoded=Prop(Prop(pending,"Result"),"Image");
            var handle=(FileStream)Prop(Field(Prop(decoded,"Animation"),"source"),"Stream");
            if(accepted) registration.Dispose();
            cancel.Cancel();
            if(!accepted) Wait(()=>!handle.CanRead,"orphan close");
            Assert(handle.CanRead==accepted,"handoff ownership");
            registration.Dispose();
            ((IDisposable)decoded).Dispose();
        }
        Pass("后台任务完成后取消释放未接收流，注销后取消保留已移交流");

        var blocked=Block(TypeOf("AnimatedImage"),"FrameLane");
        Open("near/b.gif");
        var anim=Animation;
        var cache=(BitmapSource[])Field(anim,"cache");
        var stream=(FileStream)Prop(Field(anim,"source"),"Stream");
        Spin(180);
        Assert(cache.Length==120 && cache.Count(f=>f!=null)==1 && Field(canvas,"activeFrame")==cache[0] &&
            (bool)Win("animationAdvancing") && Cache.Count==0 && Win("prefetchRequest")==null,"frame zero");
        Assert((long)Prop(Image,"MemoryBytes")==60L*1024*1024,"reserve full cache");
        blocked.Set();
        var fill=Stopwatch.StartNew();
        Wait(()=>Field(anim,"source")==null && cache.All(f=>f!=null) && (int)Win("animationFrame")>0,"fill");
        Assert(!stream.CanRead,"closed after fill");
        var indexed=cache[60];
        Assert(indexed.Format==System.Windows.Media.PixelFormats.Indexed8,"lossless palette");
        var bgra=new FormatConvertedBitmap(indexed,System.Windows.Media.PixelFormats.Bgra32,null,0);
        var reference=File.ReadAllBytes("near/60.raw");
        var actualPixels=new byte[reference.Length];
        bgra.CopyPixels(actualPixels,512*4,0);
        Assert(actualPixels.SequenceEqual(reference),"indexed cache exact");
        Pass("索引缓存第 60 帧逐像素对照 Pillow");
        Pass("60 MiB GIF 阻塞补帧时首图已上画布，追帧等待，预取为零，解阻后补齐并关流",new {frames=cache.Length,fillAndAdvanceMs=fill.ElapsedMilliseconds});

        blocked=Block(TypeOf("AnimatedImage"),"FrameLane");
        Open("anim/play.GIF");
        stream=(FileStream)Prop(Field(Animation,"source"),"Stream");
        Spin(120);
        Open("large/stream.webp");
        Assert(!stream.CanRead,"pending fill released");
        blocked.Set();
        var foreground=Block(TypeOf("ImagePreview"),"ForegroundLane");
        var seen=new HashSet<BitmapSource>();
        for(int i=0;i<6;i++)
        {
            var before=Field(canvas,"activeFrame");
            Wait(()=>before!=Field(canvas,"activeFrame"),"independent frame");
            var frame=(BitmapSource)Field(canvas,"activeFrame");
            Assert(frame is WriteableBitmap && frame.Dispatcher==win.Dispatcher,"UI surface");
            seen.Add(frame);
        }
        Assert(seen.Count==2,"reuse surfaces");
        foreground.Set();
        Pass("取消待补帧立即关流，前台通道阻塞时流式动图连续推进，UI 双位图轮换");

        Open("opaque/clear.gif");
        var frames=(BitmapSource[])Field(Animation,"cache");
        Wait(()=>frames[1]!=null,"opaque disposal");
        byte[] expected=File.ReadAllBytes("opaque/expected.raw");
        byte[] actual=new byte[expected.Length];
        frames[1].CopyPixels(actual,32*4,0);
        Assert(actual.SequenceEqual(expected) && (bool)Prop(Animation,"HasAlpha"),"clear to transparent");
        Pass("GIF 不透明 disposal 2 后全画布 BGRA（含透明区 RGB）逐像素一致");

        Open("anim/play.WeBp");
        Assert((int)Call(Animation,"GetDelayMs",1)==100,"5 ms clamp");
        var matches=TypeOf("StaticImage").GetMethod("MatchesCanvas",All);
        bool Fits(int w,int h)=>(bool)matches.Invoke(null,new object[]{Prop(Image,"Bitmap"),w,h});
        Assert(Fits(480,240) && !Fits(481,240) && !Fits(480,241),"WebP fallback");
        Pass("WebP 5 ms 钳制为 100 ms，旧扩展尺寸不符降级判定（宽、高分别模拟）");

        var budget=typeof(MainWindow).GetMethod("PrefetchBudget",All);
        long Available(long used)=>(long)budget.Invoke(null,new object[]{new Size(2520,1241),used});
        long total=60L*1024*1024;
        Assert(Available(total-123456)==123456 && Available(total)==0 && Available(total+1)==0,"shared budget");
        Pass("预取扣除当前像素，预算用尽或超出时返回零");
    }
}
