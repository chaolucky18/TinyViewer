"""Offline M3 review regression. Run from a Windows desktop with the viewer closed."""
import ctypes
import datetime
import hashlib
import importlib.util
import json
import os
import io
import struct
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import traceback

from PIL import Image, ImageDraw
import psutil
import win32api
import win32gui

spec = importlib.util.spec_from_file_location('m3', Path(__file__).with_name('m3-verify.py'))
m3 = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m3)
out, package = m3.out, m3.package
work = m3.work = out/'m3r-test'
exe = m3.exe = work/'TinyPicViewer.exe'
checks = m3.checks
info = []
curves = {}
limit = 150_000_000


def opaque_disposal():
    # Nontransparent red screen, then an opaque blue patch. Expected alpha
    # outside the patch follows the viewer policy, not Pillow's palette fill.
    palette = bytes.fromhex('00ff00 ff0000 0000ff') + bytes(759)
    header = b'GIF89a'+struct.pack('<HHBBB',32,24,247,0,0)+palette
    body = b''
    for x,y,w,h,index,disposal in [(0,0,32,24,1,2),(8,6,16,12,2,1)]:
        patch = Image.new('P',(w,h),index)
        patch.putpalette(palette)
        buf = io.BytesIO()
        patch.save(buf,'GIF',optimize=False)
        part = buf.getvalue()[len(header):-1]
        assert part[0]==44
        body += b'!\xf9\x04'+struct.pack('<BHBB',disposal*4,100,0,0)
        body += b','+struct.pack('<HH',x,y)+part[5:]
    Path('opaque').mkdir(exist_ok=True)
    Path('opaque/clear.gif').write_bytes(header+body+b';')
    expected = Image.new('RGBA',(32,24))
    expected.paste('blue',(8,6,24,18))
    Path('opaque/expected.raw').write_bytes(expected.tobytes('raw','BGRA'))


def prepare():
    if not __debug__:
        raise RuntimeError('Run without -O')
    assert not any(p.info['name']=='TinyPicViewer.exe' for p in psutil.process_iter(['name']))
    work.mkdir(exist_ok=True)
    os.chdir(work)
    files = {f.name:f.stat().st_size for f in package.iterdir()}
    log = (out/'m3r-build.log').read_bytes()
    log = log.decode('utf-16' if log.startswith(b'\xff\xfe') else 'utf-8-sig')
    assert '    0 个错误' in log and '    0 个警告' in log and 'Portable build:' in log
    assert set(files)=={exe.name, exe.name+'.config'} and sum(files.values()) <= 10_000_000
    for file in files:
        shutil.copy2(package/file, work/file)
    (work/'settings.json').write_text('{}')
    m3.record('Release 零警告零错误与便携白名单', files=files, bytes=sum(files.values()))
    m3.fixtures()
    opaque_disposal()
    Path('return').mkdir(exist_ok=True)
    shutil.copyfile('single/one.jpg','return/one.jpg')
    Path('near').mkdir(exist_ok=True)
    for name in ('a','c'):
        shutil.copyfile('0.jpg', 'near/'+name+'.jpg')
    images = [Image.new('RGB', (512,256), (i*2,110,240-i*2)) for i in range(120)]
    for i, image in enumerate(images):
        draw = ImageDraw.Draw(image)
        draw.ellipse((i*3,40,i*3+110,150),fill='#edca36')
        draw.rectangle((150,190,150+i*2,220),fill='#4462b4')
    images[0].save('near/b.gif', save_all=True, append_images=images[1:], loop=0, duration=50)
    with Image.open('near/b.gif') as gif:
        gif.seek(60)
        Path('near/60.raw').write_bytes(gif.convert('RGBA').tobytes('raw','BGRA'))
    m3.compile_probe('/define:M3R', m3.root/'scripts/M3RProbe.cs')


