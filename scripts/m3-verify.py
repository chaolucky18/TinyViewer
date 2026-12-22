"""Run after scripts/build.ps1 with python -X utf8 scripts/m3-verify.py (Windows x64)."""
import ctypes as ct
import threading
import datetime, hashlib, io, json, os, shutil, struct, subprocess, sys, tempfile, time, traceback
from pathlib import Path

import psutil
import win32api, win32gui, win32event, win32process, win32security, win32ui
from PIL import Image, ImageDraw

root = Path(__file__).resolve().parents[1]
out = root / 'artifacts'
package = out / 'TinyPicViewer'
work = out / 'm3-test'
if __name__ == "__main__":
    work.mkdir(exist_ok=True)
exe = work / 'TinyPicViewer.exe'
if __name__ == "__main__":
    os.chdir(work)
checks = []


def record(name, **info):
    print(name, info, flush=True)
    checks.append(dict(name=name, status='passed', **info))


def u24(n):
    return n.to_bytes(3, 'little')


def chunk(name, data):
    return name + struct.pack('<I', len(data)) + data + b'\0' * (len(data) % 2)


def patch(color, size=(140, 140)):
    im = Image.new('RGBA', size)
    draw = ImageDraw.Draw(im)
    draw.rounded_rectangle((0, 0, size[0]-1, size[1]-1), radius=32, fill=color)
    draw.ellipse((40, 40, 99, 99), fill='white')
    return im


