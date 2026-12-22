# TinyViewer 第二阶段技术与多模型协作方案文档

> **文档版本**：v2.0.0-spec（第二阶段开发指导基线）
> **基线代码**：`v1.0.0`（C# 12 + WPF + .NET Framework 4.8，Windows x64）
> **目标受众**：项目负责人及由负责人指派执行各工作包（WP0–WP7）的协作 AI 模型
> **核心铁律**：保持主程序 `TinyViewer.exe` 百 KB 级超小体积、零外部重依赖、完全离线、免安装，冷启动首图 **≤ 1 秒**；严格继承 v1.0.0 全部性能与交互红线。

---

## 目录

1. [架构总览与第一阶段基线衔接](#1-架构总览与第一阶段基线衔接)
2. [模块一：工程与品牌全面更名（TinyPicViewer → TinyViewer）](#2-模块一工程与品牌全面更名tinypicviewer--tinyviewer)
3. [模块二：配置文件存放位置可选与 settings.json v2 契约](#3-模块二配置文件存放位置可选与-settingsjson-v2-契约)
4. [模块三：动图播放控制（GIF + 动态 WebP）详细设计](#4-模块三动图播放控制gif--动态-webp详细设计)
5. [模块四：插件系统架构与精确代码契约](#5-模块四插件系统架构与精确代码契约)
6. [模块五：官方首批 5 类交付插件实现规格](#6-模块五官方首批-5-类交付插件实现规格)
7. [模块六：GitHub 公开仓库、文档体系与 Release 打包规范](#7-模块六github-公开仓库文档体系与-release-打包规范)
8. [多模型协作开发指南与工作包切分（WP0–WP7）](#8-多模型协作开发指南与工作包切分wp0wp7)
9. [统一质量红线与自动化回归验收方案](#9-统一质量红线与自动化回归验收方案)

---

## 1. 架构总览与第一阶段基线衔接

### 1.1 现有 v1.0.0 代码基线盘点

第二阶段所有设计均直接构建在当前已验证通过的 v1.0.0 架构之上，避免破坏既有的稳定性与低开销特性：

| 现有核心文件（v1.0.0） | 核心机制与必须延续的工程约束 | 第二阶段演进角色 |
|---|---|---|
| `Program.cs` | `Local\TinyPicViewer.<SID>` 单实例互斥体、`WM_COPYDATA` 跨进程传参、`NoInlining` 延迟启动 WPF | 更名为 `TinyViewer.<SID>`，保持零插件阻塞冷启动 |
| `ImageFiles.cs` | 6 种核心扩展名过滤、`StrCmpLogicalW` 自然排序、长路径 `\\?\` 适配、`DecodeLane`（单任务最新覆盖队列 + 独立专用动画线程） | 拆分为“核心 6 格式 ∪ 启用解码插件格式”动态集合 |
| `StaticImage.cs` | WIC `BitmapDecoder` 延迟创建、EXIF 方向读取、按视口 `DecodePixelWidth/Height` 解码、60 MiB 像素预算守门 | 新增插件解码器分派分支，统一走 60 MiB 预算与 `StaticImage` 生命周期 |
| `AnimatedImage.cs` | 60 MiB 预算内全帧缓存（≥ 24 MiB 启用 256 色精确调色板压缩）与超预算流式 `FrameSource` 双路径、双缓冲 `WriteableBitmap` | 增加帧累计时间轴、`FrameSource` 取消脏标记修复、非破坏性完播保留与防竞态 Seek 支持 |
| `ImageCanvas.cs` | `FrameworkElement.OnRender` 直接绘制、灰白 14 px 透明棋盘格、EXIF 方向矩阵、光标为中心滚轮缩放、左键平移与边界钳制 | 新增纯视图旋转/翻转矩阵与“视口坐标 ↔ 图像像素坐标”精确逆变换及像素采样接口 |
| `ImageDetails.cs` | 后台 `detailsLane` 独立读取 EXIF/XMP 与纯文本离线 GPS | 保留核心元数据读取，详情栏底部挂载 `detail-panel` 插件区 |
| `WindowSettings.cs` | 零反射手写 `SimpleJson`、同目录临时文件 + `MoveFileEx(REPLACE_EXISTING \| WRITE_THROUGH)` 原子落盘、`GetWindowPlacement/SetWindowPlacement` 物理像素记忆 | 抽出共享 `JsonUtil.cs`；扩展无注册表双目录探测、原子迁移与 `Plugins` 启停持久化 |
| `Shortcuts.cs` | 7 项快捷键枚举、系统键白名单拦截、冲突检测与默认仅 `←`/`→` | 扩展为 8 项（新增 `ToggleAnimationPlayback`，默认空绑定） |
| `FileAssociation.cs` | 纯 `HKCU` 无管理员权限登记、可注入 `Root` 与 `OpenDefaultAppsAction` 便于隔离测试 | 更名为 `TinyViewer` 体系，并在登记与取消关联时精准清理旧版 `TinyPicViewer` 残留 |
| `MainWindow.xaml(.cs)` / `MainWindow.Delete.cs` | 顶部工具栏 + 左右悬停箭头 + 右键菜单 + 底部状态栏 + 右侧详情栏 + `IFileOperation` 回收站核验 | 拆分分部类（`MainWindow.Animation.cs`、`MainWindow.Plugins.cs`、`MainWindow.Settings.cs`）实现多模型并行无冲突开发 |

### 1.2 v2.0.0 目标架构与解决方案拓扑

```text
<repo-root>/
├── TinyViewer.sln                                  # 新增统一解决方案
├── LICENSE                                         # 新增 MIT License
├── README.md                                       # 重写：面向 GitHub 的简体中文主文档
├── CHANGELOG.md                                    # 新增：v1.0.0 & v2.0.0 变更记录
├── .gitignore                                      # 更新：排除本地私有备忘与大样本
├── docs/                                           # 统一文档归档目录
│   ├── TinyViewer-第二阶段方案文档.md                # 本文档
│   ├── 轻量图片查看器-产品文档.md                    # 归档自根目录
│   └── 界面草图.html                                # 归档自根目录
├── src/
│   ├── TinyViewer.Plugins/                         # 新增：超轻量纯契约程序集（~15 KB，零外部重依赖）
│   │   ├── TinyViewer.Plugins.csproj               # net48 类库，仅引用 WPF 基础框架
│   │   ├── PluginContracts.cs                      # 核心接口与模型（解码/详情/画布工具/宿主上下文）
│   │   └── PluginMetadata.cs                       # 清单与描述契约类型
│   ├── TinyViewer/                                 # 原 src/TinyPicViewer 更名
│   │   ├── TinyViewer.csproj                       # net48 WinExe，引用 TinyViewer.Plugins
│   │   ├── JsonUtil.cs                             # 抽出共享零反射 JSON 解析/序列化工具
│   │   ├── AnimationControlBar.xaml(.cs)           # 新增：画布底部悬浮动图控制胶囊
│   │   ├── MainWindow.Animation.cs                 # 新增：动图播放状态机与调速/拖拽调度
│   │   ├── MainWindow.Settings.cs                  # 新增：设置弹窗接线与配置迁移反馈
│   │   ├── MainWindow.Plugins.cs                   # 新增：插件视图/菜单/工具栏挂载与懒加载调度
│   │   └── Plugins/                                # 新增：插件宿主引擎
│   │       ├── PluginManifest.cs                   # plugin.json 声明模型与校验器
│   │       ├── PluginManager.cs                    # 双目录扫描、去重、启停状态与隔离调度
│   │       ├── PluginLoader.cs                     # 按需 Assembly.LoadFrom 与原生 x64 DLL 解析
│   │       ├── CommandLineEscaper.cs               # 安全参数数组转义（禁 cmd /c 注入）
│   │       ├── CliPluginRunner.cs                  # 外部命令与可选 CLI 解码桥执行器
│   │       └── ViewportHostAdapter.cs              # IImageViewportHost 实现（对接 ImageCanvas）
│   └── Plugins/                                    # 新增：官方首批 5 项插件源码
│       ├── TinyViewer.Plugin.Histogram/            # 官方插件 1：色彩直方图（随核心包，DLL）
│       ├── TinyViewer.Plugin.CanvasTools/          # 官方插件 2：旋转/翻转/取色器（随核心包，DLL）
│       ├── TinyViewer.Plugin.SystemCommands/       # 官方插件 3：外部 CLI 样板（随核心包，纯 JSON）
│       ├── TinyViewer.Plugin.WicExtraDecoders/     # 官方插件 4：ICO/TIFF 轻量解码（随核心包，DLL）
│       └── TinyViewer.Plugin.ExtraDecoders/        # 官方插件 5：HEIC/AVIF/SVG/RAW 独立重型包（DLL）
└── scripts/
    ├── build.ps1                                   # 更新：构建核心主程序 + 4 项随包插件并校验 ≤10 MB
    ├── package-release.ps1                         # 新增：产出核心便携 zip + 重型解码包 zip + SHA256
    └── v2-verify.py                                # 新增：v2.0.0 全量自动化性能与功能回归验收
```

### 1.3 核心架构流程图（零阻塞启动 + 双模插件加载）

```mermaid
flowchart TD
    A["启动 TinyViewer.exe [path]"] --> B["单实例 Mutex 检测 / WM_COPYDATA 转交"]
    B --> C["无注册表探测 settings.json<br/>1. 同级目录 → 2. %APPDATA% → 3. 默认同级目录"]
    C --> D{"首图路径是否为核心 6 格式？"}
    D -- "是 / 无首图" --> E["零插件加载，立即走 WIC 解码与首图渲染<br/>(冷启动红线 ≤ 1 秒)"]
    D -- "否（如 .ico / .heic）" --> F["快速解析 plugin.json 清单索引 (~2 ms)<br/>定位对应已启用 decoder 插件"]
    F --> G{"找到可用解码插件？"}
    G -- "是" --> H["仅按需 LoadFrom 该单一解码插件<br/>执行解码并受 60 MiB 预算管控"]
    G -- "否" --> I["匹配内置已知扩展表<br/>显示友好缺插件提示（非损坏报错）"]
    E --> J["首图展示完成后 (ApplicationIdle)<br/>后台解析双目录 plugin.json 清单"]
    H --> J
    J --> K["动态合并扩展名至 ImageFiles / OpenFileDialog<br/>挂载右键 CLI 命令与画布工具入口"]
    K --> L["detail-panel / canvas-tool DLL<br/>仅在面板展开或工具启用时按需加载"]
```

---

## 2. 模块一：工程与品牌全面更名（TinyPicViewer → TinyViewer）

### 2.1 全量更名映射清单

| 维度 | v1.0.0 旧标识 | v2.0.0 新标识 | 涉及文件 |
|---|---|---|---|
| 源码目录与项目 | `src/TinyPicViewer/TinyPicViewer.csproj` | `src/TinyViewer/TinyViewer.csproj` | `.csproj`、`TinyViewer.sln`、`scripts/build.ps1` |
| 输出程序集与配置 | `TinyPicViewer.exe` / `TinyPicViewer.exe.config` | `TinyViewer.exe` / `TinyViewer.exe.config` | `.csproj`、`scripts/*.ps1` |
| 便携交付目录 | `artifacts/TinyPicViewer` | `artifacts/TinyViewer` | `scripts/build.ps1` |
| C# / XAML 命名空间 | `TinyPicViewer` | `TinyViewer`（契约程序集用 `TinyViewer.Plugins`） | 全部 `.cs` 与 `.xaml` |
| 应用清单标识 | `TinyPicViewer.app`（version `1.0.0.0`） | `TinyViewer.app`（version `2.0.0.0`） | `src/TinyViewer/app.manifest` |
| 单实例 Mutex 与 Window Prop | `TinyPicViewer.<SID>` | `TinyViewer.<SID>` | `Program.cs` |
| `WM_COPYDATA` Tag | `0x54505632` (`TPV2`) | `0x54565732` (`TVW2`) | `Program.cs` |
| 注册表 ProgID | `TinyPicViewer.Image` | `TinyViewer.Image` | `FileAssociation.cs` |
| RegisteredApplications 值名 | `TinyPicViewer` | `TinyViewer` | `FileAssociation.cs` |
| Capabilities 键路径 | `Software\TinyPicViewer\Capabilities` | `Software\TinyViewer\Capabilities` | `FileAssociation.cs` |
| App Paths 键名 | `...\App Paths\TinyPicViewer.exe` | `...\App Paths\TinyViewer.exe` | `FileAssociation.cs` |
| 临时可写探测文件前缀 | `.tpv-write-<guid>.tmp` | `.tv-write-<guid>.tmp` | `WindowSettings.cs` |

### 2.2 旧版 `TinyPicViewer` 注册表历史兼容清理规则

为防止从 v1.0.0 升级的用户在 `HKCU` 下留下旧版死入口，`FileAssociation` 必须新增内部方法 `CleanupLegacyTinyPicViewer()`，并在 `Register(...)` 与 `Unregister(...)` 成功执行后（`NotifyShell()` 之前）统一调用：

1. **作用域严格限定**：始终操作 `FileAssociation.Root`（生产环境为 `Registry.CurrentUser`，测试环境为隔离临时子键），**绝不触碰 `HKLM` 或 `UserChoice`**。
2. **精准清理目标（仅限旧版 `TinyPicViewer` 写入项）**：
   - `Software\RegisteredApplications`：仅当值 `"TinyPicViewer"` 存在且其字符串值（忽略大小写）等于 `Software\TinyPicViewer\Capabilities` 时删除该值。
   - `Software\TinyPicViewer\Capabilities\FileAssociations`：删除 6 个核心扩展名值；随后仅在键为空时逐级删除 `FileAssociations`、`Capabilities`、`Software\TinyPicViewer`。
   - `Software\Classes\TinyPicViewer.Image`：清理 `DefaultIcon`、`shell\open\command`、`shell\open`、`shell` 及 `TinyPicViewer.Image` 键。
   - `Software\Microsoft\Windows\CurrentVersion\App Paths\TinyPicViewer.exe`：仅当其默认值路径与旧 `TinyPicViewer.Image\DefaultIcon` 记录一致，或指向当前目录旧 `TinyPicViewer.exe` 时删除其 `""` 与 `Path` 值并在空键时删键。
   - `Software\Classes\<ext>\OpenWithProgids`（对 6 个核心扩展名逐一检查）：**仅删除名为 `"TinyPicViewer.Image"` 的单个值**；若该 `OpenWithProgids` 键下还有任何其他程序的值，**严禁删除该键或其他程序的值**。
3. **幂等与容错**：若旧版残留本就不存在，静默跳过不抛异常；单点清理异常记录 `Trace.TraceWarning` 而不阻断新版登记主流程。

---

## 3. 模块二：配置文件存放位置可选与 `settings.json` v2 契约

### 3.1 配置文件存放位置与无注册表探测优先级

系统支持两种配置存储位置（无需写入任何注册表记录当前位置）：

```csharp
namespace TinyViewer
{
    internal enum SettingsLocation
    {
        AppDirectory = 0,  // <TinyViewer.exe 所在目录>\settings.json（便携模式）
        UserProfile = 1    // %APPDATA%\TinyViewer\settings.json（用户家目录）
    }
}
```

**启动路径解析规则（`AppSettings.ResolveStartupLocation()`）**：

1. 计算两处候选路径：
   - `appPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json")`
   - `userPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyViewer", "settings.json")`
   - （为支持自动化测试隔离，保留可注入属性 `internal static string AppDirectoryOverride` 与 `internal static string UserProfileDirectoryOverride`，默认 `null`；同时保留 `AppSettings.FilePath` 显式覆盖能力，当测试直接设置 `FilePath` 时跳过自动探测。）
2. **优先级判定**：
   - 若 `File.Exists(ImageFiles.Access(appPath))` 为 `true` → 选中 `SettingsLocation.AppDirectory`（便携优先：只要软件文件夹内带了 `settings.json`，整包拷贝到任何电脑都自动沿用该配置）。
   - 否则若 `File.Exists(ImageFiles.Access(userPath))` 为 `true` → 选中 `SettingsLocation.UserProfile`。
   - 否则（全新首次启动，两处均不存在）→ 默认选中 `SettingsLocation.AppDirectory`。
3. **只读安装目录的优雅逃生路径**：
   - 若用户将便携包放入只读位置（如 `C:\Program Files\TinyViewer`）且两处均无 `settings.json`：程序默认启动完全正常；打开设置弹窗后，顶部提示当前选中的“软件同级目录”不可写，但只要用户将「配置文件位置」单选切换为“用户家目录（`%APPDATA%\TinyViewer`）”并点击保存，程序即自动在 `%APPDATA%\TinyViewer` 建目录并完成持久化，下次启动按规则 2 自动命中用户家目录！

### 3.2 切换配置位置时的原子迁移流程

当用户在设置弹窗更改「配置文件位置」并点击「保存」时，调用 `AppSettings.MigrateAndSave(SettingsLocation targetLocation, out string warningOrError)`：

```text
Step 1: 目标路径准备
  - 若 targetLocation == ActiveLocation：直接走原路径原子写入（沿用 v1.0.0 行为）。
  - 计算 targetPath 与 targetDir；若 targetLocation == UserProfile，先调用 Directory.CreateDirectory(ImageFiles.Access(targetDir))。

Step 2: 目标位置原子写入
  - 序列化当前完整 AppSettings v2（含最新快捷键、窗口位置、插件启停状态）。
  - 在 targetDir 内创建 settings.<Guid:N>.tmp，UTF-8 无 BOM 写入，fs.Flush(flushToDisk: true)。
  - 调用 Win32 MoveFileEx(temp, targetPath, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)。
  - 若 Step 1 或 Step 2 失败：
    → 删除残留 tmp（尽力清理）；
    → 严格回滚：不修改 ActiveLocation 与 FilePath，绝不删除原位置的 settings.json；
    → 返回 false 及明确错误文案（如“无法写入目标配置目录，已保留原配置位置”）。

Step 3: 切换内存活动路径并清理旧文件
  - 更新 ActiveLocation = targetLocation，FilePath = targetPath。
  - 若旧路径 oldPath 存在（File.Exists(ImageFiles.Access(oldPath))）：
    → 尝试 File.Delete(ImageFiles.Access(oldPath))。
    → 若删除成功：返回 true，warningOrError = null。
    → 若删除失败（最典型场景：旧文件位于只读的软件同级目录）：
       - 保留新位置的写入成果，返回 true，但输出非空 warningOrError：
         * 当 oldLocation == AppDirectory：“配置已保存至用户家目录，但软件同级目录的旧 settings.json 无法自动删除（可能为只读）。因启动时优先读取同级目录，请手动删除旧文件以免下次启动读取旧配置。”
         * 当 oldLocation == UserProfile：“配置已保存至软件同级目录，但未能删除用户家目录的旧 settings.json，您可按需手动清理。”
```

### 3.3 `settings.json` v2 Schema 与向下兼容规范

采用共享零反射手写 JSON（`JsonUtil.cs`）读写，文件大小上限放宽至 `262144` 字节（256 KB，足以容纳大量插件配置），输出使用 UTF-8 无 BOM、2 空格缩进、`\n` 换行。

**完整 `settings.json` v2 示例**：

```json
{
  "SchemaVersion": 2,
  "Window": {
    "NormalLeft": 160,
    "NormalTop": 90,
    "NormalRight": 1120,
    "NormalBottom": 730,
    "Maximized": false
  },
  "Shortcuts": {
    "Open": "",
    "Previous": "Left",
    "Next": "Right",
    "ToggleZoom": "",
    "ToggleDetails": "",
    "OpenSettings": "",
    "Delete": "",
    "ToggleAnimationPlayback": ""
  },
  "Plugins": {
    "States": {
      "tinyviewer.histogram": true,
      "tinyviewer.canvas-tools": true,
      "tinyviewer.system-commands": true,
      "tinyviewer.wic-extra-decoders": true,
      "tinyviewer.example-disabled": false
    }
  }
}
```

**字段与兼容规则**：
1. `SchemaVersion`：整型 `2`。读取 v1.0.0（无 `SchemaVersion`）或更早 M2–M5（顶层 `Left/Top/Width/Height/Scale`）配置文件时自动平滑兼容迁移，下次保存自动升级写出 v2 格式。
2. `Shortcuts`：
   - 新增第 8 项 `"ToggleAnimationPlayback"`（对应界面名称“动图暂停 / 继续”）。
   - 读取旧版仅含 7 项的 `settings.json` 时，缺失的 `"ToggleAnimationPlayback"` 默认填充 `ShortcutBinding.None`（空字符串 `""`），绝不预设空格或其他默认键。
   - 加载时仍执行重复绑定去重（先出现项保留，后出现重复项置空）。
3. `Plugins.States`：
   - 键为规范化小写 `plugin.id`（按字典序写出），值为布尔启停状态。
   - **解析优先级**：`Plugins.States` 中若包含某 `plugin.id`（忽略大小写），以该布尔值为准；若不包含（例如用户新拷贝入 `plugins/` 的官方重型解码包），回退到该插件 `plugin.json` 中的 `defaultEnabled`（缺省为 `true`）。既满足“放入 `plugins/` 即插即用”，也完整支持 `defaultEnabled: false` 的按需启用插件。
4. **未知字段容错**：解析时忽略未识别字段，损坏或类型错误的字段回退默认值，绝不崩溃。

### 3.4 设置弹窗 UI 扩展规范

在现有 `SettingsDialog.xaml`（最大宽 `640 px`，深色主题 `#272B32`，支持 `ScrollViewer` 自适应小屏）中保持清晰分区：

1. **默认看图程序区**（沿用 v1，更新文案为 TinyViewer 并说明清理旧版关联）。
2. **配置文件位置区**（新增）：
   - 两个单选按钮：`软件同级目录（便携模式）` / `用户家目录（%APPDATA%\TinyViewer）`。
   - 下方用辅助色 `#AAB2BF` + 等宽/自动换行只读文本展示**当前生效（或待迁移目标）的完整路径**。
   - 切换单选后实时检测目标目录是否可写，动态联动顶部 `ReadOnlyBanner` 显隐（例如原同级目录只读时红条显示，用户一点“用户家目录”且可写，红条立即消失！）。
3. **自定义快捷键区**（沿用 v1 表格样式，自动随 `ShortcutCatalog.Count == 8` 渲染 8 行，新增“动图暂停 / 继续”）。
4. **插件管理区**（新增轻量清单，无联网商店）：
   - 列表展示所有扫描到的插件：左侧「启用开关（CheckBox）」+ 插件名称与版本号 + 类型徽标（`解码` / `详情` / `画布` / `命令`）+ 来源标签（`程序目录` / `配置目录`）；下方一行展示简短描述或红色错误原因（当插件 `Status == Faulted` 时高亮提示，开关禁用或可关闭）。
   - 若未发现任何插件，展示轻量空文案“未检测到插件”。
   - 底部附一行说明：“插件启停状态将在点击「保存」后生效；解码格式变更即时同步至浏览列表。”

---

## 4. 模块三：动图播放控制（GIF + 动态 WebP）详细设计

### 4.1 适用范围、视觉规范与自动淡出策略

1. **适用范围**：统一覆盖所有 `currentImage?.IsAnimated == true`（即帧数 `> 1` 且成功创建 `AnimatedImage` 的 **GIF 与动态 WebP**）。静态图（含单帧 GIF / 静态 WebP）或空状态/错误状态下控制条 `Visibility = Collapsed`。
2. **布局与零跳动原则**：
   - 控件 `AnimationControlBar`（`UserControl`）直接叠加在 `MainWindow.xaml` 的 `Viewport`（`Grid.Row="1" Grid.Column="0"`）底部中央：`HorizontalAlignment="Center" VerticalAlignment="Bottom" Margin="16,0,16,18"`，Z 序高于 `ImageCanvas`、低于 `NoticeHost`。
   - **绝不占用 `Viewport` 独立行高**：`Canvas.ActualHeight` 与 `Canvas.PreviewSize` 在静态图与动图之间切换时保持恒定，杜绝切图时的缩放抖动。
3. **视觉设计（遵循现有深色规范）**：
   - 外壳：半透明胶囊 `Border`，`Background="#E6242830"`、`BorderBrush="#2EFFFFFF"`、`BorderThickness="1"`、`CornerRadius="22"`、`Height="44"`、`Padding="10,0,12,0"`、`MaxWidth="620"`。
   - 强调色：`#75CAFF`（进度条已播放轨道、当前选中倍速项、焦点边框）；主文字 `#F2F5FA`；次文字 `#AAB2BF`。
   - 内部控件从左到右：
     1. `PrevFrameButton`（上一帧单步按钮，`28×28`，`Focusable="False"`，ToolTip：`上一帧`）
     2. `PlayPauseButton`（暂停 / 继续 / 重播按钮，`32×32`，`Focusable="False"`，动态同步快捷键 ToolTip）
     3. `NextFrameButton`（下一帧单步按钮，`28×28`，`Focusable="False"`，ToolTip：`下一帧`）
     4. `ProgressSlider`（自定义深色细轨道进度条，`Minimum="0"`、`Maximum="{FrameCount - 1}"`、`IsSnapToTickEnabled="True"`、`TickFrequency="1"`、`IsMoveToPointEnabled="True"`，支持直接点击任意位置跳帧与拖拽连续定位，`MinWidth="96"`，`Width` 自适应）
     5. `ReadoutText`（等宽感清晰读数，如 `12/48 · 1.2s/4.8s`，`FontSize="12"`，`Foreground="#DCE4EE"`）
     6. `SpeedButton`（倍速切换胶囊按钮，显示 `1x` / `0.25x` / `0.5x` / `2x` / `4x`，点击弹出深色 `ContextMenu` 或 `Popup` 列出严格 5 档倍速；当前档位以 `#75CAFF` 高亮）。
   - 窄窗自适应：当 `Viewport.ActualWidth < 520` 时自动收窄进度条最小宽度并隐藏时长后半段仅保留 `12/48`，确保 420 px 最小窗宽下按钮不裁切。
4. **自动淡出规则（2 秒静默）**：
   - 维护 2000 ms `DispatcherTimer`（`autoHideTimer`）。
   - **强制常显条件**（满足任一条件即保持 `Opacity = 1.0`、`IsHitTestVisible = true` 且停止 `autoHideTimer`）：
     1. 处于 `Paused` 或 `Completed` 状态；
     2. 鼠标当前悬停在 `AnimationControlBar` 内部（`IsMouseOver == true`）；
     3. 正在拖拽进度条（`isScrubbing == true`）；
     4. 倍速菜单已展开（`isSpeedMenuOpen == true`）。
   - **正常播放中**：
     - 鼠标在 `Viewport` 内移动时：若控制条已淡出则 150 ms 淡入至 `Opacity = 1.0`、`IsHitTestVisible = true`，并重置 `autoHideTimer` 为 2000 ms。
     - 若鼠标静止满 2000 ms 且不满足上述 4 条常显条件：启动 220 ms `DoubleAnimation` 淡出至 `Opacity = 0`，淡出完成后设置 `IsHitTestVisible = false`（确保透明状态下鼠标点击和拖拽平移直接穿透到 `ImageCanvas`）。
     - 鼠标离开窗口（`MouseLeave`）且处于正常播放时：继续倒计时 2000 ms 后平滑淡出。

### 4.2 播放状态机与关键交互规则

```csharp
internal enum AnimationPlaybackState
{
    Stopped,    // 非动图或已停止清理
    Playing,    // 正常按倍速推进播放
    Paused,     // 用户主动暂停或单步/拖拽停留
    Completed   // 有限循环 (LoopCount > 0) 播完自然停止在末帧，对象不释放
}
```

1. **暂停 / 继续 / 窗口最小化分离**：
   - **关键修正（相对 v1.0.0）**：拆分为 `playbackState`（用户逻辑状态）与 `windowMinimized`（窗口最小化挂起标记）。
   - 最小化时仅停止 `animationTimer` 与 `animationClock`，不改变 `playbackState`；窗口恢复时**仅当 `playbackState == Playing`** 才恢复计时器。避免“用户已手动暂停，最小化再恢复后意外自动播放”的缺陷。
   - 当 `playbackState == Completed`（有限循环播完停在末帧 `FrameCount - 1`）时：
     - 播放按钮图标显示“播放/重播”（ToolTip：“重新播放”）；
     - 点击播放按钮（或触发 `ToggleAnimationPlayback` 快捷键）→ 重置 `animationPlaysCompleted = 0`，跳转至第 `0` 帧并切换为 `Playing`！
2. **上一帧 / 下一帧单步规则**：
   - 若当前为 `Playing`，点击上一帧/下一帧立即切换为 `Paused`（停计时器）并步进 1 帧。
   - **首尾循环步进规则**：
     - 下一帧：`target = (currentFrame + 1) % FrameCount`
     - 上一帧：`target = (currentFrame - 1 + FrameCount) % FrameCount`
   - 若原本处于 `Completed`，点击上一帧进入 `Paused` 并跳至 `FrameCount - 2`（2 帧动图为 `0`）；点击下一帧进入 `Paused` 并循环跳至 `0`，同时清零 `animationPlaysCompleted = 0`。
3. **五档倍速规则（严格不含 `1.5x`）**：
   - 合法档位数组严格固定：`internal static readonly double[] SpeedPresets = [0.25, 0.5, 1.0, 2.0, 4.0];`
   - 显示文本固定：`0.25x`、`0.5x`、`1x`、`2x`、`4x`。
   - 实际帧等待时长计算：
     ```csharp
     internal const int MinScheduledDelayMs = 15;
     int effectiveDelayMs = Math.Max(MinScheduledDelayMs, (int)Math.Round(animation.GetDelayMs(frameIndex) / playbackSpeed));
     ```
   - 播放中切换倍速：立即按新倍速重算当前帧剩余等待时间（不超过新 `effectiveDelayMs`），重新设定 `frameDue` 并重启计时器，无需等完当前慢速长帧。
4. **进度读数计算（帧号 + 时长同显）**：
   - 在 `AnimatedImage` 构造时一次性预计算累计原始时间戳数组 `int[] frameStartMs`（长度 `FrameCount + 1`）：
     - `frameStartMs[0] = 0`
     - `frameStartMs[i + 1] = frameStartMs[i] + delays[i]`
     - `TotalDurationMs = frameStartMs[FrameCount]`
   - 读数格式（始终反映原始帧延时时间轴，不随倍速变化而缩放总时长）：
     - 当前帧显示为 **1-based**：`currentFrame + 1` / `FrameCount`。
     - 当前时间：`playbackState == Completed ? TotalDurationMs : frameStartMs[currentFrame]`。
     - 格式化规则（`CultureInfo.InvariantCulture`）：
       - 若 `TotalDurationMs < 60_000`：`"{curFrame}/{totalFrames} · {curSec:0.0}s/{totSec:0.0}s"`（例如 `12/48 · 1.2s/4.8s`）。
       - 若 `TotalDurationMs >= 60_000`：`"{curFrame}/{totalFrames} · {curMin}:{curSec:00.0}/{totMin}:{totSec:00.0}"`（例如 `120/600 · 0:12.0/1:00.0`）。
5. **切图重置**：
   - 任何切换上一张/下一张、拖入新图、打开对话框或单实例转交新图，`StartAnimation` 一律重置：`playbackSpeed = 1.0`、`playbackState = Playing`、`animationPlaysCompleted = 0`。
6. **自定义快捷键扩展**：
   - 新增 `ShortcutAction.ToggleAnimationPlayback = 7`（名称“动图暂停 / 继续”，JSON 键名 `"ToggleAnimationPlayback"`，默认 `ShortcutBinding.None`）。
   - 当前显示静态图或空状态时触发该快捷键安全无操作；动图播放时触发切换为 `Paused`，暂停时切换为 `Playing`，完播时从第 `0` 帧重播。
   - 右键菜单在 `currentImage?.IsAnimated == true` 时显示「暂停动图 / 继续播放」菜单项并实时同步 `InputGestureText`（静态图时 `Visibility = Collapsed`）。

### 4.3 `AnimatedImage.cs` 双路径定位与防竞态 Seek 架构（关键防坑）

> **⚠️ 必须修复的 v1.0.0 三个潜在陷阱**：
> 1. **有限循环完播误释放**：v1.0.0 在 `OnAnimationTick` 达到 `LoopCount` 后直接调用 `animation.Dispose()`。v2.0.0 **严禁在自然完播时释放 `AnimatedImage`**，必须保留实例以支持后续拖拽和重播，仅在切图/关窗/删除/致命解码失败时释放。
> 2. **`Frame already in progress` 并发租赁冲突**：`AnimatedImage.GetFrameAsync` 存在单租赁锁 `leased`，保护 `FrameSource.canvas` 与 `expanded` 缓冲不被并发改写。拖拽进度条或快速连点单步绝不能并发重入 `GetFrameAsync`。
> 3. **流式 GIF 中途取消导致画布脏数据**：`AnimatedImage.FrameSource.Read(target, token)` 在 `Composite(cursor + 1, token)` 内部检查 `token.ThrowIfCancellationRequested()`；若在已执行 `DisposePrevious()` 或写入部分行后被取消，`cursor` 虽未自增，但 `canvas` 已被局部改写！若下一次 Seek 的目标帧 `newTarget > cursor`，原有 `if (target <= cursor || cursor < 0)` 会误认为 `canvas` 仍完整有效而叠加出花屏。

**精准解决方案**：

1. **`FrameSource` 脏画布标记（`AnimatedImage.cs`）**：
   ```csharp
   private bool canvasDirty;
   // 在 Read(int target, CancellationToken token) 的 GIF 分支中：
   if (canvasDirty || target <= cursor || cursor < 0)
   {
       cursor = -1;
       previousDisposal = 0;
       Array.Clear(canvas, 0, canvas.Length);
       canvasDirty = false;
   }
   while (cursor < target)
   {
       token.ThrowIfCancellationRequested();
       canvasDirty = true;
       DisposePrevious();
       Composite(cursor + 1, token);
       cursor++;
       canvasDirty = false;
   }
   ```
2. **串行化最新目标帧合并器（`MainWindow.Animation.cs`）**：
   - 将“帧生命周期”与“单帧请求取消”拆分为两个 `CancellationTokenSource`：
     - `animationLifetimeCts`：切图或关闭时取消。
     - `frameFetchCts`：每次有新的 Seek / Step 目标时可立即取消在途旧帧请求。
   - 维护状态：`private int? pendingTargetFrame; private bool framePumpRunning;`
   - **拖拽节流策略**：
     - 全缓存动图（`animation.IsCached == true`）：点击与拖拽直接投递 `RequestSeek(frame)`，UI 实时跟手（几乎零延迟）。
     - 流式动图（`animation.IsCached == false`，超 60 MiB，往回拖需从第 0 帧重合成）：
       - 拖拽期间立即更新进度条滑块与读数显示（乐观反馈）；
       - 使用 **50 ms 合并节流计时器**（`scrubThrottleTimer`）：连续拖动时合并中间帧，仅当停顿 50 ms 或松手（`DragCompleted`）/ 点击轨道时，立刻取消在途旧 `frameFetchCts` 并投递最新 `pendingTargetFrame`。
   - **串行泵循环（杜绝 `leased` 竞态）**：
     ```csharp
     private async Task PumpFrameRequestsAsync(AnimatedImage animation)
     {
         if (framePumpRunning) return;
         framePumpRunning = true;
         try
         {
             while (pendingTargetFrame.HasValue && currentImage?.Animation == animation && !closing)
             {
                 int target = pendingTargetFrame.Value;
                 pendingTargetFrame = null;
                 Cancel(ref frameFetchCts);
                 frameFetchCts = CancellationTokenSource.CreateLinkedTokenSource(animationLifetimeCts.Token);
                 try
                 {
                     BitmapSource bmp = await animation.GetFrameAsync(target, frameFetchCts.Token);
                     if (!frameFetchCts.IsCancellationRequested && currentImage?.Animation == animation && bmp != null)
                     {
                         animationFrame = target;
                         Canvas.UpdateFrame(bmp);
                         UpdateAnimationBarReadout();
                     }
                 }
                 catch (OperationCanceledException)
                 {
                     // 旧目标已被更新的 pendingTargetFrame 取代，直接进入下一轮 while 循环读取最新目标。
                 }
             }
         }
         finally
         {
             framePumpRunning = false;
         }
     }
     ```
   - 定时播放的 `OnAnimationTick` 与手动 Seek/Step 共用同一套串行互斥保护（当 `framePumpRunning` 或 `isScrubbing` 为 `true` 时，自动播放 Tick 直接跳过），从根本上保证任意时刻最多只有 1 个 `GetFrameAsync` 在途！

---

## 5. 模块四：插件系统架构与精确代码契约

### 5.1 总体原则与双模宿主模型

| 维度 | 设计规格 |
|---|---|
| 契约程序集 | `TinyViewer.Plugins.dll`（`net48`，体积 ~15 KB，零外部 NuGet 依赖，所有 DLL 插件引用它且设 `<Private>false</Private>`） |
| 扩展模式 | **双模按需加载**：① 纯声明式外部进程 CLI 插件（零 DLL 加载）；② 懒加载 `.NET Framework 4.8` 强类型接口 DLL 插件 |
| 四大扩展点 | `decoder`（图片解码）、`detail-panel`（详情栏面板）、`canvas-tool`（画布视图辅助）、`command`（外部 CLI 命令） |
| 离线与安全 | 100% 离线，无联网商店、无遥测；禁用 `cmd.exe /c` 字符串拼接；异常全面捕获隔离 |

### 5.2 双目录扫描、去重与优先级规则

插件宿主扫描以下两处目录（**严格单层子目录** `plugins/<folder>/plugin.json`，严禁深层递归扫描）：

1. **目录 A（软件同级目录，优先级高）**：`<AppDomain.CurrentDomain.BaseDirectory>\plugins\`
2. **目录 B（当前生效配置目录，优先级低）**：`<Path.GetDirectoryName(AppSettings.FilePath)>\plugins\`

**合并规则**：
- 若目录 A 与目录 B 规范化路径一致（如配置在软件同级目录），仅扫描一次。
- 若目录不同（如配置在 `%APPDATA%\TinyViewer`），先扫 A 再扫 B；当遇到相同 `id`（`StringComparer.OrdinalIgnoreCase`）时，**保留目录 A（软件同级目录）版本**，忽略目录 B 重复项并写入 `Trace.TraceInformation`。
- 当用户在设置弹窗切换配置文件位置并保存后，宿主自动触发一次轻量清单重扫（`PluginManager.RefreshCatalog()`），刷新设置页与动态格式列表。

### 5.3 `plugin.json` 完整字段定义与校验规则

每个插件目录内必须包含一个 UTF-8 编码的 `plugin.json`（文件大小上限 **64 KB**，使用 `JsonUtil` 零反射解析）：

```json
{
  "manifestVersion": 1,
  "id": "tinyviewer.wic-extra-decoders",
  "name": "轻量扩展格式解码器",
  "version": "2.0.0",
  "description": "使用 Windows 本机 WIC 支持 ICO、TIFF 格式解码。",
  "author": "TinyViewer",
  "kind": "decoder",
  "mode": "dll",
  "defaultEnabled": true,
  "entryAssembly": "TinyViewer.Plugin.WicExtraDecoders.dll",
  "entryType": "TinyViewer.Plugin.WicExtraDecoders.WicExtraDecoderPlugin",
  "minHostVersion": "2.0.0",
  "extensions": [".ico", ".tif", ".tiff"],
  "nativeSubdir": "native"
}
```

**CLI 命令插件示例（`kind: "command"`, `mode: "cli"`）**：

```json
{
  "manifestVersion": 1,
  "id": "tinyviewer.system-commands",
  "name": "系统外部工具",
  "version": "2.0.0",
  "description": "在资源管理器中定位当前图片，或调用系统画图打开。",
  "author": "TinyViewer",
  "kind": "command",
  "mode": "cli",
  "defaultEnabled": true,
  "commands": [
    {
      "id": "reveal-in-explorer",
      "label": "在资源管理器中定位文件",
      "executable": "explorer.exe",
      "args": ["/select,{file}"],
      "runMode": "detached",
      "requireImage": true
    },
    {
      "id": "open-in-mspaint",
      "label": "用系统画图打开",
      "executable": "mspaint.exe",
      "args": ["{file}"],
      "runMode": "detached",
      "requireImage": true
    }
  ]
}
```

**可选 CLI 解码桥插件示例（`kind: "decoder"`, `mode: "cli"`）**：

```json
{
  "manifestVersion": 1,
  "id": "community.example-cli-decoder",
  "name": "示例外部命令行解码器",
  "version": "1.0.0",
  "description": "通过外部命令行工具将自定义格式转为 PNG 供 TinyViewer 显示。",
  "kind": "decoder",
  "mode": "cli",
  "defaultEnabled": true,
  "extensions": [".qoi"],
  "cliDecoder": {
    "executable": "qoi2png.exe",
    "args": ["{file}", "{outPng}", "--max-width", "{maxWidth}", "--max-height", "{maxHeight}"],
    "formatLabel": "QOI",
    "timeoutMs": 15000
  }
}
```

**字段校验规则（`PluginManifestValidator`）**：

| 字段 | 必选性 | 校验约束 |
|---|---|---|
| `manifestVersion` | 必选 | 必须等于整型 `1` |
| `id` | 必选 | 非空，长度 `3..64`，仅允许 `[a-z0-9._-]`（大小写不敏感去重） |
| `name` | 必选 | 非空，长度 `1..64` |
| `version` | 必选 | 非空，合法 `Major.Minor.Patch` |
| `kind` | 必选 | 严格枚举：`decoder` / `detail-panel` / `canvas-tool` / `command` |
| `mode` | 必选 | 严格枚举：`dll` / `cli`；且 `detail-panel`、`canvas-tool` 仅支持 `dll`，`command` 仅支持 `cli`，`decoder` 支持 `dll` 与 `cli` |
| `defaultEnabled` | 可选 | 布尔，默认 `true` |
| `entryAssembly` / `entryType` | `mode=="dll"` 必选 | `entryAssembly` 不得含 `..` 或根路径，对应 DLL 必须存在于插件目录内 |
| `nativeSubdir` | 可选 | 相对子目录名（不得含 `..`），供宿主自动加入本插件原生 x64 DLL 查找路径 |
| `extensions` | `kind=="decoder"` 必选 | 非空字符串数组，每项必须以 `.` 开头、长度 `2..16`、仅字母数字；**若声明核心 6 扩展名之一则忽略该核心项（核心 WIC 始终优先，防止插件劫持核心 6 格式拖慢首图速度）** |
| `commands` | `kind=="command"` 必选 | 非空数组；每项含 `id`、`label`、`executable`、`args`（字符串数组）、`runMode`（`detached` / `background`）、`timeoutMs`（`background` 模式默认 `15000`，范围 `1000..60000`） |
| `uiEntries` | `kind=="canvas-tool"` 可选 | 可选轻量化静态按钮/菜单描述，允许宿主在不加载 DLL 前先展示入口并在首次点击时加载 DLL |

任何校验失败的 `plugin.json` 都不会抛未处理异常，而是将对应插件标记为 `PluginStatus.Faulted` 并附带简体中文错误说明展示在设置弹窗中。

### 5.4 `TinyViewer.Plugins` 精确 C# 接口契约（WP0 必须原样落地）

以下接口全部位于 `src/TinyViewer.Plugins/`（命名空间 `TinyViewer.Plugins`），作为所有跨模型协作的**唯一权威编译契约**：

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyViewer.Plugins
{
    public enum PluginKind
    {
        Decoder,
        DetailPanel,
        CanvasTool,
        Command
    }

    public enum PluginStatus
    {
        Discovered,   // 清单有效，尚未懒加载 DLL（或纯 CLI 就绪）
        Loaded,       // DLL 已加载并初始化
        Disabled,     // 用户在设置中禁用
        Faulted       // 清单无效、加载失败或运行时异常隔离
    }

    /// <summary>所有 DLL 插件必须实现的根接口，并具备无参 public 构造函数。</summary>
    public interface ITinyViewerPlugin : IDisposable
    {
        string Id { get; }
        void Initialize(IPluginHostContext host);
    }

    /// <summary>宿主注入给插件的基础环境与安全反馈能力。</summary>
    public interface IPluginHostContext
    {
        Version HostVersion { get; }
        string PluginDirectory { get; }
        string ConfigDirectory { get; }
        void ShowNotice(string message, int durationMs = 2500);
        void TraceInfo(string message);
        void TraceWarning(string message);
    }

    /// <summary>当前查看图片的只读上下文快照（由宿主在 UI 线程构建并保证 BitmapSource 已冻结或安全可读）。</summary>
    public sealed class ImageContextSnapshot
    {
        public string FilePath { get; set; }
        public int OriginalWidth { get; set; }
        public int OriginalHeight { get; set; }
        public int Orientation { get; set; }
        public string Format { get; set; }
        public bool IsAnimated { get; set; }
        public int CurrentFrameIndex { get; set; }
        public int FrameCount { get; set; }
        public bool IsAnimationPlaying { get; set; }
        /// <summary>当前展示的已解码像素源（静态图为冻结 BitmapSource；动图为当前帧快照，可能为 null）。</summary>
        public BitmapSource DisplayBitmap { get; set; }
        /// <summary>供插件判断图片内容是否真正变化的递增版本号。</summary>
        public long ImageVersion { get; set; }
    }

    // ==================== 1. 图片解码扩展点 ====================

    public sealed class ImageDecodeRequest
    {
        public string FilePath { get; set; }
        public string Extension { get; set; }
        public int TargetMaxWidth { get; set; }
        public int TargetMaxHeight { get; set; }
        public long MemoryBudgetBytes { get; set; }
        public CancellationToken CancellationToken { get; set; }
    }

    public sealed class DecodedImageResult
    {
        /// <summary>必须已调用 Freeze() 的位图（BGRA32 / BGR32 / BGR24 优先）。</summary>
        public BitmapSource Bitmap { get; set; }
        public int OriginalWidth { get; set; }
        public int OriginalHeight { get; set; }
        /// <summary>EXIF 方向（1–8）；若插件已在像素层摆正请返回 1。</summary>
        public int Orientation { get; set; } = 1;
        /// <summary>底部状态栏展示的短格式名，如 "ICO"、"TIFF"、"HEIC"、"AVIF"、"SVG"、"RAW"。</summary>
        public string FormatDisplayName { get; set; }
        public bool HasAlpha { get; set; }
        /// <summary>可选：若该格式不走 WIC 读取元数据，可随解码提供补充拍摄信息键值对。</summary>
        public IDictionary<string, string> ExtraCameraMetadata { get; set; }
    }

    public interface IImageDecoderPlugin : ITinyViewerPlugin
    {
        /// <summary>声明支持的小写扩展名（带点，如 ".ico"）。</summary>
        IReadOnlyList<string> SupportedExtensions { get; }

        /// <summary>
        /// 在后台 DecodeLane 线程调用。禁止访问 UI 线程对象；返回 Bitmap 必须 Freeze()。
        /// 无法解码时返回 null 或抛出异常，宿主将捕获隔离并展示友好提示。
        /// </summary>
        DecodedImageResult Decode(ImageDecodeRequest request);
    }

    // ==================== 2. 详情面板扩展点 ====================

    public sealed class DetailPanelSection
    {
        public string SectionId { get; set; }
        public string Title { get; set; }
        /// <summary>可选 24x24 SVG Path Data，用于分组标题左侧图标。</summary>
        public string IconPathData { get; set; }
        /// <summary>嵌入右侧 DetailsPanel ScrollViewer 的 WPF 控件。</summary>
        public FrameworkElement Content { get; set; }
        public int Order { get; set; } = 100;
    }

    public interface IDetailPanelPlugin : ITinyViewerPlugin
    {
        /// <summary>仅在用户首次展开详细信息面板时在 UI 线程调用一次。</summary>
        DetailPanelSection CreateSection();

        /// <summary>
        /// 当图片切换、面板展开、缩放升级或动图暂停跳帧时由宿主在 UI 线程通知。
        /// 当 isPanelVisible == false 时插件不得执行重计算，应立即取消在途后台统计。
        /// </summary>
        void OnImageContextChanged(ImageContextSnapshot snapshot, bool isPanelVisible);
    }

    // ==================== 3. 画布视图辅助扩展点 ====================

    /// <summary>纯视图几何变换状态（不修改原图，切图自动重置）。</summary>
    public readonly struct ViewTransformState : IEquatable<ViewTransformState>
    {
        /// <summary>顺时针 90° 次数，始终归一化为 0 / 1 / 2 / 3。</summary>
        public int QuarterTurns { get; }
        public bool FlipHorizontal { get; }
        public bool FlipVertical { get; }

        public ViewTransformState(int quarterTurns, bool flipHorizontal, bool flipVertical)
        {
            QuarterTurns = ((quarterTurns % 4) + 4) % 4;
            FlipHorizontal = flipHorizontal;
            FlipVertical = flipVertical;
        }

        public static ViewTransformState Identity => default;
        public bool IsIdentity => QuarterTurns == 0 && !FlipHorizontal && !FlipVertical;
        public bool Equals(ViewTransformState other) =>
            QuarterTurns == other.QuarterTurns && FlipHorizontal == other.FlipHorizontal && FlipVertical == other.FlipVertical;
        public override bool Equals(object obj) => obj is ViewTransformState o && Equals(o);
        public override int GetHashCode() => QuarterTurns | (FlipHorizontal ? 4 : 0) | (FlipVertical ? 8 : 0);
    }

    /// <summary>宿主暴露给画布工具插件的受控视口操作接口。</summary>
    public interface IImageViewportHost
    {
        bool HasImage { get; }
        ImageContextSnapshot CurrentSnapshot { get; }
        ViewTransformState ViewTransform { get; }

        void SetViewTransform(ViewTransformState state);
        void ResetViewTransform();

        /// <summary>将相对 Viewport/Canvas 的 DIP 坐标逆变换为当前已解码图像的像素坐标。</summary>
        bool TryMapViewportPointToPixel(Point viewportPoint, out int pixelX, out int pixelY);

        /// <summary>采样指定解码像素坐标处的 BGRA 颜色值（支持静态图与动图当前帧）。</summary>
        bool TrySamplePixelColor(int pixelX, int pixelY, out Color color);

        /// <summary>在画布顶层叠加/移除插件专属覆盖层（如取色器放大镜悬浮提示）。</summary>
        void SetOverlayElement(string key, FrameworkElement element);
        void RemoveOverlayElement(string key);

        /// <summary>请求进入/退出独占指针交互模式（如取色器启用期间接管左键点击与光标样式）。</summary>
        void SetPointerToolActive(string toolId, bool active, System.Windows.Input.Cursor cursor = null);
    }

    public sealed class CanvasToolAction
    {
        public string ActionId { get; set; }
        public string Label { get; set; }
        public string ToolTip { get; set; }
        public string IconPathData { get; set; }
        /// <summary>是否为开关型工具（如取色器），宿主据此渲染 Selected 高亮态。</summary>
        public bool IsToggle { get; set; }
        public bool IsChecked { get; set; }
        public Action Execute { get; set; }
    }

    public interface ICanvasToolPlugin : ITinyViewerPlugin
    {
        /// <summary>提供挂载至画布工具入口与右键“视图工具”子菜单的动作清单。</summary>
        IReadOnlyList<CanvasToolAction> CreateActions(IImageViewportHost viewport);

        /// <summary>切图或图片清空时由宿主通知（用于重置取色器状态等）。</summary>
        void OnImageChanged(ImageContextSnapshot snapshot);

        /// <summary>当该插件的指针工具处于激活态时，宿主转发画布指针与按键事件。</summary>
        void OnViewportMouseMove(Point viewportPoint);
        bool OnViewportMouseLeftDown(Point viewportPoint);
        void OnViewportMouseLeave();
        bool OnViewportEscape();
    }
}
```

### 5.5 原生 x64 依赖解析与隔离机制（`PluginLoader.cs`）

针对重型解码插件（如包含 `Magick.Native-Q8-x64.dll` 等非托管 DLL 的插件），在 `.NET Framework 4.8` 下通过以下三层机制确保插件文件夹**即拷即用、互不污染**：

1. **托管程序集按目录加载**：使用 `Assembly.LoadFrom(fullDllPath)` 加载插件入口 DLL；注册 `AppDomain.CurrentDomain.AssemblyResolve`，根据 `args.RequestingAssembly.Location` 在该插件所在目录内查找同名依赖 `.dll`（防止插件依赖污染主程序根目录）。
2. **非托管 x64 DLL 查找**：若 `plugin.json` 声明了 `nativeSubdir`（或插件根目录存在原生 `.dll`），宿主在首次加载该插件前，按顺序调用 `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS)` 与 `AddDllDirectory(pluginNativePath)`（Windows 8/10/11 原生支持），同时保持各插件隔离。
3. **运行时异常熔断隔离**：
   - `Initialize` 或 `LoadFrom` 抛异常 → 标记该插件为 `PluginStatus.Faulted`，记录人类可读错误文案（展示在设置页），后续不再调用。
   - `Decode` / `OnImageContextChanged` / `Execute` 抛异常 → 捕获并写入 `Trace.TraceWarning`，向用户展示非阻断提示（`ShowNotice`），绝不触发全局 `DispatcherUnhandledException` 或崩溃主窗口。

### 5.6 外部 CLI 安全参数转义（`CommandLineEscaper.cs`）

- 严格使用 `ProcessStartInfo { FileName = executable, Arguments = escapedArgs, UseShellExecute = false, CreateNoWindow = (runMode == "background") }`（仅当 `runMode == "detached"` 且 `executable` 非完整路径需借助系统 PATH/`App Paths` 解析如 `mspaint.exe`/`explorer.exe` 时，仍可使用 `UseShellExecute = false` 因为 `CreateProcess` 原生搜索 `PATH` 与 `System32`）。
- 占位符替换表：
  - `{file}` → `ImageFiles.Display(currentPath)`
  - `{dir}` → `Path.GetDirectoryName(ImageFiles.Display(currentPath))`
  - `{name}` → `Path.GetFileName(currentPath)`
  - `{nameNoExt}` → `Path.GetFileNameWithoutExtension(currentPath)`
  - `{ext}` → `Path.GetExtension(currentPath).ToLowerInvariant()`
- **防注入转义规则**：
  - 针对每个模板参数先替换占位符，再按 Win32 `CommandLineToArgvW` 逆规则进行引号与尾随反斜杠转义（处理空格、双引号、中文、`&`、`|`、`^` 等全部特殊字符）。
  - 特例规则：若某 `args` 项以 `/select,` 开头且紧跟 `{file}`（即 `explorer.exe` 标准用法），自动格式化为 `"/select,\"" + escapedFile + "\""`，确保含空格和逗号的路径在资源管理器中精确定位。

---

## 6. 模块五：官方首批 5 类交付插件实现规格

### 6.1 官方插件总览表

| 编号 | 插件 ID | 类型 / 模式 | 交付归属 | 预估体积 | 核心功能 |
|---|---|---|---|---|---|
| 插件 1 | `tinyviewer.histogram` | `detail-panel` / DLL | 随核心包（默认启用） | ~18 KB | 右侧信息栏 RGB + 亮度直方图 |
| 插件 2 | `tinyviewer.canvas-tools` | `canvas-tool` / DLL | 随核心包（默认启用） | ~28 KB | 顺/逆旋转 90°、水平/垂直翻转、像素取色器 |
| 插件 3 | `tinyviewer.system-commands` | `command` / CLI | 随核心包（默认启用） | ~1 KB | 资源管理器定位文件、系统画图打开 |
| 插件 4 | `tinyviewer.wic-extra-decoders` | `decoder` / DLL | 随核心包（默认启用） | ~16 KB | 基于本机 WIC 的 `.ico`、`.tif`/`.tiff` 解码 |
| 插件 5 | `tinyviewer.extra-decoders` | `decoder` / DLL | **独立可选插件包**（不计入 10 MB 限制） | ~15–28 MB（独立 zip） | 离线 x64 解码 `.heic`/`.heif`、`.avif`、`.svg`、主流相机 RAW |

> **核心包体积核算**：`TinyViewer.exe`（~160 KB）+ `TinyViewer.exe.config`（~1 KB）+ `TinyViewer.Plugins.dll`（~15 KB）+ 随包 4 项官方插件（~65 KB）≈ **240 KB**，远低于 **10 MB** 红线（余量 > 97%）。

---

### 6.2 插件 1：色彩直方图插件（`tinyviewer.histogram`）

- **挂载位置**：右侧 `DetailsPanel` 内位于 `GPS 经纬度` 分组下方，通过分隔线隔开，标题「色彩直方图」。
- **零浪费策略**：
  - 面板处于折叠状态（`isPanelVisible == false`）时，**不触发任何像素拷贝与统计**，并立即取消未完成的后台任务。
  - 仅在面板展开且 `ImageVersion` 变更，或动图处于 `Paused` / `Completed` / 刚加载首帧时计算；动图正常播放中（`IsAnimationPlaying == true && CurrentFrameIndex > 0`）跳过逐帧重算，避免白耗 CPU；用户点击暂停或拖拽停稳后防抖 `150 ms` 计算当前帧直方图。
- **统计性能与抽样算法**：
  - 后台 `Task.Run` 执行，支持 `CancellationToken`。
  - 若 `DisplayBitmap` 非 `Bgra32`/`Bgr32`/`Bgr24`，先转为 `Bgra32`（`FormatConvertedBitmap`）。
  - 统计 4 组 256-bin 计数：`r[256]`, `g[256]`, `b[256]`, `luma[256]`（`Y = (54 * R + 183 * G + 19 * B) >> 8`），忽略完全透明像素（`A == 0`）。
  - 分块拷贝（每次 ≤ 256 KB 缓冲，避免 LOH 分配）；若总像素 `W * H > 500_000`，按均匀行/列步长 `step = (int)Math.Ceiling(Math.Sqrt(W * H / 500_000.0))` 抽样统计，保证 4K / 千万像素图统计耗时 **< 10 ms**。
- **渲染视图**：
  - 自绘轻量 `FrameworkElement`（高 `112 px`，宽自适应 `DetailsPanel`，背景 `#171A20`，圆角 `6`，3 条暗色竖向四分网格线）。
  - 顶部附微型切换标签：`RGB + 亮度` / `仅亮度`；底部显示简要统计摘要（平均亮度、暗部/高光比例）。
  - 纵向缩放采用去除极值 0/255 尖峰干扰的 99% 分位或对数/线性截断归一化，使纯黑/纯白边框图依然清晰展现中间调分布。

---

### 6.3 插件 2：画布视图辅助插件（`tinyviewer.canvas-tools`）

1. **纯视图旋转 / 翻转与 `ImageCanvas` 数学耦合规范**：
   - 提供动作：逆时针旋转 90°（`QuarterTurns - 1`）、顺时针旋转 90°（`QuarterTurns + 1`）、水平翻转（`FlipHorizontal = !FlipHorizontal`）、垂直翻转（`FlipVertical = !FlipVertical`）、重置视图变换（仅当 `!ViewTransform.IsIdentity` 时启用）。
   - **坐标系严格规则（在 `ImageCanvas.cs` 中由 WP3 实现，WP4 调用）**：
     - 设 EXIF 摆正后的逻辑尺寸为 `(baseW, baseH) = (image.Width, image.Height)`。
     - 叠加用户 `ViewTransformState` 后的显示逻辑尺寸：
       ```csharp
       bool swapUser = (viewTransform.QuarterTurns & 1) == 1;
       int displayWidth = swapUser ? image.Height : image.Width;
       int displayHeight = swapUser ? image.Width : image.Height;
       ```
     - `FitZoom`、`ImageBounds()`、透明棋盘格矩形 `destination` 以及左键拖动边界限制**全部使用 `(displayWidth, displayHeight)`**。
     - 绘制矩阵在单位空间 `[0, 1] × [0, 1]` 合成：
       1. `Matrix m = ExifOrientationMatrix(image.Orientation)`（将原解码像素坐标映射到 EXIF 摆正后的单位正方形）；
       2. `m.Append(UserTransformMatrix(viewTransform))`（先以 `(0.5, 0.5)` 为中心做水平/垂直翻转，再做 `QuarterTurns * 90°` 旋转）；
       3. `m.Scale(destination.Width, destination.Height)`；
       4. `m.Translate(destination.X, destination.Y)`。
     - 逆变换（供像素取色器使用）：对上述总矩阵求逆 `inv = m; inv.Invert()`，将视口点 `p` 乘以 `inv` 得到归一化像素坐标 `(u, v) ∈ [0, 1)`，乘以 `(activeFrame.PixelWidth, activeFrame.PixelHeight)` 即得精确的 `activeFrame` 像素坐标 `(px, py)`！无论经过任意 EXIF 方向 + 旋转 + 翻转 + 缩放 + 平移 + 高 DPI，取色点都保证 100% 像素级精准！
   - 切图重置：宿主在 `Canvas.SetImage(next, reset: true)` 中自动执行 `viewTransform = ViewTransformState.Identity`，并通知 `canvas-tool` 退出取色器模式。
2. **像素取色器（Eyedropper）**：
   - 点击「取色器」按钮进入激活态（按钮呈现 `#23425A` / `#9CDCFF` 选中态，画布光标变为 `Cursors.Cross`，禁用此时画布的左键拖拽平移）。
   - 鼠标在图像范围内移动时，通过 `viewport.TryMapViewportPointToPixel` 与 `TrySamplePixelColor` 获取精确色值，在 `OverlayLayer` 渲染跟随光标（自动避让窗口右下边界）的深色半透明预览卡片：
     - `24×24` 实色色块（带浅灰边框）；
     - `#RRGGBB` 十六进制主文案 + `RGB(r, g, b)` + 透明通道（有透明时显示 `A: a`）+ 像素坐标 `(x, y)`。
   - **左键点击**：将 `#RRGGBB`（6 位大写，如 `#75CAFF`）写入系统剪贴板（最多重试 3 次间隔 25 ms 容忍剪贴板瞬时锁定），调用 `host.ShowNotice($"已复制 {hex}")`；默认复制后保持取色模式以便连续取色，按 `Esc` / 点击右键 / 再次点击取色器按钮 / 切图即退出。
3. **轻量化入口布局**：
   - 顶部工具栏：在缩放分段控件与右侧「详细信息」按钮之间放置紧凑的「视图工具」图标组（宽窗 ≥ 920 px 直接展开 5 个 30 px 纯图标按钮；较窄窗口自动折叠为 1 个“视图工具 ▾”下拉菜单按钮，绝不挤压现有 7 项主按钮！）。
   - 右键菜单：在缩放与详细信息之间新增「视图工具 ▸」二级子菜单，包含全部 5 项动作与“重置变换”，保证 100% 鼠标可达。

---

### 6.4 插件 3：外部 CLI 工具样板插件（`tinyviewer.system-commands`）

- 交付物：仅 `plugins/tinyviewer.system-commands/plugin.json`（零编译 DLL，开箱即用，同时作为社区开发者编写自定义 CLI 插件的官方参考范本）。
- 内置命令：
  1. **在资源管理器中定位文件**：`explorer.exe` + `["/select,{file}"]`（`runMode: "detached"`）
  2. **用系统画图打开**：`mspaint.exe` + `["{file}"]`（`runMode: "detached"`）
- 右键菜单挂载：位于右键菜单底部「删除当前图片」分隔线上方，以「外部工具 ▸」子菜单（当命令总数 ≤ 3 时也可直接平铺于独立分隔区块内，推荐统一收敛在「外部工具 ▸」子菜单，防止用户安装多个 CLI 插件后右键菜单过长）。

---

### 6.5 插件 4：轻量格式解码样板插件（`tinyviewer.wic-extra-decoders`）

- **随核心包默认附带**，纯 C# 零第三方依赖（约 16 KB）。
- **覆盖格式**：`.ico`、`.tif`、`.tiff`。
- **实现细节**：
  - `.ico`：使用 `IconBitmapDecoder` 枚举全部 `Frames`，按 `PixelWidth * PixelHeight` 最大优先、同尺寸下 `Format.BitsPerPixel` 最大优先挑选最佳清晰度帧（避免默认取到 16×16 模糊小图），按需缩放并 `Freeze()`，`HasAlpha = true`（或检测透明通道），`FormatDisplayName = "ICO"`。
  - `.tif` / `.tiff`：使用 `TiffBitmapDecoder` 读取首页（第 0 页），读取 `/ifd/{ushort=274}` EXIF 方向，超过 `TargetMaxWidth/Height` 时通过 `TransformedBitmap` 等比缩放到视口预览尺寸（兼顾 60 MiB 预算），检测透明通道，`FormatDisplayName = "TIFF"`。
- **元数据与浏览融合**：
  - 启用后 `.ico/.tif/.tiff` 自动纳入 `ImageFiles` 同文件夹自然排序扫描、`OpenFileDialog` 筛选器及窗口拖放。
  - **系统默认关联策略（稳健决策）**：`FileAssociation` 默认仍稳定登记核心 6 种格式（`.jpg`, `.jpeg`, `.png`, `.bmp`, `.gif`, `.webp`），避免禁用或移除某插件后在 Windows 注册表遗留无效默认关联；插件扩展格式通过右键“打开方式”、拖入窗口、打开对话框及同文件夹浏览无缝支持。

---

### 6.6 插件 5：重型格式独立插件包（`tinyviewer.extra-decoders`）

- **独立分发定位**：打包为独立压缩包 `TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip`，**其体积完全不计入主程序 10 MB 限制**。用户下载后解压至 `<TinyViewer目录>\plugins\tinyviewer.extra-decoders\` 或 `%APPDATA%\TinyViewer\plugins\tinyviewer.extra-decoders\`，重启或打开设置刷新即可即插即用。
- **覆盖后缀清单**：
  - 现代高效格式：`.heic`、`.heif`、`.avif`
  - 矢量图：`.svg`
  - 常见相机 RAW：`.dng`、`.cr2`、`.cr3`、`.nef`、`.arw`、`.orf`、`.rw2`、`.raf`、`.pef`、`.srw`
- **离线 x64 技术选型（推荐落地架构）**：

| 候选方案 | 覆盖能力 | `.NET Framework 4.8` 兼容性 | 独立包体积 | 结论 |
|---|---|---|---|---|
| **方案 A（推荐主选）：`Magick.NET-Q8-x64` 统一离线引擎** | 原生内置 `libheif`（HEIC/AVIF）、`LibRaw`（主流相机 RAW）、SVG 渲染与 EXIF 自动摆正，单包覆盖全部目标后缀 | 原生提供 `net48` / `netstandard2.0` 目标，零 C++/CLI 兼容风险 | 约 18–26 MB（压缩 zip 约 10–14 MB） | **作为 v2.0.0 官方独立包主方案**：维护成本最低、单一 `Magick.Native-Q8-x64.dll`、完全离线无系统扩展依赖 |
| 方案 B（SVG 增强可选补充）：`Magick.NET-Q8-x64` + `resvg.dll`（纯 C ABI P/Invoke） | 在方案 A 基础上，对复杂 CSS/渐变/滤镜 `.svg` 用 `resvg.dll`（~2.5 MB）按 `TargetMaxWidth/Height` 矢量光栅化，缩放 100%+ 更锐利 | 极佳（纯 P/Invoke） | +2.5 MB | WP5 可选增强项；若优先保证纯 NuGet 离线可复现构建，方案 A 即可满足全部需求 |

- **解码性能与内存保护要求（WP5 必守）**：
  1. **HEIC / HEIF / AVIF**：先用 `MagickImageInfo` 轻量读取原始宽高；若目标需要缩略预览，解码后立即缩放到 `TargetMaxWidth × TargetMaxHeight` 以内再转 `Bgra32` 冻结 `BitmapSource`（确保单张符合 60 MiB 预算）；调用 `AutoOrient()` 摆正方向并返回 `Orientation = 1`。
  2. **SVG**：禁止直接按极小默认画布或超大尺寸盲解；通过 `MagickReadSettings { BackgroundColor = MagickColors.Transparent, Density = ... }` 按 `TargetMaxWidth/Height` 自适应光栅化，保持透明通道 `HasAlpha = true`。
  3. **RAW**：启用 `DngReadDefines` / 自动白平衡与方向摆正；对超大图受 `TargetMaxWidth/Height` 与 `MemoryBudgetBytes` 严格约束，取消令牌 `CancellationToken` 在读取前与像素拷贝前均需检查。
  4. **输出格式标签**：按扩展名规范返回 `"HEIC"` / `"HEIF"` / `"AVIF"` / `"SVG"` / `"RAW (CR3)"` 等清晰格式名。
- **未安装独立包时的友好提示（主程序内置，约 20 行代码零开销）**：
  - `MainWindow.HandleLoadError` 与 `StaticImage` 内置极简已知扩展名集合 `{ ".heic", ".heif", ".avif", ".svg", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw" }`。
  - 当用户打开上述后缀文件且当前没有已启用的 `decoder` 插件认领它时，区分两种友好文案：
    - 插件已安装但被禁用：`"无法打开：扩展解码插件已禁用，请在「设置 → 插件管理」中启用后重试。"`
    - 插件未安装：`"无法打开：当前未安装 {ext.ToUpperInvariant()} 解码插件。请下载官方扩展解码包（TinyViewer-ExtraDecoders）并放入 plugins 目录后重试。"`

---

## 7. 模块六：GitHub 公开仓库、文档体系与 Release 打包规范

### 7.1 开源许可证与仓库隐私卫生

1. **`LICENSE`**：根目录创建标准 **MIT License**（`Copyright (c) 2026 TinyViewer Contributors`）。
2. **`.gitignore` 更新**：
   ```gitignore
   /.tools/
   /artifacts/
   **/bin/
   **/obj/
   **/__pycache__/
   *.user
   *.suo
   .vs/
   # 明确排除私有本地备忘与临时草稿
   给自己看的备忘录agent不用看.txt
   *.local.txt
   *.local.md
   ```
3. **发布前安全与历史核查清单（WP7 必须逐项执行）**：
   - 核查 `git status --ignored` 与 `git ls-files`，确认不存在 `给自己看的备忘录agent不用看.txt`、本机测试图片、临时日志或个人绝对路径。
   - 核查 `git log --all --full-history -- "给自己看的备忘录agent不用看.txt"` 输出必须为空；若历史上曾误入，必须在公开推送前完成历史清理。
   - 检索源码与文档中是否泄露个人本机路径（如 `C:\Users\<username>\...`、本地工作盘绝对路径等），确保面向公众的 `README.md` 与 `CHANGELOG.md` 仅使用相对路径或通用占位路径。

### 7.2 文档目录整理与简体中文 `README.md` 蓝图

- **文档归档**（由 WP7 执行）：
  - `轻量图片查看器-产品文档.md` → `docs/轻量图片查看器-产品文档.md`
  - `界面草图.html` → `docs/界面草图.html`
  - `docs/TinyViewer-第二阶段方案文档.md`（已就位于 `docs/`）
- **新版 `README.md` 结构（仅简体中文，不创建 `README.en.md`）**：
  1. 标题、项目徽章（Windows x64 / .NET Framework 4.8 / MIT License / Offline Portable）与一句话定位。
  2. 核心亮点（百 KB 级本体、≤1s 冷启动、60 MiB 像素预算、完全离线、动图播放控制、轻量双模插件）。
  3. 界面预览占位区（预留 `docs/screenshots/main-window.png`、`anim-controls.png`、`settings.png` 截图位）。
  4. 功能总览（看图与浏览 / 动图播放控制 / 信息与直方图 / 视图辅助 / 安全删除 / 设置与双路径配置 / 插件生态）。
  5. 下载与免安装使用指南（核心便携包 + 可选 `TinyViewer-ExtraDecoders` 重型解码包安装步骤 + 配置文件双位置说明）。
  6. 插件系统简介（支持哪 4 类扩展点、如何编写 `plugin.json` 快速接入外部 CLI 工具或 C# DLL 插件）。
  7. 源码构建与验证指南（Windows x64 + .NET 10 SDK、离线 `.tools` 机制、`.\scripts\build.ps1`、`.\scripts\package-release.ps1`）。
  8. 仓库目录结构、文档导航与 MIT 许可证说明。
- **`CHANGELOG.md`**：按 Keep a Changelog 风格完整记录 `v1.0.0`（M1–M6 首版里程碑）与 `v2.0.0`（更名 TinyViewer、动图播放控制、双配置路径、插件系统与官方 5 类插件、MIT 开源发布）。

### 7.3 `scripts/package-release.ps1` 打包规格

| 产物文件名 | 包含内容 | 硬性校验 |
|---|---|---|
| `artifacts/release/TinyViewer-v2.0.0-win-x64.zip` | `TinyViewer.exe`、`TinyViewer.exe.config`、`TinyViewer.Plugins.dll`、`LICENSE`、`plugins/tinyviewer.histogram/`、`plugins/tinyviewer.canvas-tools/`、`plugins/tinyviewer.system-commands/`、`plugins/tinyviewer.wic-extra-decoders/` | 解压后目录总大小严格 **≤ 10,000,000 字节（10 MB）**，不含 `.pdb` 与本地 `settings.json` |
| `artifacts/release/TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip` | `plugins/tinyviewer.extra-decoders/`（含 `plugin.json`、托管与原生 x64 DLL、`THIRD-PARTY-NOTICES.txt`）+ `安装说明.txt` | 不计入 10 MB 限制；必须校验 `plugin.json` 与入口 DLL、原生 x64 DLL 均完整存在 |
| `artifacts/release/SHA256SUMS.txt` | 上述两个 zip 包的 SHA-256 校验值 | UTF-8 无 BOM 输出 |

---

## 8. 多模型协作开发指南与工作包切分（WP0–WP7）

### 8.1 协作架构核心思想：契约先行 + 文件边界隔离

为支持由用户自由指派不同 AI 模型（如 Claude / GPT / Codex / Gemini / DeepSeek 等）并行开发或分阶段接力，本方案采用**两级隔离防冲突策略**：

1. **串行前置基座（Stage 0 / WP0）**：在启动任何功能开发前，由单一模型先行完成「工程更名 + `TinyViewer.Plugins` 契约程序集 + `JsonUtil.cs` + `MainWindow` 分部类钩子与 `IPluginSettingsHost` 桩接口」。WP0 完成后立即 `git commit` 打基座标签 `v2-wp0-base`。
2. **文件级互斥并行层（Stage 1 / WP1–WP5）**：基于 `v2-wp0-base`，WP1、WP2、WP3、WP4、WP5 分别操作**彼此互不重叠的文件或独立项目目录**，可直接开独立分支或依次顺序合并，实现**零合并冲突（或仅 2–3 行极简接线）**。
3. **统一总装与发布（Stage 2 / WP6–WP7）**：汇总接线、构建打包、自动化性能回归与 GitHub 开源整理。

```mermaid
flowchart LR
    WP0["WP0: 更名 + 契约基座<br/>(唯一串行前置)"]
    WP0 --> WP1["WP1: 双配置路径<br/>+ 设置弹窗升级"]
    WP0 --> WP2["WP2: 动图播放控制<br/>(GIF + WebP)"]
    WP0 --> WP3["WP3: 插件宿主引擎<br/>+ Canvas/解码集成"]
    WP0 --> WP4["WP4: 4 项轻量官方插件<br/>(独立 src/Plugins)"]
    WP0 --> WP5["WP5: 重型解码独立包<br/>(独立 src/Plugins)"]
    WP1 --> WP6["WP6: 总装集成 + 打包脚本<br/>+ v2-verify.py 回归"]
    WP2 --> WP6
    WP3 --> WP6
    WP4 --> WP6
    WP5 --> WP6
    WP6 --> WP7["WP7: GitHub 开源文档<br/>+ 隐私安全核查"]
```

### 8.2 工作包总览与模型指派槽位表

| 工作包 | 阶段 | 核心交付 | 前置依赖 | 建议模型能力画像 | 指定执行模型 |
|---|---|---|---|---|---|
| **WP0** | Stage 0（串行） | 全面更名 `TinyViewer` + 契约程序集 `TinyViewer.Plugins` + `JsonUtil` + `FileAssociation` 旧版清理 + 桩接口 | 无 | 强工程重构与编译排错能力、严谨细节把控 | `Codex · GPT-6.3-Astra` |
| **WP1** | Stage 1（并行） | 双配置路径无注册表探测、原子迁移、`settings.json` v2、设置弹窗 UI（路径+8快捷键+插件开关表） | WP0 | 擅长 WPF XAML 布局、Windows 文件系统原子操作与边界提示 | `Antigravity · Gemini Neon (High)` |
| **WP2** | Stage 1（并行） | 动图悬浮胶囊控制条、2 秒自动淡出、5 档倍速、`AnimatedImage` 脏画布修复与防竞态 Seek 状态机 | WP0 | 强异步并发/线程模型与 WPF 动画交互设计能力 | `Codex · GPT-6.3-Astra` |
| **WP3** | Stage 1（并行） | 插件宿主引擎（双目录扫描、懒加载、原生 DLL 解析、CLI 安全转义）、`ImageCanvas` 变换/采样 API、主窗集成 | WP0 | 强系统架构、.NET 程序集加载与二维矩阵数学能力 | `Antigravity · Gemini Neon (High)` |
| **WP4** | Stage 1（并行） | 官方 4 项轻量随包插件（直方图、画布视图辅助、CLI 样板、ICO/TIFF 解码） | WP0 | 擅长图形像素算法（直方图/WIC）与轻量 WPF 自绘控件 | `Antigravity · Gemini Neon (High)` |
| **WP5** | Stage 1（并行） | 官方重型独立解码插件包（HEIC/AVIF/SVG/RAW 离线 x64）与安装说明 | WP0 | 擅长原生库集成、NuGet x64 依赖裁剪与图像处理性能调优 | `Codex · GPT-6.3-Astra` |
| **WP6** | Stage 2（集成） | 最终总装验证、`build.ps1` 更新、`package-release.ps1` 打包脚本、`v2-verify.py` 自动化性能与功能回归 | WP1–WP5 | 强系统联调、PowerShell/Python Windows 桌面自动化测试能力 | `Codex · GPT-6.3-Astra` |
| **WP7** | Stage 2（收尾） | MIT `LICENSE`、`.gitignore`、`docs/` 归档、简体中文 `README.md`、`CHANGELOG.md` 与推送前安全核查 | WP6 | 强中文技术写作、开源项目规范与 Git 安全审查能力 | `Antigravity · Gemini Helium` |

---

### 8.3 各工作包详细执行任务卡

#### WP0：工程更名、契约骨架与防冲突基座
- **指定执行模型**：`Codex · GPT-6.3-Astra`
- **建议能力画像**：擅长大型 C#/WPF 重构、精准跨文件改名与 API 契约建模。
- **前置依赖**：无（基于 v1.0.0 干净工作树）。
- **允许创建/修改的文件清单**：
  - 重命名 `src/TinyPicViewer/` → `src/TinyViewer/`（含 `.csproj`、`app.manifest`、所有 `.cs`/`.xaml` 命名空间）
  - 新增 `TinyViewer.sln`
  - 新增 `src/TinyViewer.Plugins/TinyViewer.Plugins.csproj`、`PluginContracts.cs`、`PluginMetadata.cs`（严格按本文第 5.4 节签名落地）
  - 新增 `src/TinyViewer/JsonUtil.cs`（将 `WindowSettings.cs` 内 `SimpleJson` 与 `EscapeJson` 抽出为内部共享静态类）
  - 修改 `Program.cs`、`FileAssociation.cs`（完成 `TinyViewer` 更名 + 第 2.2 节旧版 `TinyPicViewer` 清理逻辑）
  - 修改 `Shortcuts.cs`（扩展为 8 项，新增 `ShortcutAction.ToggleAnimationPlayback = 7`，默认 `ShortcutBinding.None`）
  - 在 `src/TinyViewer/Plugins/PluginHostStubs.cs` 中定义供 WP1/WP3 解耦的宿主内部接口：`internal interface IPluginSettingsHost`（含 `IReadOnlyList<PluginDescriptor> GetAllPlugins()`, `void ApplyPluginStates(IDictionary<string, bool> states)`, `void RefreshCatalog()`）及空实现 `NullPluginSettingsHost`
  - 修改 `scripts/build.ps1` 适配 `TinyViewer.csproj`、`TinyViewer.exe` 与 `TinyViewer.Plugins.dll`
- **禁止修改边界**：
  - 不实现动图控制条 UI 与 Seek 算法（留给 WP2）；
  - 不实现设置弹窗的双路径与插件表 UI（留给 WP1）；
  - 不实现插件扫描与加载引擎本体（留给 WP3）；
  - 不改动 `docs/` 文档与根目录 `README.md`（留给 WP7）。
- **独立自测与验收检查项**：
  1. `.\scripts\build.ps1` 零错误零警告构建成功，产出 `artifacts/TinyViewer/TinyViewer.exe`、`TinyViewer.exe.config`、`TinyViewer.Plugins.dll`，总大小 < 500 KB。
  2. 全局搜索源码确认无残留 `namespace TinyPicViewer`、`TinyPicViewer.csproj`、`TinyPicViewer.exe`（除 `FileAssociation.CleanupLegacyTinyPicViewer` 中的旧键清理常量外）。
  3. 隔离 HKCU 单元测试验证：`FileAssociation.Register` / `Unregister` 正确写入 `TinyViewer.Image` 并精准清理预埋的 `TinyPicViewer.Image` 残留，同时保留同级其他程序的 `OpenWithProgids`。
  4. 启动 `TinyViewer.exe` 打开 JPG/PNG/GIF/WebP、删除、打开设置弹窗均正常无回归。

---

#### WP1：配置文件双位置可选、原子迁移与设置弹窗升级
- **指定执行模型**：`Antigravity · Gemini Neon (High)`
- **建议能力画像**：熟悉 WPF 表单交互、Windows 文件原子操作与边界异常处理。
- **前置依赖**：WP0。
- **独占/允许修改的文件清单**：
  - `src/TinyViewer/WindowSettings.cs`（`AppSettings` 的 `SettingsLocation` 无注册表探测优先级、`MigrateAndSave` 原子迁移、`Plugins.States` 序列化与反序列化、v1/M2–M5 向下兼容）
  - `src/TinyViewer/SettingsDialog.xaml`、`src/TinyViewer/SettingsDialog.xaml.cs`（新增配置文件位置单选与路径展示、只读横幅随目标目录动态联动、8 项快捷键渲染、基于 `IPluginSettingsHost` 的插件启停列表与故障状态展示）
  - `src/TinyViewer/MainWindow.Settings.cs`（新建分部类，将 `MainWindow.xaml.cs` 中的 `SettingsClicked` 迁入并接入配置迁移警告提示与插件状态保存回调）
- **禁止修改边界**：
  - 严禁修改 `AnimatedImage.cs`、`ImageCanvas.cs`、`StaticImage.cs`、`FileAssociation.cs`、`src/TinyViewer.Plugins/`、`src/Plugins/`。
- **输入/输出契约**：
  - 输入：WP0 的 `JsonUtil`、`ShortcutCatalog`（8 项）、`IPluginSettingsHost`。
  - 输出：`AppSettings.ActiveLocation`、`AppSettings.ResolveStartupLocation()`、`AppSettings.MigrateAndSave(...)`、`AppSettings.PluginStates`、`SettingsDialog` 完整保存结果。
- **独立自测与验收检查项**：
  1. 同级目录与 `%APPDATA%\TinyViewer` 同时存在 `settings.json` 时，启动优先加载同级目录。
  2. 仅 `%APPDATA%\TinyViewer\settings.json` 存在时，启动正确加载用户家目录。
  3. 两处均不存在且同级目录设为只读时，程序正常启动；设置弹窗切换至“用户家目录”后红条消失并可成功保存，重启后自动读取用户家目录配置。
  4. 双向切换位置时，新位置原子写入成功且旧位置 `settings.json` 被删除；模拟旧文件只读无法删除时给出明确警示文案且不丢失新配置。
  5. 读取旧版 v1.0.0（7 项快捷键）`settings.json` 不报错，自动补齐空 `ToggleAnimationPlayback`。

---

#### WP2：动图播放控制（GIF + 动态 WebP）
- **指定执行模型**：`Codex · GPT-6.3-Astra`
- **建议能力画像**：擅长 WPF 控件交互、异步状态机、并发取消与像素缓冲线程安全。
- **前置依赖**：WP0。
- **独占/允许修改的文件清单**：
  - `src/TinyViewer/AnimatedImage.cs`（新增 `TotalDurationMs`、`GetFrameStartMs(int)`、`FrameSource.canvasDirty` 取消防花屏修复）
  - `src/TinyViewer/AnimationControlBar.xaml`、`src/TinyViewer/AnimationControlBar.xaml.cs`（新建底部悬浮胶囊控件，含上一帧/播放暂停/下一帧/可点击拖拽进度条/帧号时长读数/5 档倍速菜单/2 秒淡入淡出视觉）
  - `src/TinyViewer/MainWindow.Animation.cs`（新建分部类，承接全部动图状态机、`PumpFrameRequestsAsync` 串行合并器、50 ms 流式拖拽节流、窗口最小化状态分离、切图重置、鼠标活动 2 秒自动淡出控制、`ToggleAnimationPlayback` 快捷键执行）
  - 极小约定接入点：`MainWindow.xaml`（`Viewport` 内添加 1 行 `<local:AnimationControlBar x:Name="AnimationBar" .../>` 及右键菜单 1 项动图暂停/继续）、`MainWindow.xaml.cs`（仅将原动图方法迁出至 `MainWindow.Animation.cs` 并在 `OnPreviewKeyDown` 的 `switch` 中增加 `case ShortcutAction.ToggleAnimationPlayback`）。
- **禁止修改边界**：
  - 严禁修改 `WindowSettings.cs`、`SettingsDialog.*`、`FileAssociation.cs`、`ImageCanvas.cs`、`src/TinyViewer/Plugins/`、`src/Plugins/`。
- **输入/输出契约**：
  - 暴露内部通知事件/方法 `OnAnimationFramePresented(int frameIndex, bool isPlaying)`，供 WP3 在动图暂停/跳帧时通知 `IDetailPanelPlugin`（直方图）刷新。
- **独立自测与验收检查项**：
  1. 静态图（JPG/PNG/单帧 GIF/静态 WebP）完全隐藏控制条，且切图时 `Canvas.ActualHeight` 零变化。
  2. 多帧 GIF 与动态 WebP 自动播放并显示胶囊控制条；鼠标静止 2 秒后平滑淡出且点击穿透至画布；鼠标移动、悬停控制条、拖拽进度条、展开倍速菜单或暂停时常显。
  3. 播放中点击上一帧/下一帧立即转暂停并单步步进（首尾循环）。
  4. **压力测试**：对 > 60 MiB 的流式大 GIF 疯狂来回拖拽进度条 20 次，UI 不卡死、不抛出 `Frame already in progress`、画面无撕裂花屏。
  5. 有限循环（`LoopCount = 1`）GIF 播完停在末帧后，拖拽进度条或点播放可立即重新播放。
  6. 倍速菜单严格仅含 `0.25x / 0.5x / 1x / 2x / 4x` 五档（无 `1.5x`），切换后立即生效，切图重置为自动播放 + `1x`。
  7. 读数严格为 `1-based 帧号/总帧数 · 当前秒/总秒`（如 `12/48 · 1.2s/4.8s`）。

---

#### WP3：插件宿主引擎与主程序核心集成
- **指定执行模型**：`Antigravity · Gemini Neon (High)`
- **建议能力画像**：精通 .NET Framework 4.8 `Assembly.LoadFrom`、原生 DLL 探测、WPF 矩阵几何变换与低开销解耦架构。
- **前置依赖**：WP0。
- **独占/允许修改的文件清单**：
  - `src/TinyViewer/Plugins/` 下全部正式实现文件（`PluginManifest.cs`、`PluginManager.cs`、`PluginLoader.cs`、`CommandLineEscaper.cs`、`CliPluginRunner.cs`、`ViewportHostAdapter.cs`，替换 WP0 的 `NullPluginSettingsHost` 注册）
  - `src/TinyViewer/ImageFiles.cs`（区分 `CoreExtensions` 与动态合并插件解码扩展名、动态 `Filter`）
  - `src/TinyViewer/StaticImage.cs`（接入 `IImageDecoderPlugin` 与 CLI 解码桥分派、60 MiB 预算核验、以及未安装重型格式时的结构化异常类型 `MissingDecoderPluginException`）
  - `src/TinyViewer/ImageCanvas.cs`（实现 `ViewTransformState` 旋转/翻转渲染矩阵、棋盘格与缩放边界适配、`TryMapViewportPointToPixel`、`TrySamplePixelColor`、指针工具独占事件转发）
  - `src/TinyViewer/MainWindow.Plugins.cs`（新建分部类：首图后空闲扫描、非核心扩展名冷启动快速清单索引、详情面板插件区挂载与折叠零算力保护、工具栏与右键菜单画布工具/外部 CLI 命令动态挂载、未安装重型解码包友好提示）
- **禁止修改边界**：
  - 严禁修改 `AnimatedImage.cs`、`AnimationControlBar.*`、`WindowSettings.cs`、`SettingsDialog.*`、`FileAssociation.cs`、`src/Plugins/`。
- **输入/输出契约**：
  - 严格实现 `TinyViewer.Plugins` 全部宿主接口（`IPluginHostContext`、`IImageViewportHost`）与 WP0 定义的 `IPluginSettingsHost`。
- **独立自测与验收检查项**：
  1. 启动打开核心 4K JPG 时，在首图呈现前 `PluginLoader` 零次调用 `Assembly.LoadFrom`，冷启动耗时无回退。
  2. 同级目录与配置目录同时存在相同 `id` 的插件时，同级目录版本生效。
  3. 故意放入损坏 `plugin.json`、缺失 DLL 或运行时抛异常的测试插件：主程序不崩溃、正常看图，设置列表显示该插件 `Faulted` 及错误原因。
  4. `CommandLineEscaper` 单元测试覆盖含空格、中文、括号、`&`、单双引号及 `explorer.exe /select,` 路径。
  5. `ImageCanvas` 单元测试/探针验证：在任意 EXIF 方向（1–8）+ 旋转（0/90/180/270）+ 翻转（H/V）+ 缩放平移下，`TryMapViewportPointToPixel` 逆变换与实际渲染像素 100% 吻合。

---

#### WP4：官方随包 4 项轻量插件（直方图 / 画布视图辅助 / CLI 样板 / WIC 轻量解码）
- **指定执行模型**：`Antigravity · Gemini Neon (High)`（如需要进一步提速，可由用户拆为 `WP4-A`：直方图+画布工具，与 `WP4-B`：CLI 样板+WIC 解码，二者完全零文件重叠）
- **建议能力画像**：擅长 C# 图形像素处理、WIC 解码与轻量无外部依赖 WPF 自定义绘制。
- **前置依赖**：WP0（仅依赖 `TinyViewer.Plugins.csproj`，可与 WP1–WP3 100% 并行开发！）。
- **独占目录**：
  - `src/Plugins/TinyViewer.Plugin.Histogram/`（`.csproj`、`plugin.json`、`HistogramPlugin.cs`、`HistogramView.cs`）
  - `src/Plugins/TinyViewer.Plugin.CanvasTools/`（`.csproj`、`plugin.json`、`CanvasToolsPlugin.cs`、`ColorPickerOverlay.cs`）
  - `src/Plugins/TinyViewer.Plugin.SystemCommands/`（`plugin.json`）
  - `src/Plugins/TinyViewer.Plugin.WicExtraDecoders/`（`.csproj`、`plugin.json`、`WicExtraDecoderPlugin.cs`）
- **禁止修改边界**：
  - 严禁修改 `src/TinyViewer/` 与 `src/TinyViewer.Plugins/` 中任何文件！
  - 所有 DLL 插件项目引用 `TinyViewer.Plugins.csproj` 时必须设置 `<Private>false</Private>`，禁止引入任何第三方重 NuGet 包。
- **独立自测与验收检查项**：
  1. 4 个插件编译输出总大小合计 < 200 KB，输出目录干净无冗余 `TinyViewer.Plugins.dll` 副本。
  2. 直方图插件：对 4K 图计算耗时 < 15 ms，面板关闭时不启动后台计算，动图播放中不逐帧重算。
  3. 画布工具插件：旋转/翻转正确修改 `ViewTransformState`；取色器悬停实时展示 `#RRGGBB` / `RGB` / 像素坐标，左键复制至剪贴板并弹 Toast，`Esc` 退出。
  4. CLI 样板插件：`plugin.json` 完全符合第 5.3 节 Schema，含空格与中文路径能正确定位与打开画图。
  5. WIC 轻量解码插件：多帧 `.ico` 正确挑选最高分辨率帧；`.tif`/`.tiff` 正确摆正 EXIF 方向且返回冻结 `BitmapSource`。

---

#### WP5：官方重型格式独立解码插件包（HEIC / AVIF / SVG / RAW）
- **指定执行模型**：`Codex · GPT-6.3-Astra`
- **建议能力画像**：熟悉离线图像原生编解码库（`Magick.NET-Q8-x64` / `LibRaw` / `libheif`）、大尺寸内存控制与跨进程/原生 DLL 部署。
- **前置依赖**：WP0（仅依赖 `TinyViewer.Plugins.csproj`，完全可与 WP1–WP4 并行开发！）。
- **独占目录**：
  - `src/Plugins/TinyViewer.Plugin.ExtraDecoders/`（`.csproj`、`plugin.json`、`ExtraDecodersPlugin.cs`、`THIRD-PARTY-NOTICES.txt`、`安装说明.txt`）
- **禁止修改边界**：
  - 严禁修改 `src/TinyViewer/` 与 `src/TinyViewer.Plugins/` 中任何文件；
  - 严禁把重型解码依赖写入主程序 `TinyViewer.csproj` 或默认复制到核心便携包！
- **独立自测与验收检查项**：
  1. 独立构建产出可直接拷贝进 `plugins/tinyviewer.extra-decoders/` 的自包含目录（含 `plugin.json`、托管 DLL、x64 原生 DLL、第三方许可声明）。
  2. 完全断网环境下，能准确解码 `.heic`、`.avif`、`.svg`（含透明背景）、至少 2 种常见相机 RAW（如 `.dng` / `.cr2` / `.nef` / `.arw`）。
  3. 严格遵守 `ImageDecodeRequest.TargetMaxWidth/Height` 与 `MemoryBudgetBytes`（60 MiB），且尊重 `CancellationToken`，解码结束正确释放非托管对象无内存泄漏。

---

#### WP6：总装集成、构建发布脚本与自动化回归（`v2-verify.py`）
- **指定执行模型**：`Codex · GPT-6.3-Astra`
- **建议能力画像**：擅长集成排错、PowerShell 打包脚本与 Python/Win32 桌面 UI 自动化测试。
- **前置依赖**：WP1、WP2、WP3、WP4、WP5 全部完成。
- **独占/允许修改的文件清单**：
  - `scripts/build.ps1`（构建 `TinyViewer` + 4 项随包官方插件输出到 `artifacts/TinyViewer/plugins/`，校验核心包总大小 ≤ 10 MB）
  - `scripts/package-release.ps1`（新建：分别产出 `TinyViewer-v2.0.0-win-x64.zip`、`TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip` 与 `SHA256SUMS.txt`）
  - `scripts/v2-verify.py`（新建：v2.0.0 自动化回归验收脚本，详见第 9 章）
  - 仅修复 WP1–WP5 联调中发现的接线问题（`MainWindow.xaml` / `MainWindow.xaml.cs` 最终总装）。
- **独立自测与验收检查项**：
  1. `.\scripts\build.ps1` 与 `.\scripts\package-release.ps1` 一键通过，核心便携包 ≤ 10 MB，独立重型包可即插即用。
  2. `python -X utf8 scripts/v2-verify.py` 全部硬性检查项与性能红线 100% 通过，生成 `artifacts/v2-verification.json`。

---

#### WP7：GitHub 公开仓库整理、文档体系与安全核查
- **指定执行模型**：`Antigravity · Gemini Helium`
- **建议能力画像**：擅长中文开源项目文档编撰、仓库目录治理与安全合规检查。
- **前置依赖**：WP6（确保最终产物文件名、体积数据与功能行为均已实测定型）。
- **独占/允许修改的文件清单**：
  - 新增 `LICENSE`（MIT）
  - 更新 `.gitignore`
  - 移动归档 `轻量图片查看器-产品文档.md`、`界面草图.html` 至 `docs/`
  - 重写根目录简体中文 `README.md`（不创建 `README.en.md`）
  - 新增根目录 `CHANGELOG.md`
- **禁止修改边界**：
  - 严禁修改 `src/` 下任何 C#/XAML 逻辑源码；
  - 严禁读取或提交 `给自己看的备忘录agent不用看.txt`。
- **独立自测与验收检查项**：
  1. `README.md` 内全部相对文档链接有效、无死链、无本机私有路径泄露。
  2. 执行第 7.1 节安全核查清单，`git status` 干净，私有备忘录已严格被 `.gitignore` 忽略且未曾进入 Git 索引。
  3. 重新跑一次 `.\scripts\build.ps1` 确认文档移动未影响构建。

---

### 8.4 模型任务派发与交接标准模板

每次由用户向指定模型下发某个工作包时，直接附带本方案文档路径及以下简短指令即可开工：

```markdown
请严格依据 `docs/TinyViewer-第二阶段方案文档.md` 执行工作包 **WP<编号>**：
1. 严禁读取或触碰根目录 `给自己看的备忘录agent不用看.txt`。
2. 仅修改 WP<编号> 规定的“允许修改文件清单”，严禁越界改动其他工作包文件，严禁擅自修改 `TinyViewer.Plugins` 公共接口签名（如需变更必须先汇报）。
3. 完成后运行 WP<编号> 的独立自测检查项，并在回复中按以下清单交接：
   - 修改/新增文件列表
   - 编译与自测命令及实际结果
   - 暴露给下游工作包（如有）的接线说明与遗留注意项
```

---

## 9. 统一质量红线与自动化回归验收方案

### 9.1 继承与新增的硬性质量红线

| 类别 | 验收指标 | 硬性目标 | 核验口径 |
|---|---|---|---|
| **体积红线** | 核心便携包总体积 | **≤ 10 MB**（预期 < 500 KB） | `artifacts/TinyViewer` 含主程序、契约 DLL 与随包 4 项官方插件 |
| **冷启动速度** | 4K 以内本地 JPG 首次打开出图 | **≤ 1.0 秒** | 新进程启动至画布 9 点像素匹配（预热文件缓存，同 v1.0.0 口径；插件不得阻塞首图） |
| **切图速度** | 5000 张 4K 目录切换下一张 | **≤ 0.3 秒** | 投递切图键至目标图渲染完成 |
| **删除切图** | 回收站删除后显示下一张 | **≤ 0.3 秒** | 投递确认 Enter 至下张渲染完成 |
| **内存占用** | 单张 4K 普通 JPG 进程工作集 | **≤ 150 MB** | 常规看图态（含默认随包插件启用状态） |
| **离线纯净** | 网络外连 | **0 次** | 完全离线环境下所有核心与官方插件功能正常 |
| **动图稳定性** | 流式大 GIF 连续拖拽压力 | **0 异常 / 0 花屏 / UI 响应** | 连续 20 次跨帧随机拖拽，无 `Frame already in progress` |
| **鼠标完备性** | 清空全部 8 项快捷键后操作 | **100% 鼠标可达** | 含原 7 项 + 动图播放控制 + 画布视图辅助 + CLI 工具 |

### 9.2 `scripts/v2-verify.py` 自动化验证矩阵

在沿用 `scripts/v1-verify.py` 的隔离临时目录、隔离 HKCU 子键与 `PrintWindow` 像素比对框架基础上，`scripts/v2-verify.py` 扩展以下 7 组自动化测试集并输出 `artifacts/v2-verification.json`：

1. **Suite A — 更名与旧版注册表清理验收**：验证 `TinyViewer.exe` 嵌入 7 尺寸 PNG RGBA 图标、单实例 `WM_COPYDATA` 转发、`FileAssociation.Register/Unregister` 写入 `TinyViewer.Image` 并精准清理预埋的 `TinyPicViewer.Image`（同时保留伪造第三方 `OtherViewer.Image` 不受影响）。
2. **Suite B — 性能红线回归**：5000 张 4K JPEG 目录实测首图出图、切图、删除切图耗时与 4K 单图工作集内存，同时校验核心便携包字节数 `<= 10_000_000`。
3. **Suite C — 配置文件双路径与原子迁移**：
   - 验证启动优先级（同级 > `%APPDATA%\TinyViewer` > 默认同级）；
   - 验证只读同级目录切换至家目录后正常落盘；
   - 验证双向原子迁移后旧文件自动移除，以及旧文件只读时的保留与警告行为；
   - 验证 v1.0.0 7 项 `settings.json` 向下兼容读取。
4. **Suite D — 动图播放控制（GIF + 动态 WebP）**：
   - 生成测试多帧 GIF（含有限循环 `LoopCount=1` 与无限循环）及流式大尺寸多帧 GIF（超过 60 MiB 缓存阈值）；
   - 验证静态图控制条隐藏、动图控制条显示与 2 秒自动淡出、暂停常显；
   - 验证暂停/继续、单步上一帧/下一帧、拖拽进度条（含缓存与流式两条路径）、5 档倍速（核验不含 `1.5x`）、帧号+时长读数与切图重置、第 8 项自定义快捷键生效。
5. **Suite E — 插件宿主容错与随包 4 项官方插件**：
   - 验证首图呈现前无插件 DLL 抢先加载；
   - 验证双目录同 `id` 去重（同级目录优先）与损坏插件隔离不崩溃；
   - 验证 `.ico` / `.tiff` 解码显示与同目录浏览；
   - 验证详细信息面板展开时直方图正常渲染、收起时无后台计算；
   - 验证画布旋转 90°/翻转后棋盘格与取色器采样精确返回目标 `#RRGGBB`；
   - 验证 CLI 参数转义对含空格/中文/特殊字符路径的安全性。
6. **Suite F — 重型独立解码插件包即插即用**：
   - 未安装独立包时打开 `.svg`/`.heic` 样本验证展示“未安装解码插件”友好文案；
   - 将 `TinyViewer-ExtraDecoders` 解压至临时副本 `plugins/` 目录后重新打开 `.svg`（及可用样本 `.heic`/`.avif`/`.dng`），验证正确渲染出图与内存受控。
7. **Suite G — 开源仓库卫生自动检查**：校验 `LICENSE` 存在、`.gitignore` 覆盖私有备忘文件、Release 两个 zip 与 `SHA256SUMS.txt` 校验匹配。

---

*本文档作为 TinyViewer v2.0.0 第二阶段唯一技术与协作基线。所有参与开发的工作包在进入编码前须先核对对应章节接口与文件边界；如需调整公共契约，须同步修订本文档后再推进下游工作包。*
