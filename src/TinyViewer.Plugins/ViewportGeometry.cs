using System;
using System.Windows;
using System.Windows.Media;

namespace TinyViewer.Plugins
{
    /// <summary>
    /// 规范化后的矩形像素选区（显示坐标系下的原图分辨率像素，采用左闭右开区间 [X, Right) × [Y, Bottom)）。
    /// 矩形边界坐标（Right/Bottom 为排他上界）与像素索引（LastPixelX/LastPixelY 为闭区间末像素）明确分离。
    /// </summary>
    public readonly struct PixelSelectionRect : IEquatable<PixelSelectionRect>
    {
        public static readonly PixelSelectionRect Empty = default(PixelSelectionRect);

        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }

        public int Right => X + Width;
        public int Bottom => Y + Height;
        public bool IsValid => Width > 0 && Height > 0;
        public bool IsEmpty => !IsValid;

        /// <summary>选区覆盖的最后一列像素索引（仅在 IsValid 时有效，等于 Right - 1）。</summary>
        public int LastPixelX => Width > 0 ? X + Width - 1 : -1;

        /// <summary>选区覆盖的最后一行像素索引（仅在 IsValid 时有效，等于 Bottom - 1）。</summary>
        public int LastPixelY => Height > 0 ? Y + Height - 1 : -1;

        public PixelSelectionRect(int x, int y, int width, int height)
        {
            if (width <= 0 || height <= 0)
            {
                X = 0;
                Y = 0;
                Width = 0;
                Height = 0;
            }
            else
            {
                X = x;
                Y = y;
                Width = width;
                Height = height;
            }
        }

        public Int32Rect ToInt32Rect()
        {
            return IsValid ? new Int32Rect(X, Y, Width, Height) : Int32Rect.Empty;
        }

        public Rect ToRect()
        {
            return IsValid ? new Rect(X, Y, Width, Height) : Rect.Empty;
        }

        public bool Equals(PixelSelectionRect other)
        {
            return X == other.X && Y == other.Y && Width == other.Width && Height == other.Height;
        }