def webp():
    # Explicit ANMF offsets, blend (bit 1 clear), replace and dispose to background.
    data = chunk(b'VP8X', b'\x12\0\0\0' + u24(479) + u24(239))
    data += chunk(b'ANIM', struct.pack('<IH', 0, 2))
    for x, y, color, flags, ms in [
        (24, 50, '#1164cf', 2, 0), (100, 60, '#ff6644', 0, 5),
        (196, 36, '#ffb207', 3, 180), (310, 54, '#00ad95', 0, 220)
    ]:
        buf = io.BytesIO()
        patch(color).save(buf, 'WEBP', lossless=True)
        header = u24(x//2)+u24(y//2)+u24(139)+u24(139)+u24(ms)+bytes([flags])
        data += chunk(b'ANMF', header + buf.getvalue()[12:])
    Path('anim/play.WeBp').write_bytes(chunk(b'RIFF', b'WEBP'+data))


def gif():
    # Keep partial frame zero and all four disposal modes independent of encoder optimizations.
    palette = bytes.fromhex('000000 1164cf ff6644 ffb207 00ad95 ffffff') + bytes(750)
    header = b'GIF89a' + struct.pack('<HHBBB', 480, 240, 247, 0, 0) + palette
    body = b''
    for i, (x, y, delay) in enumerate([(24, 50, 0), (100, 60, 1), (196, 36, 18), (310, 54, 22), (62, 18, 16), (400, 120, 16)]):
        im = Image.new('P', (140, 140))
        im.putpalette(palette)
        draw = ImageDraw.Draw(im)
        draw.rounded_rectangle((0, 0, 139, 139), radius=32, fill=i % 4+1)
        draw.ellipse((40, 40, 99, 99), fill=5)
        buf = io.BytesIO()
        im.save(buf, 'GIF', optimize=False)
        part = buf.getvalue()[len(header):-1]
        assert part[0] == 44
        body += b'!\xf9\x04' + struct.pack('<BHBB', min(3, i)*4+1, delay, 0, 0)
        body += b',' + struct.pack('<HH', x, y) + part[5:]
        if i == 4:
            Path('anim/once.gif').write_bytes(header + body + b';')
            Path('anim/play.GIF').write_bytes(header + b'!\xff\x0bNETSCAPE2.0\x03\x01\x01\0\0' + body + b';')
    Path('anim/clip.gif').write_bytes(header + body + b';')


def fixtures():
    for name in ('anim', 'bad', 'large', 'sort', 'still', 'changes', 'single'):
        Path(name).mkdir(exist_ok=True)
    webp()
    gif()
    for file in ('anim/play.GIF', 'anim/play.WeBp'):
        im = Image.open(file)
        for i in range(im.n_frames):
            im.seek(i)
            rgba = im.convert('RGBA')
            Path(file+str(i)+'.raw').write_bytes(rgba.tobytes('raw', 'BGRA'))
    for ext in ('gif', 'webp'):
        Path('bad/broken.'+ext).write_bytes(b'not an image')
        patch('red').save('still/alpha.'+ext, lossless=True)
        Image.new('RGB', (140, 140), 'blue').save('still/solid.'+ext, lossless=True)
        images = [Image.new('RGB', (1280, 800), (i*12, 110, 240-i*12)) for i in range(18)]
        images[0].save('large/stream.'+ext, save_all=True, append_images=images[1:], loop=0, duration=75, lossless=True)
    im = Image.new('RGB', (160, 90), 'red')
    ImageDraw.Draw(im).rectangle((80, 0, 159, 89), fill='blue')
    exif = Image.Exif()
    exif[274] = 6
    im.save('still/rotate.webp', exif=exif, lossless=True)
    im.save('still/sample.BMP')
    im.save('still/a.png')
    im.save('single/one.jpg')
    for i in range(1, 6):
        shutil.copyfile('single/one.jpg', f'changes/{i}.jpg')
    for i, color in enumerate(('#dc301d', '#1ac37b', '#2562ee')):
        Image.new('RGB', (3840, 2160), color).save(f'{i}.jpg')
    for name, index in [('2.jpg', 0), ('10.JPG', 1), ('中文 照片.jPeG', 2), ('hidden.jpg', 1), ('system.jpg', 1)]:
        if Path('sort/'+name).exists():
            win32api.SetFileAttributes('sort/'+name, 128)
        shutil.copyfile(f'{index}.jpg', 'sort/'+name)
    win32api.SetFileAttributes('sort/hidden.jpg', 2)
    win32api.SetFileAttributes('sort/system.jpg', 4)
    Path('sort/skip.txt').write_text('skip')
    longdir = work / ('长路径'*36) / ('子文件夹'*28)
    extended = Path('\\\\?\\'+str(longdir))
    extended.mkdir(exist_ok=True, parents=True)
    for n in (1, 2):
        shutil.copyfile('0.jpg', extended / f'{n}.jpg')
    Path('long.txt').write_text(str(longdir / '1.jpg'), encoding='utf8')


def compile_probe(*extra):
    compiler = next(root.glob('.tools/dotnet/sdk/*/Roslyn/bincore/csc.dll'))
    ref = next(root.glob('.tools/nuget/microsoft.netframework.referenceassemblies.net48/*/build/.NETFramework/v4.8'))
    libs = 'mscorlib System System.Core System.Xaml System.Web.Extensions WindowsBase PresentationCore PresentationFramework'
    subprocess.run([root/'.tools/dotnet/dotnet.exe', compiler, '/nologo', '/nostdlib', '/platform:x64',
                    '/out:Probe.exe', '/r:TinyPicViewer.exe', '/win32manifest:'+str(root/'src/TinyPicViewer/app.manifest'),
                    *['/r:'+str(ref/(lib+'.dll')) for lib in libs.split()], root/'scripts/M3Probe.cs', *extra], check=True)
    shutil.copy2('TinyPicViewer.exe.config', 'Probe.exe.config')


def probe(short):
    compile_probe()
    rc = subprocess.run(['.\\Probe.exe', short], timeout=90).returncode
    checks.extend(json.loads(Path('probe.json').read_text(encoding='utf-8-sig')))
    if rc:
        raise RuntimeError('WPF probe failed')


def wait(fn, name, seconds=7):
    end = time.monotonic()+seconds
    while time.monotonic() < end:
        result = fn()
        if result:
            return result
        time.sleep(.016)
    raise RuntimeError(name)


def windows(pid):
    found = []
    def inspect(h, _):
        if win32gui.IsWindowVisible(h) and win32process.GetWindowThreadProcessId(h)[1] == pid and win32gui.GetWindowText(h):
            found.append(h)
        return True
    win32gui.EnumWindows(inspect, None)
    return found


def capture(h):
    _, _, w, b = win32gui.GetClientRect(h)
    dc = win32gui.GetDC(h)
    src = win32ui.CreateDCFromHandle(dc)
    mem = src.CreateCompatibleDC()
    bm = win32ui.CreateBitmap()
    bm.CreateCompatibleBitmap(src, w, b)
    old = mem.SelectObject(bm)
    try:
        assert ct.windll.user32.PrintWindow(ct.c_void_p(h), ct.c_void_p(mem.GetSafeHdc()), 3)
        return Image.frombytes('RGB', (w, b), bm.GetBitmapBits(True), 'raw', 'BGRX', 0, 1)
    finally:
        mem.SelectObject(old)
        win32gui.DeleteObject(bm.GetHandle())
        mem.DeleteDC()
        win32gui.ReleaseDC(h, dc)


def native(prefix='m3-', memory=record):
    ct.windll.user32.SetProcessDpiAwarenessContext(ct.c_void_p(-4))
    p = h = None
    def launch(file):
        nonlocal p, h
        p = subprocess.Popen([exe, file])
        h = wait(lambda: windows(p.pid), 'no primary')[0]
    def forward(file):
        second = subprocess.Popen([exe, file])
        assert second.wait(8) == 0 and windows(p.pid) == [h]
    def stop():
        if p and p.poll() is None:
            if h and win32gui.IsWindow(h):
                win32gui.PostMessage(h, 16, 0, 0)
            assert p.wait(6) == 0
    def solid(channel):
        im = capture(h)
        return im.getpixel((im.width//2, im.height//2))[channel] > 200
    try:
        # A real second process sees the per-user mutex held without a registered window.
        token = win32security.OpenProcessToken(win32api.GetCurrentProcess(), 8)
        sid = win32security.ConvertSidToStringSid(win32security.GetTokenInformation(token, 1)[0])
        mutex = win32event.CreateMutex(None, True, 'Local\\TinyPicViewer.'+sid)
        try:
            p = subprocess.Popen([exe, 'sort/2.jpg'])
            time.sleep(2.9)
            assert p.poll() is None and not windows(p.pid)
        finally:
            win32event.ReleaseMutex(mutex)
            mutex.Close()
        h = wait(lambda: windows(p.pid), 'takeover')[0]
        wait(lambda: solid(0), 'takeover image')
        record('旧窗口消失且互斥量延迟释放，第二进程接管并显示目标', pid=p.pid)
        win32gui.ShowWindow(h, 6)
        forward('sort/中文 照片.jPeG')
        wait(lambda: not win32gui.IsIconic(h) and solid(2), 'forward')
        forward(Path('long.txt').read_text(encoding='utf8'))
        wait(lambda: solid(0), 'long argument')
        record('单实例转交中文空格、最小化还原、超长参数')
        win32gui.MoveWindow(h, 94, 82, 960, 640, True)
        time.sleep(.3)
        bounds = win32gui.GetWindowRect(h)
        win32gui.ShowWindow(h, 3)
        wait(lambda: solid(0), 'maximized')
        forward('sort/2.jpg')
        wait(lambda: solid(0), 'maximized two neighbors')
        time.sleep(.9)
        rss = psutil.Process(p.pid).memory_info().rss
        memory('最大化预取后独立进程工作集', client=win32gui.GetClientRect(h), workingSetBytes=rss)
        stop()
        launch('single/one.jpg')
        time.sleep(.4)
        restored = win32gui.GetWindowRect(h)
        assert max(abs(a-b) for a,b in zip(bounds, restored)) <= 2, (bounds, restored)
        record('最大化关闭后记忆普通窗口位置与大小', bounds=restored)
        stop()
        # Keep a handle alive while the owning thread exits without releasing the mutex.
        handles = []
        created = threading.Event()
        abandon = threading.Event()
        def old_owner():
            handles.append(win32event.CreateMutex(None, True, 'Local\\TinyPicViewer.'+sid))
            created.set()
            abandon.wait(8)
        owner = threading.Thread(target=old_owner)
        owner.start()
        assert created.wait(3)
        try:
            p = subprocess.Popen([exe, 'sort/10.JPG'])
            time.sleep(2.9)
            assert p.poll() is None and not windows(p.pid)
        finally:
            abandon.set()
            owner.join()
        h = wait(lambda: windows(p.pid), 'abandoned mutex')[0]
        handles.pop().Close()
        # The green JPEG is below 200 on channel 1.
        def is_green():
            im = capture(h)
            r,g,b = im.getpixel((im.width//2, im.height//2))
            return g>180 and r<40 and b<140
        wait(is_green, 'target after abandoned mutex')
        record('持有互斥量的线程异常退出后接管并显示目标')
        for ext in ('GIF', 'WeBp'):
            forward('anim/play.'+ext)
            def sample():
                im = capture(h)
                x, y = im.width//2, im.height//2+8
                if im.getpixel((x-190, y))[2] > 165:
                    return im
            first = wait(sample, 'first '+ext)
            def changed():
                im = sample()
                if im and im.crop((im.width//2-30, im.height//2-40, im.width//2+160, im.height//2+40)).tobytes() != first.crop((first.width//2-30, first.height//2-40, first.width//2+160, first.height//2+40)).tobytes():
                    return im
            after = wait(changed, 'frame change '+ext)
            after.save(out/(prefix+ext.lower()+'.png'))
            record(ext+' 独立进程播放画面区域像素变化')
            forward('sort/2.jpg')
            wait(lambda: solid(0), 'reset')
        if prefix != 'm3-':
            return
        for ext in ('gif', 'webp'):
            forward('large/stream.'+ext)
            wait(lambda: solid(2), 'large '+ext)
            time.sleep(2.9)
            assert p.poll() is None
            record(ext+' 大图播放后工作集', workingSetBytes=psutil.Process(p.pid).memory_info().rss)
            forward('sort/2.jpg')
            wait(lambda: solid(0), 'release')
    finally:
        stop()


def main():
    if not __debug__:
        raise RuntimeError("Run without -O so assertions are active")
    assert not any(p.info['name']=='TinyPicViewer.exe' for p in psutil.process_iter(['name']))
    files = {f.name:f.stat().st_size for f in package.iterdir()}
    log = (out/'m3-build.log').read_bytes()
    log = log.decode('utf-16' if log.startswith(b'\xff\xfe') else 'utf-8-sig')
    assert '    0 个错误' in log and '    0 个警告' in log and 'Portable build:' in log
    assert set(files)=={exe.name, exe.name+'.config'} and sum(files.values()) <= 10000000
    for file in files:
        shutil.copy2(package/file, work/file)
    (work/'settings.json').write_text('{}')
    record('Release 零警告、零错误及便携包白名单', files=files, bytes=sum(files.values()))
    fixtures()
    with tempfile.TemporaryDirectory(prefix='Tiny Pic Viewer M3 ') as tmp:
        file = Path(tmp)/'Long file name.jpg'
        shutil.copy2('0.jpg', file)
        shutil.copy2('1.jpg', Path(tmp)/'next.jpg')
        short = win32api.GetShortPathName(str(file))
        assert '~' in short
        probe(short)
    native()


if __name__ == '__main__':
    try:
        main()
    except Exception:
        checks.append(dict(name='verification', status='failed', detail=traceback.format_exc()))
        raise
    finally:
        passed = sum(c['status']=='passed' for c in checks)
        report = dict(method=[
            '在便携包副本中执行 WPF 探针，按 BGRA 逐像素对照 Pillow，透明像素忽略 RGB。GIF 含局部首帧、disposal 0–3，WebP 含 blend 和 dispose。',
            '使用阻塞任务检验通道上限，并在 WPF 窗口内定时触发方向键事件。悬停箭头验证 Click 事件，拖放验证 DataObject 路径选择。',
            '单实例竞态通过持有同名互斥量且无窗口模拟，分别释放和遗弃。截图和播放变化来自独立进程 PrintWindow，工作集为 psutil RSS 采样值。'
        ], date=datetime.datetime.now().astimezone().isoformat(),
                      sha256=hashlib.sha256((package/exe.name).read_bytes()).hexdigest(),
                      run='python -X utf8 scripts/m3-verify.py', checks=checks,
                      passed=passed, failed=len(checks)-passed)
        (out/'m3-verification.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf8')
        print('passed', passed, 'failed', len(checks)-passed)