def curve(ext):
    subprocess.run([work/'Probe.exe','curve',ext], check=True, timeout=65)
    d = json.loads(Path(ext+'.json').read_text())
    samples = d['samples']
    assert len(samples)==30 and all(0<=s['elapsedMs']-i*1000<500 for i,s in enumerate(samples,1))
    assert all(a['displayedChanges']<b['displayedChanges'] for a,b in zip(samples,samples[1:]))
    d['peak'] = {k:max(s[k] for s in samples) for k in ('rss','privateBytes')}
    d['aboveReference'] = d['peak']['rss']>limit
    d['firstSecond'] = samples[0]
    d['end30'] = samples[-1]
    d['last5MeanRss'] = round(sum(s['rss'] for s in samples[-5:])/5)
    curves[ext] = d
    m3.record(ext+' 连续播放与逐秒采样完整性', samples=len(samples))
    info.append(dict(name=ext+' 动图工作集', peak=d['peak'], referenceBytes=limit,
                     status='above_reference' if d['aboveReference'] else 'observed'))



def probe():
    with tempfile.TemporaryDirectory(prefix='Tiny Pic Viewer M3R ') as tmp:
        file = Path(tmp)/'Long file name.jpg'
        shutil.copyfile('0.jpg', file)
        shutil.copyfile('1.jpg', Path(tmp)/'next.jpg')
        short = win32api.GetShortPathName(str(file))
        assert '~' in short
        rc = subprocess.run([work/'Probe.exe',short], timeout=100).returncode
        checks.extend(json.loads(Path('probe.json').read_text(encoding='utf-8-sig')))
        if rc:
            raise RuntimeError('WPF probe failed')


def gate(name, ok, **values):
    checks.append(dict(name=name, status='passed' if ok else 'failed', **values))
    print(name, ok, values, flush=True)


def visible(h, index):
    im = m3.capture(h)
    w,b = im.size
    dpi = ctypes.windll.user32.GetDpiForWindow(ctypes.c_void_p(h))/96
    scale = min((w-40*dpi)/3840,(b-128*dpi)/2160,1)
    rgb = [(220,48,29),(26,195,123),(37,98,238)][index%3]
    for x in (-1360,0,1360):
        for y in (-680,0,680):
            pixel = im.getpixel((round(w/2+scale*x), round(b/2+8*dpi+scale*y)))
            if max(abs(a-b) for a,b in zip(pixel,rgb))>16:
                return False
    return True


def timings():
    # Reuse M2's 4K photos with nine colored markers, read-only.
    many = out/'m2-fixtures'/'5000'
    solo = out/'m2-fixtures'/'standalone'/'4K.jpg'
    if not solo.exists() or len(list(many.glob('*.jpg')))!=5000:
        # Clean checkout without the historical local photos.
        many = work/'5000'
        many.mkdir(exist_ok=True)
        for i in range(1,5001):
            dest = many/f'{i}.jpg'
            src = work/f'{i//900}-{i%3}.jpg'
            if not src.exists():
                shutil.copyfile(work/f'{i%3}.jpg',src)
            if not dest.exists():
                os.link(src,dest)
        solo = work/'solo'/'4K.jpg'
        solo.parent.mkdir(exist_ok=True)
        shutil.copyfile('0.jpg',solo)
    assert len(list(many.glob('*.jpg')))==5000
    info.append(dict(name='耗时样本',directory=str(many),single=str(solo),status='observed'))
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    def elapsed(t):
        return round((time.perf_counter()-t)*1000,2)
    def wait_image(index):
        end = time.perf_counter()+5
        while time.perf_counter()<end:
            if visible(h,index):
                return
            time.sleep(.004)
        raise TimeoutError(index)

    for mode in ('small','maximized','single'):
        Path('settings.json').write_text(json.dumps(dict(Width=960,Height=640,Left=90,Top=80,Scale=1)))
        path = many/'2500.jpg' if mode!='single' else solo
        start = time.perf_counter()
        p = subprocess.Popen([exe,path])
        h = None
        try:
            h = m3.wait(lambda:m3.windows(p.pid),'no window')[0]
            if mode=='maximized':
                win32gui.ShowWindow(h,3)
                m3.wait(lambda:ctypes.windll.user32.IsZoomed(ctypes.c_void_p(h)),'maximize')
            index = 0 if mode=='single' else 2500
            wait_image(index)
            first = elapsed(start)
            client = win32gui.GetClientRect(h)
            time.sleep(1)
            rss = psutil.Process(p.pid).memory_info().rss
            if mode=='single':
                gate('单张普通 4K JPG 工作集 ≤150 MB',rss<=limit,rss=rss)
                continue
            gate(mode+' 5000 张首图 ≤1000 ms',first<=1000,firstMs=first,client=client)
            info.append(dict(name=mode+' 5000 张首图后 1 秒',rss=rss,
                             status='above_reference' if rss>limit else 'observed'))
            for step in (1,-1):
                values = []
                for i in range(12):
                    index += step
                    key = 39 if step>0 else 37
                    start = time.perf_counter()
                    win32gui.PostMessage(h,256,key,1)
                    win32gui.PostMessage(h,257,key,0xc0000001)
                    wait_image(index)
                    values.append(elapsed(start))
                gate(mode+(' →' if step==1 else ' ←')+' 逐张 ≤300 ms',max(values)<=300,
                     timesMs=values,meanMs=round(sum(values)/len(values),2),maxMs=max(values))
        finally:
            if p.poll() is None:
                if h:
                    win32gui.PostMessage(h,16,0,0)
                else:
                    p.terminate()
                p.wait(6)



