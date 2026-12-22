using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyPicViewer;

partial class Probe
{
    static IEnumerable<TextBox> Boxes(DependencyObject node)
    {
        if (node is TextBox box) yield return box;
        else for (int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach (var child in Boxes(VisualTreeHelper.GetChild(node,i))) yield return child;
    }

    static TextBox PathBox => (TextBox)Win("PathValue");
    static Border Panel => (Border)Win("DetailsPanel");
    static void Settled()
    {
        Wait(()=>Win("detailsRequest")==null && Win("scanRequest")==null && (bool)Win("displayFinished"),"settled");
        win.UpdateLayout();
    }

    static string[] Values()
    {
        win.UpdateLayout();
        var boxes=Boxes(Panel).ToArray();
        Assert(boxes.Length==10 && boxes.All(b=>b.IsReadOnly && b.TextWrapping==TextWrapping.Wrap),"read-only fields "+boxes.Length);
        return boxes.Skip(1).Select(b=>b.Text).ToArray();
    }

    static void Missing(string path)
    {
        Assert(PathBox.Text==(path==null?"无":Path.GetFullPath(path)) && Values().All(s=>s=="无"),"missing "+path+" "+PathBox.Text);
    }

    static void Shot(string name)
    {
        Spin(150);
        var root=(FrameworkElement)win.Content;
        var target=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        var background=new DrawingVisual();
        using(var dc=background.RenderOpen()) dc.DrawRectangle(win.Background,null,new Rect(root.RenderSize));
        target.Render(background);
        target.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var output=File.Create("../m4-details"+name+".png");
        encoder.Save(output);
    }

    static void Metadata(string path,bool north)
    {
        Open(path);
        Settled();
        string[] expected={"2024-02-29 17:08:09",north?"Canon EOS R5":"Canon EOS R6","RF50mm F1.8 STM","50 mm",
            "f/2.8",north?"1/250 s":"2 s","ISO 400",north?"北纬 31.230416°":"南纬 31.230416°",
            north?"东经 121.473701°":"西经 121.473701°"};
        string[] actual=Values();
        Assert(PathBox.Text==Path.GetFullPath(path) && actual.SequenceEqual(expected),"fields "+string.Join("|",actual));
        using var stream=File.OpenRead(path);
        var meta=(BitmapMetadata)BitmapDecoder.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.None).Frames[0].Metadata;
        string root=path.EndsWith(".webp")?"/ifd":"/app1/ifd";
        var lat=(ulong[])meta.GetQuery(root+"/gps/{ushort=2}");
        var aperture=(ulong)meta.GetQuery(root+"/exif/{ushort=33437}");
        Assert((uint)lat[0]==31 && (lat[0]>>32)==1 && (uint)lat[2]==30936 && (lat[2]>>32)==625 &&
               (uint)aperture==14 && (aperture>>32)==5,"WIC packed rational");
        Pass(path+" WIC 高低位与面板精确值",new {root,lat,aperture,actual});
    }

