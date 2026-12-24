# TinyViewer · Agent 导航与开发手册

> 本文件供 AI Agent 在修改项目前直接定位目标文件、减少全仓扫描和 token 消耗。

## 1. 项目概况与扫描禁区
- **技术栈**：.NET Framework 4.8 (`net48`) + WPF + C# 12，`x64` 单架构，零外部运行时依赖。
- **视觉基调**：深色主题，主背景 `#272B32`，次级卡片 `#1D2026`，强调色 `#75CAFF`，警示色 `#FFABA3`，字体 `Microsoft YaHei UI`。
- **绝对不要读取或修改**：`给自己看的备忘录agent不用看.txt`（用户个人备忘）。
- **避免无谓扫描（省 token）**：不要递归枚举 `.tools/`（内含本地 .NET SDK 与 NuGet 缓存）、`bin/`、`obj/`、`artifacts/`；`docs/` 下为历史归档长文档（20–92 KB），除非明确查阅原始需求否则不必读取。

---

## 2. 按改动需求速查（改什么 → 直接看哪几个文件）

| 改动场景 | 优先查看/修改的文件 |
|---|---|
| **启动、单实例转发、启动异常弹窗** | `src/TinyViewer/Program.cs`、`src/TinyViewer/App.xaml.cs` |
| **主窗口布局、工具栏、状态栏、右键菜单、全局样式** | `src/TinyViewer/MainWindow.xaml`、`src/TinyViewer/App.xaml`、`src/TinyViewer/MainWindow.xaml.cs` |
| **图片加载流程、目录扫描、切换、预取、缩放升级** | `src/TinyViewer/MainWindow.xaml.cs`、`src/TinyViewer/ImageFiles.cs`、`src/TinyViewer/StaticImage.cs` |
| **画布渲染、缩放平移、棋盘格、旋转翻转、像素取色坐标** | `src/TinyViewer/ImageCanvas.cs`、`src/TinyViewer/Plugins/ViewportHostAdapter.cs` |
| **GIF / 动态 WebP 解码、播放控制条、倍速与拖拽 Seek** | `src/TinyViewer/AnimatedImage.cs`、`src/TinyViewer/MainWindow.Animation.cs`、`src/TinyViewer/AnimationControlBar.xaml(.cs)` |
| **右侧详细信息面板、EXIF / XMP / GPS 读取** | `src/TinyViewer/ImageDetails.cs`、`src/TinyViewer/MainWindow.xaml(.cs)` |
| **删除文件、回收站判定、永久删除确认框** | `src/TinyViewer/FileDeletion.cs`、`src/TinyViewer/MainWindow.Delete.cs`、`src/TinyViewer/DeleteDialog.xaml(.cs)` |
| **设置窗口（常规/快捷键/插件/关于）** | `src/TinyViewer/SettingsDialog.xaml(.cs)`、`src/TinyViewer/MainWindow.Settings.cs` |
| **配置文件双位置读写、迁移、窗口位置记忆** | `src/TinyViewer/WindowSettings.cs`、`src/TinyViewer/JsonUtil.cs` |
| **快捷键定义、录制、冲突检测与触发分发** | `src/TinyViewer/Shortcuts.cs`、`src/TinyViewer/SettingsDialog.xaml.cs`、`src/TinyViewer/MainWindow.xaml.cs` |
| **Windows 默认看图程序 / 文件格式关联（HKCU）** | `src/TinyViewer/FileAssociation.cs`、`src/TinyViewer/SettingsDialog.xaml(.cs)` |
| **插件发现、清单校验、DLL 懒加载、原生库目录、CLI 执行** | `src/TinyViewer/Plugins/PluginManager.cs`、`PluginManifest.cs`、`PluginLoader.cs`、`CliPluginRunner.cs` |
| **插件挂载到主窗口（详情区/工具栏/右键菜单）** | `src/TinyViewer/MainWindow.Plugins.cs`、`src/TinyViewer/Plugins/ViewportHostAdapter.cs` |
| **修改/新增插件公共契约接口** | `src/TinyViewer.Plugins/PluginContracts.cs`、`src/TinyViewer.Plugins/PluginMetadata.cs` |
| **新增/修改图片解码格式** | `src/Plugins/TinyViewer.Plugin.WicExtraDecoders/`（WIC 轻量）、`src/Plugins/TinyViewer.Plugin.ExtraDecoders/`（Magick.NET 离线重型）、`scripts/build.ps1`、`scripts/package-release.ps1` |
| **直方图 / 旋转翻转取色器 / 系统外部命令** | `src/Plugins/TinyViewer.Plugin.Histogram/`、`CanvasTools/`、`SystemCommands/plugin.json` |
| **构建打包、体积限制、发布归档、自动化回归** | `scripts/build.ps1`、`scripts/package-release.ps1`、`scripts/v2-verify.py`、`scripts/V2Probe.cs` |

