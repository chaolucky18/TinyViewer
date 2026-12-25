"""Run with python -X utf8 scripts/v2-verify.py on an interactive Windows desktop.
Requires pywin32, psutil, Pillow with AVIF, pillow-heif, and the local .tools SDK."""
import sys
import zipfile
from PIL import TiffImagePlugin as tif
import ctypes
import hashlib
import io
import struct
import win32api
import importlib.util
import json
import os
from pathlib import Path
import shutil
import statistics
import subprocess
import tempfile
import time
import traceback
import uuid

from PIL import Image
import psutil
import win32com.client
import win32gui

spec = importlib.util.spec_from_file_location("m3r", Path(__file__).with_name("m3r-verify.py"))
m3r = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m3r)
m3 = m3r.m3
out, package = m3.out, m3.out/"TinyViewer"
exe = package / "TinyViewer.exe"
many = out / "m2-fixtures" / "5000"
checks, observations, metrics = [], [], []
report = dict(sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), hardChecks=checks,
              observations=observations, timings=metrics,
              method="Fresh process Popen to M3R PrintWindow 9/9 markers ±16. Keydown to same endpoint for navigation and confirmation Enter. Warm OS file cache (explicit read, no purge).")


def check(name, ok, **detail):
    checks.append(dict(name=name, status="passed" if ok else "failed", detail=detail))
    print(name, checks[-1]["status"], detail, flush=True)


def icon_resources():
    ico = m3.root/"src/TinyViewer/TinyViewer.ico"
    sizes = [16,24,32,48,64,128,256]
    source = out/"icon-candidates/option-b-layered-cards.png"
    with Image.open(ico) as icon:
        check("ICO frames", icon.ico.sizes()=={(n,n) for n in sizes}, sizes=sizes)
        frames = {n:icon.ico.getimage((n,n)).copy() for n in sizes}
    if source.exists():
        with Image.open(source) as image:
            premult = image.convert("RGBa")
            check("Option B premultiplied Lanczos", all(
                premult.resize(f.size, Image.Resampling.LANCZOS).convert("RGBA").tobytes()==f.tobytes()
                for f in frames.values()))
    module = win32api.LoadLibraryEx(str(exe),0,2)
    try:
        group = win32api.LoadResource(module,14,win32api.EnumResourceNames(module,14)[0])
        embedded = []
        for w,h,_,_,_,bits,length,rid in struct.iter_unpack("<BBBBHHIH",group[6:]):
            data = win32api.LoadResource(module,3,rid)
            n = w or 256
            with Image.open(io.BytesIO(data)) as f:
                if (w==h and len(data)==length and f.format=="PNG" and bits==32 and
                    f.mode=="RGBA" and f.size==(n,n) and f.tobytes()==frames[n].tobytes() and
                    f.getchannel("A").getextrema()==(0,255) and len(f.getchannel("A").getcolors())>2):
                    embedded.append(n)
        check("EXE PNG RGBA resources equal ICO",sorted(embedded)==sizes,sizes=embedded)
        report["icon"] = dict(sizes=embedded,sha256=hashlib.sha256(ico.read_bytes()).hexdigest())
    finally:
        win32api.FreeLibrary(module)


def keypress(h, key):
    win32gui.PostMessage(h,256,key,1)
    win32gui.PostMessage(h,257,key,0xc0000001)


