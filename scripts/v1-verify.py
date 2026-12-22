"""Run with python -X utf8 scripts/v1-verify.py on an interactive Windows desktop."""
import ctypes
import hashlib
import io
import struct
import win32api
import win32ui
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
import winreg

from PIL import Image
import psutil
import win32com.client
import win32gui

spec = importlib.util.spec_from_file_location("m3r", Path(__file__).with_name("m3r-verify.py"))
m3r = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m3r)
m3 = m3r.m3
out, package = m3.out, m3.package
exe = package / "TinyPicViewer.exe"
many = out / "m2-fixtures" / "5000"
checks, observations, metrics = [], [], []
report = dict(sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), hardChecks=checks,
              observations=observations, timings=metrics,
              correction="撤回 M6 的 195.85 ms 和提速 33% 结论。720p 窗口出现不代表解码并出图，不能与 M3R 比较。",
              method="Fresh process Popen to M3R PrintWindow 9/9 markers ±16. Keydown to same endpoint for navigation and confirmation Enter. Warm OS file cache (explicit read, no purge).")


def check(name, ok, **detail):
    checks.append(dict(name=name, status="passed" if ok else "failed", detail=detail))
    print(name, checks[-1]["status"], detail, flush=True)


def icon_resources():
    ico = m3.root/"src/TinyPicViewer/TinyViewer.ico"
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
        report["icon"] = dict(sizes=embedded,sha256=hashlib.sha256(ico.read_bytes()).hexdigest(),
                              screenshot="artifacts/v1-window-icon.png")
    finally:
        win32api.FreeLibrary(module)


def window_icons(h, name):
    # Render borrowed WM_GETICON handles and shell-extracted EXE icons on identical black DCs.
    def draw(icon,n):
        dc = win32ui.CreateDCFromHandle(win32gui.GetDC(0))
        mem = dc.CreateCompatibleDC()
        bm = win32ui.CreateBitmap()
        bm.CreateCompatibleBitmap(dc,n,n)
        old = mem.SelectObject(bm)
        try:
            mem.FillSolidRect((0,0,n,n),0)
            win32gui.DrawIconEx(mem.GetSafeHdc(),0,0,icon,n,n,0,0,3)
            return bm.GetBitmapBits(True)
        finally:
            mem.SelectObject(old)
            win32gui.DeleteObject(bm.GetHandle())
            mem.DeleteDC()
            win32gui.ReleaseDC(0,dc.GetSafeHdc())

    large,small = win32gui.ExtractIconEx(str(exe),0,1)
    try:
        for kind,expected,n in [(0,small[0],16),(1,large[0],32)]:
            actual = win32gui.SendMessage(h,127,kind,0)
            ref = draw(expected,n)
            check(name+" icon "+str(n), bool(actual) and any(ref) and draw(actual,n)==ref)
    finally:
        for icon in large+small:
            win32gui.DestroyIcon(icon)


def screenshot(h):
    x,y,r,b = win32gui.GetWindowRect(h)
    w,height = r-x,b-y
    handle = win32gui.GetWindowDC(h)
    dc = win32ui.CreateDCFromHandle(handle)
    mem = dc.CreateCompatibleDC()
    bm = win32ui.CreateBitmap()
    bm.CreateCompatibleBitmap(dc,w,height)
    old = mem.SelectObject(bm)
    try:
        if not ctypes.windll.user32.PrintWindow(ctypes.c_void_p(h),ctypes.c_void_p(mem.GetSafeHdc()),2):
            raise RuntimeError("PrintWindow full")
        im = Image.frombytes("RGB",(w,height),bm.GetBitmapBits(True),"raw","BGRX",0,1)
        im.save(out/"v1-window-icon.png")
    finally:
        mem.SelectObject(old)
        win32gui.DeleteObject(bm.GetHandle())
        mem.DeleteDC()
        win32gui.ReleaseDC(h,handle)


def inspect_windows(folder):
    Path("settings.json").write_text(json.dumps(dict(Width=960,Height=640,Left=90,Top=80,Scale=1,
        Shortcuts={"OpenSettings":"S","Delete":"Delete"})))
    p = subprocess.Popen([Path.cwd()/exe.name,folder/"2500.jpg"])
    try:
        h = m3.wait(lambda:m3.windows(p.pid),"icon window")[0]
        m3.wait(lambda:m3r.visible(h,2500),"photo")
        time.sleep(.5)
        window_icons(h,"MainWindow")
        screenshot(h)
        for key,name in [(83,"SettingsDialog"),(46,"DeleteDialog")]:
            keypress(h,key)
            dialog = m3.wait(lambda:next((w for w in m3.windows(p.pid) if w!=h),None),name)
            time.sleep(.2)
            window_icons(dialog,name)
            win32gui.PostMessage(dialog,16,0,0)
            m3.wait(lambda:not win32gui.IsWindow(dialog),"closed")
        win32gui.PostMessage(h,16,0,0)
        p.wait(5)
    finally:
        if p.poll() is None:
            p.kill()
            p.wait()