---

## 3. 完整源码文件索引

### 3.1 主程序 `src/TinyViewer/`
| 文件 | 职责与核心类型/符号 |
|---|---|
| `Program.cs` | 入口 `Main`、单实例互斥锁 `TryAcquireSingleInstance`、`WM_COPYDATA` 转交、`ReportStartupFailure`（缺失 DLL 弹窗并以退出码 1 退出） |
| `App.xaml` / `App.xaml.cs` | 全局深色滚动条/基础样式资源；`DispatcherUnhandledException` 与 `AppDomain.UnhandledException` 兜底 |
| `MainWindow.xaml` / `.xaml.cs` | 主界面布局、加载编排 `OpenImage`/`DisplayAsync`、目录扫描 `ScanAsync`、相邻预取 `StartPrefetch`、缩放高清升级 `OnViewChanged`/`NeedsUpgrade`、快捷键分发 `OnPreviewKeyDown` |
| `MainWindow.Animation.cs` | 动图播放状态机（`AnimationPlaybackState`）、定时器推进、悬浮控制条显隐与 Seek 节流 |
| `MainWindow.Delete.cs` | 删除流程编排（回收站 vs 永久删除弹窗、删后切图或回空状态） |
| `MainWindow.Plugins.cs` | 插件宿主集成：空闲扫描、详情面板懒挂载、画布工具栏/右键子菜单绑定、外部 CLI 命令执行与异常隔离 |
| `MainWindow.Settings.cs` | 打开 `SettingsDialog` 并回写快捷键、配置位置迁移与插件开关状态（`ApplySettingsDialogResult`） |
| `ImageCanvas.cs` | 自定义 `FrameworkElement` 画布：绘制位图与透明棋盘格、缩放/平移、EXIF 与视图几何变换、逆矩阵坐标映射与像素取色 |
| `StaticImage.cs` | `StaticImage.Decode`：核心 6 格式内置 WIC 解码，其余扩展名路由至 `PluginManager.Current.TryDecode`；`MissingDecoderPluginException` |
| `ImageFiles.cs` | 核心扩展名 `CoreExtensions` 与动态合并表 `ActiveExtensions`、`Filter`、长路径 `Access`/`Display`/`Canonical`、自然排序扫描 `Scan`、串行解码通道 `DecodeLane`、`ImagePreview` |
| `AnimatedImage.cs` | GIF / 动态 WebP 多帧解码、帧合成、60 MiB 预算内缓存与流式大动图播放 |
| `AnimationControlBar.xaml(.cs)` | 动图底部悬浮胶囊播放条（播放/暂停、单步、进度条、五档倍速菜单） |
| `ImageDetails.cs` | 通过 WIC 读取拍摄信息（EXIF/XMP）与离线 GPS 经纬度 |
| `FileDeletion.cs` | `CanRecycle` 卷与超长路径判断、`IFileOperation` 安全移至回收站（`FOFX_RECYCLEONDELETE` + `PreDeleteItem`）、永久删除与错误映射 |
| `DeleteDialog.xaml(.cs)` | 删除确认弹窗（含永久删除警示与 400 ms 防 `Enter` 误触保护） |
| `FileAssociation.cs` | 纯 `HKCU` 注册表登记/注销：动态包含核心 + 已启用插件扩展名（`GetRegistrableExtensions` / `HasExtensionChanges`），重登记与取消关联自动清理失效项且不伤第三方 |
| `SettingsDialog.xaml(.cs)` | 左侧导航设置弹窗（常规/快捷键/插件/关于）：格式关联展示、双位置配置切换、快捷键录制、插件启停 |
| `WindowSettings.cs` | `AppSettings`（`settings.json` 双位置探测、原子写入与双向迁移、插件开关持久化）与 `WindowSettings`（跨 DPI `GetWindowPlacement` 窗口位置记忆） |
| `Shortcuts.cs` | 8 项 `ShortcutAction`、`ShortcutBinding` 序列化/按键捕获、`ShortcutCatalog` 冲突检测 |
| `JsonUtil.cs` | 零依赖轻量 JSON 解析器 `Parse` 与字符串转义 `EscapeJson`（供配置与插件清单共用） |

