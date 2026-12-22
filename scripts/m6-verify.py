"""M6 verification suite (plus 3 M5 review fixes). Run after scripts/build.ps1 on an interactive Windows desktop."""
import hashlib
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

from PIL import Image, ImageDraw, ImageOps
import win32com.client
import win32gui
import win32process

spec = importlib.util.spec_from_file_location("m3", Path(__file__).with_name("m3-verify.py"))
m3 = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m3)
out, package = m3.out, m3.package
exe = package / "TinyPicViewer.exe"
checks, observations = [], []
report = dict(
    sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
    hardChecks=checks,
    observations=observations,
)


def check(name, ok, detail=None):
    checks.append(dict(name=name, status="passed" if ok else "failed", detail=detail))


def create_samples():
    Path("常规").mkdir()
    scene = ImageOps.colorize(Image.effect_noise((3840, 2160), 32), "#223b50", "#f0dca4")
    for i in range(1, 8):
        draw = ImageDraw.Draw(scene)
        draw.rectangle((1500, 800, 2200, 1400), fill=(25 * i, 110, 130))
        scene.save(Path(f"常规/{i:02}.jpg"), quality=88)

    # 297+ char Chinese long path
    long_path = Path("长" * 120) / ("图" * 120) / "超长.jpg"
    long_path.parent.mkdir(parents=True)
    scene.resize((640, 360)).save(long_path)

    # 5000-file directory for cold open & switch regression
    big_dir = Path("big5000")
    big_dir.mkdir()
    small = scene.resize((1280, 720))
    first_img = big_dir / "img_0001.jpg"
    small.save(first_img, quality=85)
    raw = first_img.read_bytes()
    for i in range(2, 5001):
        (big_dir / f"img_{i:04}.jpg").write_bytes(raw)
    return str(long_path.resolve()), str(first_img.resolve())


def measure_cold_open_5000(app_exe, target_img):
    # Cold start TinyPicViewer.exe on the 5000-file directory and wait until the window becomes visible with title/loaded.
    t0 = time.perf_counter()
    proc = subprocess.Popen([str(app_exe), target_img])
    hwnd_found = []
    try:
        deadline = time.perf_counter() + 10.0
        while time.perf_counter() < deadline:
            def enum_cb(hwnd, _):
                if win32gui.IsWindowVisible(hwnd):
                    _, pid = win32process.GetWindowThreadProcessId(hwnd)
                    if pid == proc.pid and win32gui.GetWindowText(hwnd) == "轻量图片查看器":
                        hwnd_found.append(hwnd)
            win32gui.EnumWindows(enum_cb, None)
            if hwnd_found:
                break
            time.sleep(0.01)
        elapsed_ms = round((time.perf_counter() - t0) * 1000, 2)
    finally:
        if hwnd_found:
            win32gui.PostMessage(hwnd_found[0], 0x0010, 0, 0)  # WM_CLOSE
        try:
            proc.wait(timeout=4)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait(timeout=3)
    return elapsed_ms, bool(hwnd_found)


def recycle_items(root, originals):
    items = win32com.client.Dispatch("Shell.Application").NameSpace(10).Items()
    found = {}
    for item in items:
        folder = item.ExtendedProperty("System.Recycle.DeletedFrom")
        if not folder or not folder.startswith(str(root) + os.sep):
            continue
        for path in originals:
            if folder == str(path.parent) and item.Name in (path.name, path.stem):
                found[path] = item
    return found


