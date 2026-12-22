# TinyViewer

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D4?style=flat-square)
![Runtime](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square)
![License](https://img.shields.io/badge/License-MIT-green?style=flat-square)
![Offline](https://img.shields.io/badge/Offline-100%25%20Portable-2ea44f?style=flat-square)

**极致轻量、秒开响应、完全离线的 Windows 开源图片查看器。**  
基于 C# 12、WPF 与 `.NET Framework 4.8` 构建，免安装、零外部运行时依赖，并通过轻量化双模插件架构在保持百 KB 级本体的同时按需扩展现代与专业格式。

---

## 核心亮点

- **百 KB 级便携本体**：核心便携包（含主程序、契约程序集及 4 项官方默认插件）解压后仅约 **335 KB** / ZIP 压缩包约 **170 KB**（远低于 10 MB 体积预算）。
- **毫秒级启动与切图**：5000 张 4K JPEG 目录冷启动首图 **~557 ms**，单张 4K 图冷启动 **~369 ms**；左右切图均值 **~24 ms**，回收站删除后切换下张均值 **~59 ms**。
- **低内存占用**：常规看图态（4K 单图、默认随包插件启用）进程工作集约 **~98 MB**；当前图与相邻预取共享 **60 MiB** 解码像素预算。
- **100% 离线纯净**：零联网请求、零遥测、零广告；默认关联图片格式仅写入 `HKEY_CURRENT_USER`，无需管理员权限。
- **流畅动图播放控制**：支持 GIF 与动态 WebP 悬浮胶囊播放条，内置暂停/继续、逐帧单步、可拖拽进度条、五档倍速调速与流式大动图预算管控。
- **双模懒加载插件**：支持声明式 `plugin.json` 外部 CLI 工具与懒加载 `.NET` DLL 插件，首图呈现前零插件 DLL 抢占加载，官方附带直方图、画布工具、系统命令与 ICO/TIFF 解码插件，并可选配重型解码包（HEIC / AVIF / SVG / 相机 RAW）。

> **实测口径说明**：上述性能与体积指标来自 `scripts/v2-verify.py`（59/59 通过）在预热系统文件缓存条件下对 `TinyViewer v2.0.0` 发布包的自动化回归实测；实际冷盘与硬件表现可能有所差异。

---

## 界面预览

> 正式实机截图归档目录预留于 `docs/screenshots/`，后续将补齐以下界面截图：
> - 主窗口看图界面：`docs/screenshots/main-window.png`
> - 动图悬浮胶囊控制条：`docs/screenshots/anim-controls.png`
> - 设置弹窗（双路径配置 / 快捷键 / 插件管理）：`docs/screenshots/settings.png`

在截图补齐前，可直接用浏览器打开仓库内置的离线交互原型查看界面布局与视觉风格：[docs/界面草图.html](docs/界面草图.html)。

---

## 功能总览

全部核心功能均提供完整的鼠标操作路径，即使清空全部 8 项自定义快捷键，仍可通过顶部工具栏、画布悬停按钮与右键菜单完成 **100% 操作**。

### 1. 极速看图、缩放平移与自然排序循环浏览
- 支持双击（设为默认后）、右键“打开方式”、拖入窗口与文件选择对话框 4 种打开方式；采用单实例运行（`WM_COPYDATA` 转交），弹窗开启期间的新请求会延后至关闭弹窗后执行。
- 内置核心格式：**JPG / JPEG、PNG、BMP、GIF、WebP**（大小写不敏感），支持透明灰白棋盘格背景及 JPEG / 静态 WebP 的 EXIF 方向自动摆正。
- 同文件夹按 Windows 资源管理器自然名称顺序循环浏览，自动跳过非图片与失效文件。
- 大图默认适应窗口、小图默认 100%，支持以光标为中心的滚轮缩放、左键拖动平移以及切图比例自动重置。
- 首图解码与目录扫描并行执行；切图与关闭窗口时安全释放解码流与非托管资源。

### 2. GIF 与动态 WebP 悬浮胶囊播放控制
- 播放多帧 GIF 或动态 WebP 时，画布底部浮现半透明胶囊控制条；静态图（含单帧 GIF、静态 WebP）自动隐藏且不占用画布高度。
- **自动淡出防遮挡**：鼠标静止 2 秒后平滑淡出并允许点击穿透至画布；鼠标移动、悬停控制条、拖拽进度条、展开倍速菜单或暂停时保持常显。
- **完整控制能力**：支持暂停/继续（含第 8 项自定义快捷键）、逐帧单步（首尾循环）、可点击与拖拽的进度条。
- **精准读数与倍速**：实时显示 `1-based 帧号/总帧数 · 当前秒/总秒`（例如 `12/48 · 1.2s/4.8s`）；提供 `0.25x / 0.5x / 1x / 2x / 4x` 五档倍速切换，切图后自动重置为播放态与 `1x`。
- **流式大动图管控**：超过 **60 MiB** 像素预算的大动图自动进入视口流式解码播放，配合串行合并与节流 Seek 状态机，连续高频拖拽进度条不卡死、不花屏；有限循环动图播完停在末帧后可随时拖拽或点击播放重播。

### 3. 状态栏、详细信息面板与 RGB + 亮度直方图
- 底部状态栏常显文件名、像素尺寸、文件大小、格式、修改时间、缩放比例及当前序号 / 总数。
- 右侧可收起详细信息面板在独立后台通道按需读取：完整文件路径（支持换行、选中复制与拖放）、拍摄信息（EXIF / XMP）以及纯文本离线 GPS 经纬度，缺失字段统一显示“无”。
- **色彩直方图插件（默认启用）**：在详细信息面板内展示 **RGB + 亮度** 或 **仅亮度** 分布图及亮暗部统计摘要；面板折叠时零计算开销，动图播放期间跳过逐帧重算，仅在暂停或跳帧停稳后防抖更新。

### 4. 画布视图辅助（旋转 / 翻转 / 实时取色器）
- **纯视图几何变换**：支持逆时针旋转 90°、顺时针旋转 90°、水平翻转、垂直翻转与重置变换，不修改原图文件，切图自动重置；透明棋盘格、缩放边界与拖动约束实时同步匹配。
- **实时像素取色器**：激活后在光标旁显示色块、`#RRGGBB` 十六进制色值、`RGB(r, g, b)`、透明通道（若存在）与精确像素坐标；在任意 EXIF 方向、旋转、翻转与缩放平移下均通过逆矩阵精确采样。左键点击即可将 `#RRGGBB` 复制到剪贴板，按 `Esc`、右键或切图退出。
- 宽窗口下工具栏直接展开图标按钮，窄窗口自动折叠为“视图工具”下拉菜单，右键菜单始终提供完整入口。

### 5. 安全回收站删除与防误触保护
- 默认通过系统 `IFileOperation`（`FOFX_RECYCLEONDELETE` + `PreDeleteItem` 校验）移至回收站；每次删除前弹出确认框，支持 `Enter` 确认与 `Esc` 取消。
- 对不支持回收站的位置（UNC 路径、映射网络盘、非固定盘、超过单卷回收站上限、无法确认卷策略，以及 **≥ 260 字符超长路径**）明确提示“将永久删除”，确认框打开后 **400 ms 内忽略 `Enter`** 防止连按误删，仅在用户确认后通过 `\\?\` 前缀执行删除。
- 删除成功后自动切换至下一张（末张循环至首张，仅剩一张回到空状态）；失败时给出具体原因并保留原图与当前视图。

### 6. 设置、默认看图程序、快捷键与双位置配置
- **纯 `HKCU` 默认看图程序**：覆盖 `.jpg`、`.jpeg`、`.png`、`.bmp`、`.gif`、`.webp` 六种核心扩展名，登记 `TinyViewer.Image` `ProgID`、`Capabilities`、`RegisteredApplications`、`App Paths` 与 `OpenWithProgids`，无需管理员权限；取消关联时精准清理本程序写入的键/值（同时兼容清理早期 `TinyPicViewer` 遗留键），绝不影响其他应用。因 Windows 安全策略，登记后需在系统“默认应用”页面确认最终绑定。
- **8 项自定义快捷键**：默认仅绑定 `←` 上一张、`→` 下一张，其余 6 项（含动图播放/暂停）初始为空；支持冲突检测高亮、单项清除、恢复默认与清空全部；系统键（`Enter` / `Esc` / `Tab` / `Alt+F4` 等）优先且不可抢占，详情栏只读文本框聚焦时自动让出方向键与复制快捷键。
- **双位置配置与原子迁移**：支持在 **软件同级目录** 与 **用户家目录（`%APPDATA%\TinyViewer`）** 之间自由切换 `settings.json` 存储位置，切换时采用原子写入并清理旧文件；若旧文件只读无法移除，会明确提示且不丢失新配置。同级目录只读时可直接在设置中切至用户家目录正常保存。
- **跨 DPI 窗口记忆**：通过 `GetWindowPlacement` / `SetWindowPlacement` 按物理像素记忆正常位置、大小与最大化状态，启动前校验标题栏可见面积，离屏时自动居中回退。

### 7. 双模插件架构与官方 5 类插件一览

TinyViewer 采用声明式 `plugin.json` 清单驱动的双模插件体系：支持零编译的 **外部 CLI 工具**，以及按需懒加载的 **.NET Framework 4.8 DLL 插件**。单个插件清单损坏、依赖缺失或运行时异常均会被熔断隔离并标记为故障态，不影响主程序正常看图。

| 插件 ID | 名称 | 类型 / 模式 | 分发归属 | 主要能力 |
|---|---|---|---|---|
| `tinyviewer.histogram` | 色彩直方图 | `detail-panel` / DLL | 随核心包（默认启用） | 右侧信息栏 RGB + 亮度直方图与亮暗部摘要 |
| `tinyviewer.canvas-tools` | 画布视图工具 | `canvas-tool` / DLL | 随核心包（默认启用） | 顺/逆时针 90° 旋转、水平/垂直翻转、实时 `#RRGGBB` 取色器 |
| `tinyviewer.system-commands` | 系统外部命令 | `command` / CLI | 随核心包（默认启用） | 在资源管理器中定位文件、使用系统画图打开 |
| `tinyviewer.wic-extra-decoders` | WIC 轻量解码器 | `decoder` / DLL | 随核心包（默认启用） | `.ico`（自动挑选最高清晰度帧）、`.tif` / `.tiff` 解码 |
| `tinyviewer.extra-decoders` | 扩展图片解码器 | `decoder` / DLL | **独立可选扩展包** | 离线 x64 解码 `.heic`、`.heif`、`.avif`、`.svg` 及相机 RAW（`.dng` / `.cr2` / `.cr3` / `.nef` / `.arw` / `.orf` / `.rw2` / `.raf` / `.pef` / `.srw`） |

---

## 下载与免安装使用

### 核心便携包（推荐）
1. 获取发布包 `TinyViewer-v2.0.0-win-x64.zip` 与 `SHA256SUMS.txt` 并校验哈希。
2. 解压至任意本地目录（需 Windows 10 / 11 x64，系统自带 `.NET Framework 4.8` 或更高 4.x 版本即可运行）。
3. 双击 `TinyViewer.exe` 即可使用。

> 便携包内已包含 `TinyViewer.exe`、`TinyViewer.exe.config`、`TinyViewer.Plugins.dll`、`LICENSE` 及 4 项官方默认插件（`plugins/` 子目录）。

### 可选：重型格式扩展解码包（即插即用）
如需离线查看 **HEIC / HEIF / AVIF / SVG / 相机 RAW**：
1. 获取独立扩展包 `TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip`（与核心包分离分发，不增加主程序体积）。
2. 将压缩包内的 `plugins/tinyviewer.extra-decoders/` 目录解压至以下任一位置：
   - `<TinyViewer 程序目录>\plugins\tinyviewer.extra-decoders\`（便携随行，优先级更高）
   - `%APPDATA%\TinyViewer\plugins\tinyviewer.extra-decoders\`（按当前用户共享）
3. 重启 `TinyViewer.exe` 或在「设置 → 插件管理」中刷新，即可自动识别并启用。未安装时打开对应格式会给出清晰的中文引导提示。

### 配置文件优先级规则
启动时按以下顺序探测 `settings.json`：
1. **软件同级目录**（`<程序目录>\settings.json`）——最高优先级，便于便携拷走；
2. **用户家目录**（`%APPDATA%\TinyViewer\settings.json`）——当同级目录不存在配置时自动回退读取；
3. 若两处均不存在，默认使用软件同级目录；若该目录只读，可在设置弹窗中一键切换至用户家目录。

---

## 插件开发快速上手

### 双目录扫描与去重规则
TinyViewer 启动出图后的空闲阶段自动扫描以下两个插件目录（每个插件占一个子目录，内含 `plugin.json`）：
1. `<TinyViewer 程序目录>\plugins\<plugin-folder>\plugin.json`（优先）
2. `%APPDATA%\TinyViewer\plugins\<plugin-folder>\plugin.json`

当两个目录存在相同 `id` 的插件时，**程序同级目录版本生效**。核心 6 种格式（JPG / JPEG / PNG / BMP / GIF / WebP）始终由宿主内置 WIC 优先处理，防止插件劫持拖慢首图速度。

### 最小 `plugin.json` 示例（外部 CLI 命令插件）

```json
{
  "manifestVersion": 1,
  "id": "community.open-in-explorer",
  "name": "在资源管理器中定位",
  "version": "1.0.0",
  "description": "在 Windows 资源管理器中选中当前图片文件。",
  "kind": "command",
  "mode": "cli",
  "defaultEnabled": true,
  "commands": [
    {
      "id": "reveal",
      "label": "在资源管理器中定位",
      "executable": "explorer.exe",
      "args": ["/select,{file}"],
      "runMode": "detached",
      "requireImage": true
    }
  ]
}
```

宿主会自动按 Win32 `CommandLineToArgvW` 规则安全转义路径参数（兼容空格、中文、`&`、括号与引号），支持 `{file}`、`{dir}`、`{name}`、`{nameNoExt}`、`{ext}` 等占位符。

### `TinyViewer.Plugins` 四大扩展点
开发 `.NET Framework 4.8` DLL 插件时，引用 `TinyViewer.Plugins.dll`（设置 `<Private>false</Private>`）并实现 `ITinyViewerPlugin` 及以下任一扩展接口（详见 [docs/TinyViewer-第二阶段方案文档.md](docs/TinyViewer-第二阶段方案文档.md) 第 5 章）：
- **`IImageDecoderPlugin`**（`kind: "decoder"`）：在后台解码线程按 `ImageDecodeRequest` 解码并返回已 `Freeze()` 的 `BitmapSource`。
- **`IDetailPanelPlugin`**（`kind: "detail-panel"`）：向右侧详细信息面板挂载自定义 WPF 控件区域，支持折叠态零算力通知。
- **`ICanvasToolPlugin`**（`kind: "canvas-tool"`）：通过 `IImageViewportHost` 操作视图变换、坐标逆映射、像素采样及叠加覆盖层。
- **声明式 CLI 命令**（`kind: "command"`）：无需编译 DLL，仅编写 `plugin.json` 即可在右键“外部工具”子菜单注册命令行动作。

---

## 从源码构建、打包与验证

### 环境要求
- Windows 10 / 11 x64
- .NET 10 SDK（构建脚本优先使用仓库内 `.tools/dotnet/dotnet.exe`，否则使用 `PATH` 中的 SDK）

### 构建核心便携包与默认插件
```powershell
.\scripts\build.ps1
```
输出位于 `artifacts/TinyViewer/`（包含 `TinyViewer.exe`、`TinyViewer.exe.config`、`TinyViewer.Plugins.dll` 与 `plugins/` 下 4 项官方默认插件）。构建脚本会在调用期间关闭 SDK 遥测，并将缓存限制在 `.tools/` 目录内。

### 生成发布 ZIP 与校验文件
```powershell
.\scripts\package-release.ps1
```
自动构建全部项目（含独立重型解码包）并在 `artifacts/release/` 下生成：
- `TinyViewer-v2.0.0-win-x64.zip`（含根目录 `LICENSE`，硬性校验解压后体积 ≤ 10 MB，不含 `.pdb` 与本地 `settings.json`）
- `TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip`（含托管/原生 x64 DLL、第三方许可说明与安装说明）
- `SHA256SUMS.txt`（UTF-8 无 BOM）

### 自动化回归验证
在交互式 Windows 桌面上运行完整自动化回归（结果写入 `artifacts/v2-verification.json`）：
```powershell
python -X utf8 scripts/v2-verify.py
```
仅快速校验发布包完整性、SHA-256 与功能探针时可使用：
```powershell
python -X utf8 scripts/v2-verify.py --probe-only
```

---

## 仓库目录结构与文档索引

```text
.
├── docs/
│   ├── TinyViewer-第二阶段方案文档.md   # v2.0.0 架构、插件契约、多模型协作与验收基线
│   ├── 轻量图片查看器-产品文档.md        # v1.0.0 首版产品需求与验收文档（已归档）
│   └── 界面草图.html                    # 离线交互界面原型（已归档）
├── scripts/
│   ├── build.ps1                       # 一键构建脚本
│   ├── package-release.ps1             # Release 打包与 SHA-256 生成脚本
│   ├── v2-verify.py                    # v2.0.0 自动化功能与性能回归脚本
│   └── v1-verify.py                    # v1.0.0 历史验证脚本
├── src/
│   ├── TinyViewer/                     # 主程序（WPF / .NET Framework 4.8）
│   ├── TinyViewer.Plugins/             # 插件公共契约程序集
│   └── Plugins/                        # 官方 5 类插件源码
│       ├── TinyViewer.Plugin.Histogram/
│       ├── TinyViewer.Plugin.CanvasTools/
│       ├── TinyViewer.Plugin.SystemCommands/
│       ├── TinyViewer.Plugin.WicExtraDecoders/
│       └── TinyViewer.Plugin.ExtraDecoders/
├── CHANGELOG.md                        # 版本变更日志
├── LICENSE                             # MIT 开源许可证
├── README.md                           # 项目说明文档
└── TinyViewer.sln                      # 解决方案文件
```

---

## 许可证

本项目基于 [MIT License](LICENSE) 开源发布。独立扩展解码包 `TinyViewer-ExtraDecoders` 中所包含的第三方组件遵循其各自许可证，详见该插件目录下的 `THIRD-PARTY-NOTICES.txt`。