### 3.2 插件宿主 `src/TinyViewer/Plugins/` 与公共契约 `src/TinyViewer.Plugins/`
| 文件 | 职责与核心类型/符号 |
|---|---|
| `src/TinyViewer.Plugins/PluginContracts.cs` | 插件公共接口：`ITinyViewerPlugin`、`IPluginHostContext`、`IImageDecoderPlugin`、`IDetailPanelPlugin`、`ICanvasToolPlugin`、`IImageViewportHost`、`ViewTransformState` 等 |
| `src/TinyViewer.Plugins/PluginMetadata.cs` | 跨边界元数据模型 `PluginDescriptor` |
| `src/TinyViewer/Plugins/PluginManager.cs` | 双目录扫描（程序目录优先于 `%APPDATA%\TinyViewer\plugins`）、去重、懒加载、扩展名同步 `SyncImageFileExtensions`、异常熔断 `MarkFaulted`、`KnownHeavyExtensions` |
| `src/TinyViewer/Plugins/PluginManifest.cs` | `plugin.json` 解析与白名单校验（`PluginManifestValidator`：防路径越界、核心扩展名保护） |
| `src/TinyViewer/Plugins/PluginLoader.cs` | `Assembly.LoadFrom` 懒加载、`AssemblyResolve` 共享契约程序集绑定、`AddDllDirectory` 配置 `native` 原生库目录 |
| `src/TinyViewer/Plugins/CliPluginRunner.cs` | 声明式外部 CLI 命令与 CLI 解码器子进程执行与超时管控 |
| `src/TinyViewer/Plugins/CommandLineEscaper.cs` | `{file}` 等占位符展开与 Win32 `CommandLineToArgvW` 安全转义 |
| `src/TinyViewer/Plugins/ViewportHostAdapter.cs` | 主窗口将 `ImageCanvas` 受控暴露给 `ICanvasToolPlugin` 的适配器 |
| `src/TinyViewer/Plugins/PluginHostStubs.cs` | 内部接口 `IPluginSettingsHost` 与空实现 `NullPluginSettingsHost` |

### 3.3 官方插件 `src/Plugins/`
| 目录 | 插件 ID | 类型/模式 | 归属与职责 |
|---|---|---|---|
| `TinyViewer.Plugin.Histogram/` | `tinyviewer.histogram` | `detail-panel` / DLL | 核心随包；`HistogramPlugin.cs`（后台采样统计）+ `HistogramView.cs`（RGB/亮度直方图控件） |
| `TinyViewer.Plugin.CanvasTools/` | `tinyviewer.canvas-tools` | `canvas-tool` / DLL | 核心随包；`CanvasToolsPlugin.cs`（旋转/翻转/取色）+ `ColorPickerOverlay.cs`（取色浮窗） |
| `TinyViewer.Plugin.WicExtraDecoders/` | `tinyviewer.wic-extra-decoders` | `decoder` / DLL | 核心随包；基于 Windows WIC 解码 `.ico`、`.tif`、`.tiff` |
| `TinyViewer.Plugin.SystemCommands/` | `tinyviewer.system-commands` | `command` / CLI | 核心随包；仅 `plugin.json`，提供资源管理器定位与画图打开 |
| `TinyViewer.Plugin.ExtraDecoders/` | `tinyviewer.extra-decoders` | `decoder` / DLL | **独立扩展包**；基于 `Magick.NET-Q8-x64`（`native/Magick.Native-Q8-x64.dll` ~25 MB）离线解码 `.heic`、`.heif`、`.avif`、`.svg` 与 10 种相机 RAW |