def measure(folder, delete=False, single=False):
    mode="B single" if single else "B"
    settings = dict(Width=960, Height=640, Left=90, Top=80, Scale=1)
    if delete:
        settings["Shortcuts"] = {"Delete":"Delete"}
    Path("settings.json").write_text(json.dumps(settings))
    for i in range(2500,2501 if single else 2504 if delete else 2513):
        (folder/f"{i}.jpg").read_bytes()
    target = folder/"2500.jpg"
    binary = Path.cwd()/exe.name
    start = time.perf_counter()
    process = subprocess.Popen([binary,target])
    h = None

    def rendered(index, t):
        while time.perf_counter()-t < 6:
            if m3r.visible(h,index):
                return round(1000*(time.perf_counter()-t),2)
            time.sleep(.004)
        raise TimeoutError((mode,index,win32gui.GetClientRect(h)))

    def record(action, values, limit):
        name = mode+" "+action
        avg, peak = round(statistics.mean(values),2), max(values)
        metrics.append(dict(name=name,metrics={"mean ms":avg,"max ms":peak}))
        check(name, peak<=limit, timesMs=values, meanMs=avg, maxMs=peak, limitMs=limit)

    try:
        h = m3.wait(lambda:m3.windows(process.pid),"window")[0]

        index = 2500
        first = rendered(index,start)
        x,y,r,b = win32gui.GetWindowRect(h)
        check(mode+" geometry and title "+folder.name, win32gui.GetWindowText(h)=="2500.jpg - TinyViewer" and
              (r-x,b-y)==(960,640), window=[r-x,b-y],client=win32gui.GetClientRect(h))
        if not delete:
            record("first",[first],1000)
            time.sleep(.8)
            rss = psutil.Process(process.pid).memory_info().rss
            report["workingSetBytes" if single else "directoryWorkingSetBytes"] = rss
            check(mode+" working set",rss<=150_000_000, MB=rss/1e6)
            check(mode+" no open network sockets",not psutil.Process(process.pid).net_connections(kind="inet"))
            if single:
                return
            subprocess.run([binary,folder/"2501.jpg"],check=True,timeout=6)
            rendered(2501,time.perf_counter())
            check("A WM_COPYDATA",process.poll() is None)
            keypress(h,37)
            rendered(2500,time.perf_counter())
        time.sleep(1)
        if delete:
            values = []
            for index in range(2500,2503):
                keypress(h,46)
                dialog = m3.wait(lambda:next((w for w in m3.windows(process.pid)
                    if win32gui.GetWindowText(w)=="TinyViewer · 删除当前图片？"),None),"recycle confirmation")
                time.sleep(.1)
                t = time.perf_counter()
                keypress(dialog,13)
                values.append(rendered(index+1,t))
                if (folder/f"{index}.jpg").exists():
                    raise RuntimeError("file still present")
                time.sleep(.35)
            record("delete",values,300)
        else:
            for step in (1,-1):
                values = []
                for _ in range(12):
                    index += step
                    t = time.perf_counter()
                    keypress(h,39 if step>0 else 37)
                    values.append(rendered(index,t))
                record("→" if step>0 else "←",values,300)
    finally:
        if process.poll() is None:
            try:
                if h:
                    win32gui.PostMessage(h,16,0,0)
                    process.wait(4)
            finally:
                if process.poll() is None:
                    process.kill()
                    process.wait()


def recycle(folder):
    items = win32com.client.Dispatch("Shell.Application").NameSpace(10).Items()
    return [item for item in items if item.ExtendedProperty("System.Recycle.DeletedFrom")==str(folder)]




release = out/"release"
core = release/"TinyViewer-v2.0.0-win-x64.zip"
extra = release/"TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip"
qr = release/"TinyViewer-QrScanner-v2.0.0-win-x64.zip"