        public override bool Equals(object obj)
        {
            return obj is PixelSelectionRect other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = X;
                hash = (hash * 397) ^ Y;
                hash = (hash * 397) ^ Width;
                hash = (hash * 397) ^ Height;
                return hash;
            }
        }

        public static bool operator ==(PixelSelectionRect left, PixelSelectionRect right) => left.Equals(right);
        public static bool operator !=(PixelSelectionRect left, PixelSelectionRect right) => !left.Equals(right);

        public override string ToString()
        {
            return IsValid ? string.Format("[{0}, {1}) x [{2}, {3}) ({4}x{5})", X, Right, Y, Bottom, Width, Height) : "Empty";
        }
    }

    /// <summary>
    /// 矩形选区规范化公共工具（§2.3 第 2 条：允许反向拖动、边界裁到图内、起点向下取整/终点向上取整、左闭右开、空区域无效）。
    /// </summary>
    public static class SelectionRectHelper
    {
        private const double Epsilon = 1e-9;

        /// <summary>
        /// 将任意两点（连续显示坐标，单位为原图分辨率像素）规范化为有效像素选区。
        /// 允许反向拖动、越界拖动；若裁剪后无有效面积（例如无移动、单线或完全落在图外），返回 <see cref="PixelSelectionRect.Empty"/>。
        /// </summary>
        public static PixelSelectionRect NormalizeFromPoints(Point start, Point end, int imageWidth, int imageHeight)
        {
            if (imageWidth <= 0 || imageHeight <= 0 ||
                double.IsNaN(start.X) || double.IsNaN(start.Y) ||
                double.IsNaN(end.X) || double.IsNaN(end.Y) ||
                double.IsInfinity(start.X) || double.IsInfinity(start.Y) ||
                double.IsInfinity(end.X) || double.IsInfinity(end.Y))
            {
                return PixelSelectionRect.Empty;
            }

            double minX = Math.Min(start.X, end.X);
            double maxX = Math.Max(start.X, end.X);
            double minY = Math.Min(start.Y, end.Y);
            double maxY = Math.Max(start.Y, end.Y);

            double clampedMinX = Clamp(minX, 0.0, imageWidth);
            double clampedMaxX = Clamp(maxX, 0.0, imageWidth);
            double clampedMinY = Clamp(minY, 0.0, imageHeight);
            double clampedMaxY = Clamp(maxY, 0.0, imageHeight);

            if (clampedMaxX - clampedMinX <= Epsilon || clampedMaxY - clampedMinY <= Epsilon)
            {
                return PixelSelectionRect.Empty;
            }

            double snappedMinX = SnapNearInteger(clampedMinX);
            double snappedMaxX = SnapNearInteger(clampedMaxX);
            double snappedMinY = SnapNearInteger(clampedMinY);
            double snappedMaxY = SnapNearInteger(clampedMaxY);

            int left = Math.Max(0, Math.Min(imageWidth, (int)Math.Floor(snappedMinX)));
            int top = Math.Max(0, Math.Min(imageHeight, (int)Math.Floor(snappedMinY)));
            int right = Math.Max(0, Math.Min(imageWidth, (int)Math.Ceiling(snappedMaxX)));
            int bottom = Math.Max(0, Math.Min(imageHeight, (int)Math.Ceiling(snappedMaxY)));

            if (right <= left || bottom <= top)
            {
                return PixelSelectionRect.Empty;
            }

            return new PixelSelectionRect(left, top, right - left, bottom - top);
        }

        /// <summary>
        /// 由闭区间像素索引范围（支持反向顺序，包含末列 imageWidth - 1 与末行 imageHeight - 1）构造左闭右开选区。
        /// </summary>
        public static PixelSelectionRect FromInclusivePixels(
            int pixelX1,
            int pixelY1,
            int pixelX2,
            int pixelY2,
            int imageWidth,
            int imageHeight)
        {
            if (imageWidth <= 0 || imageHeight <= 0)
            {
                return PixelSelectionRect.Empty;
            }

            int minX = Math.Min(pixelX1, pixelX2);
            int maxX = Math.Max(pixelX1, pixelX2);
            int minY = Math.Min(pixelY1, pixelY2);
            int maxY = Math.Max(pixelY1, pixelY2);

            if (maxX < 0 || maxY < 0 || minX >= imageWidth || minY >= imageHeight)
            {
                return PixelSelectionRect.Empty;
            }

            int left = Math.Max(0, minX);
            int top = Math.Max(0, minY);
            int right = Math.Min(imageWidth, maxX + 1);
            int bottom = Math.Min(imageHeight, maxY + 1);

            if (right <= left || bottom <= top)
            {
                return PixelSelectionRect.Empty;
            }

            return new PixelSelectionRect(left, top, right - left, bottom - top);
        }

        public static int ClampPixelIndex(double coordinate, int length)
        {
            if (length <= 0 || double.IsNaN(coordinate) || double.IsInfinity(coordinate))
            {
                return 0;
            }
            int index = (int)Math.Floor(coordinate);
            if (index < 0) return 0;
            if (index >= length) return length - 1;
            return index;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double SnapNearInteger(double value)
        {
            double rounded = Math.Round(value);
            return Math.Abs(value - rounded) <= Epsilon ? rounded : value;
        }
    }

    /// <summary>
    /// 统一的方向与坐标映射数学工具（与 ImageCanvas 渲染矩阵严格一致）。
    /// 所有坐标换算均基于单位正方形 [0, 1]² 的 EXIF 矩阵 × 视图变换矩阵。
    /// </summary>
    public static class OrientationTransformMath
    {
        public static int NormalizeExifOrientation(int orientation)
        {
            return orientation >= 1 && orientation <= 8 ? orientation : 1;
        }

        public static Matrix ExifOrientationMatrix(int orientation)
        {
            switch (orientation)
            {
                case 2: return new Matrix(-1, 0, 0, 1, 1, 0);
                case 3: return new Matrix(-1, 0, 0, -1, 1, 1);
                case 4: return new Matrix(1, 0, 0, -1, 0, 1);
                case 5: return new Matrix(0, 1, 1, 0, 0, 0);
                case 6: return new Matrix(0, 1, -1, 0, 1, 0);
                case 7: return new Matrix(0, -1, -1, 0, 1, 1);
                case 8: return new Matrix(0, -1, 1, 0, 0, 1);
                default: return Matrix.Identity;
            }
        }

        public static Matrix UserTransformMatrix(ViewTransformState state)
        {
            Matrix m = Matrix.Identity;
            if (state.FlipHorizontal)
            {
                m.Append(new Matrix(-1, 0, 0, 1, 1, 0));
            }
            if (state.FlipVertical)
            {
                m.Append(new Matrix(1, 0, 0, -1, 0, 1));
            }

            Matrix rot;
            switch (state.QuarterTurns)
            {
                case 1: rot = new Matrix(0, 1, -1, 0, 1, 0); break;
                case 2: rot = new Matrix(-1, 0, 0, -1, 1, 1); break;
                case 3: rot = new Matrix(0, -1, 1, 0, 0, 1); break;
                default: rot = Matrix.Identity; break;
            }

            if (!rot.IsIdentity)
            {
                m.Append(rot);
            }
            return m;
        }

        public static Matrix CombinedOrientationMatrix(int exifOrientation, ViewTransformState viewTransform)
        {
            Matrix m = ExifOrientationMatrix(NormalizeExifOrientation(exifOrientation));
            Matrix user = UserTransformMatrix(viewTransform);
            if (!user.IsIdentity)
            {
                m.Append(user);
            }
            return m;
        }

        /// <summary>计算仅应用 EXIF 方向后的摆正尺寸。</summary>
        public static void GetExifUprightDimensions(
            int rawWidth,
            int rawHeight,
            int exifOrientation,
            out int uprightWidth,
            out int uprightHeight)
        {
            int orient = NormalizeExifOrientation(exifOrientation);
            if (orient >= 5)
            {
                uprightWidth = rawHeight;
                uprightHeight = rawWidth;
            }
            else
            {
                uprightWidth = rawWidth;
                uprightHeight = rawHeight;
            }
        }

        /// <summary>计算应用 EXIF 方向与临时视图变换后的最终显示尺寸（原图分辨率）。</summary>
        public static void GetDisplayDimensions(
            int rawWidth,
            int rawHeight,
            int exifOrientation,
            ViewTransformState viewTransform,
            out int displayWidth,
            out int displayHeight)
        {
            int uprightWidth;
            int uprightHeight;
            GetExifUprightDimensions(rawWidth, rawHeight, exifOrientation, out uprightWidth, out uprightHeight);
            if ((viewTransform.QuarterTurns & 1) == 1)
            {
                displayWidth = uprightHeight;
                displayHeight = uprightWidth;
            }
            else
            {
                displayWidth = uprightWidth;
                displayHeight = uprightHeight;
            }
        }

        /// <summary>
        /// 将视口 DIP 坐标映射为连续的显示坐标系原图像素位置（以可见图像左上角为原点，范围 [0, displayWidth] × [0, displayHeight]）。
        /// 当 clampToImage 为 false 时仍会输出外推后的连续坐标，仅在点位于图像绘制矩形内时返回 true。
        /// </summary>
        public static bool TryMapViewportDipToDisplayPixel(
            Point viewportPoint,
            Rect imageBoundsDip,
            int displayWidth,
            int displayHeight,
            out Point displayPixelPoint,
            bool clampToImage = false)
        {
            displayPixelPoint = default(Point);
            if (imageBoundsDip.IsEmpty || imageBoundsDip.Width <= 0 || imageBoundsDip.Height <= 0 ||
                displayWidth <= 0 || displayHeight <= 0)
            {
                return false;
            }

            double dx = (viewportPoint.X - imageBoundsDip.X) / imageBoundsDip.Width * displayWidth;
            double dy = (viewportPoint.Y - imageBoundsDip.Y) / imageBoundsDip.Height * displayHeight;

            bool inside = viewportPoint.X >= imageBoundsDip.Left && viewportPoint.X < imageBoundsDip.Right &&
                          viewportPoint.Y >= imageBoundsDip.Top && viewportPoint.Y < imageBoundsDip.Bottom;

            if (clampToImage)
            {
                if (dx < 0.0) dx = 0.0;
                else if (dx > displayWidth) dx = displayWidth;
                if (dy < 0.0) dy = 0.0;
                else if (dy > displayHeight) dy = displayHeight;
                displayPixelPoint = new Point(dx, dy);
                return true;
            }

            displayPixelPoint = new Point(dx, dy);
            return inside;
        }

        /// <summary>
        /// 将显示坐标系下的原图像素位置反向映射为视口 DIP 坐标（支持精确边界 0 与 displayWidth/displayHeight，供网格与辅助线绘制）。
        /// </summary>
        public static bool TryMapDisplayPixelToViewportDip(
            Point displayPixelPoint,
            Rect imageBoundsDip,
            int displayWidth,
            int displayHeight,
            out Point viewportPoint)
        {
            viewportPoint = default(Point);
            if (imageBoundsDip.IsEmpty || imageBoundsDip.Width <= 0 || imageBoundsDip.Height <= 0 ||
                displayWidth <= 0 || displayHeight <= 0)
            {
                return false;
            }

            double vx = imageBoundsDip.X + (displayPixelPoint.X / displayWidth) * imageBoundsDip.Width;
            double vy = imageBoundsDip.Y + (displayPixelPoint.Y / displayHeight) * imageBoundsDip.Height;
            viewportPoint = new Point(vx, vy);
            return true;
        }

        /// <summary>
        /// 将显示坐标系下的原图像素索引映射到未摆正的原始存储像素索引（支持不同分辨率，例如预览位图）。
        /// </summary>
        public static bool TryMapDisplayPixelToRawPixel(
            int displayX,
            int displayY,
            int displayWidth,
            int displayHeight,
            int rawWidth,
            int rawHeight,
            int exifOrientation,
            ViewTransformState viewTransform,
            out int rawX,
            out int rawY)
        {
            rawX = 0;
            rawY = 0;
            if (displayWidth <= 0 || displayHeight <= 0 || rawWidth <= 0 || rawHeight <= 0 ||
                displayX < 0 || displayX >= displayWidth || displayY < 0 || displayY >= displayHeight)
            {
                return false;
            }

            Matrix m = CombinedOrientationMatrix(exifOrientation, viewTransform);
            if (!m.HasInverse)
            {
                return false;
            }
            m.Invert();

            Point unitDisplay = new Point((displayX + 0.5) / displayWidth, (displayY + 0.5) / displayHeight);
            Point unitRaw = m.Transform(unitDisplay);
            double u = Math.Max(0.0, Math.Min(1.0 - 1e-12, unitRaw.X));
            double v = Math.Max(0.0, Math.Min(1.0 - 1e-12, unitRaw.Y));

            rawX = Math.Max(0, Math.Min(rawWidth - 1, (int)Math.Floor(u * rawWidth)));
            rawY = Math.Max(0, Math.Min(rawHeight - 1, (int)Math.Floor(v * rawHeight)));
            return true;
        }

        /// <summary>
        /// 将未摆正的原始存储像素索引正向映射到显示坐标系下的像素索引。
        /// </summary>
        public static bool TryMapRawPixelToDisplayPixel(
            int rawX,
            int rawY,
            int rawWidth,
            int rawHeight,
            int exifOrientation,
            ViewTransformState viewTransform,
            out int displayX,
            out int displayY)
        {
            displayX = 0;
            displayY = 0;
            if (rawWidth <= 0 || rawHeight <= 0 || rawX < 0 || rawX >= rawWidth || rawY < 0 || rawY >= rawHeight)
            {
                return false;
            }

            int displayWidth;
            int displayHeight;
            GetDisplayDimensions(rawWidth, rawHeight, exifOrientation, viewTransform, out displayWidth, out displayHeight);
            if (displayWidth <= 0 || displayHeight <= 0)
            {
                return false;
            }

            Matrix m = CombinedOrientationMatrix(exifOrientation, viewTransform);
            Point unitRaw = new Point((rawX + 0.5) / rawWidth, (rawY + 0.5) / rawHeight);
            Point unitDisplay = m.Transform(unitRaw);
            double u = Math.Max(0.0, Math.Min(1.0 - 1e-12, unitDisplay.X));
            double v = Math.Max(0.0, Math.Min(1.0 - 1e-12, unitDisplay.Y));

            displayX = Math.Max(0, Math.Min(displayWidth - 1, (int)Math.Floor(u * displayWidth)));
            displayY = Math.Max(0, Math.Min(displayHeight - 1, (int)Math.Floor(v * displayHeight)));
            return true;
        }

        /// <summary>
        /// 将显示坐标系下的原图裁剪选区反向映射为原始未摆正像素坐标系中的最小包围 Int32Rect（用于高效单次局部裁剪）。
        /// </summary>
        public static bool TryMapDisplayRectToRawRect(
            PixelSelectionRect displayRect,
            int rawWidth,
            int rawHeight,
            int exifOrientation,
            ViewTransformState viewTransform,
            out Int32Rect rawRect)
        {
            rawRect = Int32Rect.Empty;
            if (!displayRect.IsValid || rawWidth <= 0 || rawHeight <= 0)
            {
                return false;
            }

            int displayWidth;
            int displayHeight;
            GetDisplayDimensions(rawWidth, rawHeight, exifOrientation, viewTransform, out displayWidth, out displayHeight);
            if (displayRect.X < 0 || displayRect.Y < 0 ||
                displayRect.Right > displayWidth || displayRect.Bottom > displayHeight)
            {
                return false;
            }

            int rx0, ry0, rx1, ry1;
            if (!TryMapDisplayPixelToRawPixel(displayRect.X, displayRect.Y, displayWidth, displayHeight,
                    rawWidth, rawHeight, exifOrientation, viewTransform, out rx0, out ry0) ||
                !TryMapDisplayPixelToRawPixel(displayRect.LastPixelX, displayRect.LastPixelY, displayWidth, displayHeight,
                    rawWidth, rawHeight, exifOrientation, viewTransform, out rx1, out ry1))
            {
                return false;
            }

            int minX = Math.Min(rx0, rx1);
            int maxX = Math.Max(rx0, rx1);
            int minY = Math.Min(ry0, ry1);
            int maxY = Math.Max(ry0, ry1);
            rawRect = new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
            return true;
        }
    }
}