    static partial void Details(string shortPath)
    {
        const string ne="照片 样本/夕照 NE.jpg", sw="照片 样本/夕照 SW.jpg", webp="照片 样本/山景.webp";
        win.Width=1120;
        win.Height=820;
        Spin(80);
        var info=(Button)Win("InfoButton");
        var close=(Button)Win("CloseInfoButton");
        var menu=(ContextMenu)Win("PictureMenu");
        var item=(MenuItem)Win("InfoMenu");
        Assert(!Panel.IsVisible && info.IsEnabled && !info.Focusable && !close.Focusable &&
            AutomationProperties.GetName(close)=="关闭详细信息面板" && item.IsEnabled,"controls");
        Assert(!((Button)Win("SettingsButton")).IsEnabled && !((Button)Win("DeleteButton")).IsEnabled &&
            menu.Items.OfType<MenuItem>().Count(m=>!m.IsEnabled && (m.Header as string is "进入设置" or "删除当前图片"))==2,"disabled");
        Click(info);
        Spin(80);
        Assert(Panel.IsVisible && (string)info.Tag=="Selected","selected");
        Missing(null);
        Shot("-empty");
        Click(close);
        Spin(60);
        Assert(!Panel.IsVisible && info.Tag==null,"close");
        Pass("工具栏、关闭按钮、焦点与选中态、设置和删除禁用、空状态");
        Open(ne);
        Spin(120);
        double full=canvas.ActualWidth, zoom=(double)Prop(canvas,"Zoom");
        void MenuClick()
        {
            menu.PlacementTarget=canvas;
            menu.IsOpen=true;
            Spin(80);
            Assert(item.IsVisible && item.IsEnabled,"menu open");
            typeof(MenuItem).GetMethod("OnClick",All).Invoke(item,null);
            Wait(()=>!menu.IsOpen,"menu dismissed");
            Spin(100);
        }
        MenuClick();
        Settled();
        var rect=(Rect)Call(canvas,"ImageBounds");
        Assert(Panel.IsVisible && Math.Abs(Panel.ActualWidth-296)<1 && Math.Abs(full-canvas.ActualWidth-296)<1 &&
               (double)Prop(canvas,"Zoom")<zoom && Math.Abs(rect.X+rect.Width/2-canvas.ActualWidth/2)<1 &&
               Math.Abs(rect.Y+rect.Height/2-canvas.ActualHeight/2)<1,"dock and fit");
        MenuClick();
        Assert(!Panel.IsVisible && canvas.ActualWidth==full && (double)Prop(canvas,"Zoom")==zoom,"restore");
        Pass("右键菜单开合，画布收窄 296、缩放居中及恢复");
        Click(info);
        Metadata(ne,true);
        Shot("");
        Metadata(sw,false);
        Metadata(webp,false);
        Open("xmp.jpg");
        Settled();
        Assert(Values().SequenceEqual(new[]{"2024-02-29 10:04:05","Nikon Z 8","无","无","f/2.8","无",
               "ISO 640","北纬 31.230416°","东经 121.473701°"}),"XMP "+string.Join("|",Values()));
        Pass("仅 XMP 的相机、日期、光圈、ISO 序列、两种坐标格式");
        var coordinate=TypeOf("ImageDetails").GetMethod("Coordinate",All);
        string FromPairs(uint[] pairs)=>(string)coordinate.Invoke(null,new object[]{pairs,"N",true});
        Assert(FromPairs(new uint[]{31,1,13,1,30936,625})=="北纬 31.230416°" &&
            FromPairs(new uint[]{31,1,13})=="无" && FromPairs(new uint[]{31,1,13,0,1,1})=="无","uint pairs");
        Pass("UInt32 成对有理数、截断数组与零分母");
        foreach(string path in new[]{"still/a.png","still/sample.BMP","still/solid.gif","single/one.jpg","anim/play.WeBp"})
        {
            Open(path);
            Settled();
            Missing(path);
            Pass(path+" 缺失字段");
        }
        foreach(string path in new[]{"照片 样本/invalid.jpg","照片 样本/range.webp"})
        {
            Open(path);
            Settled();
            string[] values=Values();
            Assert(values[7]=="无" && values[8]=="无" && values[6]=="ISO 400" &&
                (!path.Contains("invalid") || (values[0]=="无" && values[4]=="无")),"invalid "+string.Join("|",values));
            Pass(path+" 非法元数据逐项回退",values);
        }
        Begin("prefetch/1.jpg");
        Settled();
        Missing("prefetch/1.jpg");
        Assert(Image==null && Text("Notice").StartsWith("无法打开"),"broken");
        string neighbor=Path.GetFullPath("prefetch/2.jpg");
        Wait(()=>Cache.Contains(neighbor),"bad prefetch");
        object hit=Prop(Cache[neighbor],"Image");
        Step(1);
        Settled();
        Assert(Image==hit,"bad hit");
        Pass("坏图路径保留，预取相邻 JPG 并命中同一实例");

        string longName=File.ReadAllText("long.txt");
        Begin(@"\\?\"+longName);
        Settled();
        Missing(longName);
        string copied=null;
        // Capture the actual Copy payload without replacing the user's clipboard.
        DataObject.AddCopyingHandler(PathBox,(_,e)=>{ copied=(string)e.DataObject.GetData(DataFormats.UnicodeText); e.CancelCommand(); });
        PathBox.Focus();
        PathBox.SelectAll();
        PathBox.Copy();
        Assert(Image!=null && longName.Length>260 && PathBox.LineCount>=3 && PathBox.SelectedText==longName && copied==longName,
               "copy wrap "+PathBox.LineCount+" "+copied);
        Pass("超长路径去前缀、自动换行、全选复制负载",new {longName.Length,PathBox.LineCount});
        Begin(shortPath);
        Settled();
        Assert(Image!=null && PathBox.Text.EndsWith("Long file name.jpg") && !PathBox.Text.Contains("~"),"8.3");
        Pass("真实 8.3 路径展开");
        var data=new DataObject(DataFormats.FileDrop,new[]{"skip.txt",Path.GetFullPath(sw)});
        var drop=(DragEventArgs)typeof(DragEventArgs).GetConstructors(All).Single(c=>c.GetParameters().Length==5)
            .Invoke(new object[]{data,DragDropKeyStates.None,DragDropEffects.Copy,canvas,new Point(20,20)});
        drop.RoutedEvent=DragDrop.PreviewDropEvent;
        canvas.RaiseEvent(drop);
        Settled();
        Assert(drop.Handled && PathBox.Text==Path.GetFullPath(sw) && Values()[7].StartsWith("南纬"),"drop");
        Pass("FileDrop 数据经画布路由事件更新中文空格路径及详情");
        win.Width=420;
        win.Height=300;
        Spin(180);
        Click(close);
        Spin(60);
        Click(info);
        Settled();
        Assert(Math.Abs(win.ActualWidth-420)<1 && canvas.ActualWidth>=160 && Panel.ActualWidth>=190 &&
               close.IsVisible && ((ScrollViewer)Win("DetailsScroll")).ScrollableHeight>0 &&
               Panel.ActualWidth+canvas.ActualWidth<=((FrameworkElement)win.Content).ActualWidth+1,"narrow");
        Pass("420 × 300 展开后并排可滚动",new {canvas.ActualWidth,panel=Panel.ActualWidth});
        win.Width=960;
        win.Height=640;
        Spin(100);
        var lane=Win("detailsLane");
        var release=new ManualResetEventSlim();
        var started=new ManualResetEventSlim();
        Func<int> work=()=>{started.Set();release.Wait(8000);return 0;};
        lane.GetType().GetMethod("Run",All).MakeGenericMethod(typeof(int)).Invoke(lane,new object[]{work,CancellationToken.None,null});
        Wait(()=>started.IsSet,"block details");
        Open(ne);
        var token=((CancellationTokenSource)Win("detailsRequest")).Token;
        Open("still/a.png");
        Assert(token.IsCancellationRequested,"old details cancelled");
        Missing("still/a.png");
        release.Set();
        Settled();
        for(int i=0;i<24;i++)
        {
            Begin(i%2==0 ? webp : "still/a.png");
            Spin(9);
            if(i%2==1) Missing("still/a.png");
        }
        Settled();
        Spin(200);
        Missing("still/a.png");
        Metadata(ne,true);
        Pass("阻塞详情不阻塞前台，取消旧令牌，连续 24 次切换无串图");
    }
}


partial class Probe
{
    static BitmapSource Active => (BitmapSource)Field(canvas,"activeFrame");

