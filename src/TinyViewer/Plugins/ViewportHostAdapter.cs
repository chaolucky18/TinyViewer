using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyViewer.Plugins
{
    internal sealed class ViewportHostAdapter : IImageViewportHost
    {
        private readonly ImageCanvas canvas;
        private readonly Panel overlayLayer;
        private readonly Func<ImageContextSnapshot> snapshotProvider;
        private readonly Action<string, bool, Cursor> pointerToolChanged;
        private readonly Action viewTransformChanged;
        private readonly Dictionary<string, FrameworkElement> overlays = new(StringComparer.Ordinal);

        internal ViewportHostAdapter(
            ImageCanvas canvas,
            Panel overlayLayer,
            Func<ImageContextSnapshot> snapshotProvider,
            Action<string, bool, Cursor> pointerToolChanged,
            Action viewTransformChanged)
        {
            this.canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
            this.overlayLayer = overlayLayer ?? throw new ArgumentNullException(nameof(overlayLayer));
            this.snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
            this.pointerToolChanged = pointerToolChanged;
            this.viewTransformChanged = viewTransformChanged;
        }

        public bool HasImage => canvas.CurrentImage != null;

        public ImageContextSnapshot CurrentSnapshot => snapshotProvider();

        public ViewTransformState ViewTransform => canvas.ViewTransform;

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

        public bool TryMapViewportPointToPixel(Point viewportPoint, out int pixelX, out int pixelY) =>
            canvas.TryMapViewportPointToPixel(viewportPoint, out pixelX, out pixelY);

        public bool TrySamplePixelColor(int pixelX, int pixelY, out Color color) =>
            canvas.TrySamplePixelColor(pixelX, pixelY, out color);

        public void SetOverlayElement(string key, FrameworkElement element)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }
            RemoveOverlayElement(key);
            if (element != null)
            {
                overlays[key] = element;
                overlayLayer.Children.Add(element);
            }
        }

        public void RemoveOverlayElement(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }
            if (overlays.TryGetValue(key, out FrameworkElement existing))
            {
                overlays.Remove(key);
                overlayLayer.Children.Remove(existing);
            }
        }

        public void SetPointerToolActive(string toolId, bool active, Cursor cursor = null)
        {
            pointerToolChanged?.Invoke(toolId, active, cursor);
        }

        internal void ClearAllOverlays()
        {
            foreach (FrameworkElement element in overlays.Values)
            {
                overlayLayer.Children.Remove(element);
            }
            overlays.Clear();
        }
    }
}
