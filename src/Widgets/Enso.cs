// El Niño / La Niña for the weather pop-up's ocean section, from NOAA's Climate Prediction Center (free,
// no key): the weekly Niño 3.4 sea temperature anomaly (the main El Niño region of the Pacific), the ONI
// (its 3-month average, which NOAA uses to declare an event) and NOAA's official alert status.
// It changes once a week, so it's downloaded at most every few hours.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskbarWidgets.Widgets
{
    public class EnsoWeek
    {
        public DateTime Week;       // centre of the week
        public double Sst, Anom;    // Niño 3.4, °C
    }

    /// <summary>One reading of El Niño / La Niña. Never changed once made.</summary>
    public class EnsoInfo
    {
        public List<EnsoWeek> Weeks = new List<EnsoWeek>();   // oldest first
        public string OniSeason;     // "ASO 2026"
        public double? Oni;          // °C
        public string Status;        // "El Niño Advisory"
        public string Synopsis;      // NOAA's one-sentence summary
        public EnsoWeek Latest { get { return Weeks.Count == 0 ? null : Weeks[Weeks.Count - 1]; } }
    }

    public static class EnsoLogic
    {
        public const string WeeklyUrl = "https://www.cpc.ncep.noaa.gov/data/indices/wksst9120.for";
        public const string OniUrl = "https://www.cpc.ncep.noaa.gov/data/indices/oni.ascii.txt";
        public const string StatusUrl = "https://www.cpc.ncep.noaa.gov/products/analysis_monitoring/enso_advisory/ensodisc.shtml";
        public const double Threshold = 0.5;   // °C: NOAA's line for El Niño (+) / La Niña (−) conditions
        public static readonly Brush Warm = Theme.B("#ff7a4d"), Cool = Theme.B("#5ca8ff");

        /// <summary>The weekly file: " 04NOV2026     27.0 5.6     29.5 4.4     30.1 3.3     30.1 1.5" (Niño 1+2, 3, 3.4, 4: SST, anomaly).</summary>
        public static List<EnsoWeek> ParseWeekly(string text, int keep)
        {
            var list = new List<EnsoWeek>();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                var m = Regex.Match(raw, "^\\s*(\\d{2})([A-Za-z]{3})(\\d{4})\\s+(.*)$");
                if (!m.Success) continue;
                DateTime week;
                string mon = m.Groups[2].Value.Substring(0, 1).ToUpperInvariant() + m.Groups[2].Value.Substring(1).ToLowerInvariant();
                if (!DateTime.TryParseExact(m.Groups[1].Value + mon + m.Groups[3].Value, "ddMMMyyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out week)) continue;
                var nums = Regex.Matches(m.Groups[4].Value, "-?\\d+\\.\\d+").Cast<Match>().Select(x => x.Value).ToList();
                if (nums.Count < 8) continue;
                double sst, anom;
                if (!double.TryParse(nums[4], NumberStyles.Float, CultureInfo.InvariantCulture, out sst) || !double.TryParse(nums[5], NumberStyles.Float, CultureInfo.InvariantCulture, out anom)) continue;
                if (Math.Abs(anom) > 10 || sst < 10 || sst > 40) continue;   // not a real reading
                list.Add(new EnsoWeek { Week = week, Sst = sst, Anom = anom });
            }
            list = list.OrderBy(w => w.Week).ToList();
            return keep > 0 && list.Count > keep ? list.Skip(list.Count - keep).ToList() : list;
        }

        /// <summary>The ONI file's last row: "  ASO 2026  29.23   2.46" -> ("ASO 2026", 2.46).</summary>
        public static bool ParseOni(string text, out string season, out double oni)
        {
            season = null; oni = 0;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                var m = Regex.Match(raw, "^\\s*([A-Z]{3})\\s+(\\d{4})\\s+(-?\\d+\\.\\d+)\\s+(-?\\d+\\.\\d+)\\s*$");
                double v;
                if (m.Success && double.TryParse(m.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && Math.Abs(v) < 10)
                {
                    season = m.Groups[1].Value + " " + m.Groups[2].Value;
                    oni = v;
                }
            }
            return season != null;
        }

        /// <summary>From NOAA's ENSO discussion page: the alert status ("El Niño Advisory") and the first sentence of the synopsis.</summary>
        public static void ParseStatus(string html, out string status, out string synopsis)
        {
            status = synopsis = null;
            if (string.IsNullOrEmpty(html)) return;
            string text = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "\n")).Replace(' ', ' ');
            status = After(text, "ENSO Alert System Status:", 60);
            string syn = After(text, "Synopsis:", 400);
            if (syn != null)
            {
                int dot = syn.IndexOf(". ", StringComparison.Ordinal);
                synopsis = dot > 0 ? syn.Substring(0, dot + 1) : syn;
            }
        }

        /// <summary>The first non-empty text after a label (on the same line or the lines below).</summary>
        static string After(string text, string label, int max)
        {
            int i = text.IndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            foreach (string line in text.Substring(i + label.Length).Split('\n'))
            {
                string t = Regex.Replace(line, "\\s+", " ").Trim();
                if (t.Length == 0) continue;
                return t.Length > max ? t.Substring(0, max).TrimEnd() + "…" : t;
            }
            return null;
        }

        /// <summary>"very strong El Niño", "weak La Niña", "neutral" for an anomaly in °C.</summary>
        public static string Describe(double anom)
        {
            double a = Math.Abs(anom);
            if (a < Threshold) return "neutral";
            string strength = a >= 2.0 ? "very strong" : a >= 1.5 ? "strong" : a >= 1.0 ? "moderate" : "weak";
            return strength + (anom > 0 ? " El Niño" : " La Niña");
        }

        /// <summary>"El Niño", "La Niña" or "Neutral": for short places like the bar.</summary>
        public static string Phase(double anom) { return anom >= Threshold ? "El Niño" : anom <= -Threshold ? "La Niña" : "Neutral"; }

        public static Brush Color(double anom) { return anom >= Threshold ? Warm : anom <= -Threshold ? Cool : Theme.Dim; }

        /// <summary>For the bar: in the bar's own unit (a °C anomaly next to °F temperatures read as °F).</summary>
        public static string ShortAnom(double anom, bool imperial)
        {
            double v = Math.Round(imperial ? anom * 1.8 : anom, 1);   // no "−0.0"
            return (v >= 0 ? "+" : "−") + Math.Abs(v).ToString("0.0", CultureInfo.InvariantCulture) + (imperial ? "°F" : "°C");
        }

        /// <summary>"+3.3 °C" (and "+5.9 °F" in brackets for Fahrenheit users).</summary>
        public static string AnomText(double anom, bool imperial)
        {
            anom = Math.Round(anom, 1);   // no "−0.0"; the °F is worked out from the °C shown, so the two always agree
            string c = (anom >= 0 ? "+" : "−") + Math.Abs(anom).ToString("0.0", CultureInfo.InvariantCulture) + " °C";
            if (!imperial) return c;
            double f = Math.Round(anom * 1.8, 1);
            return c + " (" + (f >= 0 ? "+" : "−") + Math.Abs(f).ToString("0.0", CultureInfo.InvariantCulture) + " °F)";
        }

        /// <summary>"ASO 2026" -> "Aug–Oct 2026".</summary>
        public static string SeasonText(string season)
        {
            if (string.IsNullOrEmpty(season) || season.Length < 3) return season ?? "";
            string[] names = { "DJF", "JFM", "FMA", "MAM", "AMJ", "MJJ", "JJA", "JAS", "ASO", "SON", "OND", "NDJ" };
            int i = Array.IndexOf(names, season.Substring(0, 3));
            if (i < 0) return season;
            int first = (i + 11) % 12, last = (i + 1) % 12;   // DJF: Dec–Feb
            Func<int, string> mon = k => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(k + 1);
            return mon(first) + "–" + mon(last) + season.Substring(3);
        }

        /// <summary>Download it all (the weekly numbers are required; the ONI and the status are extras).</summary>
        public static EnsoInfo Fetch()
        {
            var info = new EnsoInfo { Weeks = ParseWeekly(Http.GetString(WeeklyUrl, 30000), 26) };
            if (info.Weeks.Count == 0) throw new InvalidOperationException("no Niño 3.4 readings in NOAA's file");
            try
            {
                string season; double oni;
                if (ParseOni(Http.GetString(OniUrl, 20000), out season, out oni)) { info.OniSeason = season; info.Oni = oni; }
            }
            catch (Exception e) { Log.Error("weather: El Niño ONI", e); }
            try
            {
                string status, synopsis;
                ParseStatus(Http.GetString(StatusUrl, 20000), out status, out synopsis);
                info.Status = status; info.Synopsis = synopsis;
            }
            catch (Exception e) { Log.Error("weather: El Niño status", e); }
            return info;
        }

        /// <summary>The pop-up part: the latest Niño 3.4 anomaly, what it means, NOAA's status and the last half year as bars.</summary>
        public static void AddToPanel(PanelBuilder p, EnsoInfo e, bool imperial)
        {
            var sub = Lumen.Overline("EL NIÑO / LA NIÑA", Lumen.Teal);
            sub.Margin = new Thickness(0, 10, 0, 2);
            p.Add(sub);
            var latest = e == null ? null : e.Latest;
            if (latest == null) { p.Line("NOAA's El Niño data isn't available right now.", Lumen.Muted, 9); return; }

            var row = new DockPanel { Tag = "enso" };
            var big = Lumen.Text(AnomText(latest.Anom, imperial), Color(latest.Anom), 13, true);
            big.Tag = "ensoanom";
            big.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(big, Dock.Left);
            row.Children.Add(big);
            var what = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var desc = Lumen.Text(Cap(Describe(latest.Anom)) + " conditions", Color(latest.Anom), 9.5, true);
            desc.Tag = "ensodesc";
            what.Children.Add(desc);
            what.Children.Add(Lumen.Text("Niño 3.4 sea temperature vs normal, week of " + latest.Week.ToString("MMM d", CultureInfo.InvariantCulture)
                                         + " (" + latest.Sst.ToString("0.0", CultureInfo.InvariantCulture) + " °C)", Lumen.Muted, 8));
            row.Children.Add(what);
            p.Add(row);

            var pairs = new List<string>();
            if (e.Status != null) pairs.AddRange(new[] { "NOAA status", e.Status });
            if (e.Oni != null) pairs.AddRange(new[] { "3-month (ONI)", AnomText(e.Oni.Value, false) + ", " + SeasonText(e.OniSeason) });
            if (pairs.Count > 0) p.TableN(2, pairs.ToArray());
            if (!string.IsNullOrEmpty(e.Synopsis))
            {
                var syn = Lumen.Text(e.Synopsis, Lumen.Muted, 8.5);
                syn.TextWrapping = TextWrapping.Wrap;
                syn.Margin = new Thickness(0, 2, 0, 0);
                syn.Tag = "ensosynopsis";
                p.Add(syn);
            }
            p.Add(Chart(e.Weeks, p.Width));
        }

        static string Cap(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        /// <summary>The last weeks as bars around zero: orange above (warmer), blue below (cooler), dashed lines at ±0.5 °C.</summary>
        public static FrameworkElement Chart(List<EnsoWeek> weeks, double width)
        {
            const double H = 54, Label = 16;
            var holder = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Tag = "ensochart" };
            var c = new Canvas { Width = width, Height = H, Background = Lumen.Surface2, ClipToBounds = true };
            holder.Children.Add(c);
            if (weeks == null || weeks.Count == 0) return holder;
            // the range shown: what the weeks reach, and always both ±0.5 °C lines (with a little room)
            double hi = Math.Max(Threshold + 0.2, weeks.Max(w => w.Anom)), lo = Math.Min(-Threshold - 0.2, weeks.Min(w => w.Anom));
            double pad = (hi - lo) * 0.08;
            hi += pad; lo -= pad;
            Func<double, double> y = v => (hi - v) / (hi - lo) * H;
            double slot = width / weeks.Count, bw = Math.Max(2, slot - 3);
            for (int i = 0; i < weeks.Count; i++)
            {
                double a = weeks[i].Anom, y0 = y(0), ya = y(a);
                var r = new Rectangle { Width = bw, Height = Math.Max(1, Math.Abs(ya - y0)), Fill = Color(a), RadiusX = 1, RadiusY = 1, Tag = "ensobar" };
                Canvas.SetLeft(r, i * slot + (slot - bw) / 2);
                Canvas.SetTop(r, Math.Min(ya, y0));
                c.Children.Add(r);
            }
            // lines on top of the bars, so they show through
            Action<double, Brush, bool> hline = (v, brush, dashed) =>
            {
                var l = new Line { X1 = 0, X2 = width, Y1 = y(v), Y2 = y(v), Stroke = brush, StrokeThickness = 1, Opacity = dashed ? 0.9 : 1 };
                if (dashed) l.StrokeDashArray = new DoubleCollection { 3, 3 };
                c.Children.Add(l);
            };
            hline(0, Lumen.Muted, false);
            hline(Threshold, Lumen.Ink, true);
            hline(-Threshold, Lumen.Ink, true);
            var labels = new DockPanel { Height = Label };
            var first = Lumen.Text(weeks[0].Week.ToString("MMM d", CultureInfo.InvariantCulture), Lumen.Muted, 7);
            DockPanel.SetDock(first, Dock.Left);
            labels.Children.Add(first);
            var last = Lumen.Text("this week", Lumen.Muted, 7);
            DockPanel.SetDock(last, Dock.Right);
            labels.Children.Add(last);
            var key = Lumen.Text("dashed: ±0.5 °C threshold", Lumen.Muted, 7);
            key.HorizontalAlignment = HorizontalAlignment.Center;
            labels.Children.Add(key);
            holder.Children.Add(labels);
            return holder;
        }
    }
}
