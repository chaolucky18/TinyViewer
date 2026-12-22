"""Offline desktop verification. Optional baseline/ contains the original M3R package."""
import datetime
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import traceback

from PIL import Image, ImageDraw, ImageChops, ImageOps
from PIL.TiffImagePlugin import IFDRational as R
import psutil
import win32api

spec = importlib.util.spec_from_file_location('review', Path(__file__).with_name('m3r-verify.py'))
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)
m3 = review.m3
out, package = m3.out, m3.package
work = m3.work = out/'m4-test'
exe = m3.exe = work/'TinyPicViewer.exe'
checks, observations, curves = m3.checks, [], {}


def photos():
    Path('照片 样本').mkdir(exist_ok=True)
    xmp = b"""<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
      <rdf:Description rdf:about="" xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:exif="http://ns.adobe.com/exif/1.0/"
        tiff:Make="Nikon" tiff:Model="Z 8" exif:FNumber="28/10" exif:DateTimeOriginal="2024-02-29T10:04:05+08:00"
        exif:GPSLatitude="31,13.82496N" exif:GPSLongitude="121,28,25.3236E">
        <exif:ISOSpeedRatings><rdf:Seq><rdf:li>640</rdf:li></rdf:Seq></exif:ISOSpeedRatings>
      </rdf:Description></rdf:RDF></x:xmpmeta>"""
    Image.new('RGB',(100,100)).save('xmp.jpg',xmp=xmp)
    # Wide scene with fine detail for fit / re-centering checks.
    im = Image.linear_gradient('L').resize((2400, 1200))
    im = ImageOps.colorize(im, '#264f86', '#f39d65', '#f4cc9a', midpoint=139)
    draw = ImageDraw.Draw(im)
    draw.ellipse((1580, 380, 1830, 630), fill='#fff2c9')
    for i, color in enumerate(['#bd7873','#825a70','#4b435f','#273955','#162a42']):
        import math
        points = [(x, 640+i*108+int(88*math.sin(x/244+i*2)+45*math.sin(x/124+i)+
                                     15*math.cos(x/37+i))) for x in range(0,2401,5)]
        draw.polygon(points+[(2400,1200),(0,1200)],fill=color)
    for name, ns, ew in [('夕照 NE.jpg','N','E'),('夕照 SW.jpg','S','W'),('山景.webp','S','W'),
                         ('invalid.jpg','N','E'),('range.webp','N','E')]:
        broken = name.startswith('invalid')
        outside = name.startswith('range')
        tags = Image.Exif()
        tags[271], tags[272] = 'Canon', 'Canon EOS R5' if ns=='N' else 'EOS R6'
        tags[34665] = {36867:'2024:02:30 99:60:61' if broken else '2024:02:29 17:08:09',
                       33437:R(28,10), 33434:R(1,250) if ns=='N' else R(2,1),
                       34855:400, 37386:R(50,1), 42036:'RF50mm F1.8 STM'}
        tags[34853] = {1:ns, 2:(R(91 if outside else 31),R(13),R(494976,10000)),
                       3:ew, 4:(R(180 if outside else 121),R(28),R(253236,10000))}
        path = Path('照片 样本')/name
        im.save(path, exif=tags, quality=92)
        if broken:
            import struct
            data = path.read_bytes()
            for num,den in [(14,5),(30936,625),(63309,2500)]:
                key = struct.pack('>II',num,den)
                assert data.count(key)==1
                data = data.replace(key,struct.pack('>II',num,0))
            path.write_bytes(data)
    Path('prefetch').mkdir(exist_ok=True)
    Path('prefetch/1.jpg').write_bytes(b'bad')
    shutil.copyfile('single/one.jpg','prefetch/2.jpg')