def native():
    def observe(name, **data):
        info.append(dict(name=name,**data,
                         status='above_reference' if data['workingSetBytes']>limit else 'observed'))
    m3.native('m3r-', memory=observe)


def write_report():
    sha = hashlib.sha256((package/exe.name).read_bytes()).hexdigest()
    passed = sum(c['status']=='passed' for c in checks)
    failed = sum(c['status']=='failed' for c in checks)
    report = dict(
        sha256=sha, date=datetime.datetime.now().astimezone().isoformat(),
        run='python -X utf8 scripts/m3r-verify.py',
        passed=passed, failed=failed, hardChecks=checks, observations=info,
        method=[
            '只统计 hardChecks。普通单张 4K JPG 的工作集门槛为 150000000 字节。动图和多图压力数据另列，超出参考值标 above_reference。',
            '每条曲线在新建 x64 .NET Framework 探针进程中加载原样 Release EXE 和真实 WPF 窗口（960×640 DIP），空窗为基线；含探针开销。每秒记录进程 RSS、PrivateBytes、累计 GC.CollectionCount 和画布位图实际切换次数 displayedChanges。',
            '动图计时从已启动窗口 OpenImage 至首帧进入画布且调度器处理到 Background 优先级。30 秒后切单张 JPG，等待 5 秒，再仅在探针内强制 GC 并等待 0.5 秒。峰值为 30 个样本的最大值。',
            '5000 张为本地 4K 硬链接，优先沿用 M2 标记图。每种窗口均冷启动新 EXE，未清 OS 缓存。计时从 Popen 前至 PrintWindow 九处像素正确，最大化包含显示窗口后立即最大化。等待 1 秒后 PostMessage 连续右 12 次再左 12 次，逐张验像素，不等待预取。非资源管理器双击或物理屏幕呈现计时。',
            'GIF/WebP 局部帧对照 Pillow，透明区忽略 RGB。不透明 disposal 2 对照独立构造的透明背景与蓝色块。旧版 WebP 使用尺寸模拟。单实例模拟旧进程释放与遗弃互斥量。'
        ], curves=curves)
    (out/'m3r-verification.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf8')
    print('passed',passed,'failed',failed,'observations',len(info),flush=True)
    return failed


def main():
    try:
        prepare()
    except Exception:
        gate('准备构建与夹具',False,detail=traceback.format_exc())
        return write_report()
    for name, test in [('timings',timings),('probe',probe),('native',native),
                       *[(ext,lambda ext=ext:curve(ext)) for ext in ('webp','gif','near')]]:
        try:
            test()
        except Exception:
            gate(name,False,detail=traceback.format_exc())
        write_report()
    return sum(c['status']=='failed' for c in checks)


if __name__=='__main__':
    raise SystemExit(int(main()>0))