def archives():
    license_path = m3.root/"LICENSE"
    files = {p.relative_to(package).as_posix():p for p in package.rglob("*") if p.is_file() and p!=package/"settings.json"}
    size = sum(p.stat().st_size for p in files.values())
    report["packageBytes"] = size
    expected = {"TinyViewer.exe","TinyViewer.exe.config","TinyViewer.Plugins.dll"}
    for name,dll in zip(["histogram","canvas-tools","system-commands","wic-extra-decoders","palette"],
                        ["Histogram","CanvasTools",None,"WicExtraDecoders","Palette"]):
        base = "plugins/tinyviewer."+name+"/"
        expected.add(base+"plugin.json")
        manifest=json.loads(files[base+"plugin.json"].read_text("utf-8-sig"))
        if manifest["defaultEnabled"] is not True:
            raise ValueError(name+" is disabled")
        if dll:
            expected.add(base+"TinyViewer.Plugin."+dll+".dll")
    check("B portable",size<=10000000 and set(files)==expected,bytes=size)
    if license_path.exists():
        files["LICENSE"] = license_path
    if license_path.exists() and "--skip-repo-docs" not in sys.argv:
        ignore = (m3.root/".gitignore").read_text("utf-8-sig")
        check("G repo docs",license_path.stat().st_size>0 and "给自己看的备忘录agent不用看.txt" in ignore)
    else:
        report["repoDocs"]="deferred WP7"
    hashes = [hashlib.sha256(p.read_bytes()).hexdigest()+"  "+p.name for p in (core,extra,qr)]
    check("G SHA256",(release/"SHA256SUMS.txt").read_text("utf8").splitlines()==hashes)
    report["archives"] = {}
    for path in (core,extra,qr):
        with zipfile.ZipFile(path) as z:
            total = sum(i.file_size for i in z.infolist())
            report["archives"][path.name] = dict(bytes=path.stat().st_size,expanded=total)
            if path==core:
                names = set(files)
            elif path==extra:
                names = {"安装说明.txt"} | {
                    "plugins/tinyviewer.extra-decoders/"+n for n in (
                        "安装说明.txt","plugin.json","TinyViewer.Plugin.ExtraDecoders.dll","Magick.NET.Core.dll",
                        "Magick.NET-Q8-x64.dll","native/Magick.Native-Q8-x64.dll","THIRD-PARTY-NOTICES.txt")}
            else:
                names = {"安装说明.txt"} | {
                    "plugins/tinyviewer.qr-scanner/"+n for n in (
                        "安装说明.txt","plugin.json","TinyViewer.Plugin.QrScanner.dll","zxing.dll",
                        "THIRD-PARTY-NOTICES.txt")}
            if set(z.namelist())!=names or len(names)!=len(z.infolist()) or z.testzip():
                raise ValueError(path)
            check("G "+path.name,path!=core or (total<=10000000 and all(z.read(n)==p.read_bytes() for n,p in files.items())))
    if any(c["status"]=="failed" for c in checks):
        raise ValueError("Release check failed")


def fixtures():
    d = Path("pics")
    d.mkdir()
    im = Image.new("RGB",(128,128),"#123456")
    im.paste("#ffa010",(0,0,64,64))
    shutil.copy2(m3.root/"src/TinyViewer/TinyViewer.ico",d/"a.ico")
    im.save(d/"b.tiff")
    im.save("sample.png")
    Image.new("RGBA",(128,128)).save("transparent.png")
    for name,n,width in [("play.gif",8,128),("play.webp",8,128),("once.gif",4,128),("large.gif",32,800)]:
        frames = [Image.new("RGB",(width,width),(20+i*6,70,150)) for i in range(n)]
        frames[0].save(name,save_all=True,append_images=frames[1:],duration=200,lossless=True,
                       **({} if name=="once.gif" else {"loop":0}))
    Path("sample.svg").write_text('<svg xmlns="http://www.w3.org/2000/svg" width="128" height="128"><rect width="128" height="128" fill="#123456"/></svg>')
    Image.new("RGB",(128,128),"#123456").save("sample.avif",quality=100)
    # Uncompressed CFA DNG, RGGB, D65.
    info = tif.ImageFileDirectory_v2()
    for tag,kind,value in [(50706,1,bytes([1,4,0,0])),(50707,1,bytes([1,1,0,0])),
            (50708,2,"TinyViewer Camera"),(262,3,32803),(33421,3,(2,2)),(33422,1,bytes([0,1,1,2])),
            (50717,4,65535),(50721,10,tuple(tif.IFDRational(int(i)) for i in "100010001")),(50778,3,21)]:
        info.tagtype[tag]=kind
        info[tag]=value
    raw=Image.new("I;16",(256,256),12000)
    raw.paste(46000,(128,0,256,256))
    raw.save("sample.dng",format="TIFF",tiffinfo=info)


