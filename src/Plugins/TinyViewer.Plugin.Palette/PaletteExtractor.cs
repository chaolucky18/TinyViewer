using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyViewer.Plugin.Palette
{
    public enum PaletteEmptyReason
    {
        None = 0,
        NoImage = 1,
        AllTransparent = 2,
        AllFiltered = 3
    }

    public sealed class PaletteExtractionOptions
    {
        public const int MinColors = 3;
        public const int MaxColorsLimit = 10;
        public const int DefaultColors = 6;
        public const int DefaultSampleMaxEdge = 128;

        public int MaxColors { get; set; } = DefaultColors;
        public bool IgnoreNearBlack { get; set; }
        public bool IgnoreNearWhite { get; set; }
        public bool IgnoreFullyTransparent { get; set; } = true;
        public int SampleMaxEdge { get; set; } = DefaultSampleMaxEdge;

        public int NormalizedMaxColors => Math.Max(MinColors, Math.Min(MaxColorsLimit, MaxColors));
        public int NormalizedSampleEdge => Math.Max(16, Math.Min(256, SampleMaxEdge));
    }

    public sealed class PaletteColorItem
    {
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public double Ratio { get; }
        public double Percent => Ratio * 100.0;
        public long PixelCount { get; }
        public string Hex { get; }
        public string Rgb { get; }
        public Color Color => Color.FromRgb(R, G, B);

        public PaletteColorItem(byte r, byte g, byte b, double ratio, long pixelCount)
        {
            R = r;
            G = g;
            B = b;
            Ratio = ratio;
            PixelCount = pixelCount;
            Hex = string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", r, g, b);
            Rgb = string.Format(CultureInfo.InvariantCulture, "rgb({0}, {1}, {2})", r, g, b);
        }
    }

    public sealed class PaletteExtractionResult
    {
        public static readonly PaletteExtractionResult Empty = new(
            Array.Empty<PaletteColorItem>(),
            PaletteEmptyReason.NoImage,
            0, 0, 0, 0, 0, 0, 0);

        public IReadOnlyList<PaletteColorItem> Colors { get; }
        public PaletteEmptyReason EmptyReason { get; }
        public int SampleWidth { get; }
        public int SampleHeight { get; }
        public long TotalSampledPixels { get; }
        public long ValidSampledPixels { get; }
        public long TransparentSkipped { get; }
        public long FilteredSkipped { get; }
        public double ElapsedMs { get; }
        public bool IsEstimate => true;

        public PaletteExtractionResult(
            IReadOnlyList<PaletteColorItem> colors,
            PaletteEmptyReason emptyReason,
            int sampleWidth,
            int sampleHeight,
            long totalSampledPixels,
            long validSampledPixels,
            long transparentSkipped,
            long filteredSkipped,
            double elapsedMs)
        {
            Colors = colors ?? Array.Empty<PaletteColorItem>();
            EmptyReason = emptyReason;
            SampleWidth = sampleWidth;
            SampleHeight = sampleHeight;
            TotalSampledPixels = totalSampledPixels;
            ValidSampledPixels = validSampledPixels;
            TransparentSkipped = transparentSkipped;
            FilteredSkipped = filteredSkipped;
            ElapsedMs = elapsedMs;
        }
    }

    /// <summary>
    /// 可复用的纯主色提取算法（支持 A04 详情面板与后续 M4.4 A06 选区主色提取）。
    /// 对源图做约 128×128 等比采样后在后台聚类，纯色不凑数，全透明不产生伪黑色。
    /// </summary>
    public static class PaletteExtractor
    {
        private const int NearBlackThreshold = 28;
        private const int NearWhiteThreshold = 228;
        private const double MinSeedDistanceSq = 24.0 * 24.0;
        private const double MergeClusterDistanceSq = 14.0 * 14.0;
        private const double ExactMergeDistanceSq = 8.0 * 8.0;
        private const int MaxKMeansIterations = 18;

        private sealed class ColorBin
        {
            public double SumR;
            public double SumG;
            public double SumB;
            public long Count;
            public double MeanR;
            public double MeanG;
            public double MeanB;
            public int Cluster;

            public void ComputeMean()
            {
                if (Count > 0)
                {
                    MeanR = SumR / Count;
                    MeanG = SumG / Count;
                    MeanB = SumB / Count;
                }
            }
        }

        private sealed class ClusterAcc
        {
            public double R;
            public double G;
            public double B;
            public long Count;
        }

        public static PaletteExtractionResult Extract(
            BitmapSource bitmap,
            PaletteExtractionOptions options = null,
            CancellationToken cancellationToken = default)
        {
            if (bitmap == null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                return PaletteExtractionResult.Empty;
            }

            cancellationToken.ThrowIfCancellationRequested();
            options ??= new PaletteExtractionOptions();
            int maxColors = options.NormalizedMaxColors;
            int maxEdge = options.NormalizedSampleEdge;
            bool ignoreNearBlack = options.IgnoreNearBlack;
            bool ignoreNearWhite = options.IgnoreNearWhite;
            bool ignoreTransparent = options.IgnoreFullyTransparent;

            Stopwatch sw = Stopwatch.StartNew();

            int width = bitmap.PixelWidth;
            int height = bitmap.PixelHeight;
            double scale = Math.Min(1.0, (double)maxEdge / Math.Max(width, height));
            int sampleW = Math.Max(1, (int)Math.Round(width * scale));
            int sampleH = Math.Max(1, (int)Math.Round(height * scale));

            BitmapSource source = PrepareReadableSource(bitmap, out int bytesPerPixel, out bool hasAlphaByte);
            int stride = checked(width * bytesPerPixel);
            byte[] rowBuffer = new byte[stride];

            int[] sampleXs = new int[sampleW];
            for (int sx = 0; sx < sampleW; sx++)
            {
                sampleXs[sx] = Math.Min(width - 1, (int)((sx + 0.5) * width / sampleW));
            }

            var exactColors = new Dictionary<int, long>();
            bool trackExact = true;
            var quantizedBins = new Dictionary<int, ColorBin>(256);

            long totalSampled = 0;
            long validSampled = 0;
            long transparentSkipped = 0;
            long filteredSkipped = 0;
            int lastReadY = -1;

            for (int sy = 0; sy < sampleH; sy++)
            {
                if ((sy & 7) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int srcY = Math.Min(height - 1, (int)((sy + 0.5) * height / sampleH));
                if (srcY != lastReadY)
                {
                    source.CopyPixels(new Int32Rect(0, srcY, width, 1), rowBuffer, stride, 0);
                    lastReadY = srcY;
                }

                for (int sx = 0; sx < sampleW; sx++)
                {
                    totalSampled++;
                    int offset = sampleXs[sx] * bytesPerPixel;
                    if (hasAlphaByte && ignoreTransparent && rowBuffer[offset + 3] == 0)
                    {
                        transparentSkipped++;
                        continue;
                    }

                    byte b = rowBuffer[offset];
                    byte g = rowBuffer[offset + 1];
                    byte r = rowBuffer[offset + 2];

                    if (ignoreNearBlack && r <= NearBlackThreshold && g <= NearBlackThreshold && b <= NearBlackThreshold)
                    {
                        filteredSkipped++;
                        continue;
                    }

                    if (ignoreNearWhite && r >= NearWhiteThreshold && g >= NearWhiteThreshold && b >= NearWhiteThreshold)
                    {
                        filteredSkipped++;
                        continue;
                    }

                    validSampled++;

                    if (trackExact)
                    {
                        int exactKey = (r << 16) | (g << 8) | b;
                        exactColors[exactKey] = exactColors.TryGetValue(exactKey, out long prev) ? prev + 1 : 1;
                        if (exactColors.Count > maxColors * 4)
                        {
                            trackExact = false;
                            exactColors.Clear();
                        }
                    }

                    int qKey = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                    if (!quantizedBins.TryGetValue(qKey, out ColorBin bin))
                    {
                        bin = new ColorBin();
                        quantizedBins.Add(qKey, bin);
                    }
                    bin.SumR += r;
                    bin.SumG += g;
                    bin.SumB += b;
                    bin.Count++;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (validSampled == 0)
            {
                sw.Stop();
                PaletteEmptyReason reason = transparentSkipped == totalSampled
                    ? PaletteEmptyReason.AllTransparent
                    : PaletteEmptyReason.AllFiltered;
                return new PaletteExtractionResult(
                    Array.Empty<PaletteColorItem>(),
                    reason,
                    sampleW, sampleH,
                    totalSampled, 0, transparentSkipped, filteredSkipped,
                    sw.Elapsed.TotalMilliseconds);
            }

            List<ClusterAcc> finalClusters;
            if (trackExact && exactColors.Count <= maxColors)
            {
                finalClusters = exactColors
                    .Select(kv => new ClusterAcc
                    {
                        R = (kv.Key >> 16) & 0xFF,
                        G = (kv.Key >> 8) & 0xFF,
                        B = kv.Key & 0xFF,
                        Count = kv.Value
                    })
                    .OrderByDescending(c => c.Count)
                    .ToList();
                finalClusters = MergeCloseClusters(finalClusters, ExactMergeDistanceSq);
            }
            else
            {
                List<ColorBin> bins = quantizedBins.Values.ToList();
                foreach (ColorBin bin in bins)
                {
                    bin.ComputeMean();
                }

                // Deterministic order: highest count first, then color coordinates for tie-breaking.
                bins.Sort((a, b) =>
                {
                    int cmp = b.Count.CompareTo(a.Count);
                    if (cmp != 0) return cmp;
                    cmp = a.MeanR.CompareTo(b.MeanR);
                    if (cmp != 0) return cmp;
                    cmp = a.MeanG.CompareTo(b.MeanG);
                    if (cmp != 0) return cmp;
                    return a.MeanB.CompareTo(b.MeanB);
                });

                List<ClusterAcc> seeds = SelectDeterministicSeeds(bins, maxColors, cancellationToken);
                finalClusters = RunWeightedKMeans(bins, seeds, cancellationToken);
                finalClusters = MergeCloseClusters(finalClusters, MergeClusterDistanceSq);
            }

            finalClusters.Sort((a, b) => b.Count.CompareTo(a.Count));
            if (finalClusters.Count > maxColors)
            {
                finalClusters = finalClusters.Take(maxColors).ToList();
            }

            var items = new List<PaletteColorItem>(finalClusters.Count);
            foreach (ClusterAcc cluster in finalClusters)
            {
                if (cluster.Count <= 0)
                {
                    continue;
                }
                byte r = ClampByte(cluster.R);
                byte g = ClampByte(cluster.G);
                byte b = ClampByte(cluster.B);
                double ratio = (double)cluster.Count / validSampled;
                items.Add(new PaletteColorItem(r, g, b, ratio, cluster.Count));
            }

            sw.Stop();
            return new PaletteExtractionResult(
                items,
                PaletteEmptyReason.None,
                sampleW, sampleH,
                totalSampled, validSampled, transparentSkipped, filteredSkipped,
                sw.Elapsed.TotalMilliseconds);
        }

        public static string FormatPaletteText(IReadOnlyList<PaletteColorItem> colors)
        {
            if (colors == null || colors.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            for (int i = 0; i < colors.Count; i++)
            {
                PaletteColorItem c = colors[i];
                if (i > 0) sb.AppendLine();
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0}  {1}  {2:0.0}%", c.Hex, c.Rgb, c.Percent);
            }
            return sb.ToString();
        }

        private static BitmapSource PrepareReadableSource(
            BitmapSource bitmap,
            out int bytesPerPixel,
            out bool hasAlphaByte)
        {
            PixelFormat fmt = bitmap.Format;
            if (fmt == PixelFormats.Bgra32)
            {
                bytesPerPixel = 4;
                hasAlphaByte = true;
                return bitmap;
            }
            if (fmt == PixelFormats.Bgr32)
            {
                bytesPerPixel = 4;
                hasAlphaByte = false;
                return bitmap;
            }
            if (fmt == PixelFormats.Bgr24)
            {
                bytesPerPixel = 3;
                hasAlphaByte = false;
                return bitmap;
            }

            // Convert Pbgra32 and all other formats to straight Bgra32 so RGB values are unpremultiplied.
            var converted = new FormatConvertedBitmap();
            converted.BeginInit();
            converted.Source = bitmap;
            converted.DestinationFormat = PixelFormats.Bgra32;
            converted.EndInit();
            if (converted.CanFreeze)
            {
                converted.Freeze();
            }
            bytesPerPixel = 4;
            hasAlphaByte = true;
            return converted;
        }

        private static List<ClusterAcc> SelectDeterministicSeeds(
            List<ColorBin> bins,
            int maxColors,
            CancellationToken token)
        {
            var seeds = new List<ClusterAcc>(maxColors);
            if (bins.Count == 0)
            {
                return seeds;
            }

            ColorBin first = bins[0];
            seeds.Add(new ClusterAcc { R = first.MeanR, G = first.MeanG, B = first.MeanB, Count = first.Count });

            double[] minDistSq = new double[bins.Count];
            for (int i = 0; i < bins.Count; i++)
            {
                minDistSq[i] = DistanceSq(bins[i].MeanR, bins[i].MeanG, bins[i].MeanB, first.MeanR, first.MeanG, first.MeanB);
            }

            while (seeds.Count < maxColors)
            {
                token.ThrowIfCancellationRequested();
                int bestIndex = -1;
                double bestScore = -1.0;

                for (int i = 0; i < bins.Count; i++)
                {
                    double dSq = minDistSq[i];
                    if (dSq < MinSeedDistanceSq)
                    {
                        continue;
                    }
                    double score = dSq * Math.Sqrt(bins[i].Count);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIndex = i;
                    }
                }

                if (bestIndex < 0)
                {
                    break;
                }

                ColorBin chosen = bins[bestIndex];
                seeds.Add(new ClusterAcc { R = chosen.MeanR, G = chosen.MeanG, B = chosen.MeanB, Count = chosen.Count });

                for (int i = 0; i < bins.Count; i++)
                {
                    double d = DistanceSq(bins[i].MeanR, bins[i].MeanG, bins[i].MeanB, chosen.MeanR, chosen.MeanG, chosen.MeanB);
                    if (d < minDistSq[i])
                    {
                        minDistSq[i] = d;
                    }
                }
            }

            return seeds;
        }

        private static List<ClusterAcc> RunWeightedKMeans(
            List<ColorBin> bins,
            List<ClusterAcc> seeds,
            CancellationToken token)
        {
            int k = seeds.Count;
            if (k <= 0)
            {
                return new List<ClusterAcc>();
            }

            double[] cR = new double[k];
            double[] cG = new double[k];
            double[] cB = new double[k];
            for (int c = 0; c < k; c++)
            {
                cR[c] = seeds[c].R;
                cG[c] = seeds[c].G;
                cB[c] = seeds[c].B;
            }

            double[] sumR = new double[k];
            double[] sumG = new double[k];
            double[] sumB = new double[k];
            long[] counts = new long[k];

            for (int iter = 0; iter < MaxKMeansIterations; iter++)
            {
                token.ThrowIfCancellationRequested();
                Array.Clear(sumR, 0, k);
                Array.Clear(sumG, 0, k);
                Array.Clear(sumB, 0, k);
                Array.Clear(counts, 0, k);

                bool changed = false;
                for (int i = 0; i < bins.Count; i++)
                {
                    ColorBin bin = bins[i];
                    int nearest = 0;
                    double bestDist = DistanceSq(bin.MeanR, bin.MeanG, bin.MeanB, cR[0], cG[0], cB[0]);
                    for (int c = 1; c < k; c++)
                    {
                        double d = DistanceSq(bin.MeanR, bin.MeanG, bin.MeanB, cR[c], cG[c], cB[c]);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            nearest = c;
                        }
                    }

                    if (iter == 0 || bin.Cluster != nearest)
                    {
                        bin.Cluster = nearest;
                        changed = true;
                    }

                    sumR[nearest] += bin.SumR;
                    sumG[nearest] += bin.SumG;
                    sumB[nearest] += bin.SumB;
                    counts[nearest] += bin.Count;
                }

                for (int c = 0; c < k; c++)
                {
                    if (counts[c] > 0)
                    {
                        cR[c] = sumR[c] / counts[c];
                        cG[c] = sumG[c] / counts[c];
                        cB[c] = sumB[c] / counts[c];
                    }
                }

                if (!changed)
                {
                    break;
                }
            }

            var result = new List<ClusterAcc>(k);
            for (int c = 0; c < k; c++)
            {
                if (counts[c] > 0)
                {
                    result.Add(new ClusterAcc { R = cR[c], G = cG[c], B = cB[c], Count = counts[c] });
                }
            }
            return result;
        }

        private static List<ClusterAcc> MergeCloseClusters(List<ClusterAcc> clusters, double thresholdSq)
        {
            if (clusters.Count <= 1)
            {
                return clusters;
            }

            clusters.Sort((a, b) => b.Count.CompareTo(a.Count));
            var merged = new List<ClusterAcc>(clusters.Count);

            foreach (ClusterAcc candidate in clusters)
            {
                bool absorbed = false;
                for (int i = 0; i < merged.Count; i++)
                {
                    ClusterAcc target = merged[i];
                    if (DistanceSq(target.R, target.G, target.B, candidate.R, candidate.G, candidate.B) <= thresholdSq)
                    {
                        long total = target.Count + candidate.Count;
                        target.R = (target.R * target.Count + candidate.R * candidate.Count) / total;
                        target.G = (target.G * target.Count + candidate.G * candidate.Count) / total;
                        target.B = (target.B * target.Count + candidate.B * candidate.Count) / total;
                        target.Count = total;
                        absorbed = true;
                        break;
                    }
                }

                if (!absorbed)
                {
                    merged.Add(new ClusterAcc
                    {
                        R = candidate.R,
                        G = candidate.G,
                        B = candidate.B,
                        Count = candidate.Count
                    });
                }
            }

            return merged;
        }

        private static double DistanceSq(double r1, double g1, double b1, double r2, double g2, double b2)
        {
            double dr = r1 - r2;
            double dg = g1 - g2;
            double db = b1 - b2;
            return dr * dr + dg * dg + db * db;
        }

        private static byte ClampByte(double value)
        {
            int v = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)v;
        }
    }
}