def motion():
    review.opaque_disposal()
    import struct
    data = Path('opaque/clear.gif').read_bytes()
    Path('opaque/partial.gif').write_bytes(data[:6]+struct.pack('<HH',48,36)+data[10:])
    Path('near').mkdir(exist_ok=True)
    for name in ('a','c'):
        shutil.copyfile('0.jpg','near/'+name+'.jpg')
    frames = [Image.new('RGB',(512,256),(i*2,110,240-i*2)) for i in range(120)]
    for i,im in enumerate(frames):
        draw = ImageDraw.Draw(im)
        draw.ellipse((i*3,40,i*3+110,150),fill='#edca36')
        draw.rectangle((150,190,150+i*2,220),fill='#4462b4')
    frames[0].save('near/b.gif',save_all=True,append_images=frames[1:],loop=0,duration=50)
    with Image.open('near/b.gif') as gif:
        gif.seek(60)
        Path('near/60.raw').write_bytes(gif.convert('RGBA').tobytes('raw','BGRA'))
    # Three distinct moving, lossy 60 MiB sets with >256 decoded colors.
    Path('color').mkdir(exist_ok=True)
    ramp = Image.linear_gradient('L').resize((512,256))
    base = Image.merge('RGB',(ramp.rotate(90,expand=True).resize(ramp.size),ramp,
                              Image.radial_gradient('L').resize(ramp.size)))
    for j in range(3):
        frames = [ImageChops.offset(base, i*(3+j)+j*50, i*2+j*40) for i in range(120)]
        path = Path(f'color/{j}.webp')
        frames[0].save(path,save_all=True,append_images=frames[1:],loop=0,duration=50,
                       quality=82,method=2,lossless=False)
        with Image.open(path) as im:
            assert im.n_frames==120 and b'VP8 ' in path.read_bytes()
            for i in range(im.n_frames):
                im.seek(i)
                assert im.getcolors(256) is None


def compile_probe():
    m3.compile_probe('/main:M4Runner',m3.root/'scripts/M3RProbe.cs',m3.root/'scripts/M4Probe.cs',
                     *sorted((m3.root/'scripts').glob('M4Checks*.cs')))