def probe():
    compiler = next(m3.root.glob('.tools/dotnet/sdk/*/Roslyn/bincore/csc.dll'))
    ref = next(m3.root.glob('.tools/nuget/microsoft.netframework.referenceassemblies.net48/*/build/.NETFramework/v4.8'))
    libs = 'mscorlib System System.Core System.Xaml System.Web.Extensions WindowsBase PresentationCore PresentationFramework'
    cmd = [m3.root/'.tools/dotnet/dotnet.exe',compiler,'/nologo','/nostdlib','/platform:x64',
           *['/r:'+str(ref/(lib+'.dll')) for lib in libs.split()]]
    subprocess.run(cmd+['/r:TinyViewer.Plugins.dll','/out:Probe.exe','/r:TinyViewer.exe','/win32manifest:'+str(m3.root/'src/TinyViewer/app.manifest'),
                        m3.root/'scripts/V2Probe.cs'],check=True)
    shutil.copy2("TinyViewer.exe.config","Probe.exe.config")
    fixtures()
    sys.path.insert(0,str(m3.root/".tools/wp6-python"))
    import pillow_heif
    pillow_heif.from_pillow(Image.new("RGB",(128,128),"#123456")).save("sample.heic",quality=95)
    home = Path("profile/plugins")
    hist = Path("plugins/tinyviewer.histogram/plugin.json")
    for name in ("duplicate","throw","bad"):
        folder=home/name
        folder.mkdir(parents=True)
        manifest=json.loads(hist.read_text("utf-8-sig"))
        if name!="duplicate":
            manifest.update(id="test."+name,entryAssembly="Bad.dll",entryType="Bad.Plugin")
            if name=="throw":
                shutil.copy2("Probe.exe",folder/"Bad.dll")
            else:
                (folder/"Bad.dll").write_bytes(b"bad")
        (folder/"plugin.json").write_text(json.dumps(manifest,ensure_ascii=False),"utf8")
    for mode in ["core","extra"]:
        if mode=="extra":
            with zipfile.ZipFile(extra) as z:
                z.extractall()
        key = "Software\\TinyViewerWP6-"+uuid.uuid4().hex
        try:
            result=subprocess.run([Path.cwd()/"Probe.exe",key,mode],timeout=120,
                                  stdout=subprocess.PIPE,stderr=subprocess.STDOUT,encoding="utf8",errors="replace")
            print(result.stdout,flush=True)
            checks.extend(json.loads(Path(mode+".json").read_text("utf-8-sig")))
            check("WPF "+mode,result.returncode==0,diagnostic=result.stdout if result.returncode else None)
        finally:
            rc=ctypes.windll.advapi32.RegDeleteTreeW(ctypes.c_void_p(-2147483647),key)
            check("A HKCU cleanup "+mode,rc in (0,2),rc=rc)
            if rc not in (0,2):
                raise OSError(rc)


def performance(root):
    if any((p.info["name"] or "").lower()=="tinyviewer.exe" for p in psutil.process_iter(["name"])):
        raise RuntimeError("Viewer already running")
    photos=list(many.glob("*.jpg"))
    if len(photos)!=5000:
        raise ValueError("5000 fixtures required")
    for p in photos:
        with Image.open(p) as im:
            if im.size!=(3840,2160) or im.format!="JPEG":
                raise ValueError(p)
    check("B 5000 4K JPEG",True)
    measure(many)
    single=root/"single"
    single.mkdir()
    shutil.copy2(many/"2500.jpg",single)
    measure(single,single=True)
    folder=root/"delete"
    folder.mkdir()
    # Keep deletion targets independent. The other entries link only to temporary copies.
    seeds = root/"seeds"
    seeds.mkdir()
    for i in range(6):
        shutil.copy2(many/f"{2502+i}.jpg",seeds/f"{i}.jpg")
    for p in photos:
        if 2500<=int(p.stem)<=2503:
            shutil.copy2(p,folder)
        else:
            os.link(seeds/f"{int(p.stem)%6}.jpg",folder/p.name)
    try:
        measure(folder,delete=True)
    finally:
        time.sleep(.4)
        found=recycle(folder)
        for item in found:
            item.InvokeVerb("undelete")
        m3.wait(lambda:not recycle(folder) and len(list(folder.glob("*.jpg")))==5000,"restore")
        check("B recycle restored",len(found)==3)


if __name__=="__main__":
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    try:
        archives()
        icon_resources()
        with tempfile.TemporaryDirectory(dir=out,prefix="wp6-") as tmp:
            original=Path.cwd()
            try:
                os.chdir(tmp)
                with zipfile.ZipFile(core) as z:
                    z.extractall()
                if "--probe-only" not in sys.argv:
                    performance(Path(tmp))
                Path("settings.json").unlink(missing_ok=True)
                probe()
            finally:
                os.chdir(original)
    except Exception:
        check("Execution",False,error=traceback.format_exc())
    report["passed"]=sum(c["status"]=="passed" for c in checks)
    report["failed"]=len(checks)-report["passed"]
    dest="v2-probe.json" if "--probe-only" in sys.argv else "v2-verification.json"
    (out/dest).write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf8")
    raise SystemExit(int(bool(report["failed"])))
