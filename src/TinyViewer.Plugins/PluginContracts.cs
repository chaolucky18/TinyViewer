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
