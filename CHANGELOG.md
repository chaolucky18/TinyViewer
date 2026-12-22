# 变更日志（CHANGELOG）

本文档记录 TinyViewer 的重要版本变更，格式参考 Keep a Changelog 规范。

## [v2.0.0] - 2026-12-22

### 新增
- **动图悬浮胶囊播放控制（GIF 与动态 WebP）**：
  - 播放多帧 GIF 与动态 WebP 时底部浮现胶囊控制条，支持暂停/继续、逐帧单步、可点击拖拽进度条、`1-based 帧号/总帧数 · 当前秒/总秒` 读数及 `0.25x / 0.5x / 1x / 2x / 4x` 五档倍速切换；
  - 鼠标静止 2 秒自动平滑淡出并穿透点击，鼠标移动、悬停、拖拽、展开菜单或暂停时常显；
  - 静态图自动隐藏控制条且不影响画布高度，切图自动重置为播放态与 `1x` 倍速；
  - 流式大动图（> 60 MiB）支持串行合并与节流 Seek，解决快速拖拽花屏与竞态问题；有限循环 GIF 播完后支持重新播放或拖拽跳转。
- **双模懒加载插件体系与 `TinyViewer.Plugins` 契约程序集**：
  - 新增 `plugin.json` 清单校验、双目录扫描（程序同级目录优先于 `%APPDATA%\TinyViewer`）、按需懒加载、原生 x64 DLL 目录探测与异常熔断隔离；
  - 新增外部 CLI 安全参数转义执行器（支持占位符替换及 `explorer.exe /select,` 精准定位）；
  - 核心 6 种格式（JPG / JPEG / PNG / BMP / GIF / WebP）始终由内置 WIC 优先处理，确保冷启动性能无回退。
- **官方 5 类插件**：
  - 随核心包默认附带 4 项轻量插件：`tinyviewer.histogram`（右侧信息栏 RGB + 亮度直方图）、`tinyviewer.canvas-tools`（顺/逆时针 90° 旋转、水平/垂直翻转、实时 `#RRGGBB` 像素取色器）、`tinyviewer.system-commands`（资源管理器定位、系统画图打开）、`tinyviewer.wic-extra-decoders`（`.ico` 与 `.tif`/`.tiff` 解码）；
  - 独立可选重型解码包 `TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip`（`tinyviewer.extra-decoders`）：基于离线 x64 解码引擎支持 `.heic`、`.heif`、`.avif`、`.svg` 及主流相机 RAW（`.dng` / `.cr2` / `.cr3` / `.nef` / `.arw` / `.orf` / `.rw2` / `.raf` / `.pef` / `.srw`），未安装时显示友好引导提示。
- **双位置配置与原子迁移**：
  - 支持在软件同级目录与用户家目录（`%APPDATA%\TinyViewer`）之间切换 `settings.json` 存储位置，启动按“同级目录 > 用户家目录 > 默认同级目录”优先级探测；
  - 切换位置时自动执行原子写入与旧文件清理，旧文件只读无法移除时给出明确警示且不丢失新配置。
- **设置弹窗升级与第 8 项快捷键**：
  - 扩展自定义快捷键至 8 项，新增 `ToggleAnimationPlayback`（默认未绑定），清空全部快捷键后仍 100% 鼠标可达；
  - 设置弹窗新增配置文件位置切换、只读状态动态提示与插件启停/故障状态管理列表。
- **开源发布与打包验证体系**：
  - 新增根目录 MIT `LICENSE`、简体中文 `README.md` 与本 `CHANGELOG.md`；
  - 新增 `scripts/package-release.ps1` 自动生成核心便携包、独立扩展包与 `SHA256SUMS.txt`；
  - 新增 `scripts/v2-verify.py` 覆盖 A–G 七组自动化功能与性能回归矩阵（59/59 通过）。

### 变更与兼容清理
- **全面更名 `TinyPicViewer` → `TinyViewer`**：
  - 工程目录、解决方案、命名空间、契约程序集及可执行文件统一更名为 `TinyViewer`（`TinyViewer.exe`）；
  - `FileAssociation` 注册的默认 `ProgID` 更新为 `TinyViewer.Image`，并在登记与取消关联时精准清理早期 `TinyPicViewer.Image` 遗留 `HKCU` 键/值，不影响其他程序的 `OpenWithProgids`；
  - 平滑兼容读取 `v1.0.0`（7 项快捷键）旧版 `settings.json`，自动补齐空 `ToggleAnimationPlayback` 项。
- **文档归档与仓库卫生**：
  - 将第一阶段文档 `轻量图片查看器-产品文档.md` 与 `界面草图.html` 归档至 `docs/`，与 `TinyViewer-第二阶段方案文档.md` 统一管理；
  - 更新 `.gitignore` 忽略本地 IDE 目录、临时运行配置与私有备忘文件。

### 实测性能与体积指标（v2.0.0 发布包）
- 核心便携包（含 4 项默认插件）：解压后约 **335 KB** / ZIP 约 **170 KB**（硬性红线 ≤ 10 MB）；
- 5000 张 4K JPEG 目录冷启动首图：**~557 ms**；单张 4K 图冷启动：**~369 ms**；
- 左右切图均值：**~24 ms**；回收站删除后切图均值：**~59 ms**；
- 单张 4K 普通图片工作集内存：**~98 MB**。

---

## [v1.0.0] - 2026-12-20

### 新增（首版里程碑 M1–M6）
- **核心看图与浏览**：支持 JPG / JPEG、PNG、BMP、GIF、WebP（含动态 GIF / WebP 播放、透明棋盘格背景与 EXIF 方向自动摆正）；支持同文件夹自然名称排序循环浏览、光标中心滚轮缩放与拖动平移；60 MiB 解码像素预算与单实例 `WM_COPYDATA` 转交。
- **状态栏与详细信息面板**：底部常显文件与缩放信息；右侧可收起详情面板异步读取完整路径、EXIF / XMP 拍摄信息与离线 GPS 经纬度。
- **安全删除与防误触保护**：默认经 `IFileOperation` 移至回收站；对不支持回收站位置及 ≥ 260 字符超长路径提示永久删除并内置 400 ms `Enter` 防连按保护。
- **设置、默认看图程序与快捷键**：纯 `HKCU` 登记 6 种核心图片格式默认关联与一键清理；支持 7 项自定义快捷键（默认仅 `←` / `→`）、冲突检测与纯鼠标可达操作；手写零反射原子 `settings.json` 读写。
- **跨 DPI 窗口记忆与图标**：基于 `GetWindowPlacement` / `SetWindowPlacement` 记忆物理像素位置、大小与最大化状态，离屏自动居中回退；EXE 内嵌 16–256 px 七尺寸叠层相片图标。
