using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;

namespace TinyPicViewer
{
    internal sealed class ImageDetails
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        internal Dictionary<string, string> Camera { get; } = new()
        {
            ["拍摄时间"] = "无", ["相机型号"] = "无", ["镜头"] = "无", ["焦距"] = "无",
            ["光圈"] = "无", ["快门"] = "无", ["ISO"] = "无"
        };
        internal Dictionary<string, string> Location { get; } = new() { ["纬度"] = "无", ["经度"] = "无" };

        internal static ImageDetails Read(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var stream = new FileStream(ImageFiles.Access(path), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation |
                BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var result = new ImageDetails();
            if (decoder.Frames[0].Metadata is not BitmapMetadata meta) return result;
            string root = decoder is JpegBitmapDecoder ? "/app1/ifd" : "/ifd";

            object Query(string query)
            {
                token.ThrowIfCancellationRequested();
                try { return meta.GetQuery(query); }
                catch (Exception) { return null; } // A malformed tag need not invalidate its siblings.
            }
            object Tag(string sub, int id) => Query(root + sub + "/{ushort=" + id + "}");
            object Exif(int id, string name) => Tag("/exif", id) ?? Tag("", id) ?? Query("/xmp/exif:" + name);
            string CameraTag(int id, string name) => Clean(Tag("", id) ?? Query("/xmp/tiff:" + name));

            var camera = result.Camera;
            string make = CameraTag(271, "Make"), model = CameraTag(272, "Model");
            camera["相机型号"] = CameraName(make, model);
            camera["镜头"] = Clean(Exif(42036, "LensModel")) ?? "无";
            string date = Clean(Exif(36867, "DateTimeOriginal") ?? Query("/xmp/xmp:CreateDate"));
            if (DateTimeOffset.TryParseExact(date, ["yyyy:MM:dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ssK",
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"], Invariant, DateTimeStyles.AssumeUniversal, out var taken))
                camera["拍摄时间"] = taken.ToString("yyyy-MM-dd HH:mm:ss", Invariant);
            double focal = Rational(Exif(37386, "FocalLength"));
            double aperture = Rational(Exif(33437, "FNumber"));
            double seconds = Rational(Exif(33434, "ExposureTime"));
            if (focal > 0) camera["焦距"] = focal.ToString("0.##", Invariant) + " mm";
            if (aperture > 0) camera["光圈"] = "f/" + aperture.ToString("0.##", Invariant);
            if (seconds > 0) camera["快门"] = (seconds <= .5 && Math.Abs(1 / seconds - Math.Round(1 / seconds)) < .001
                ? "1/" + (1 / seconds).ToString("0", Invariant) : seconds.ToString("0.##########", Invariant)) + " s";
            object iso = Exif(34855, "ISOSpeedRatings") ?? Exif(34867, "ISOSpeed");
            if (iso is BitmapMetadata) iso = Query("/xmp/exif:ISOSpeedRatings/{ulong=0}");
            if (iso is ushort[] { Length: > 0 } values) iso = values[0];
            if (uint.TryParse(iso?.ToString(), NumberStyles.None, Invariant, out uint speed) && speed > 0)
                camera["ISO"] = "ISO " + speed.ToString(Invariant);

            string Gps(int id, string name, bool latitude)
            {
                object raw = Tag("/gps", id);
                return raw == null ? XmpCoordinate(Clean(Query("/xmp/exif:" + name)), latitude)
                    : Coordinate(raw, Clean(Tag("/gps", id - 1)), latitude);
            }
            result.Location["纬度"] = Gps(2, "GPSLatitude", true);
            result.Location["经度"] = Gps(4, "GPSLongitude", false);
            return result;
        }

        private static string CameraName(string make, string model)
        {
            if (model == null) return make ?? "无";
            if (make == null || model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(make.Split(' ')[0], model.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                return model;
            return make + " " + model;
        }

        private static string Clean(object raw)
        {
            if (raw is not string text || text.Length > 1024) return null;
            text = text.TrimEnd('\0').Trim();
            return text.Length == 0 || text.Contains("\uFFFD") || text.Any(char.IsControl) ? null : text;
        }

        private static double Rational(object raw)
        {
            // WIC VT_UI8 stores the numerator in the low word, denominator in the high word.
            if (raw is ulong v) return Ratio((uint)v, (uint)(v >> 32));
            if (raw is uint[] { Length: 2 } pair) return Ratio(pair[0], pair[1]);
            if (Clean(raw) is string text)
            {
                string[] parts = text.Split('/');
                if (parts.Length == 2 && uint.TryParse(parts[0], out uint n) && uint.TryParse(parts[1], out uint d))
                    return Ratio(n, d);
                if (double.TryParse(text, NumberStyles.AllowDecimalPoint, Invariant, out double number)) return number;
            }
            return double.NaN;
        }

        private static double Ratio(uint n, uint d) => d == 0 ? double.NaN : (double)n / d;

        // XMP GPSCoordinate uses degrees and decimal minutes, or three DMS components.
        private static string XmpCoordinate(string text, bool latitude)
        {
            if (text == null) return "无";
            string[] parts = text.Substring(0, text.Length - 1).Split(',');
            if (parts.Length is not (2 or 3)) return "无";
            double Part(int i) => double.TryParse(parts[i].Trim(), NumberStyles.AllowDecimalPoint,
                Invariant, out double value) ? value : double.NaN;
            return FormatCoordinate(Part(0), Part(1), parts.Length == 3 ? Part(2) : 0,
                text.Substring(text.Length - 1), latitude);
        }

        private static string Coordinate(object raw, string reference, bool latitude)
        {
            double Part(int i) => raw switch
            {
                ulong[] { Length: 3 } packed => i > 0 && packed[i] == 0 ? 0 : Rational(packed[i]),
                uint[] { Length: 6 } pairs => i > 0 && pairs[2 * i] == 0 && pairs[2 * i + 1] == 0
                    ? 0 : Ratio(pairs[2 * i], pairs[2 * i + 1]),
                _ => double.NaN
            };
            return FormatCoordinate(Part(0), Part(1), Part(2), reference, latitude);
        }

        private static string FormatCoordinate(double degrees, double minutes, double seconds, string reference, bool latitude)
        {
            string direction = (latitude, reference?.ToUpperInvariant()) switch
            {
                (true, "N") => "北纬", (true, "S") => "南纬",
                (false, "E") => "东经", (false, "W") => "西经", _ => null
            };
            if (direction == null) return "无";
            double value = degrees + minutes / 60 + seconds / 3600;
            return minutes is >= 0 and < 60 && seconds is >= 0 and < 60 && degrees >= 0 && value <= (latitude ? 90 : 180)
                ? direction + " " + value.ToString("F6", Invariant) + "°" : "无";
        }
    }
}
