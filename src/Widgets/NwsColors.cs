// The National Weather Service's official alert priorities and map colors.
// Generated from https://www.weather.gov/help-map ("Hazard Map Colors"), retrieved 2026-11-13.
// Priority 1 is the most serious. To update: replace the table below with the current one.
using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace TaskbarWidgets.Widgets
{
    public static class NwsColors
    {
        public struct Entry
        {
            public readonly int Priority;
            public readonly Color Color;
            public Entry(int priority, string hex) { Priority = priority; Color = (Color)ColorConverter.ConvertFromString(hex); }
        }

        /// <summary>Priority used for alert types that aren't in the table (after every known one).</summary>
        public const int UnknownPriority = 1000;
        static readonly Color UnknownColor = Color.FromRgb(0xF6, 0xC3, 0x44);   // the bar's usual warning yellow
        static readonly Color Background = Color.FromRgb(0x1C, 0x1C, 0x1C);       // the taskbar

        public static int Priority(string eventName)
        {
            Entry e;
            return eventName != null && Table.TryGetValue(eventName.Trim(), out e) ? e.Priority : UnknownPriority;
        }

        /// <summary>The official NWS colour for this alert type.</summary>
        public static Color Official(string eventName)
        {
            Entry e;
            return eventName != null && Table.TryGetValue(eventName.Trim(), out e) ? e.Color : UnknownColor;
        }

        /// <summary>The official colour, lightened (same hue) only if it's too dark to read on the taskbar.</summary>
        public static Brush TextBrush(string eventName)
        {
            var b = new SolidColorBrush(Readable(Official(eventName), Background, 3.0));
            b.Freeze();
            return b;
        }

        public static Brush OfficialBrush(string eventName)
        {
            var b = new SolidColorBrush(Official(eventName));
            b.Freeze();
            return b;
        }

        static double Lum(Color c)
        {
            double[] v = { c.R / 255.0, c.G / 255.0, c.B / 255.0 };
            for (int i = 0; i < 3; i++) v[i] = v[i] <= 0.03928 ? v[i] / 12.92 : Math.Pow((v[i] + 0.055) / 1.055, 2.4);
            return 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2];
        }

        /// <summary>WCAG contrast ratio between two colours (1 = none, 21 = black on white).</summary>
        public static double Contrast(Color a, Color b)
        {
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>Mix toward white in small steps until the colour reaches the contrast asked for.</summary>
        public static Color Readable(Color c, Color background, double minContrast)
        {
            for (int step = 0; step <= 20 && Contrast(c, background) < minContrast; step++)
            {
                c = Color.FromRgb((byte)(c.R + (255 - c.R) * 0.1), (byte)(c.G + (255 - c.G) * 0.1), (byte)(c.B + (255 - c.B) * 0.1));
            }
            return c;
        }

        public static readonly Dictionary<string, Entry> Table = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase)
        {
            { "Tsunami Warning", new Entry(1, "#FD6347") },
            { "Tornado Warning", new Entry(2, "#FF0000") },
            { "Extreme Wind Warning", new Entry(3, "#FF8C00") },
            { "Severe Thunderstorm Warning", new Entry(4, "#FFA500") },
            { "Flash Flood Warning", new Entry(5, "#8B0000") },
            { "Flash Flood Statement", new Entry(6, "#8B0000") },
            { "Severe Weather Statement", new Entry(7, "#00FFFF") },
            { "Shelter In Place Warning", new Entry(8, "#FA8072") },
            { "Evacuation Immediate", new Entry(9, "#7FFF00") },
            { "Civil Danger Warning", new Entry(10, "#FFB6C1") },
            { "Nuclear Power Plant Warning", new Entry(11, "#4B0082") },
            { "Radiological Hazard Warning", new Entry(12, "#4B0082") },
            { "Hazardous Materials Warning", new Entry(13, "#4B0082") },
            { "Fire Warning", new Entry(14, "#A0522D") },
            { "Civil Emergency Message", new Entry(15, "#FFB6C1") },
            { "Law Enforcement Warning", new Entry(16, "#C0C0C0") },
            { "Storm Surge Warning", new Entry(17, "#B524F7") },
            { "Hurricane Force Wind Warning", new Entry(18, "#CD5C5C") },
            { "Hurricane Warning", new Entry(19, "#DC143C") },
            { "Typhoon Warning", new Entry(20, "#DC143C") },
            { "Special Marine Warning", new Entry(21, "#FFA500") },
            { "Blizzard Warning", new Entry(22, "#FF4500") },
            { "Snow Squall Warning", new Entry(23, "#C71585") },
            { "Ice Storm Warning", new Entry(24, "#8B008B") },
            { "Heavy Freezing Spray Warning", new Entry(25, "#00BFFF") },
            { "Winter Storm Warning", new Entry(26, "#FF69B4") },
            { "Lake Effect Snow Warning", new Entry(27, "#008B8B") },
            { "Dust Storm Warning", new Entry(28, "#FFE4C4") },
            { "Blowing Dust Warning", new Entry(29, "#FFE4C4") },
            { "High Wind Warning", new Entry(30, "#DAA520") },
            { "Tropical Storm Warning", new Entry(31, "#B22222") },
            { "Storm Warning", new Entry(32, "#9400D3") },
            { "Tsunami Advisory", new Entry(33, "#D2691E") },
            { "Tsunami Watch", new Entry(34, "#FF00FF") },
            { "Avalanche Warning", new Entry(35, "#1E90FF") },
            { "Earthquake Warning", new Entry(36, "#8B4513") },
            { "Volcano Warning", new Entry(37, "#2F4F4F") },
            { "Ashfall Warning", new Entry(38, "#A9A9A9") },
            { "Flood Warning", new Entry(39, "#00FF00") },
            { "Coastal Flood Warning", new Entry(40, "#228B22") },
            { "Lakeshore Flood Warning", new Entry(41, "#228B22") },
            { "Ashfall Advisory", new Entry(42, "#696969") },
            { "High Surf Warning", new Entry(43, "#228B22") },
            { "Extreme Heat Warning", new Entry(44, "#C71585") },
            { "Tornado Watch", new Entry(45, "#FFFF00") },
            { "Severe Thunderstorm Watch", new Entry(46, "#DB7093") },
            { "Flash Flood Watch", new Entry(47, "#2E8B57") },
            { "Gale Warning", new Entry(48, "#DDA0DD") },
            { "Flood Statement", new Entry(49, "#00FF00") },
            { "Extreme Cold Warning", new Entry(50, "#0000FF") },
            { "Freeze Warning", new Entry(51, "#483D8B") },
            { "Red Flag Warning", new Entry(52, "#FF1493") },
            { "Storm Surge Watch", new Entry(53, "#DB7FF7") },
            { "Hurricane Watch", new Entry(54, "#FF00FF") },
            { "Hurricane Force Wind Watch", new Entry(55, "#9932CC") },
            { "Typhoon Watch", new Entry(56, "#FF00FF") },
            { "Tropical Storm Watch", new Entry(57, "#F08080") },
            { "Storm Watch", new Entry(58, "#FFE4B5") },
            { "Tropical Cyclone Local Statement", new Entry(59, "#FFE4B5") },
            { "Winter Weather Advisory", new Entry(60, "#7B68EE") },
            { "Avalanche Advisory", new Entry(61, "#CD853F") },
            { "Cold Weather Advisory", new Entry(62, "#AFEEEE") },
            { "Heat Advisory", new Entry(63, "#FF7F50") },
            { "Flood Advisory", new Entry(64, "#00FF7F") },
            { "Coastal Flood Advisory", new Entry(65, "#7CFC00") },
            { "Lakeshore Flood Advisory", new Entry(66, "#7CFC00") },
            { "High Surf Advisory", new Entry(67, "#BA55D3") },
            { "Dense Fog Advisory", new Entry(68, "#708090") },
            { "Dense Smoke Advisory", new Entry(69, "#F0E68C") },
            { "Small Craft Advisory", new Entry(70, "#D8BFD8") },
            { "Brisk Wind Advisory", new Entry(71, "#D8BFD8") },
            { "Hazardous Seas Warning", new Entry(72, "#D8BFD8") },
            { "Dust Advisory", new Entry(73, "#BDB76B") },
            { "Blowing Dust Advisory", new Entry(74, "#BDB76B") },
            { "Lake Wind Advisory", new Entry(75, "#D2B48C") },
            { "Wind Advisory", new Entry(76, "#D2B48C") },
            { "Frost Advisory", new Entry(77, "#6495ED") },
            { "Freezing Fog Advisory", new Entry(78, "#008080") },
            { "Freezing Spray Advisory", new Entry(79, "#00BFFF") },
            { "Low Water Advisory", new Entry(80, "#A52A2A") },
            { "Local Area Emergency", new Entry(81, "#C0C0C0") },
            { "Winter Storm Watch", new Entry(82, "#4682B4") },
            { "Rip Current Statement", new Entry(83, "#40E0D0") },
            { "Beach Hazards Statement", new Entry(84, "#40E0D0") },
            { "Gale Watch", new Entry(85, "#FFC0CB") },
            { "Avalanche Watch", new Entry(86, "#F4A460") },
            { "Hazardous Seas Watch", new Entry(87, "#483D8B") },
            { "Heavy Freezing Spray Watch", new Entry(88, "#BC8F8F") },
            { "Flood Watch", new Entry(89, "#2E8B57") },
            { "Coastal Flood Watch", new Entry(90, "#66CDAA") },
            { "Lakeshore Flood Watch", new Entry(91, "#66CDAA") },
            { "High Wind Watch", new Entry(92, "#B8860B") },
            { "Extreme Heat Watch", new Entry(93, "#800000") },
            { "Extreme Cold Watch", new Entry(94, "#5F9EA0") },
            { "Freeze Watch", new Entry(95, "#00FFFF") },
            { "Fire Weather Watch", new Entry(96, "#FFDEAD") },
            { "Extreme Fire Danger", new Entry(97, "#E9967A") },
            { "911 Telephone Outage", new Entry(98, "#C0C0C0") },
            { "Coastal Flood Statement", new Entry(99, "#6B8E23") },
            { "Lakeshore Flood Statement", new Entry(100, "#6B8E23") },
            { "Special Weather Statement", new Entry(101, "#FFE4B5") },
            { "Marine Weather Statement", new Entry(102, "#FFDAB9") },
            { "Air Quality Alert", new Entry(103, "#808080") },
            { "Air Stagnation Advisory", new Entry(104, "#808080") },
            { "Hazardous Weather Outlook", new Entry(105, "#EEE8AA") },
            { "Hydrologic Outlook", new Entry(106, "#90EE90") },
            { "Short Term Forecast", new Entry(107, "#98FB98") },
            { "Administrative Message", new Entry(108, "#C0C0C0") },
            { "Test", new Entry(109, "#F0FFFF") },
            { "Child Abduction Emergency", new Entry(110, "#FFFFFF") },
            { "Blue Alert", new Entry(111, "#FFFFFF") },
        };
    }
}