    static void CompareFrame(string path, int width, bool exactAlpha=false)
    {
        var expected=File.ReadAllBytes(path);
        var pixels=new byte[expected.Length];
        Active.CopyPixels(pixels,width*4,0);
        for(int p=0;p<pixels.Length;p++)
            if(pixels[p]!=expected[p] && (exactAlpha || p%4==3 || expected[p|3]!=0))
                throw new Exception(path+" channel "+p+" mismatch "+pixels[p]+" vs "+expected[p]);
    }

    static partial void Motion()
    {
        StaticTests();
        var blocked=Block(TypeOf("AnimatedImage"),"FrameLane");
        Open("near/b.gif");
        var anim=Animation;
        var stream=(FileStream)Prop(Field(anim,"source"),"Stream");
        var cache=(Array)Field(anim,"cache");
        Spin(160);
        Assert(cache.Cast<object>().Count(f=>f!=null)==1 && Active is WriteableBitmap &&
            (bool)Field(anim,"leased") && (bool)Win("animationAdvancing") && Cache.Count==0,"progressive first");
        var first=Active;
        blocked.Set();
        Wait(()=>Field(anim,"source")==null && (int)Win("animationFrame")>0,"fill");
        Assert(!stream.CanRead && cache.Cast<object>().All(f=>f!=null),"cache close");
        Wait(()=>(int)Win("animationFrame")==60,"indexed frame");
        Assert(Active==first && Field(cache.GetValue(60),"Palette")!=null,"surface reuse");
        CompareFrame("near/60.raw",512,true);
        Pass("阻塞补帧仍立即呈现首帧，等待时保持租用，补齐关流，索引第 60 帧与 Pillow 一致");

        foreach(string ext in new[]{"GIF","WeBp"})
        {
            string path="anim/play."+ext;
            Open(path);
            int[] delays=(int[])Field(Animation,"delays");
            Assert((int)Prop(Animation,"LoopCount")==2 &&
                delays.SequenceEqual(ext=="GIF"?new[]{100,100,180,220,160}:new[]{100,100,180,220}),"delays");
            var frames=new HashSet<BitmapSource>();
            for(int i=0;i<delays.Length;i++)
            {
                Wait(()=>(int)Win("animationFrame")==i,"frame "+i);
                Assert(Active is WriteableBitmap && Active.Dispatcher==win.Dispatcher,"UI surface");
                frames.Add(Active);
                CompareFrame(path+i+".raw",480);
            }
            Assert(frames.Count==2 && (bool)Prop(Animation,"HasAlpha"),"two surfaces");
            var corner=Pixel(Render(),-230,-110);
            Assert(corner[0] is 197 or 233,"animated checkerboard");
            win.WindowState=WindowState.Minimized;
            Spin(100);
            var paused=Active;
            Spin(250);
            Assert((bool)Win("animationPaused") && paused==Active,"pause");
            win.WindowState=WindowState.Normal;
            Wait(()=>Active!=paused,"resume");
            Wait(()=>Win("animationTimer")==null,"end");
            CompareFrame(path+(delays.Length-1)+".raw",480);
            Pass(ext+" 全帧对照 Pillow、棋盘格、两张 UI 位图轮换、延时、暂停恢复与末帧");
        }
        Open("opaque/clear.gif");
        Wait(()=>(int)Win("animationFrame")==1,"clear");
        CompareFrame("opaque/expected.raw",32,true);
        Open("opaque/partial.gif");
        Assert(Pixel(Active,20,10)[3]==0 && Pixel(Active,-15,-10)[3]==255,"partial alpha");
        Pass("不透明 disposal 2 清透明，局部首帧之外初始透明");

        blocked=Block(TypeOf("AnimatedImage"),"FrameLane");
        Open("near/b.gif");
        stream=(FileStream)Prop(Field(Animation,"source"),"Stream");
        Spin(120);
        Open("single/one.jpg");
        Assert(!stream.CanRead,"cancel pending");
        blocked.Set();
        Pass("追帧期间切图立即释放待填充流");
        foreach(string ext in new[]{"gif","webp"})
        {
            Open("large/stream."+ext);
            var handle=(FileStream)Prop(Field(Animation,"source"),"Stream");
            Assert(!(bool)Prop(Animation,"IsCached") && Active.PixelWidth<1280,"stream");
            var seen=new HashSet<BitmapSource>{Active};
            var foreground=Block(TypeOf("ImagePreview"),"ForegroundLane");
            for(int i=1;i<=9;i++)
            {
                Wait(()=>(int)Win("animationFrame")==i,"stream tick");
                seen.Add(Active);
            }
            Assert(seen.Count==2 && Math.Abs(Pixel(Active,0,0)[2]-108)<=2,"stream surface");
            foreground.Set();
            Wait(()=>(int)Win("animationPlaysCompleted")>0 && (int)Win("animationFrame")==0,"rewind");
            Assert(Pixel(Active,0,0)[2]<=2,"rewind color");
            Call(win,"OnAnimationTick",Win("animationTimer"),EventArgs.Empty);
            Open("single/one.jpg");
            Wait(()=>!handle.CanRead,"release");
            Pass(ext+" 前台阻塞时流式双位图、回绕像素、切图关流");
        }
    }
}