def snapshot():
    def read(path):
        try:
            key = winreg.OpenKey(winreg.HKEY_CURRENT_USER, path)
        except FileNotFoundError:
            return None
        with key:
            n, m, _ = winreg.QueryInfoKey(key)
            values = sorted(winreg.EnumValue(key, i) for i in range(m))
            if path.endswith("RegisteredApplications"):
                return [v for v in values if v[0].lower() in ("tinypicviewer","tinyviewer")]
            children = [winreg.EnumKey(key, i) for i in range(n)]
            return values, {k: read(path + "\\" + k) for k in children}
    paths = [r"Software\TinyPicViewer", r"Software\Classes\TinyPicViewer.Image",
             r"Software\RegisteredApplications",
             r"Software\Microsoft\Windows\CurrentVersion\App Paths\TinyPicViewer.exe"]
    paths += [rf"Software\Classes\.{ext}\OpenWithProgids" for ext in "jpg jpeg png bmp gif webp".split()]
    return {p:read(p) for p in paths}


def probe():
    m3.compile_probe("/main:V1Runner", m3.root/"scripts/V1Probe.cs")
    key = "Software\\TinyPicViewerV1Test-" + uuid.uuid4().hex
    backup = snapshot()  # In-memory copy. Real registrations never need to be overwritten.
    try:
        rc = subprocess.run([str(Path.cwd()/"Probe.exe"), key], timeout=35).returncode
        checks.extend(json.loads(Path("v1.json").read_text(encoding="utf-8-sig")))
        if rc:
            print(checks[-1], flush=True)
    finally:
        rc = ctypes.windll.advapi32.RegDeleteTreeW(ctypes.c_void_p(-2147483647), key)
        check("Isolated HKCU removed and live backup identical", rc in (0,2) and snapshot()==backup, rc=rc)


def keypress(h, key):
    win32gui.PostMessage(h,256,key,1)
    win32gui.PostMessage(h,257,key,0xc0000001)


def measure(mode, folder, delete=False):
    settings = dict(Width=960, Height=640, Left=90, Top=80, Scale=1)
    if delete:
        settings["Shortcuts"] = {"Delete":"Delete"}
    Path("settings.json").write_text(json.dumps(settings))
    for i in range(2500,2504 if delete else 2513):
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
        if mode=="maximized":
            win32gui.ShowWindow(h,3)
            m3.wait(lambda:ctypes.windll.user32.IsZoomed(ctypes.c_void_p(h)),"maximize")
        index = 2500
        first = rendered(index,start)
        x,y,r,b = win32gui.GetWindowRect(h)
        check(mode+" geometry and title "+folder.name, win32gui.GetWindowText(h)=="TinyViewer" and
              (mode=="maximized" or (r-x,b-y)==(960,640)), window=[r-x,b-y],client=win32gui.GetClientRect(h))
        if not delete:
            record("first",[first],1000)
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


def run(root):
    if any(p.info["name"].lower()==exe.name.lower() for p in psutil.process_iter(["name"]) if p.info["name"]):
        raise RuntimeError("Close viewer first")
    files = sorted(p.name for p in package.iterdir())
    size = sum(p.stat().st_size for p in package.iterdir())
    report.update(packageBytes=size, files=files)
    check("Portable package", files==[exe.name,exe.name+".config"] and size<=10000000)
    for name in (exe.name,exe.name+".config"):
        shutil.copy2(package/name,root)
    photos = list(many.glob("*.jpg"))
    check("5000 JPG",len(photos)==5000)
    for path in photos:
        with Image.open(path) as im:
            if im.size!=(3840,2160) or im.format!="JPEG":
                raise ValueError(str(path))
    check("All fixtures 3840x2160 JPEG",len(photos)==5000)
    observations.append(dict(directory=str(many),resolution=[3840,2160],count=len(photos)))
    pics = root/"pics"
    pics.mkdir()
    for i in range(2500,2504):
        shutil.copy2(many/f"{i}.jpg",pics)
    icon_resources()
    inspect_windows(pics)
    Path("settings.json").unlink(missing_ok=True)
    probe()
    if any(c["status"]=="failed" for c in checks):
        raise RuntimeError("Functional checks failed")
    for mode in ("small","maximized"):
        measure(mode,many)
        folder = root/mode
        shutil.copytree(pics,folder)
        try:
            measure(mode,folder,True)
        finally:
            time.sleep(.4)
            found = recycle(folder)
            for item in found:
                item.InvokeVerb("undelete")
            m3.wait(lambda:not recycle(folder) and len(list(folder.glob("*.jpg")))==4,"restore")
            check(mode+" recycled only temporary copies and restored",len(found)==3)


if __name__=="__main__":
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    try:
        with tempfile.TemporaryDirectory(dir=out,prefix="v1-") as tmp:
            original = Path.cwd()
            try:
                os.chdir(tmp)
                run(Path(tmp))
            finally:
                os.chdir(original)
    except Exception:
        check("Execution",False,error=traceback.format_exc())
    report["passed"] = sum(c["status"]=="passed" for c in checks)
    report["failed"] = len(checks)-report["passed"]
    (out/"v1-verification.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf8")
    raise SystemExit(int(bool(report["failed"])))