### 3.4 构建与验证脚本 `scripts/`
| 文件 | 用途 |
|---|---|
| `scripts/build.ps1` | 标准构建脚本（自动使用 `.tools/dotnet/dotnet.exe`，强制 `-warnaserror`，输出至 `artifacts/TinyViewer` 并校验核心包 ≤ 10 MB；加 `-IncludeExtra` 同时构建 `ExtraDecoders`） |
| `scripts/package-release.ps1` | 生成 `artifacts/release/` 下核心包 ZIP、扩展解码包 ZIP 与 `SHA256SUMS.txt` |
| `scripts/v2-verify.py` + `scripts/V2Probe.cs` | v2 自动化功能、插件、注册表、配置与性能回归验证（快速探针可用 `--probe-only`） |
| `scripts/m3-*` ~ `scripts/v1-*` | 历史里程碑验证脚本（日常修改 v2 无需查看） |

---

## 4. 构建、部署与关键兼容红线

1. **禁止直接运行全局 `dotnet`**（系统默认 SDK 与 `global.json` 不匹配），统一使用：
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/build.ps1            # 核心包 -> artifacts/TinyViewer（≤ 10 MB）
   powershell -ExecutionPolicy Bypass -File scripts/build.ps1 -IncludeExtra
   powershell -ExecutionPolicy Bypass -File scripts/package-release.ps1  # release zip + SHA256SUMS
   ```
2. **零警告原则**：构建开启 `-warnaserror`，提交前必须 **0 警告 0 错误**。
3. **更新 `dist/` 目录规范**：
   - 必须同步主程序三件套：`TinyViewer.exe`、`TinyViewer.exe.config`、**`TinyViewer.Plugins.dll`**（缺此 DLL 会导致主程序启动失败）；
   - 同步 `artifacts/TinyViewer/plugins/*`（4 个核心插件）和 `ExtraDecoders` 编译产物（含 `native\Magick.Native-Q8-x64.dll`）；
   - **务必保留 `dist/settings.json`** 及用户测试文件（如 `dist/EXAMPLE.HEIC`）。
4. **反射与脚本兼容红线**（被 `MainWindow` 与 `scripts/V2Probe.cs` 通过反射调用，改动时不可破坏）：
   - `SettingsDialog`：构造函数签名、`Result*` 属性、`SelectedLocation`、`FindPluginCheckBox`、`CommitChanges()`；
   - `FileAssociation`：保持单一 `Register(string executablePath = null, bool launchSettings = true)` 与 `Unregister(string executablePath = null)` 签名（不要新增同名重载，避免反射 `GetMethod` 触发 `AmbiguousMatchException`），且 `Register` 内不要提前初始化 `PluginManager.Current`（`V2Probe` 会先跑 `RegistryTests` 再跑 `Configure` 写插件配置）；
   - 核心 6 种格式（`.jpg/.jpeg/.png/.bmp/.gif/.webp`）始终由内置 WIC 解码，首图呈现前不得提前加载任何插件 DLL（`PluginLoader.AssemblyLoadCount == 0`）。
5. **WPF UI 核对**：界面改动后，用 STA PowerShell + `RenderTargetBitmap` 离屏加载 `TinyViewer.exe` 截屏检查布局与换行，避免肉眼盲改。
