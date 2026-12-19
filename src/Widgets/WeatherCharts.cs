// The weather pop-up's live radar window and its rain / temperature graphs.
//
// Radar: RainViewer (free; the last ~2 hours in 10-minute frames, up to zoom level 7) on Esri's
// dark-gray base map with its labels on top. Graphs (rain, temperature, wind): Open-Meteo's hourly forecast for the next 3 days.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskbarWidgets.Widgets
{
    // ---- hourly data for the graphs ----------------------------------------------------------------------
    public class HourPoint { public DateTime Time; public double? Temp, RainChance, RainAmount, Wind, Gust; }

    public static class Hourly
    {
        /// <summary>The forecast hours from the current hour on (at most <paramref name="hours"/>), in order.
        /// Hours with an unreadable time are skipped; missing values stay null.</summary>
        public static List<HourPoint> From(object wx, int hours)
        {
            var list = new List<HourPoint>();
            var times = J.List(wx, "hourly", "time");
            var temps = J.List(wx, "hourly", "temperature_2m");
            var pops = J.List(wx, "hourly", "precipitation_probability");
            var amts = J.List(wx, "hourly", "precipitation");
            var winds = J.List(wx, "hourly", "wind_speed_10m");
            var gusts = J.List(wx, "hourly", "wind_gusts_10m");
            for (int i = 0; i < times.Count; i++)
            {
                DateTime t;
                if (!DateTime.TryParse(times[i] as string, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                list.Add(new HourPoint
                {
                    Time = t,
                    Temp = i < temps.Count ? J.ToNum(temps[i]) : null,
                    RainChance = i < pops.Count ? J.ToNum(pops[i]) : null,
                    RainAmount = i < amts.Count ? J.ToNum(amts[i]) : null,
                    Wind = i < winds.Count ? J.ToNum(winds[i]) : null,
                    Gust = i < gusts.Count ? J.ToNum(gusts[i]) : null
                });
            }
            list = list.OrderBy(p => p.Time).ToList();
            DateTime now;
            if (Wx.Now(wx, out now))
            {
                DateTime hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
                list = list.Where(p => p.Time >= hour).ToList();
            }
            return list.Take(Math.Max(0, hours)).ToList();
        }

        /// <summary>Is this high or low just where the graph starts or ends, on a day it only partly shows? Then it is
        /// only the edge of the graph (it is still warming at 10 AM), not that day's high or low: no label.</summary>
        public static bool AtCutEdge(List<HourPoint> pts, HourPoint p)
        {
            int i = pts.IndexOf(p);
            if (i != 0 && i != pts.Count - 1) return false;
            return pts.Count(x => x.Time.Date == p.Time.Date) < 20;
        }

        /// <summary>For each calendar day in the points: the hour with the highest and the lowest temperature.</summary>
        public static List<KeyValuePair<HourPoint, HourPoint>> DailyExtremes(List<HourPoint> pts)
        {
            var result = new List<KeyValuePair<HourPoint, HourPoint>>();
            foreach (var day in pts.Where(p => p.Temp != null).GroupBy(p => p.Time.Date))
            {
                var hi = day.OrderByDescending(p => p.Temp.Value).ThenBy(p => p.Time).First();
                var lo = day.OrderBy(p => p.Temp.Value).ThenBy(p => p.Time).First();
                result.Add(new KeyValuePair<HourPoint, HourPoint>(hi, lo));
            }
            return result;
        }
    }

    // ---- the graphs ----------------------------------------------------------------------------------------
    public static class WeatherGraphs
    {
        static readonly Brush Grid = Lumen.Edge, Axis = Lumen.EdgeStrong, RainLine = Theme.B("#5ca8ff"), RainFill = Theme.B("#335ca8ff"),
                              RainBar = Theme.B("#995ca8ff"), TempLine = Theme.B("#ffb547"), TempFill = Theme.B("#26ffb547"),
                              WindLine = Theme.B("#b392f0"), WindFill = Theme.B("#33b392f0"), GustLine = Theme.B("#99b392f0");

        /// <summary>Room on the left for the y labels and along the bottom for the hour labels.</summary>
        public const double AxisLeft = 38, AxisBottom = 18;

        static TextBlock Small(string s, Brush c, double pt = 7.5) { return Lumen.Text(s, c, pt); }

        static void Put(Canvas c, UIElement e, double left, double top) { Canvas.SetLeft(e, left); Canvas.SetTop(e, top); c.Children.Add(e); }

        static Func<int, double> XMap(int n, double left, double right) { return i => n < 2 ? left : left + i * (right - left) / (n - 1); }

        /// <summary>"6a", "12p", "6p"…</summary>
        public static string HourLabel(int hour)
        {
            hour = ((hour % 24) + 24) % 24;
            if (hour == 0) return "12a";
            if (hour == 12) return "12p";
            return hour < 12 ? hour + "a" : (hour - 12) + "p";
        }

        /// <summary>Round-number tick values between min and max (at most maxCount of them).</summary>
        public static List<double> NiceTicks(double min, double max, int maxCount)
        {
            var list = new List<double>();
            if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max) || !(max > min) || maxCount < 1) return list;
            foreach (double step in new[] { 1.0, 2, 5, 10, 20, 25, 50, 100, 250, 500, 1000 })
            {
                double first = Math.Ceiling(min / step) * step;
                int n = (int)Math.Floor((max - first) / step + 1e-9) + 1;
                if (n <= maxCount)
                {
                    for (int k = 0; k < n; k++) list.Add(first + k * step);
                    return list;
                }
            }
            list.Add(min); list.Add(max);
            return list;
        }

        /// <summary>Bottom axis: a tick every 3 hours (longer and labelled every 6), a dashed line and the
        /// day's name at each midnight, "Now" at the start.</summary>
        static void XAxis(Canvas c, List<HourPoint> pts, Func<int, double> x, double plotTop, double axisY, double left, double right)
        {
            c.Children.Add(new Line { X1 = left, X2 = right, Y1 = axisY + 0.5, Y2 = axisY + 0.5, Stroke = Axis, StrokeThickness = 1 });
            for (int i = 0; i < pts.Count; i++)
            {
                double xi = Math.Round(x(i)) + 0.5;
                int hr = pts[i].Time.Hour;
                if (i > 0 && pts[i].Time.Date != pts[i - 1].Time.Date)
                {
                    c.Children.Add(new Line { X1 = xi, X2 = xi, Y1 = plotTop, Y2 = axisY, Stroke = Grid, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 } });
                    // no room for the name if the day starts within 24 px of the right edge, or right behind the "Now" label
                    if (xi <= right - 24 && xi + 3 >= left + 26)
                    {
                        var day = Small(pts[i].Time.ToString("ddd", CultureInfo.InvariantCulture), Lumen.Muted);
                        day.Tag = "day";
                        Put(c, day, xi + 3, -1);
                    }
                }
                if (hr % 3 != 0) continue;
                bool major = hr % 6 == 0;
                c.Children.Add(new Line { X1 = xi, X2 = xi, Y1 = axisY + 1, Y2 = axisY + (major ? 4 : 2.5), Stroke = Axis, StrokeThickness = 1, Tag = "xtick" });
                if (!major || (hr == 0 && i > 0)) continue;   // midnight already has the day's name
                var lab = Small(HourLabel(hr), Lumen.Muted, 6.5);
                lab.Tag = "x";
                lab.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double lx = xi - lab.DesiredSize.Width / 2;
                if (lx < left - 2 || lx + lab.DesiredSize.Width > right + 4) continue;
                Put(c, lab, lx, axisY + 3);
            }
            var now = Small("Now", Lumen.Muted);
            now.Tag = "day";
            Put(c, now, left + 2, -1);
        }

        /// <summary>Left axis: a tick, a faint grid line and a label for each value.</summary>
        static void YAxis(Canvas c, IEnumerable<double> ticks, Func<double, double> y, Func<double, string> fmt, double plotTop, double axisY, double left, double right)
        {
            c.Children.Add(new Line { X1 = left - 0.5, X2 = left - 0.5, Y1 = plotTop, Y2 = axisY + 1, Stroke = Axis, StrokeThickness = 1 });
            foreach (double t in ticks)
            {
                double yy = Math.Round(y(t)) + 0.5;
                if (double.IsNaN(yy) || yy < 0 || yy > c.Height) continue;
                c.Children.Add(new Line { X1 = left, X2 = right, Y1 = yy, Y2 = yy, Stroke = Grid, StrokeThickness = 1 });
                c.Children.Add(new Line { X1 = left - 4, X2 = left - 1, Y1 = yy, Y2 = yy, Stroke = Axis, StrokeThickness = 1, Tag = "ytick" });
                var lab = Small(fmt(t), Lumen.Muted, 6.5);
                lab.Tag = "y";
                lab.Width = Math.Max(0, left - 6);
                lab.TextAlignment = TextAlignment.Right;
                Put(c, lab, 0, Math.Max(0, Math.Min(c.Height - 14, yy - 7)));
            }
        }

        static FrameworkElement Unavailable(double width, double height)
        {
            var b = new Border { Width = width, Height = height, Background = Lumen.Surface2, CornerRadius = Lumen.RadiusMd };
            var t = Small("Not available right now", Lumen.Muted, 8.5);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            b.Child = t;
            return b;
        }

        /// <summary>Chance of rain (line + area, left axis in %) and the amount expected each hour (bars).</summary>
        public static FrameworkElement Rain(List<HourPoint> pts, double width, double height, bool imperial)
        {
            if (pts == null || pts.Count(p => p.RainChance != null) < 2) return Unavailable(width, height);
            var c = new Canvas { Width = width, Height = height, ClipToBounds = true, Background = Lumen.Surface2 };
            double left = Math.Min(AxisLeft, width / 3), right = Math.Max(left + 1, width - 6);
            double top = 14, axisY = Math.Max(top + 1, height - AxisBottom), span = axisY - top;
            var x = XMap(pts.Count, left, right);
            Func<double, double> y = pct => axisY - Math.Max(0, Math.Min(100, pct)) / 100 * span;
            YAxis(c, new[] { 0.0, 50, 100 }, y, v => Wx.R(v) + "%", top, axisY, left, right);
            double maxAmt = Math.Max(imperial ? 0.1 : 2.5, pts.Max(p => p.RainAmount ?? 0));   // bars: tallest = heaviest hour (min. scale 0.1 in / 2.5 mm)
            double barW = Math.Max(1, (right - left) / pts.Count - 1);
            for (int i = 0; i < pts.Count; i++)
            {
                double a = pts[i].RainAmount ?? 0;
                if (a <= 0) continue;
                double bh = Math.Max(1, a / maxAmt * span * 0.9);
                var bar = new Rectangle { Width = barW, Height = bh, Fill = RainBar };
                Put(c, bar, x(i) - barW / 2, axisY - bh);
            }
            var line = new PointCollection();
            for (int i = 0; i < pts.Count; i++)
                if (pts[i].RainChance != null) line.Add(new Point(x(i), y(pts[i].RainChance.Value)));
            var area = new PointCollection();
            if (line.Count > 1)
            {
                area.Add(new Point(line[0].X, axisY));
                foreach (var pt in line) area.Add(pt);
                area.Add(new Point(line[line.Count - 1].X, axisY));
            }
            c.Children.Add(new Polygon { Points = area, Fill = RainFill });
            c.Children.Add(new Polyline { Points = line, Stroke = RainLine, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round });
            XAxis(c, pts, x, top, axisY, left, right);
            return c;
        }

        /// <summary>Temperature line (left axis in degrees) with each day's high and low marked.</summary>
        public static FrameworkElement Temperature(List<HourPoint> pts, double width, double height)
        {
            var temps = pts == null ? new List<double>() : pts.Where(p => p.Temp != null).Select(p => p.Temp.Value).ToList();
            if (temps.Count < 2) return Unavailable(width, height);
            var c = new Canvas { Width = width, Height = height, ClipToBounds = true, Background = Lumen.Surface2 };
            double left = Math.Min(AxisLeft, width / 3), right = Math.Max(left + 1, width - 6);
            double axisY = Math.Max(2, height - AxisBottom), top = Math.Min(22, axisY / 3), bottom = Math.Max(top + 1, axisY - 11);   // room for the high / low labels
            double min = temps.Min(), max = temps.Max();
            if (max - min < 4) { double mid = (max + min) / 2; min = mid - 2; max = mid + 2; }   // flat days don't become wild zig-zags
            var x = XMap(pts.Count, left, right);
            Func<double, double> y = t => bottom - (t - min) / (max - min) * (bottom - top);
            YAxis(c, NiceTicks(min, max, 4), y, v => Wx.R(v) + "°", 12, axisY, left, right);
            var line = new PointCollection();
            for (int i = 0; i < pts.Count; i++) if (pts[i].Temp != null) line.Add(new Point(x(i), y(pts[i].Temp.Value)));
            var area = new PointCollection { new Point(line[0].X, axisY) };
            foreach (var pt in line) area.Add(pt);
            area.Add(new Point(line[line.Count - 1].X, axisY));
            c.Children.Add(new Polygon { Points = area, Fill = TempFill });
            c.Children.Add(new Polyline { Points = line, Stroke = TempLine, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round });
            XAxis(c, pts, x, 12, axisY, left, right);
            foreach (var ex in Hourly.DailyExtremes(pts))
            {
                foreach (bool high in new[] { true, false })
                {
                    var p = high ? ex.Key : ex.Value;
                    if (!high && ReferenceEquals(ex.Key, ex.Value)) continue;
                    if (Hourly.AtCutEdge(pts, p)) continue;
                    int i = pts.IndexOf(p);
                    double px = x(i), py = y(p.Temp.Value);
                    var dot = new Ellipse { Width = 4, Height = 4, Fill = high ? TempLine : Lumen.Muted };
                    Put(c, dot, px - 2, py - 2);
                    var label = Small(Wx.R(p.Temp) + "°", high ? TempLine : Lumen.Muted, 7.5);
                    label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double lx = Math.Max(left, Math.Min(width - label.DesiredSize.Width, px - label.DesiredSize.Width / 2));
                    label.Tag = high ? "high" : "low";
                    Put(c, label, lx, high ? Math.Max(9, py - 14) : Math.Max(0, Math.Min(axisY - 11, py + 2)));
                }
            }
            return c;
        }

        /// <summary>The lowest top of the wind graph's scale (10 mph or km/h): a calm day stays a low line.</summary>
        public const double WindMinScale = 10;

        /// <summary>Wind speed (filled line) and gusts (thinner dashed line) each hour, from 0 up (left axis in mph or
        /// km/h; the unit is in the heading).</summary>
        public static FrameworkElement Wind(List<HourPoint> pts, double width, double height)
        {
            if (pts == null || pts.Count(p => p.Wind != null) < 2) return Unavailable(width, height);
            var c = new Canvas { Width = width, Height = height, ClipToBounds = true, Background = Lumen.Surface2, Tag = "windgraph" };
            double left = Math.Min(AxisLeft, width / 3), right = Math.Max(left + 1, width - 6);
            double top = 14, axisY = Math.Max(top + 1, height - AxisBottom);
            double peak = pts.Max(p => Math.Max(p.Wind ?? 0, p.Gust ?? 0));
            if (double.IsNaN(peak) || double.IsInfinity(peak)) peak = 0;
            var ticks = NiceTicks(0, Math.Max(WindMinScale, peak), 3);
            if (ticks.Count == 0 || ticks[0] != 0) ticks.Insert(0, 0);
            double scaleTop = Math.Max(Math.Max(WindMinScale, peak), ticks[ticks.Count - 1]);
            var x = XMap(pts.Count, left, right);
            Func<double, double> y = v => axisY - Math.Max(0, Math.Min(scaleTop, v)) / scaleTop * (axisY - top);
            YAxis(c, ticks, y, v => Wx.R(v), top, axisY, left, right);
            var line = new PointCollection();
            for (int i = 0; i < pts.Count; i++) if (pts[i].Wind != null) line.Add(new Point(x(i), y(pts[i].Wind.Value)));
            var area = new PointCollection { new Point(line[0].X, axisY) };
            foreach (var pt in line) area.Add(pt);
            area.Add(new Point(line[line.Count - 1].X, axisY));
            c.Children.Add(new Polygon { Points = area, Fill = WindFill });
            var gust = new PointCollection();
            for (int i = 0; i < pts.Count; i++) if (pts[i].Gust != null) gust.Add(new Point(x(i), y(pts[i].Gust.Value)));
            if (gust.Count > 1)
                c.Children.Add(new Polyline { Points = gust, Stroke = GustLine, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 2 }, StrokeLineJoin = PenLineJoin.Round, Tag = "gusts" });
            c.Children.Add(new Polyline { Points = line, Stroke = WindLine, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, Tag = "wind" });
            XAxis(c, pts, x, top, axisY, left, right);
            return c;
        }
    }

    // ---- radar --------------------------------------------------------------------------------------------
    public class RadarFrame
    {
        public DateTime Time; public string Path;

        /// <summary>The newest frame is "Live" only while it is recent: if the frame list stopped updating
        /// (radar service down), an hours-old picture must not be called live.</summary>
        public static string Caption(DateTime frame, bool newest, DateTime now)
        {
            string t = frame.ToString("h:mm tt", CultureInfo.InvariantCulture);
            if (!newest) return t;
            return (now - frame).TotalMinutes <= 25 ? "Live  ·  " + t : "Radar from " + t + " (not updating)";
        }
    }

    /// <summary>Pure map maths and RainViewer parsing (tested without the network).</summary>
    public static class RadarMath
    {
        public const int Zoom = 7;                 // RainViewer's free limit
        public const string RadarHost = "https://tilecache.rainviewer.com";

        /// <summary>Web-Mercator pixel position of a place at a zoom level (256-px tiles).</summary>
        public static Point Pixel(double lat, double lon, int zoom)
        {
            lat = Math.Max(-85.0511, Math.Min(85.0511, lat));
            double n = 256 * Math.Pow(2, zoom);
            double x = (lon + 180) / 360 * n;
            double r = lat * Math.PI / 180;
            double y = (1 - Math.Log(Math.Tan(r) + 1 / Math.Cos(r)) / Math.PI) / 2 * n;
            return new Point(x, y);
        }

        /// <summary>Tiles needed to fill a view centred on a place: (tile x, tile y, left, top) with left/top in view
        /// pixels. Wraps around the date line; rows above / below the map are skipped.</summary>
        public static List<int[]> Tiles(double lat, double lon, int zoom, int width, int height)
        {
            var list = new List<int[]>();
            var c = Pixel(lat, lon, zoom);
            double ox = c.X - width / 2.0, oy = c.Y - height / 2.0;
            int n = 1 << zoom;
            int x0 = (int)Math.Floor(ox / 256), x1 = (int)Math.Floor((ox + width - 1) / 256);
            int y0 = (int)Math.Floor(oy / 256), y1 = (int)Math.Floor((oy + height - 1) / 256);
            for (int ty = y0; ty <= y1; ty++)
            {
                if (ty < 0 || ty >= n) continue;
                for (int tx = x0; tx <= x1; tx++)
                    list.Add(new[] { ((tx % n) + n) % n, ty, (int)Math.Round(tx * 256 - ox), (int)Math.Round(ty * 256 - oy) });
            }
            return list;
        }

        /// <summary>RainViewer's frame list, oldest first. Only paths of the expected shape are accepted.</summary>
        public static List<RadarFrame> Frames(object maps)
        {
            var list = new List<RadarFrame>();
            if (J.Str(maps, "host") != RadarHost) return list;
            foreach (object f in J.List(maps, "radar", "past"))
            {
                double? t = J.Num(f, "time");
                string path = J.Str(f, "path");
                if (t == null || path == null || !System.Text.RegularExpressions.Regex.IsMatch(path, "^/v2/radar/[A-Za-z0-9]+$")) continue;
                list.Add(new RadarFrame { Time = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t.Value).ToLocalTime(), Path = path });
            }
            return list.OrderBy(f => f.Time).ToList();
        }

        public static string RadarTile(RadarFrame f, int z, int x, int y) { return RadarHost + f.Path + "/256/" + z + "/" + x + "/" + y + "/2/1_1.png"; }
        public static string BaseTile(int z, int x, int y) { return "https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/" + z + "/" + y + "/" + x; }
        public static string LabelTile(int z, int x, int y) { return "https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Reference/MapServer/tile/" + z + "/" + y + "/" + x; }
    }

    /// <summary>Downloads and keeps map tiles and the radar frame list (shared by every radar window).</summary>
    public static class RadarCache
    {
        static readonly object Sync = new object();
        static readonly Dictionary<string, ImageSource> Images = new Dictionary<string, ImageSource>();
        static readonly LinkedList<string> Order = new LinkedList<string>();
        // radar tiles plus team logos. A tile is 256 KB once decoded and one radar loop is about 130 of them; the radar
        // gets new frames every 10 minutes, so old ones are dropped first (and logos in use are kept: see Touch)
        public const int MaxImages = 300;
        static List<RadarFrame> frames;
        static DateTime framesAt = DateTime.MinValue;

        /// <summary>Self-test hook: replaces downloads (url -> bytes, or null for "failed").</summary>
        public static Func<string, byte[]> FetchHook;

        static byte[] Fetch(string url)
        {
            if (FetchHook != null) return FetchHook(url);
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = Http.UserAgent;
            req.Timeout = req.ReadWriteTimeout = 15000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[32768];
                int n, total = 0;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); total += n; if (total > 4 * 1024 * 1024) throw new IOException("tile too large"); }
                return ms.ToArray();
            }
        }

        /// <summary>Background thread. Null when it can't be fetched or isn't an image.</summary>
        public static ImageSource Image(string url)
        {
            lock (Sync) { ImageSource hit; if (Images.TryGetValue(url, out hit)) { Touch(url); return hit; } }
            ImageSource img = null;
            try
            {
                byte[] bytes = Fetch(url);
                if (bytes != null && bytes.Length > 0)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = new MemoryStream(bytes);
                    bi.EndInit();
                    bi.Freeze();
                    img = bi;
                }
            }
            catch (Exception) { return null; }   // one missing tile just leaves a gap
            if (img == null) return null;
            lock (Sync)
            {
                if (!Images.ContainsKey(url))
                {
                    Images[url] = img;
                    Order.AddLast(url);
                    while (Order.Count > MaxImages) { Images.Remove(Order.First.Value); Order.RemoveFirst(); }
                }
            }
            return img;
        }

        /// <summary>Used again: move to the back of the line to be dropped. Call inside lock (Sync).</summary>
        static void Touch(string url)
        {
            var node = Order.Last;
            if (node != null && node.Value == url) return;
            node = Order.FindLast(url);
            if (node != null) { Order.Remove(node); Order.AddLast(node); }
        }

        /// <summary>Already downloaded? (any thread; never fetches)</summary>
        public static ImageSource Peek(string url)
        {
            if (url == null) return null;
            lock (Sync) { ImageSource hit; if (!Images.TryGetValue(url, out hit)) return null; Touch(url); return hit; }
        }

        public static int CachedCount { get { lock (Sync) return Images.Count; } }
        public static void Clear() { lock (Sync) { Images.Clear(); Order.Clear(); frames = null; framesAt = DateTime.MinValue; } }

        /// <summary>Background thread. The radar frames, refreshed at most every 5 minutes.</summary>
        public static List<RadarFrame> Frames()
        {
            lock (Sync) { if (frames != null && (DateTime.UtcNow - framesAt).TotalMinutes < 5) return frames; }
            List<RadarFrame> list;
            try
            {
                byte[] bytes = Fetch("https://api.rainviewer.com/public/weather-maps.json");
                list = bytes == null ? new List<RadarFrame>() : RadarMath.Frames(J.Parse(System.Text.Encoding.UTF8.GetString(bytes)));
            }
            catch (Exception e) { Log.Error("radar: frame list", e); list = new List<RadarFrame>(); }
            lock (Sync) { if (list.Count > 0) { frames = list; framesAt = DateTime.UtcNow; } else if (frames != null) list = frames; }
            return list;
        }
    }

    /// <summary>The radar window: base map, radar loop, labels, your location. Click to pause / play.</summary>
    public class RadarView : Border
    {
        readonly double lat, lon;
        readonly int w, h;
        readonly Canvas canvas = new Canvas();
        readonly Canvas baseLayer = new Canvas(), labelLayer = new Canvas();
        readonly List<Canvas> frameLayers = new List<Canvas>();
        readonly TextBlock timeText, status, playIcon;
        readonly Border progress;
        List<RadarFrame> frames = new List<RadarFrame>();
        DispatcherTimer timer;
        int current = -1, hold;
        bool paused, wasShown;
        /// <summary>The radar now on screen. A pop-up that rebuilds with new data makes a new one; if the old one was paused, so is the new one.</summary>
        static RadarView live;
        public bool Paused { get { return paused; } }
        /// <summary>Test hook: no radar counts as being on screen.</summary>
        public static void ForgetLive() { live = null; }

        public const int FrameMs = 450, HoldFrames = 4;

        /// <summary>Test hooks.</summary>
        public int FrameCount { get { return frames.Count; } }
        public int CurrentFrame { get { return current; } }
        public bool Ready { get; private set; }
        public string StatusText { get { return status.Text; } }

        public RadarView(double lat, double lon, int width, int height)
        {
            this.lat = lat; this.lon = lon; w = width; h = height;
            Width = width; Height = height;
            CornerRadius = Lumen.RadiusMd;
            Background = Lumen.Surface2;
            ClipToBounds = true;
            Cursor = Cursors.Hand;
            ToolTip = "Live radar: click to pause / play";
            canvas.Width = width; canvas.Height = height;
            canvas.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 4, 4);
            canvas.Children.Add(baseLayer);
            var frameHost = new Canvas();
            canvas.Children.Add(frameHost);
            canvas.Children.Add(labelLayer);
            // your location
            var ring = new Ellipse { Width = 14, Height = 14, Stroke = Lumen.Ink, StrokeThickness = 1.6 };
            var dot = new Ellipse { Width = 5, Height = 5, Fill = Lumen.Ink };
            Canvas.SetLeft(ring, width / 2.0 - 7); Canvas.SetTop(ring, height / 2.0 - 7);
            Canvas.SetLeft(dot, width / 2.0 - 2.5); Canvas.SetTop(dot, height / 2.0 - 2.5);
            canvas.Children.Add(ring); canvas.Children.Add(dot);
            // time + play state, bottom left
            var pill = new Border { Background = Lumen.Surface1, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2) };
            var pillRow = new StackPanel { Orientation = Orientation.Horizontal };
            playIcon = Lumen.Text("", Lumen.Muted, 7.5, true);
            timeText = Lumen.Text("Loading radar…", Lumen.Ink, 8.5, true);
            pillRow.Children.Add(timeText);
            pillRow.Children.Add(playIcon);
            pill.Child = pillRow;
            Canvas.SetLeft(pill, 8); Canvas.SetTop(pill, height - 26);
            canvas.Children.Add(pill);
            // credits, bottom right (required by the map / radar providers)
            var credit = Lumen.Text("Esri, HERE, Garmin, © OpenStreetMap · RainViewer", Lumen.Muted, 6.5);
            credit.Width = Math.Max(0, width - 12);
            credit.TextAlignment = TextAlignment.Right;
            Canvas.SetLeft(credit, 6); Canvas.SetTop(credit, height - 18);
            canvas.Children.Add(credit);
            // progress along the loop
            progress = new Border { Height = 2, Width = 0, Background = Lumen.Line };
            Canvas.SetLeft(progress, 0); Canvas.SetTop(progress, height - 2);
            canvas.Children.Add(progress);
            status = Lumen.Text("", Lumen.Muted, 9);
            status.Width = width; status.TextAlignment = TextAlignment.Center;
            Canvas.SetTop(status, height / 2.0 + 12);
            canvas.Children.Add(status);
            Child = canvas;

            MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; paused = !paused; ShowPlayState(); };
            Loaded += delegate { wasShown = true; };
            Unloaded += delegate { Stop(); if (live == this) live = null; };
            if (live != null && live.paused && live.lat == lat && live.lon == lon) { paused = true; ShowPlayState(); }
            live = this;
            Load(frameHost);
        }

        void ShowPlayState() { playIcon.Text = paused ? "   ❚❚ paused" : ""; }

        public void Stop() { if (timer != null) { timer.Stop(); timer = null; } }

        void Load(Canvas frameHost)
        {
            var tiles = RadarMath.Tiles(lat, lon, RadarMath.Zoom, w, h);
            var disp = Dispatcher;
            ThreadPool.QueueUserWorkItem(delegate
            {
              try
              {
                // base map and labels first, so there's something to see straight away
                var baseImgs = FetchAll(tiles.Select(t => RadarMath.BaseTile(RadarMath.Zoom, t[0], t[1])));
                var labelImgs = FetchAll(tiles.Select(t => RadarMath.LabelTile(RadarMath.Zoom, t[0], t[1])));
                disp.BeginInvoke(new Action(delegate { Place(baseLayer, tiles, baseImgs, 1); Place(labelLayer, tiles, labelImgs, 1); }));
                var list = RadarCache.Frames();
                if (list.Count == 0)
                {
                    disp.BeginInvoke(new Action(delegate { timeText.Text = "Radar"; status.Text = "Radar isn't available right now"; Ready = true; }));
                    return;
                }
                // newest frame first (shown while the rest load), then the others
                var layers = new ImageSource[list.Count][];
                for (int k = list.Count - 1; k >= 0; k--)
                {
                    var f = list[k];
                    layers[k] = FetchAll(tiles.Select(t => RadarMath.RadarTile(f, RadarMath.Zoom, t[0], t[1]))).ToArray();
                    if (k == list.Count - 1)
                    {
                        var first = layers[k];
                        disp.BeginInvoke(new Action(delegate
                        {
                            frames = new List<RadarFrame> { list[list.Count - 1] };
                            var layer = new Canvas();
                            Place(layer, tiles, first.ToList(), 0.75);
                            frameHost.Children.Add(layer);
                            frameLayers.Add(layer);
                            Show(0);
                        }));
                    }
                }
                disp.BeginInvoke(new Action(delegate
                {
                    frameHost.Children.Clear();
                    frameLayers.Clear();
                    frames = list;
                    for (int k = 0; k < list.Count; k++)
                    {
                        var layer = new Canvas { Visibility = Visibility.Collapsed };
                        Place(layer, tiles, layers[k].ToList(), 0.75);
                        frameHost.Children.Add(layer);
                        frameLayers.Add(layer);
                    }
                    current = -1;
                    Show(list.Count - 1);
                    Ready = true;
                    if (!(wasShown && PresentationSource.FromVisual(this) == null)) StartLoop();   // closed while loading: don't animate
                }));
              }
              catch (Exception e)
              {
                  Log.Error("radar: loading", e);
                  disp.BeginInvoke(new Action(delegate { status.Text = "Radar isn't available right now"; Ready = true; }));
              }
            });
        }

        /// <summary>Several tiles at once (in order); a failed one is null.</summary>
        static List<ImageSource> FetchAll(IEnumerable<string> urls)
        {
            return urls.ToList().AsParallel().AsOrdered().WithDegreeOfParallelism(6).Select(u => RadarCache.Image(u)).ToList();
        }

        static void Place(Canvas layer, List<int[]> tiles, List<ImageSource> imgs, double opacity)
        {
            layer.Children.Clear();
            layer.Opacity = opacity;
            for (int i = 0; i < tiles.Count && i < imgs.Count; i++)
            {
                if (imgs[i] == null) continue;
                var img = new Image { Source = imgs[i], Width = 256, Height = 256 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                Canvas.SetLeft(img, tiles[i][2]); Canvas.SetTop(img, tiles[i][3]);
                layer.Children.Add(img);
            }
        }

        void Show(int k)
        {
            if (k < 0 || k >= frameLayers.Count) return;
            if (current >= 0 && current < frameLayers.Count) frameLayers[current].Visibility = Visibility.Collapsed;
            frameLayers[k].Visibility = Visibility.Visible;
            current = k;
            var f = frames[Math.Min(k, frames.Count - 1)];
            bool live = k == frames.Count - 1;
            timeText.Text = RadarFrame.Caption(f.Time, live, DateTime.Now);
            live = live && timeText.Text.StartsWith("Live");
            timeText.Foreground = live ? Lumen.Ink : Lumen.Muted;
            progress.Width = frames.Count < 2 ? w : w * (k + 1.0) / frames.Count;
            ShowPlayState();
        }

        void StartLoop()
        {
            Stop();
            if (frameLayers.Count < 2) return;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FrameMs) };
            var started = DateTime.UtcNow;
            timer.Tick += delegate
            {
                // replaced before it ever reached the screen (the pop-up rebuilt while the radar loaded): Unloaded never
                // comes, so without this it would animate, and keep its frames alive, until the app closes
                if (!wasShown && PresentationSource.FromVisual(this) == null && DateTime.UtcNow - started > TimeSpan.FromSeconds(30)) { Stop(); return; }
                Advance();
            };
            timer.Start();
        }

        /// <summary>One animation step (also driven by the self-test).</summary>
        public void Advance()
        {
            // the pop-up was closed or rebuilt: stop animating something nobody can see
            if (wasShown && PresentationSource.FromVisual(this) == null) { Stop(); return; }
            if (paused || frameLayers.Count < 2) return;
            if (current == frameLayers.Count - 1 && hold < HoldFrames) { hold++; return; }   // linger on "Live"
            hold = 0;
            Show((current + 1) % frameLayers.Count);
        }

        public void Pause(bool p) { paused = p; ShowPlayState(); }
    }
}