def run(root):
    files = sorted(p.name for p in package.iterdir())
    size = sum(p.stat().st_size for p in package.iterdir())
    report.update(packageBytes=size, files=files)
    check(
        "便携包白名单与 10 MB 上限",
        files == [exe.name, exe.name + ".config"] and size <= 10000000,
        dict(files=files, bytes=size),
    )

    for name in [exe.name, exe.name + ".config"]:
        shutil.copy2(package / name, root)
    m3.compile_probe("/main:M6Runner", m3.root / "scripts/M6Probe.cs")

    long_path, big_first = create_samples()
    originals = {p for p in (root / "常规").glob("*.jpg")}

    # Cold open 5000-file directory benchmark (outside Probe mutex)
    cold_ms, visible = measure_cold_open_5000(root / exe.name, big_first)
    check("性能回归：5000文件目录冷启动首图 ≤1000 ms", visible and cold_ms <= 1000, dict(coldOpenMs=cold_ms))

    # Remove settings.json created by cold open before Probe starts so state 1 is clean
    (root / "settings.json").unlink(missing_ok=True)

    expected_recycled = set()
    try:
        subprocess.run([str(root / "Probe.exe"), long_path, big_first], check=True, timeout=120)
        data = json.loads(Path("result.json").read_text(encoding="utf-8-sig"))
        checks.extend(data["checks"])
        observations.extend(data["observations"])
        expected_recycled = set(map(Path, data["recycled"]))

        report["performance"] = dict(
            coldOpen5000Ms=cold_ms,
            switch5000Ms=data["switchTimings"],
            switch5000MaxMs=max(data["switchTimings"]) if data["switchTimings"] else None,
            delete4kMs=data["deleteTimings"],
            delete4kMaxMs=max(data["deleteTimings"]) if data["deleteTimings"] else None,
        )

        for shot_name in ["m6-settings.png", "m6-settings-conflict.png", "m6-settings-readonly.png"]:
            shot = Path(shot_name)
            if shot.exists():
                shutil.copy2(shot, out / shot_name)
            check(f"截图产出：{shot_name}", shot.exists())
    finally:
        time.sleep(0.3)
        found = recycle_items(root, originals)
        # Also verify the 297-char long path is NOT in recycle bin
        all_bin_from_root = []
        items = win32com.client.Dispatch("Shell.Application").NameSpace(10).Items()
        for item in items:
            folder = item.ExtendedProperty("System.Recycle.DeletedFrom")
            if folder and folder.startswith(str(root) + os.sep):
                all_bin_from_root.append(dict(name=item.Name, deletedFrom=folder))
        report["recycleBin"] = all_bin_from_root
        check(
            "回收站核验：仅常规删除项入站，297字符超长路径永久删除未入站",
            bool(expected_recycled) and set(found) == expected_recycled and len(all_bin_from_root) == len(expected_recycled),
            dict(expected=len(expected_recycled), matched=len(found), totalInBin=len(all_bin_from_root)),
        )
        for p, item in found.items():
            if not p.exists():
                item.InvokeVerb("undelete")
        deadline = time.monotonic() + 6
        while any(not p.exists() for p in found) and time.monotonic() < deadline:
            time.sleep(0.1)
        remaining = recycle_items(root, originals)
        observations.append(dict(restored=sum(p.exists() for p in found), remainingInBin=list(map(str, remaining))))


if __name__ == "__main__":
    previous = Path.cwd()
    # Backup any existing settings.json in artifacts/TinyPicViewer
    pkg_settings = package / "settings.json"
    backup_settings = pkg_settings.read_bytes() if pkg_settings.exists() else None
    try:
        with tempfile.TemporaryDirectory(prefix="m6-", dir=out) as folder:
            try:
                os.chdir(folder)
                run(Path(folder))
            finally:
                os.chdir(previous)
        check("临时目录清理", not Path(folder).exists())
    except Exception:
        check("verification", False, traceback.format_exc())
    finally:
        if backup_settings is not None:
            pkg_settings.write_bytes(backup_settings)
        elif pkg_settings.exists():
            pkg_settings.unlink()

    report["passed"] = sum(item["status"] == "passed" for item in checks)
    report["failed"] = len(checks) - report["passed"]
    (out / "m6-verification.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    for item in checks:
        if item["status"] == "failed":
            print("FAIL:", item)
    print(report["passed"], "passed", report["failed"], "failed")
    raise SystemExit(bool(report["failed"]))