def load(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def run_probe(folder, mode, *args):
    # Each process resolves TinyPicViewer.exe beside Probe.exe, using the same fixtures.
    Path('checks.json').write_text('[]')
    (folder/'settings.json').write_text('{}')
    rc = subprocess.run([folder/'Probe.exe',mode,*args],timeout=85).returncode
    checks.extend(load('checks.json'))
    if rc:
        raise RuntimeError(f'{folder.name} {mode} failed')


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def measure(folder, version):
    for mode in ['gif','webp','release']:
        print(version,mode,flush=True)
        run_probe(folder,mode)
        data = load(mode+'.json')
        data['sha256'] = sha(folder/exe.name)
        if mode!='release':
            samples = data['samples']
            assert len(samples)==30 and all(0<=s['elapsedMs']-1000*i<500 for i,s in enumerate(samples,1))
            assert all(a['displayedChanges']<b['displayedChanges'] for a,b in zip(samples,samples[1:]))
            data['peak'] = {key:max(s[key] for s in samples) for key in ['rss','privateBytes']}
            data['privateGrowth'] = data['peak']['privateBytes']-samples[0]['privateBytes']
            if version=='M4':
                assert data['privateGrowth'] < 50*1024*1024
            m3.record(version+' '+mode+' 120 帧完整播放与 30 秒采样', changes=data['changes'])
        else:
            assert data['live']==0
            if version=='M4':
                for key in ['rss','privateBytes']:
                    assert data['afterGc'][key] < data['history'][-1]['sample'][key]
            m3.record(version+' 连开四张并回到 JPG 后缓存均不可达')
        curves[version+'-'+mode] = data
        shutil.copyfile(mode+'.json',version+'-'+mode+'.json')


def baseline():
    old = work/'baseline'
    if not (old/exe.name).exists():
        observations.append(dict(name='无 M3R 包，跳过旧版对照'))
        return
    assert sha(old/exe.name)==load(out/'m3r-verification.json')['sha256']
    for name in ['Probe.exe','Probe.exe.config']:
        shutil.copyfile(name,old/name)
    measure(old,'M3R')


def details():
    with tempfile.TemporaryDirectory(prefix='Tiny Pic M4 ') as tmp:
        path=Path(tmp)/'Long file name.jpg'
        shutil.copyfile('single/one.jpg',path)
        short=win32api.GetShortPathName(str(path))
        assert '~' in short
        run_probe(work,'details',short)


def native():
    subprocess.run(['powershell.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',
                    m3.root/'scripts/m4-native.ps1',work/'照片 样本/夕照 NE.jpg',work/'照片 样本/山景.webp'],
                   check=True,timeout=50)
    m3.record('便携 EXE 命令行与真实系统打开对话框，UI Automation 操作开关并读取路径')


def prepare():
    if not __debug__:
        raise RuntimeError('Run without -O')
    assert not any(p.info['name']=='TinyPicViewer.exe' for p in psutil.process_iter(['name']))
    work.mkdir(exist_ok=True)
    os.chdir(work)
    files = {f.name:f.stat().st_size for f in package.iterdir()}
    log = (out/'m4-build.log').read_bytes()
    log = log.decode('utf-16' if log.startswith(b'\xff\xfe') else 'utf-8-sig')
    assert ('    0 个错误' in log and '    0 个警告' in log or
            '    0 Error(s)' in log and '    0 Warning(s)' in log) and 'Portable build:' in log
    assert set(files)=={exe.name,exe.name+'.config'} and sum(files.values())<=10_000_000
    for file in files:
        shutil.copy2(package/file,work/file)
        assert sha(package/file)==sha(work/file)
    m3.record('Release 零警告零错误，白名单与 10 MB 上限', files=files, bytes=sum(files.values()))
    import re
    source = m3.root/'src/TinyPicViewer'
    forbidden = r'Hyperlink|NavigateUri|System\.Net|WebClient|HttpClient|WebRequest|Process\.Start|ShellExecute|wininet|winhttp|ws2_32|地图|https?://'
    inspected = []
    for file in [*source.glob('*.cs'),*source.glob('*.xaml')]:
        text = file.read_text(encoding='utf-8-sig').replace('http://schemas.microsoft.com/winfx/2006/xaml','')
        assert not re.search(forbidden,text,re.I), file.name
        inspected.append(file.name)
    m3.record('应用源码静态检查，无超链接、地图、外部启动或常见联网 API', inspected=inspected)
    m3.fixtures()
    photos()
    motion()
    m3.record('三张有损 WebP 逐帧均超过 256 色，512×256×120',
              fixtures={path:sha(path) for path in ['near/b.gif','color/0.webp','color/1.webp','color/2.webp']})
    compile_probe()


def report():
    passed=sum(c['status']=='passed' for c in checks)
    failed=sum(c['status']=='failed' for c in checks)
    metrics=[]
    for name,data in curves.items():
        metrics.append(dict(name=name,firstMs=data.get('firstMs'),peak=data.get('peak'),
                            privateGrowth=data.get('privateGrowth'),afterGc=data.get('afterGc')))
    result=dict(sha256=sha(package/exe.name),date=datetime.datetime.now().astimezone().isoformat(),
                run='python -X utf8 scripts/m4-verify.py',passed=passed,failed=failed,
                hardChecks=checks,observations=observations+metrics,curves=curves,
                method=[
                    '只统计 hardChecks。内存绝对值和首帧耗时为观测项。每条曲线独立进程，加载未修改 EXE，含 WPF 探针开销。',
                    '960×640 DIP，打开至画布首帧，之后每秒记录 RSS 和 PrivateBytes（字节）、位图变化和 GC 次数。peak 取 30 个样本最大值，privateGrowth 相对第 1 秒。M4 增幅须小于 50 MiB。',
                    '分进程连续播放 3 张不同有损 WebP 和 1 张 GIF 各一整轮，回到单张 JPG 后重绘，探针执行 GC、等待终结器、再次 GC、等待 2 秒。检查旧缓存弱引用及 M4 回落。',
                    '按钮和菜单使用 WPF 点击与 UI Automation，拖放用 FileDrop 路由事件。复制在写入系统剪贴板前截获数据。截图为 WPF 客户区渲染。离线检查为源码检查，未抓包。',
                    'GIF 和 WebP 局部帧对照 Pillow，完全透明处忽略 RGB。GIF disposal 2 与索引第 60 帧含透明 RGB 逐字节比较。'
                ])
    (out/'m4-verification.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
    print('passed',passed,'failed',failed,flush=True)
    return failed


def main():
    for name,test in [('prepare',prepare),('details',details),('native',native),
                      ('motion',lambda:run_probe(work,'motion')),('baseline',baseline),('M4',lambda:measure(work,'M4'))]:
        print(name,flush=True)
        start=len(checks)
        try:
            test()
        except Exception:
            message=traceback.format_exc()
            print(message,flush=True)
            if not any(c['status']=='failed' for c in checks[start:]):
                checks.append(dict(name=name,status='failed',detail=message))
            if name=='prepare':
                break
        report()
    return int(report()>0)


if __name__=='__main__':
    raise SystemExit(main())
