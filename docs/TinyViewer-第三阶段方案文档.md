# TinyViewer 第三阶段需求与实施方案文档（界面与动效优化）

> **文档版本**：v3.0.0-spec（第三阶段开发指导基线）
> **基线代码**：`v2.0.0`（.NET Framework 4.8 + WPF + C# 12，Windows x64）
> **阶段主题**：全面升级界面视觉精致度与交互动效，补齐现代桌面看图软件的层次感、反馈感与物理流畅度。
> **核心铁律**：保持核心便携包 **≤ 10 MB**、零外部重依赖、完全离线、免安装，冷启动首图 **≤ 1 秒**；严格继承 v2.0.0 全部性能、插件懒加载与自动化探针兼容红线。

---

## 目录

1. [阶段目标、现状诊断与工程红线](#1-阶段目标现状诊断与工程红线)
2. [统一视觉设计系统与动效规范](#2-统一视觉设计系统与动效规范)
3. [阶段一（M3.1）：全局质感地基、弹窗与状态反馈升级](#3-阶段一m31全局质感地基弹窗与状态反馈升级)
4. [阶段二（M3.2）：主窗口工具栏、翻页箭头与详情侧栏](#4-阶段二m32主窗口工具栏翻页箭头与详情侧栏)
5. [阶段三（M3.3）：画布核心物理动效与渲染细节](#5-阶段三m33画布核心物理动效与渲染细节)
6. [阶段四（M3.4）：动图控制条、设置页、官方插件与动效偏好](#6-阶段四m34动图控制条设置页官方插件与动效偏好)
7. [全阶段文件改动矩阵](#7-全阶段文件改动矩阵)
8. [验收标准与自动化回归方案](#8-验收标准与自动化回归方案)

---

## 1. 阶段目标、现状诊断与工程红线

### 1.1 v2.0.0 界面与动效现状诊断

在 v2.0.0 基线中，功能完备度与性能已稳定达标，但在视觉层次与动效体验上仍存在以下短板：

1. **动效几乎空白**：全项目仅动图悬浮控制条存在一处 `Opacity` 淡入/淡出动画（`MainWindow.Animation.cs:310-335`），其余所有交互（缩放、旋转、翻转、切图、侧栏显隐、弹窗开关、提示条、折叠面板、按钮状态）均为瞬切。
2. **原生控件割裂感**：`App.xaml` 未覆盖全局 `ToolTip` 样式，全项目 20 余处悬停提示仍为 Windows 原生亮白直角气泡；`SettingsDialog` 与 `DeleteDialog` 为无边框直角窗口，在 Windows 11 上缺乏原生圆角与系统阴影。
3. **关键操作缺少过程反馈**：拖入文件经过窗口时无 Drop Zone 遮罩；大图解码「加载中」仅静态文字；删除确认弹窗的 400 ms 防误触保护仅静态降透明度；插件取色复制与报错提示均居中遮挡画布中心。
4. **画布视觉与手感可进一步打磨**：滚轮缩放和适应/100% 切换硬跳且缺双击切换；旋转/翻转无方向过渡；透明背景默认浅灰白棋盘格（`#E9E9E9/#C5C5C5`）在 `#121418` 深色画布上过于刺眼；左右翻页箭头常驻遮挡画面边缘。

### 1.2 必须坚守的工程与兼容红线

所有第三期改动必须无条件遵守以下约束：

| 类别 | 红线要求 | 验证方式 |
|---|---|---|
| **构建与体积** | 仅通过 `scripts/build.ps1` 构建，`-warnaserror` 保持 **0 警告 0 错误**；核心包 `artifacts/TinyViewer` 总大小 **≤ 10 MB**，不引入外部动画/UI 第三方库 | `scripts/build.ps1 -IncludeExtra` |
| **启动与插件懒加载** | 首图呈现前不得提前加载任何插件 DLL（`PluginLoader.AssemblyLoadCount == 0`）；冷启动首图不因动画初始化增加明显耗时 | `scripts/v2-verify.py --probe-only` |
| **命名控件契约** | `MainWindow` 上必须保留 `FileStatus`、`CountStatus`、`DetailStatus`、`Notice`（`TextBlock` 且承载缺插件/报错文案）、`AnimationBar`、`AnimationMenu`、`NextButton`、`ExternalToolsMenu`、`CanvasToolOverflowButton`（`< 920px` 可见）、`PictureMenu`、`ViewToolsMenu`、`Canvas`、`toolbarActionBindings` | `scripts/V2Probe.cs` 全量通过 |
| **反射 API 契约** | `SettingsDialog` 保持构造函数签名、`Result*` 属性、`SelectedLocation`、`FindPluginCheckBox`（返回 `CheckBox`）、`CommitChanges()`；`FileAssociation` 保持单一 `Register` / `Unregister` 签名 | `scripts/V2Probe.cs` 反射测试通过 |
| **配置文件兼容** | 新增 UI/动效偏好项必须向后兼容现有 v2 `settings.json`：旧配置缺失字段时自动采用安全默认值，不得破坏现有窗口位置、快捷键与插件开关读写 | 旧 `settings.json` 读写回归 |
| **无障碍与性能** | 所有非必要过渡动画自动尊重 `SystemParameters.ClientAreaAnimation` 与应用内「界面动效」开关；优先使用 `Opacity` 与 `RenderTransform` 走 GPU 合成，避免动画期间频繁触发全树 `Measure/Arrange` | 开关切换 + 连续切图压测 |

---

## 2. 统一视觉设计系统与动效规范

### 2.1 色彩与表面层级（统一收敛至 `App.xaml`）

消除当前画刷在 `App.xaml`、`MainWindow.xaml`、`SettingsDialog.xaml(.cs)`、`DeleteDialog.xaml` 等处分散硬编码的问题，在 `App.xaml` 建立统一设计 Token：

| 层级 / Token | 建议色值 | 用途 |
|---|---|---|
| `CanvasBrush` (Surface 0) | `#121418` | 主画布底色 |
| `CardBgBrush` (Surface 1) | `#1D2026` | 状态栏、次级卡片、输入框底色 |
| `ToolbarBrush` (Surface 2) | `#242830` | 顶部工具栏、右侧详情面板、动图胶囊 |
| `DialogBrush` (Surface 3) | `#272B32` | 设置窗口、删除确认框主背景 |
| `PopoverBrush` (Surface 4) | `#292D35` | 右键菜单、下拉菜单、ToolTip 气泡 |
| `DividerBrush` | `#1CFFFFFF` | 面板分割线、工具栏底线、状态栏顶线 |
| `CardBorderBrush` | `#24FFFFFF` | 卡片与浮层外描边 |
| `AccentBrush` / `AccentHoverBrush` | `#75CAFF` / `#99D8FF` | 强调色、选中态、主按钮 |
| `AccentSurfaceBrush` | `#23425A` | 选中按钮/标签柔和底色 |
| `DangerBrush` | `#FFABA3` | 删除按钮、错误与永久删除警示 |
| `TextBrush` / `SubTextBrush` / `MutedTextBrush` | `#F2F5FA` / `#C2C9D3` / `#AAB2BF` | 三级文字对比体系 |

### 2.2 动效时长与缓动曲线标准

在 `src/TinyViewer/Motion.cs`（新增共享动效工具类）中统一封装时长与缓动，避免散落魔数：

| 档位 | 时长 | 缓动函数 | 典型场景 |
|---|---|---|---|
| **Instant** | `0 ms` | — | 关闭动效模式、键盘连按快速切图、打断收敛 |
| **Micro** | `110–130 ms` | `CubicEase (EaseOut)` | 按钮 Hover/Press、Toggle Switch 滑块、缩放胶囊滑块、ToolTip 出现 |
| **Standard** | `160–180 ms` | `CubicEase (EaseOut)` | 弹窗打开缩放淡入、平滑缩放、旋转/翻转、设置切页、Toast 进出场、箭头滑入 |
| **Panel** | `200–220 ms` | `QuarticEase (EaseOut)` | 右侧详情面板展开/收起、折叠面板展开、动图控制条退场 |

### 2.3 共享基础设施设计

1. **`src/TinyViewer/Motion.cs`**（新增）：
   - `Motion.IsEnabled`：综合 `AppSettings.Current.EnableAnimations`（默认 `true`）与 `SystemParameters.ClientAreaAnimation`；关闭时所有辅助动画方法自动直接落定终态（`0 ms`）。
   - 提供统一可打断动画助手：`FadeTo`、`SlideFadeIn`、`SlideFadeOut`、`AnimateScale`、`AnimateTranslate`、`AnimateDouble`、`StartPulse` / `StopPulse`。
   - 所有冻结缓动实例（`EaseOutCubic`、`EaseOutQuart`）作为 `static readonly` 复用，零 GC 抖动。
2. **`src/TinyViewer/WindowChromeHelper.cs`**（新增）：
   - 统一封装 `DwmSetWindowAttribute`：
     - 深色标题栏（`DWMWA_USE_IMMERSIVE_DARK_MODE` 20/19）与标题栏颜色（35）
     - Win11 原生窗口圆角（`DWMWA_WINDOW_CORNER_PREFERENCE = 33`，值 `DWMWCP_ROUND = 2`）
     - 窗口边框色（`DWMWA_BORDER_COLOR = 34`，深灰细边，使无边框窗口拥有系统级阴影与清晰轮廓）
   - 在 Win10 等不支持上述属性的旧系统上静默忽略 HRESULT 错误，自动优雅降级。

---

## 3. 阶段一（M3.1）：全局质感地基、弹窗与状态反馈升级

> **阶段定位**：优先级 **P0**，投入产出比最高、不触碰解码与画布核心逻辑，完成后整套软件的“第一眼高级感”显著跃升。

### WP1-1：视觉 Token 整合、动效基建与全局深色 ToolTip

- **目标文件**：`src/TinyViewer/App.xaml`、`src/TinyViewer/Motion.cs`（新增）、`src/TinyViewer/WindowChromeHelper.cs`（新增）
- **需求明细**：
  1. 在 `App.xaml` 补齐 2.1 节共享画刷资源，并定义无 Key 的全局 `Style TargetType="ToolTip"`：
     - 深色胶囊卡片（背景 `#292D35`，边框 `#2EFFFFFF`，`CornerRadius="6"`，`Padding="9,5"`，字号 `12`，`DropShadowEffect` 柔和投影）。
     - 自动匹配 `Microsoft YaHei UI` 与深色前景 `#F2F5FA`，彻底消灭全项目原生亮白色 ToolTip。
  2. 将 `MainWindow.xaml.cs` 中散落的 DWM P/Invoke 收口到 `WindowChromeHelper`，供主窗与全部弹窗复用。

### WP1-2：无边框弹窗质感升级（`SettingsDialog` & `DeleteDialog`）

- **目标文件**：`src/TinyViewer/SettingsDialog.xaml(.cs)`、`src/TinyViewer/DeleteDialog.xaml(.cs)`、`src/TinyViewer/MainWindow.xaml`
- **需求明细**：
  1. **原生圆角与投影**：在 `SettingsDialog` 与 `DeleteDialog` 的 `OnSourceInitialized` 中调用 `WindowChromeHelper.ApplyFramelessRoundCorner(hwnd)`，Win11 下自动获得流畅圆角与原生 DWM 阴影。
  2. **弹窗入场动效**：窗口 `Loaded` 时对其根视觉容器执行 `150 ms` `Opacity: 0 → 1` + `ScaleTransform: 0.96 → 1.0`（中心缩放）淡入动画（关闭动效时瞬显）。
  3. **主窗口模态暗化蒙层**：在 `MainWindow.xaml` 顶层增加 `ModalBackdrop`（纯黑 35% 透明层，`IsHitTestVisible="False"`），弹出设置或删除框时 `120 ms` 淡入，关闭后 `120 ms` 淡出，突出模态焦点。
  4. **删除弹窗细节增强**：
     - 标题左侧增加语义矢量图标（回收站图标使用 `#75CAFF`，永久删除/失败警示三角使用 `#FFABA3`）。
     - 永久删除 400 ms 防误触锁定期，在「永久删除」按钮底部或背景叠加平滑解锁进度过渡（`0 → 100%`，`400 ms`），让用户直观感知正在解锁而非按钮假死；400 ms 解锁后键盘 `Enter` 行为与现有逻辑完全一致。

### WP1-3：空状态重设计与拖拽 Drop Zone 视觉反馈

- **目标文件**：`src/TinyViewer/MainWindow.xaml`、`src/TinyViewer/MainWindow.xaml.cs`
- **需求明细**：
  1. **空状态卡片升级**：保留 `EmptyOpen` 按钮的名称与 `Click="OpenClicked"` 交互（同时兼容窄窗口 `< 280px` 精简文案），重构其 `ControlTemplate` 为精致的居中引导卡片：
     - 虚线圆角边框（`StrokeDashArray="4 3"`）+ 40×40 线性相册图标 + 主文案「拖入图片，或点击打开」+ 次级快捷提示胶囊（如 `Ctrl+O`）+ 支持格式小标签。
     - 鼠标悬停时边框渐变提亮为 `#75CAFF`、背景微亮并轻微上浮 `2 px`。
  2. **拖拽悬停遮罩（Drop Zone Overlay）**：
     - 在 `Viewport` 新增 `DropOverlay`（`Panel.ZIndex="4"`，`IsHitTestVisible="False"`，默认隐藏）。
     - `OnDragOver` 识别有效图片时淡入暗色半透明遮罩 + `#75CAFF` 虚线圆角高亮框 +「松开以打开图片」；拖入不支持的文件时切换为 `#FFABA3` 警示边框 +「不支持的文件格式」。
     - 在 `PreviewDragLeave` 与 `PreviewDrop` 时平滑淡出（注意处理 WPF 子元素间移动误触发 `DragLeave` 的经典边界，通过边界坐标判断避免闪烁）。

### WP1-4：Notice 悬浮提示分层与加载中 Spinner

- **目标文件**：`src/TinyViewer/MainWindow.xaml`、`src/TinyViewer/MainWindow.xaml.cs`、`src/TinyViewer/MainWindow.Plugins.cs`
- **需求明细**：
  1. **保留兼容契约**：继续保留 `NoticeHost` 与 `x:Name="Notice"`（`TextBlock`），确保 `V2Probe.cs` 中对 `Notice.Text` 的全部断言 100% 无需改动。
  2. **提示分级展示**：
     - **轻提示（Toast，如复制色值、设置保存提示、外部命令反馈）**：靠底部居中偏上（`VerticalAlignment="Bottom"`，遇动图控制条可见时自动抬高避让），字号调整为 `13.5`，带状态小圆点（蓝/绿/红）与投影，采用 `150 ms` 上浮 `8px` 淡入与 `180 ms` 淡出动效。
     - **加载中态（`ShowLoading`）**：保留 150 ms 延迟触发避免快图闪烁，展示胶囊内左侧增加轻量纯 XAML 矢量旋转圆环（`RotateTransform` 持续平滑旋转）+「加载中…」，加载结束时及时停止 Storyboard 释放渲染开销。
     - **阻断错误态（无法打开/缺少解码插件）**：居中卡片展示，带警示图标与清晰双行排版，清晰不刺眼。

### WP1-5：插件开关升级为 Toggle Switch 滑动开关

- **目标文件**：`src/TinyViewer/SettingsDialog.xaml`
- **需求明细**：
  1. 保持插件列表每一项依然实例化 `System.Windows.Controls.CheckBox`（满足 `FindPluginCheckBox` 返回类型与自动化探针调用），将其样式 `DarkCheckBox` 重构为现代 **Toggle Switch**（或新增 `DarkToggleSwitch` 应用于插件开关）：
     - 尺寸约 `36 × 20`，胶囊轨道（关闭 `#343A44` / 开启 `#75CAFF`），内部 `14 × 14` 白色圆形滑块。
     - 勾选状态变化时通过 `ControlTemplate.Triggers` 的 `EnterActions / ExitActions` 驱动 `140 ms` `CubicEase` 滑块平移动画与轨道颜色过渡；禁用/异常状态保持清晰灰态。

---

## 4. 阶段二（M3.2）：主窗口工具栏、翻页箭头与详情侧栏

> **阶段定位**：优先级 **P1（框架层）**，全面消除主窗口高频 Chrome 控件的生硬跳变。

### WP2-1：工具栏微交互、缩放滑动胶囊与菜单投影

- **目标文件**：`src/TinyViewer/MainWindow.xaml`、`src/TinyViewer/MainWindow.xaml.cs`
- **需求明细**：
  1. **边界细分割线**：在 `ToolbarGrid` 底部与底部状态栏顶部补 `1 px` `#18FFFFFF` 细分割线，使主画布与上下栏分层更干净。
  2. **按钮微交互**：为 `ToolbarButton` 增加背景色平滑过渡（`120 ms`）与按压微缩反馈（`ScaleTransform 0.96`）；禁用态与选中态颜色过渡柔和。
  3. **缩放分段滑动胶囊**：在 `ZoomControls` 内底层放置一枚 `ZoomHighlightPill`（圆角 `#23425A` 高亮底块），当「适应窗口」与「100%」切换时，高亮底块平滑滑动并匹配目标按钮宽度（自由缩放非 100% 且非 Fit 时柔和淡出）。
  4. **右键菜单与视图工具下拉弹窗质感**：为 `PictureMenu`、`PictureSubMenu` 与 `CanvasToolOverflowClicked` 动态创建的 `ContextMenu` 模板补上柔和 `DropShadowEffect`（模糊半径 14、低透明黑色阴影）、`Padding="5"` 留白与菜单项 Hover 过渡动画。

### WP2-2：左右悬浮翻页箭头平滑动效与自动隐退

- **目标文件**：`src/TinyViewer/MainWindow.xaml`、`src/TinyViewer/MainWindow.xaml.cs`
- **需求明细**：
  1. 将 `PrevArrow` / `NextArrow` 从生硬的 `Visibility` 触发器改为由代码结合 `Motion` 控制的 `Opacity` + `TranslateTransform.X` 动效：
     - 唤醒时从边缘外侧 `10 px` 平滑滑入并淡入（`160 ms`）；
     - 鼠标在画布静止约 `1.8 s`（且未悬停在箭头上）后自动平滑淡隐，还给图片完整无遮挡的视野；
     - 当鼠标移动至画布左右边缘热区（或任意移动重新唤醒）时立刻平滑再现，取色器激活或拖拽平移期间自动隐藏避免干扰。
  2. 箭头按钮增加柔和背景投影，悬停时图标向对应方向微移 `2 px`（左箭头向左、右箭头向右），强化方向直觉。

### WP2-3：右侧「详细信息」面板平滑展开与卡片化升级

- **目标文件**：`src/TinyViewer/MainWindow.xaml`、`src/TinyViewer/MainWindow.xaml.cs`、`src/TinyViewer/MainWindow.Plugins.cs`
- **需求明细**：
  1. **平滑展开/收起动画**：
     - 保持 `DetailsPanel.Visibility` 在展开开始时立即可见、收起动画完成时切回 `Collapsed`，同时以 `200 ms QuarticEase` 驱动面板宽度（`0 ↔ 296`，并受 `MaxWidth` 约束）+ 内部内容轻度平移淡入（`TranslateX: 14 → 0`、`Opacity: 0 → 1`）。
     - 展开/收起过程中支持连续快速点击打断并反向平滑过渡，避免动画竞态导致面板卡在半宽。
  2. **分组卡片化与一键复制**：
     - 将「文件位置」「拍摄信息 · EXIF」「GPS 经纬度」三组外包统一次级卡片容器（`#1D2026`、`CornerRadius="8"`、细边框），与直方图插件卡片和设置页风格完全统一。
     - 为非空字段行增加轻量悬停高亮，点击（或右侧悬停浮现小复制图标）可一键复制该字段值，并在对应行或 Toast 给出轻量「已复制」反馈。

---

## 5. 阶段三（M3.3）：画布核心物理动效与渲染细节

> **阶段定位**：优先级 **P1（核心看图体验）**，决定看图软件是否“跟手、顺滑、有质感”。所有动画由 `ImageCanvas` 内部统一帧循环（`CompositionTarget.Rendering`）按需挂载、静止即注销，空载 0% CPU 占用。

### WP3-1：平滑缩放、双击切换与 Zoom HUD 浮标

- **目标文件**：`src/TinyViewer/ImageCanvas.cs`、`src/TinyViewer/MainWindow.xaml`、`src/TinyViewer/MainWindow.xaml.cs`
- **需求明细**：
  1. **可打断阻尼缩放**：
     - 滚轮缩放与点击「适应窗口 / 100%」改为设定 `targetZoom` / `targetOffset`，通过 `CompositionTarget.Rendering` 以指数阻尼（`1 - exp(-dt / tau)`，典型收束时长 `120–160 ms`）向光标锚点平滑逼近；误差小于阈值（`< 0.0005`）立即吸附终态并卸载渲染回调。
     - 连续滚动滚轮时实时累加目标值，绝不滞后卡顿；在「关闭动效」模式下直接瞬时落位。
     - 高清重解码升级（`MainWindow.xaml.cs` 的 `NeedsUpgrade`）在缩放目标收敛或延迟窗口后触发，避免缩放动画中间每帧重复取消/重启解码任务。
  2. **画布双击切换缩放**：
     - 在 `ImageCanvas.OnMouseLeftButtonDown` 检测 `e.ClickCount == 2`（非取色器等指针工具激活时）：当前为适应窗口则以鼠标点击点为中心平滑缩放到 `100%`（若原图小于窗口则放大至 `200%`）；否则平滑回到「适应窗口」。
  3. **Zoom HUD 缩放百分比浮标**：
     - 缩放发生变化时，在视口居中偏下位置淡入一枚紧凑半透明胶囊（如 `145%`，`Consolas` 等宽字体防数字跳动），静止 `650 ms` 后平滑淡出。

### WP3-2：旋转 90° 与水平/垂直翻转平滑过渡

- **目标文件**：`src/TinyViewer/ImageCanvas.cs`
- **需求明细**：
  1. 在 `ImageCanvas` 内增加纯视觉过渡状态：`animAngleDeg`、`animScaleX`、`animScaleY`（默认值 `0, 1, 1`），仅在 `OnRender` 中叠加在目标 `ComputeRenderMatrix` 之上。
  2. 当 `SetViewTransform` 被调用时：
     - 若仅旋转 ±90°：视觉角度从 `∓90°` 在 `180 ms EaseOut` 内平滑归零至 `0°`，同时伴随 `FitZoom` 目标尺寸平滑过渡（避免长宽比互换时画面尺寸突跳）。
     - 若水平/垂直翻转：对应轴缩放系数从 `-1 → +1`（或微压缩再展开）在 `180 ms EaseOut` 内平滑过渡，方向感清晰。
     - 若重置视图变换：旋转角与翻转轴同步平滑回正。
  3. **严格隔离数据与视图**：`ViewTransform` 属性与 `TryMapViewportPointToPixel` 始终反映真实终态，切图或调用 `SetImage(next, reset: true)` 时立即清零过渡状态。

### WP3-3：切图极速淡入与平移惯性阻尼

- **目标文件**：`src/TinyViewer/ImageCanvas.cs`、`src/TinyViewer/MainWindow.xaml.cs`
- **需求明细**：
  1. **轻量交叉淡入**：单次切换上一张/下一张时，保留前图快照在底层做 `90–110 ms` 极速交叉淡入；若在 `120 ms` 内检测到连续快速切图（长按方向键或快滚），自动跳过淡入直接瞬切，确保高速翻图零拖泥带水。
  2. **拖动平移惯性（Inertia）**：拖拽放大后的图片快速松手时，根据松手前 `60 ms` 的采样速度施加短程指数减速滑行（约 `220 ms` 内自然停住），触及边界时平滑减速停止；再次按下鼠标、滚轮缩放或切图立即终止惯性。
  3. **首尾循环微提示**：当目录图数 ≥ 3 且从最后一张切回第 1 张（或第 1 张切到最后一张）时，通过轻 Toast 短暂提示「已循环至第一张 / 最后一张」（`1200 ms` 自动淡出）。

### WP3-4：透明棋盘格深色化与高倍像素渲染优化

- **目标文件**：`src/TinyViewer/ImageCanvas.cs`
- **需求明细**：
  1. 新增低对比深色棋盘格预设（`#2A2E37` / `#21252C`，14 px 格子），默认采用深色棋盘格，大幅降低深色模式下查看透明 PNG/WebP/SVG 的视觉刺眼感；同时保留浅色棋盘格作为可选配置（WP4-4）。
  2. 为图片绘制区域外围叠加极淡 `1 px` 轮廓描边（`#22FFFFFF` 或暗边），解决全黑/暗色图片边缘融入 `#121418` 画布导致边界不可辨的问题。
  3. 当画布缩放倍率 `Zoom >= 3.0` 时动态切换 `RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor)`，放大查看像素细节或使用像素取色器时边缘锐利清晰；`< 3.0` 恢复 `Fant / HighQuality`。

---

## 6. 阶段四（M3.4）：动图控制条、设置页、官方插件与动效偏好

> **阶段定位**：优先级 **P2（精细打磨与闭环）**，把所有次级页面与官方插件拉齐到同一套交互品质。

### WP4-1：动图悬浮控制条体验升级

- **目标文件**：`src/TinyViewer/AnimationControlBar.xaml(.cs)`、`src/TinyViewer/MainWindow.Animation.cs`
- **需求明细**：
  1. **上浮淡入/退场 + 投影**：在现有 `Opacity` 动画基础上叠加 `TranslateTransform.Y`（入场 `8px → 0`，退场 `0 → 6px`），并为 `Capsule` 增加柔和 `DropShadowEffect`。
  2. **进度条交互强化**：鼠标悬停或拖拽 `ProgressSlider` 时，轨道高度从 `3px` 平滑增粗至 `5px`，圆点 Thumb 从 `12px` 放大至 `15px` 并带柔和外发光环；悬停在进度条任意位置时显示轻量帧号/时间浮窗提示。
  3. **按钮微动效**：播放/暂停图标切换加入 `100 ms` 轻缩放弹性反馈；倍速按钮选中更新时给文字轻微脉冲高亮。

### WP4-2：设置窗口页面与表单微动效

- **目标文件**：`src/TinyViewer/SettingsDialog.xaml(.cs)`
- **需求明细**：
  1. **左侧导航与切页动效**：左侧选中态指示条 `Indicator` 加入高度伸展过渡；右侧切换「常规 / 快捷键 / 插件 / 关于」时，目标页执行 `140 ms` `Opacity: 0 → 1` + `TranslateY: 6 → 0` 平滑切换。
  2. **平滑折叠面板**：将「支持的格式」按钮与插件卡片「展开/收起」的静态字符 `﹀ / ︿` 替换为矢量 Chevron `Path`，展开/收起时旋转 `0° ↔ 180°`（`160 ms`），内容区平滑淡入展开。
  3. **快捷键录制反馈**：进入「请按键…」录制状态时，键帽边框执行柔和呼吸脉冲动画（`#75CAFF` 透明度周期微呼吸），录入成功后给一次短促高亮闪烁；冲突条与只读提示条改为平滑滑入显隐。
  4. **复制路径微反馈**：「复制路径」成功后按钮背景轻微转绿/强调色微亮并切为「✓ 已复制」，`1.5s` 后平滑恢复。

### WP4-3：官方内置插件界面精修（直方图 & 像素取色器）

- **目标文件**：`src/Plugins/TinyViewer.Plugin.Histogram/HistogramView.cs`、`src/Plugins/TinyViewer.Plugin.CanvasTools/ColorPickerOverlay.cs`、`src/Plugins/TinyViewer.Plugin.CanvasTools/CanvasToolsPlugin.cs`
- **需求明细**：
  1. **直方图插件（`HistogramView.cs`）**：
     - 顶部「RGB + 亮度 / 仅亮度」两枚模式按钮补齐鼠标 Hover 态与选中平滑过渡；
     - 无图片或等待采样时，在图表正中显示柔和占位文字（「暂无图像数据」/「计算中…」）而非全黑空框；
     - 切换图片或切换模式时给曲线容器叠加轻量 `120 ms` 淡入刷新过渡。
  2. **像素取色器插件（`ColorPickerOverlay.cs`）**：
     - 为取色浮窗补充 `DropShadowEffect` 柔和投影与更平滑的边缘避让定位；
     - 可选在色块旁增加轻量 **7×7 像素放大镜网格**（通过 `viewport.TrySamplePixelColor` 或当前帧小块裁切绘制，中心高亮 1×1 像素红/白双色瞄准框），极大提升精准取色体验；
     - 左键点击取色成功时，色块轻微缩放脉冲并在浮窗内显示 `800 ms` 淡出的「已复制」微徽章，减少视线来回跳转。

### WP4-4：设置「常规」页新增「界面与动效」配置项

- **目标文件**：`src/TinyViewer/WindowSettings.cs`、`src/TinyViewer/SettingsDialog.xaml(.cs)`、`src/TinyViewer/MainWindow.Settings.cs`
- **需求明细**：
  1. 在 `AppSettings` 中新增两个可选配置字段（保持向后兼容，旧 `settings.json` 缺省读取默认值）：
     - `EnableAnimations`（`bool`，默认 `true`）：开启/减少界面动效；
     - `CheckerboardTheme`（枚举：`Dark` / `Light`，默认 `Dark`）：透明背景棋盘格风格。
  2. 在 `SettingsDialog`「常规」页新增「界面与显示」简洁分区：
     - Toggle Switch / Radio 控制「界面动效（跟随系统减少动画设置）」与「透明背景棋盘格（深灰 / 浅灰）」。
     - 保存后即时生效，无需重启应用；同步刷新画布与动效总控。

---

## 7. 全阶段文件改动矩阵

| 阶段 | 新增文件 | 修改文件 | 风险等级 |
|---|---|---|---|
| **M3.1（P0）** | `src/TinyViewer/Motion.cs`<br>`src/TinyViewer/WindowChromeHelper.cs` | `src/TinyViewer/App.xaml`<br>`src/TinyViewer/MainWindow.xaml(.cs)`<br>`src/TinyViewer/MainWindow.Plugins.cs`<br>`src/TinyViewer/SettingsDialog.xaml(.cs)`<br>`src/TinyViewer/DeleteDialog.xaml(.cs)` | 低 |
| **M3.2（P1-上）** | — | `src/TinyViewer/MainWindow.xaml(.cs)`<br>`src/TinyViewer/MainWindow.Plugins.cs` | 低–中 |
| **M3.3（P1-下）** | — | `src/TinyViewer/ImageCanvas.cs`<br>`src/TinyViewer/MainWindow.xaml(.cs)` | 中 |
| **M3.4（P2）** | — | `src/TinyViewer/AnimationControlBar.xaml(.cs)`<br>`src/TinyViewer/MainWindow.Animation.cs`<br>`src/TinyViewer/SettingsDialog.xaml(.cs)`<br>`src/TinyViewer/WindowSettings.cs`<br>`src/TinyViewer/MainWindow.Settings.cs`<br>`src/Plugins/TinyViewer.Plugin.Histogram/HistogramView.cs`<br>`src/Plugins/TinyViewer.Plugin.CanvasTools/ColorPickerOverlay.cs`<br>`src/Plugins/TinyViewer.Plugin.CanvasTools/CanvasToolsPlugin.cs` | 低–中 |

---

## 8. 验收标准与自动化回归方案

### 8.1 每阶段完成必跑检查（质量门禁）

每个阶段（M3.1 / M3.2 / M3.3 / M3.4）提交前必须全部通过：

1. **零警告构建与体积校验**：
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/build.ps1 -IncludeExtra
   ```
   确认 0 警告 0 错误，且 `artifacts/TinyViewer` 核心包体积 **≤ 10 MB**。
2. **v2 自动化探针无回归**：
   ```powershell
   python scripts/v2-verify.py --probe-only
   ```
   确认单实例、配置迁移、快捷键录制、插件懒加载（`AssemblyLoadCount == 0`）、注册表关联、动图播放、工具栏宽度折叠全部通过。
3. **离屏 UI 渲染核对（按 `AGENTS.md` 规范）**：
   使用 STA PowerShell + `RenderTargetBitmap` 离屏渲染关键界面状态并核对无截断、无错位、无文字重叠：
   - 主窗口：空状态、加载中、正常图 + 详情栏展开、窄窗（`480×360`）、动图控制条、深/浅棋盘格；
   - 设置窗口：常规 / 快捷键（含录制态与冲突态）/ 插件（Toggle Switch 与展开详情）/ 关于；
   - 删除弹窗：回收站确认、永久删除 400 ms 锁定态与解锁态、删除失败错误态。

### 8.2 第三期专项体感与边界验收清单

- **快速连按压测**：在 50+ 张图片目录长按 `→` / `←` 快速翻图，确认切图淡入自动跳过、无残影、无内存上涨、无解码堆积。
- **动画打断鲁棒性**：快速连点「旋转」4 次、快速连点「详细信息」展开/收起、缩放动画中途拖拽或切图、弹窗弹出瞬间按 `Esc` 关闭，均无异常抛错或卡在半中间状态。
- **关闭动效模式验收**：在设置中关闭「界面动效」（或关闭系统动画效果），全界面仍美观完整且所有操作即时落位，无残留透明度为 0 的隐形元素。
- **多 DPI 与多屏验收**：在 `100%`、`125%`、`150%` 缩放比例下检查 1px 分割线、矢量图标、Zoom HUD、取色器放大镜网格与 Win11 弹窗圆角无模糊或偏移。
- **发布产物同步**：阶段收官后同步更新 `dist/`（主程序三件套 + 4 核心插件 + `ExtraDecoders`，严格保留 `dist/settings.json` 与测试样本）并更新 `CHANGELOG.md` 与 `AGENTS.md` 文件索引。
