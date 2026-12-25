using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace TinyViewer.Plugins
{
    /// <summary>指针工具退出或被取消的原因，供插件统一清理临时状态与覆盖层。</summary>
    public enum PointerToolDeactivationReason
    {
        Requested = 0,
        EscapeKey = 1,
        RightClick = 2,
        SwitchedTool = 3,
        ImageChanged = 4,
        PluginDisabled = 5,
        WindowClosing = 6,
        LostCapture = 7
    }

    /// <summary>右键菜单分组（§2.2：复制 / 另存与导出 / 视图工具 / 文件整理）。</summary>
    public enum ContextMenuGroup
    {
        Copy = 0,
        SaveAndExport = 1,
        ViewTools = 2,
        FileOrganize = 3
    }

    /// <summary>挂载至主窗口右键分组菜单的动作项定义。</summary>
    public sealed class HostMenuAction
    {
        public string ActionId { get; set; }
        public ContextMenuGroup Group { get; set; } = ContextMenuGroup.ViewTools;
        public string Label { get; set; }
        public string ToolTip { get; set; }
        public string IconPathData { get; set; }
        public string InputGestureText { get; set; }
        public int Order { get; set; } = 100;

        /// <summary>为 true 时无图空窗口自动禁用；为 false 时空窗口也可用（如收藏列表、最近打开、拼接）。</summary>
        public bool RequiresImage { get; set; } = true;

        /// <summary>仅当当前打开动图时显示（如动图帧提取）。</summary>
        public bool AnimatedOnly { get; set; }

        public bool IsToggle { get; set; }
        public bool IsChecked { get; set; }
        public Func<ImageContextSnapshot, bool> IsEnabledPredicate { get; set; }
        public Func<ImageContextSnapshot, bool> IsVisiblePredicate { get; set; }
        public Action Execute { get; set; }

        /// <summary>可选子菜单项；非空时该动作以折叠子菜单形式挂载。</summary>
        public IReadOnlyList<HostMenuAction> Children { get; set; }
    }

    /// <summary>
    /// 可选扩展接口：插件可实现此接口将动作挂载到「复制 / 另存与导出 / 视图工具 / 文件整理」四个右键分组。
    /// 旧版插件无需实现此接口即可正常加载运行。
    /// </summary>
    public interface IHostMenuActionProvider
    {
        IReadOnlyList<HostMenuAction> CreateMenuActions(IImageViewportHost viewport);
    }

    /// <summary>
    /// 可选扩展接口：为需要拖拽选区或完整指针生命周期（按下/移动/抬起/捕获/丢失捕获/取消清理）的画布工具插件补齐事件。
    /// 旧版仅实现 <see cref="ICanvasToolPlugin"/> 的插件 DLL 无需重编即可继续工作。
    /// </summary>
    public interface ICanvasPointerToolPlugin
    {
        /// <summary>当该插件的指针工具处于激活态时转发左键抬起事件。</summary>
        bool OnViewportMouseLeftUp(Point viewportPoint);

        /// <summary>画布丢失鼠标捕获时通知（如 Alt+Tab、弹窗打断），插件应取消进行中的拖拽态。</summary>
        void OnViewportLostCapture();

        /// <summary>当指针工具被退出、切换至其他工具、切图、禁用插件或关闭窗口时通知，确保彻底清理临时状态。</summary>
        void OnPointerToolDeactivated(string toolId, PointerToolDeactivationReason reason);
    }

    /// <summary>
    /// 可选扩展视口宿主接口（继承自 <see cref="IImageViewportHost"/>，向后兼容旧版插件）。
    /// 提供图像实际绘制边界、DPI/缩放状态、完整坐标正逆映射、指针捕获、交互覆盖层与视图变更通知。
    /// </summary>
    public interface IImageViewportHost2 : IImageViewportHost
    {
        /// <summary>当前图像在画布内的实际绘制矩形（DIP）；无图时为 <see cref="Rect.Empty"/>。</summary>
        Rect ImageBoundsDip { get; }

        /// <summary>画布视口当前尺寸（DIP）。</summary>
        Size ViewportSizeDip { get; }

        /// <summary>当前视口的 DPI 缩放比例（例如 1.0 / 1.5 / 2.0）。</summary>
        double DpiScale { get; }

        /// <summary>当前逻辑缩放倍率。</summary>
        double Zoom { get; }

        /// <summary>当前是否处于适应窗口模式。</summary>
        bool IsFit { get; }

        /// <summary>应用 EXIF 方向与当前视图变换后的原图分辨率显示宽度（像素）。</summary>
        int DisplayPixelWidth { get; }

        /// <summary>应用 EXIF 方向与当前视图变换后的原图分辨率显示高度（像素）。</summary>
        int DisplayPixelHeight { get; }

        /// <summary>当前画布展示的位图是否已达到原始分辨率（降采样预览时为 false）。</summary>
        bool IsFullResolutionLoaded { get; }

        /// <summary>当前处于激活态的指针工具 ID（无激活工具时为 null）。</summary>
        string ActivePointerToolId { get; }

        /// <summary>视图缩放、平移、窗口尺寸、DPI、图片或视图变换发生变化时触发。</summary>
        event Action ViewportChanged;

        /// <summary>视图旋转/翻转状态变化时触发。</summary>
        event Action<ViewTransformState> ViewTransformChanged;

        /// <summary>为当前激活的指针工具申请鼠标捕获（仅当 toolId 为当前激活工具时生效）。</summary>
        bool TryCapturePointer(string toolId);

        /// <summary>释放由指定指针工具持有的鼠标捕获。</summary>
        void ReleasePointerCapture(string toolId);

        /// <summary>当前鼠标捕获是否由指定指针工具持有。</summary>
        bool IsPointerCapturedBy(string toolId);

        /// <summary>直接设置缩放与平移偏移（DIP）。</summary>
        void SetZoomAndOffset(double targetZoom, Vector panOffset);

        /// <summary>将视口缩放并居中至指定的显示坐标系原图矩形区域（例如 A06 放大至选区）。</summary>
        void ZoomToDisplayRect(Rect displayPixelRect);

        /// <summary>
        /// 将视口 DIP 坐标映射为连续显示坐标系原图像素坐标 [0, DisplayPixelWidth] × [0, DisplayPixelHeight]。
        /// clampToImage 为 false 时，若坐标落在图像外部则返回 false（但仍输出外推坐标供拖出边界计算）。
        /// </summary>
        bool TryMapViewportToDisplayPixel(Point viewportPoint, out Point displayPixelPoint, bool clampToImage = false);

        /// <summary>将显示坐标系原图像素坐标反向映射为视口 DIP 坐标。</summary>
        bool TryMapDisplayPixelToViewport(Point displayPixelPoint, out Point viewportPoint);

        /// <summary>将视口内图像上的 DIP 坐标映射为离散原图显示像素索引 [0, DisplayPixelWidth - 1] × [0, DisplayPixelHeight - 1]。</summary>
        bool TryMapViewportToDisplayPixelIndex(Point viewportPoint, out int displayX, out int displayY);

        /// <summary>将原图显示像素索引映射到当前已解码位图中的像素索引（自动处理 EXIF、旋转翻转与预览比例）。</summary>
        bool TryMapDisplayPixelIndexToDecodedPixel(int displayX, int displayY, out int decodedX, out int decodedY);

        /// <summary>在可交互覆盖层挂载/移除控件（如选区浮动操作条，空白区域穿透鼠标）。</summary>
        void SetInteractiveOverlayElement(string key, FrameworkElement element);
        void RemoveInteractiveOverlayElement(string key);
    }

    /// <summary>主色提取单项结果（供选区主色提取等跨插件边界传输）。</summary>
    public sealed class PaletteColorInfo
    {
        public byte R { get; set; }
        public byte G { get; set; }
        public byte B { get; set; }
        public string Hex { get; set; }
        public string Rgb { get; set; }
        public double Ratio { get; set; }
        public double Percent { get; set; }
        public long PixelCount { get; set; }
    }

    /// <summary>选区主色提取服务返回结果（支持主色插件禁用/故障时的清晰降级）。</summary>
    public sealed class SelectionPaletteResult
    {
        public bool IsAvailable { get; set; }
        public string UnavailableReason { get; set; }
        public IReadOnlyList<PaletteColorInfo> Colors { get; set; } = Array.Empty<PaletteColorInfo>();
        public string EmptyReason { get; set; }
        public long ValidSampledPixels { get; set; }
    }

    /// <summary>
    /// 可选宿主选区与输出桥接服务（由支持 M4.4 的视口宿主实现，向后兼容旧版插件）。
    /// 提供选区同步（供二维码识别/桌面贴图读取）、原分辨率选区复制、原分辨率选区另存与选区主色提取。
    /// </summary>
    public interface IViewportSelectionServices
    {
        /// <summary>当前有效像素选区（无选区、退出工具或切图后为 null）。</summary>
        PixelSelectionRect? ActiveSelectionRect { get; }

        /// <summary>同步当前有效选区给宿主与其他功能模块。</summary>
        void SetActiveSelectionRect(PixelSelectionRect? selection);

        /// <summary>当有效选区变化时触发。</summary>
        event Action<PixelSelectionRect?> ActiveSelectionRectChanged;

        /// <summary>主色提取插件当前是否可用（禁用或故障时返回 false）。</summary>
        bool IsPaletteExtractionAvailable { get; }

        /// <summary>按操作瞬间快照独立解码原分辨率选区并写入剪贴板（保留透明 PNG 与 DIB）。</summary>
        Task<bool> CopySelectionToClipboardAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>打开另存与转换流程按原分辨率保存指定选区。</summary>
        Task<bool> SaveSelectionAsAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>通过宿主主色服务提取指定选区代表色；若主色插件禁用则返回清晰降级信息。</summary>
        Task<SelectionPaletteResult> ExtractSelectionPaletteAsync(
            PixelSelectionRect selection,
            int maxColors = 6,
            bool ignoreNearBlack = false,
            bool ignoreNearWhite = false,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>通知宿主刷新菜单勾选与交互状态。</summary>
        void RequestMenuRefresh();
    }

    /// <summary>单个二维码离线识别结果（纯文本，严禁自动触发打开链接或执行命令）。</summary>
    public sealed class QrCodeItem
    {
        public string Text { get; set; }
        public string Format { get; set; }
        public double? RotationDegrees { get; set; }
    }

    /// <summary>二维码离线识别汇总结果。</summary>
    public sealed class QrDecodeResult
    {
        public bool Succeeded { get; set; }
        public string ErrorMessage { get; set; }
        public IReadOnlyList<QrCodeItem> Items { get; set; } = Array.Empty<QrCodeItem>();
    }

    /// <summary>
    /// 可选扩展接口：本地离线二维码识别插件契约（用于独立可选包 tinyviewer.qr-scanner）。
    /// 严禁发起网络请求、自动打开网址或将二维码正文写入日志。
    /// </summary>
    public interface IQrDecoderPlugin : ITinyViewerPlugin
    {
        QrDecodeResult Decode(
            System.Windows.Media.Imaging.BitmapSource bitmap,
            CancellationToken cancellationToken = default(CancellationToken));
    }
}
