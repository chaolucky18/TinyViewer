using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyViewer.Plugins
{
    internal sealed class ViewportHostAdapter : IImageViewportHost2, IViewportSelectionServices
    {
        private readonly ImageCanvas canvas;
        private readonly Panel overlayLayer;
        private readonly Panel interactiveOverlayLayer;
        private readonly Func<ImageContextSnapshot> snapshotProvider;
        private readonly Func<string> activePointerToolIdProvider;
        private readonly Action<string, string, bool, Cursor> pointerToolChanged;
        private readonly Action viewTransformChanged;
        private readonly Func<PixelSelectionRect, CancellationToken, Task<bool>> copySelectionHandler;
        private readonly Func<PixelSelectionRect, CancellationToken, Task<bool>> saveSelectionHandler;
        private readonly Func<PixelSelectionRect, int, bool, bool, CancellationToken, Task<SelectionPaletteResult>> extractSelectionPaletteHandler;
        private readonly Func<bool> paletteAvailableProvider;
        private readonly Action menuRefreshHandler;
        private readonly Dictionary<string, OverlayRecord> overlays = new(StringComparer.Ordinal);
        private readonly Dictionary<string, OverlayRecord> interactiveOverlays = new(StringComparer.Ordinal);
        private PixelSelectionRect? activeSelectionRect;
        private string activeSelectionOwnerId;

        private sealed class OverlayRecord
        {
            public string OwnerId { get; set; }
            public FrameworkElement Element { get; set; }
        }

        internal ViewportHostAdapter(
            ImageCanvas canvas,
            Panel overlayLayer,
            Panel interactiveOverlayLayer,
            Func<ImageContextSnapshot> snapshotProvider,
            Func<string> activePointerToolIdProvider,
            Action<string, string, bool, Cursor> pointerToolChanged,
            Action viewTransformChanged,
            Func<PixelSelectionRect, CancellationToken, Task<bool>> copySelectionHandler = null,
            Func<PixelSelectionRect, CancellationToken, Task<bool>> saveSelectionHandler = null,
            Func<PixelSelectionRect, int, bool, bool, CancellationToken, Task<SelectionPaletteResult>> extractSelectionPaletteHandler = null,
            Func<bool> paletteAvailableProvider = null,
            Action menuRefreshHandler = null)
        {
            this.canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
            this.overlayLayer = overlayLayer ?? throw new ArgumentNullException(nameof(overlayLayer));
            this.interactiveOverlayLayer = interactiveOverlayLayer;
            this.snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
            this.activePointerToolIdProvider = activePointerToolIdProvider;
            this.pointerToolChanged = pointerToolChanged;
            this.viewTransformChanged = viewTransformChanged;
            this.copySelectionHandler = copySelectionHandler;
            this.saveSelectionHandler = saveSelectionHandler;
            this.extractSelectionPaletteHandler = extractSelectionPaletteHandler;
            this.paletteAvailableProvider = paletteAvailableProvider;
            this.menuRefreshHandler = menuRefreshHandler;

            this.canvas.ViewChanged += OnCanvasViewChanged;
            this.canvas.ViewTransformChanged += OnCanvasViewTransformChanged;
        }

        public bool HasImage => canvas.CurrentImage != null;

        public ImageContextSnapshot CurrentSnapshot => snapshotProvider();

        public ViewTransformState ViewTransform => canvas.ViewTransform;

        public Rect ImageBoundsDip => canvas.ImageBounds();

        public Size ViewportSizeDip => new Size(canvas.ActualWidth, canvas.ActualHeight);

        public double DpiScale => canvas.DpiScale;

        public double Zoom => canvas.Zoom;

        public bool IsFit => canvas.IsFit;

        public int DisplayPixelWidth => canvas.DisplayPixelWidth;

        public int DisplayPixelHeight => canvas.DisplayPixelHeight;

        public bool IsFullResolutionLoaded => canvas.IsFullResolutionLoaded;

        public string ActivePointerToolId => activePointerToolIdProvider?.Invoke();

        public event Action ViewportChanged;

        public event Action<ViewTransformState> ViewTransformChanged;

        public PixelSelectionRect? ActiveSelectionRect => activeSelectionRect;

        public event Action<PixelSelectionRect?> ActiveSelectionRectChanged;

        public bool IsPaletteExtractionAvailable => paletteAvailableProvider?.Invoke() ?? false;

        public void SetActiveSelectionRect(PixelSelectionRect? selection) =>
            SetActiveSelectionRectForOwner(null, selection);

        internal void SetActiveSelectionRectForOwner(string ownerId, PixelSelectionRect? selection)
        {
            PixelSelectionRect? normalized = selection.HasValue && selection.Value.IsValid ? selection : null;
            string nextOwner = normalized.HasValue ? ownerId : null;
            if (Nullable.Equals(activeSelectionRect, normalized) &&
                string.Equals(activeSelectionOwnerId, nextOwner, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            activeSelectionRect = normalized;
            activeSelectionOwnerId = nextOwner;
            ActiveSelectionRectChanged?.Invoke(activeSelectionRect);
        }

        internal void ClearSelectionForOwner(string ownerId)
        {
            if (activeSelectionRect.HasValue &&
                (string.IsNullOrEmpty(ownerId) ||
                 string.Equals(activeSelectionOwnerId, ownerId, StringComparison.OrdinalIgnoreCase)))
            {
                SetActiveSelectionRectForOwner(null, null);
            }
        }

        public Task<bool> CopySelectionToClipboardAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default) =>
            copySelectionHandler != null
                ? copySelectionHandler(selection, cancellationToken)
                : Task.FromResult(false);

        public Task<bool> SaveSelectionAsAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default) =>
            saveSelectionHandler != null
                ? saveSelectionHandler(selection, cancellationToken)
                : Task.FromResult(false);

        public Task<SelectionPaletteResult> ExtractSelectionPaletteAsync(
            PixelSelectionRect selection,
            int maxColors = 6,
            bool ignoreNearBlack = false,
            bool ignoreNearWhite = false,
            CancellationToken cancellationToken = default) =>
            extractSelectionPaletteHandler != null
                ? extractSelectionPaletteHandler(selection, maxColors, ignoreNearBlack, ignoreNearWhite, cancellationToken)
                : Task.FromResult(new SelectionPaletteResult
                {
                    IsAvailable = false,
                    UnavailableReason = "当前宿主未提供选区主色提取服务。"
                });

        public void RequestMenuRefresh() => menuRefreshHandler?.Invoke();

        public void SetViewTransform(ViewTransformState state)
        {
            canvas.SetViewTransform(state);
            viewTransformChanged?.Invoke();
        }

        public void ResetViewTransform()
        {
            canvas.ResetViewTransform();
            viewTransformChanged?.Invoke();
        }

        public void SetZoomAndOffset(double targetZoom, Vector panOffset)
        {
            canvas.SetZoomAndOffset(targetZoom, panOffset);
        }

        public void ZoomToDisplayRect(Rect displayPixelRect)
        {
            canvas.ZoomToDisplayRect(displayPixelRect);
        }

        public bool TryMapViewportPointToPixel(Point viewportPoint, out int pixelX, out int pixelY) =>
            canvas.TryMapViewportPointToPixel(viewportPoint, out pixelX, out pixelY);

        public bool TrySamplePixelColor(int pixelX, int pixelY, out Color color) =>
            canvas.TrySamplePixelColor(pixelX, pixelY, out color);

        public bool TryMapViewportToDisplayPixel(Point viewportPoint, out Point displayPixelPoint, bool clampToImage = false) =>
            canvas.TryMapViewportToDisplayPixel(viewportPoint, out displayPixelPoint, clampToImage);

        public bool TryMapDisplayPixelToViewport(Point displayPixelPoint, out Point viewportPoint) =>
            canvas.TryMapDisplayPixelToViewport(displayPixelPoint, out viewportPoint);

        public bool TryMapViewportToDisplayPixelIndex(Point viewportPoint, out int displayX, out int displayY) =>
            canvas.TryMapViewportToDisplayPixelIndex(viewportPoint, out displayX, out displayY);

        public bool TryMapDisplayPixelIndexToDecodedPixel(int displayX, int displayY, out int decodedX, out int decodedY) =>
            canvas.TryMapDisplayPixelIndexToDecodedPixel(displayX, displayY, out decodedX, out decodedY);

        public void SetOverlayElement(string key, FrameworkElement element) =>
            SetOverlayElementForOwner(null, key, element, interactive: false);

        public void RemoveOverlayElement(string key) =>
            RemoveOverlayElementInternal(key, interactive: false);

        public void SetInteractiveOverlayElement(string key, FrameworkElement element) =>
            SetOverlayElementForOwner(null, key, element, interactive: true);

        public void RemoveInteractiveOverlayElement(string key) =>
            RemoveOverlayElementInternal(key, interactive: true);

        public void SetPointerToolActive(string toolId, bool active, Cursor cursor = null) =>
            SetPointerToolActiveForOwner(null, toolId, active, cursor);

        public bool TryCapturePointer(string toolId)
        {
            if (string.IsNullOrWhiteSpace(toolId) ||
                !string.Equals(ActivePointerToolId, toolId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return canvas.TryCapturePointerToolMouse();
        }

        public void ReleasePointerCapture(string toolId)
        {
            if (string.IsNullOrEmpty(toolId) ||
                string.Equals(ActivePointerToolId, toolId, StringComparison.OrdinalIgnoreCase))
            {
                canvas.ReleasePointerToolMouseCapture();
            }
        }

        public bool IsPointerCapturedBy(string toolId) =>
            !string.IsNullOrWhiteSpace(toolId) &&
            string.Equals(ActivePointerToolId, toolId, StringComparison.OrdinalIgnoreCase) &&
            canvas.IsPointerToolMouseCaptured;

        internal IImageViewportHost2 CreateScopedHost(string ownerId) =>
            new ScopedViewportHost(this, ownerId);

        internal void SetPointerToolActiveForOwner(string ownerId, string toolId, bool active, Cursor cursor)
        {
            pointerToolChanged?.Invoke(ownerId, toolId, active, cursor);
        }

        internal void SetOverlayElementForOwner(string ownerId, string key, FrameworkElement element, bool interactive)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }
            Panel targetLayer = interactive ? (interactiveOverlayLayer ?? overlayLayer) : overlayLayer;
            Dictionary<string, OverlayRecord> store = interactive ? interactiveOverlays : overlays;
            RemoveOverlayElementInternal(key, interactive);
            if (element != null)
            {
                store[key] = new OverlayRecord { OwnerId = ownerId, Element = element };
                targetLayer.Children.Add(element);
                SyncInteractiveLayerVisibility();
            }
        }

        internal void RemoveOverlayElementInternal(string key, bool interactive)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }
            Panel targetLayer = interactive ? (interactiveOverlayLayer ?? overlayLayer) : overlayLayer;
            Dictionary<string, OverlayRecord> store = interactive ? interactiveOverlays : overlays;
            if (store.TryGetValue(key, out OverlayRecord existing))
            {
                store.Remove(key);
                targetLayer.Children.Remove(existing.Element);
                SyncInteractiveLayerVisibility();
            }
        }

        internal void ClearOverlaysForOwner(string ownerId)
        {
            if (string.IsNullOrWhiteSpace(ownerId))
            {
                return;
            }
            ClearOwnerFromStore(ownerId, overlays, overlayLayer);
            if (interactiveOverlayLayer != null)
            {
                ClearOwnerFromStore(ownerId, interactiveOverlays, interactiveOverlayLayer);
            }
            else
            {
                ClearOwnerFromStore(ownerId, interactiveOverlays, overlayLayer);
            }
            SyncInteractiveLayerVisibility();
        }

        internal void ClearAllOverlays()
        {
            foreach (OverlayRecord record in overlays.Values)
            {
                overlayLayer.Children.Remove(record.Element);
            }
            overlays.Clear();

            Panel targetInteractive = interactiveOverlayLayer ?? overlayLayer;
            foreach (OverlayRecord record in interactiveOverlays.Values)
            {
                targetInteractive.Children.Remove(record.Element);
            }
            interactiveOverlays.Clear();
            SyncInteractiveLayerVisibility();
        }

        internal void Detach()
        {
            canvas.ViewChanged -= OnCanvasViewChanged;
            canvas.ViewTransformChanged -= OnCanvasViewTransformChanged;
            SetActiveSelectionRectForOwner(null, null);
            ClearAllOverlays();
        }

        private static void ClearOwnerFromStore(string ownerId, Dictionary<string, OverlayRecord> store, Panel layer)
        {
            List<string> keysToRemove = null;
            foreach (KeyValuePair<string, OverlayRecord> pair in store)
            {
                if (string.Equals(pair.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
                {
                    keysToRemove ??= new List<string>();
                    keysToRemove.Add(pair.Key);
                }
            }
            if (keysToRemove == null)
            {
                return;
            }
            foreach (string key in keysToRemove)
            {
                layer.Children.Remove(store[key].Element);
                store.Remove(key);
            }
        }

        private void SyncInteractiveLayerVisibility()
        {
            if (interactiveOverlayLayer != null)
            {
                interactiveOverlayLayer.Visibility = interactiveOverlayLayer.Children.Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void OnCanvasViewChanged() => ViewportChanged?.Invoke();

        private void OnCanvasViewTransformChanged(ViewTransformState state) => ViewTransformChanged?.Invoke(state);

        private sealed class ScopedViewportHost(ViewportHostAdapter inner, string ownerId) : IImageViewportHost2, IViewportSelectionServices
        {
            public bool HasImage => inner.HasImage;
            public ImageContextSnapshot CurrentSnapshot => inner.CurrentSnapshot;
            public ViewTransformState ViewTransform => inner.ViewTransform;
            public Rect ImageBoundsDip => inner.ImageBoundsDip;
            public Size ViewportSizeDip => inner.ViewportSizeDip;
            public double DpiScale => inner.DpiScale;
            public double Zoom => inner.Zoom;
            public bool IsFit => inner.IsFit;
            public int DisplayPixelWidth => inner.DisplayPixelWidth;
            public int DisplayPixelHeight => inner.DisplayPixelHeight;
            public bool IsFullResolutionLoaded => inner.IsFullResolutionLoaded;
            public string ActivePointerToolId => inner.ActivePointerToolId;
            public PixelSelectionRect? ActiveSelectionRect => inner.ActiveSelectionRect;
            public bool IsPaletteExtractionAvailable => inner.IsPaletteExtractionAvailable;

            public event Action ViewportChanged
            {
                add => inner.ViewportChanged += value;
                remove => inner.ViewportChanged -= value;
            }

            public event Action<ViewTransformState> ViewTransformChanged
            {
                add => inner.ViewTransformChanged += value;
                remove => inner.ViewTransformChanged -= value;
            }

            public event Action<PixelSelectionRect?> ActiveSelectionRectChanged
            {
                add => inner.ActiveSelectionRectChanged += value;
                remove => inner.ActiveSelectionRectChanged -= value;
            }

            public void SetViewTransform(ViewTransformState state) => inner.SetViewTransform(state);
            public void ResetViewTransform() => inner.ResetViewTransform();
            public void SetZoomAndOffset(double targetZoom, Vector panOffset) => inner.SetZoomAndOffset(targetZoom, panOffset);
            public void ZoomToDisplayRect(Rect displayPixelRect) => inner.ZoomToDisplayRect(displayPixelRect);
            public bool TryMapViewportPointToPixel(Point viewportPoint, out int pixelX, out int pixelY) =>
                inner.TryMapViewportPointToPixel(viewportPoint, out pixelX, out pixelY);
            public bool TrySamplePixelColor(int pixelX, int pixelY, out Color color) =>
                inner.TrySamplePixelColor(pixelX, pixelY, out color);
            public bool TryMapViewportToDisplayPixel(Point viewportPoint, out Point displayPixelPoint, bool clampToImage = false) =>
                inner.TryMapViewportToDisplayPixel(viewportPoint, out displayPixelPoint, clampToImage);
            public bool TryMapDisplayPixelToViewport(Point displayPixelPoint, out Point viewportPoint) =>
                inner.TryMapDisplayPixelToViewport(displayPixelPoint, out viewportPoint);
            public bool TryMapViewportToDisplayPixelIndex(Point viewportPoint, out int displayX, out int displayY) =>
                inner.TryMapViewportToDisplayPixelIndex(viewportPoint, out displayX, out displayY);
            public bool TryMapDisplayPixelIndexToDecodedPixel(int displayX, int displayY, out int decodedX, out int decodedY) =>
                inner.TryMapDisplayPixelIndexToDecodedPixel(displayX, displayY, out decodedX, out decodedY);

            public void SetOverlayElement(string key, FrameworkElement element) =>
                inner.SetOverlayElementForOwner(ownerId, key, element, interactive: false);
            public void RemoveOverlayElement(string key) =>
                inner.RemoveOverlayElementInternal(key, interactive: false);
            public void SetInteractiveOverlayElement(string key, FrameworkElement element) =>
                inner.SetOverlayElementForOwner(ownerId, key, element, interactive: true);
            public void RemoveInteractiveOverlayElement(string key) =>
                inner.RemoveOverlayElementInternal(key, interactive: true);
            public void SetPointerToolActive(string toolId, bool active, Cursor cursor = null) =>
                inner.SetPointerToolActiveForOwner(ownerId, toolId, active, cursor);
            public bool TryCapturePointer(string toolId) => inner.TryCapturePointer(toolId);
            public void ReleasePointerCapture(string toolId) => inner.ReleasePointerCapture(toolId);
            public bool IsPointerCapturedBy(string toolId) => inner.IsPointerCapturedBy(toolId);

            public void SetActiveSelectionRect(PixelSelectionRect? selection) =>
                inner.SetActiveSelectionRectForOwner(ownerId, selection);
            public Task<bool> CopySelectionToClipboardAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default) =>
                inner.CopySelectionToClipboardAsync(selection, cancellationToken);
            public Task<bool> SaveSelectionAsAsync(PixelSelectionRect selection, CancellationToken cancellationToken = default) =>
                inner.SaveSelectionAsAsync(selection, cancellationToken);
            public Task<SelectionPaletteResult> ExtractSelectionPaletteAsync(
                PixelSelectionRect selection,
                int maxColors = 6,
                bool ignoreNearBlack = false,
                bool ignoreNearWhite = false,
                CancellationToken cancellationToken = default) =>
                inner.ExtractSelectionPaletteAsync(selection, maxColors, ignoreNearBlack, ignoreNearWhite, cancellationToken);
            public void RequestMenuRefresh() => inner.RequestMenuRefresh();
        }
    }
}
