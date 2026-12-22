"""Run after build.ps1 on an interactive Windows desktop. No changes to user settings."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import statistics
import struct
import subprocess
import tempfile
import time
import traceback

from PIL import Image, ImageDraw, ImageOps
from PIL.TiffImagePlugin import IFDRational
import win32com.client

spec = importlib.util.spec_from_file_location("m3", Path(__file__).with_name("m3-verify.py"))
m3 = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m3)
out, package = m3.out, m3.package
exe = package/"TinyPicViewer.exe"
checks, observations = [], []
report = dict(sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), hardChecks=checks, observations=observations)


def check(name, ok, detail=None):
    checks.append(dict(name=name, status="passed" if ok else "failed", detail=detail))


def samples():
    for name in ["照片 组", "单张", "损坏", "动画", "缓存", "无回收站", "锁定", "只读", "外部"]:
        Path(name).mkdir()
    scene = ImageOps.colorize(Image.effect_noise((3840, 2160), 32), "#254158", "#f2dfa8")
    tags = Image.Exif()
    tags[271], tags[272] = "NIKON CORPORATION", "NIKON Z 8"
    tags[34853] = {1: "N", 2: tuple(map(IFDRational, [31, 11, 13]))}
    for i in range(1, 11):
        draw = ImageDraw.Draw(scene)
        draw.rectangle((1550, 800, 2250, 1400), fill=(22*i, 100, 120))
        path = Path(f"照片 组/{i:02}.jpg")
        scene.save(path, quality=89, exif=tags)
        if i == 1:
            data = path.read_bytes()
            for n in [11, 13]:
                pair = struct.pack(">II", n, 1)
                assert data.count(pair) == 1
                data = data.replace(pair, bytes(8))
            path.write_bytes(data)
    long_path = Path("长"*120)/("图"*120)/"超长.jpg"
    long_path.parent.mkdir(parents=True)
    for path in ["单张/山景.jpg", "无回收站/海边.jpg", "锁定/日落.jpg", "只读/保留.jpg", "只读/照片.jpg",
                 "外部/1.jpg", "外部/2.jpg", long_path]:
        scene.resize((640, 360)).save(path)
    for path in Path("只读").iterdir():
        path.chmod(0o444)
    Path("损坏/bad.jpg").write_bytes(b"invalid")
    frames = [Image.new("RGB", (960, 540), (i*6, 90, 180)) for i in range(36)]
    frames[0].save("动画/play.gif", save_all=True, append_images=frames[1:], duration=65, loop=0)
    frames[0].save("缓存/small.gif", save_all=True, append_images=frames[1:4], duration=90, loop=0)
    return long_path


def recycle_items(root, originals):
    # Never enumerate/delete $R or $I files directly. Only restore exact matches from this unique run.
    items = win32com.client.Dispatch("Shell.Application").NameSpace(10).Items()
    found = {}
    for item in items:
        folder = item.ExtendedProperty("System.Recycle.DeletedFrom")
        if not folder or not folder.startswith(str(root)+os.sep):
            continue
        for path in originals:
            if folder == str(path.parent) and item.Name in (path.name, path.stem):
                found[path] = item
    return found


def run(root):
    files = sorted(p.name for p in package.iterdir())
    size = sum(p.stat().st_size for p in package.iterdir())
    report.update(packageBytes=size, files=files)
    check("便携包白名单与 10 MB 上限", files == [exe.name, exe.name+".config"] and size <= 10000000)
    for name in [exe.name, exe.name+".config"]:
        shutil.copy2(package/name, root)
    m3.compile_probe("/main:M5Runner", m3.root/"scripts/M5Probe.cs")
    path = samples()
    originals = {p for p in root.rglob("*") if p.suffix in (".jpg", ".gif")}
    expected = set()
    try:
        subprocess.run([root/"Probe.exe", path], check=True, timeout=100)
        data = json.loads(Path("result.json").read_text(encoding="utf-8-sig"))
        checks.extend(data["checks"])
        observations.extend(data["observations"])
        observations.append(dict(shellTrace=data["trace"].splitlines()))
        expected = set(map(Path, data["recycled"]))
        times = data["timings"]
        if times:
            report["performance"] = dict(samplesMs=times, meanMs=round(statistics.mean(times), 2), maxMs=max(times),
                method="本地 3840×2160 JPG，960×640 窗口，详情展开，预取命中。从向模态窗口投递 Enter 至删除完成、WPF 调度与画布 RenderTargetBitmap 渲染并回读中心像素。不含等待用户确认及显示器扫描。")
        for name in ["confirm", "error", "permanent"]:
            shot = Path(f"m5-delete-{name}.png")
            if shot.exists():
                shutil.copy2(shot, out)
            check(shot.name, shot.exists())
    finally:
        time.sleep(.3)
        found = recycle_items(root, originals)
        report["recycleBin"] = [dict(name=p.name, deletedFrom=str(p.parent), shellName=item.Name)
                                for p, item in found.items()]
        check("Shell.NameSpace(10) 原文件名和原路径逐一匹配，永久删除样本未入站",
              bool(expected) and set(found) == expected, dict(expected=len(expected), matched=len(found)))
        for p, item in found.items():
            if not p.exists():
                item.InvokeVerb("undelete")
        deadline = time.monotonic()+6
        while any(not p.exists() for p in found) and time.monotonic() < deadline:
            time.sleep(.1)
        remaining = recycle_items(root, originals)
        observations.append(dict(restored=sum(p.exists() for p in found), remainingInBin=list(map(str, remaining))))


if __name__ == "__main__":
    previous = Path.cwd()
    try:
        with tempfile.TemporaryDirectory(prefix="m5-", dir=out) as folder:
            try:
                os.chdir(folder)
                run(Path(folder))
            finally:
                os.chdir(previous)
        check("临时目录清理", not Path(folder).exists())
    except Exception:
        check("verification", False, traceback.format_exc())
    report["passed"] = sum(item["status"] == "passed" for item in checks)
    report["failed"] = len(checks) - report["passed"]
    (out/"m5-verification.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    for item in checks:
        if item["status"] == "failed":
            print(item)
    print(report["passed"], "passed", report["failed"], "failed")
    raise SystemExit(bool(report["failed"]))
