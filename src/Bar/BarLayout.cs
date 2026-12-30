// Where tiles go on one bar of the new bar. Pure, so it can be tested.
using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskbarWidgets
{
    /// <summary>The part of the bar a tile is held by.</summary>
    public enum Anchor { Left, Center, Right }

    public struct TileAsk
    {
        public Anchor Anchor;
        /// <summary>Its remembered place; NaN = none yet. Left: from the bar's left end to the tile's left edge. Right: from
        /// the bar's right end to its right edge. Center: only says where it comes in the row.</summary>
        public double X;
        public double Width;
        /// <summary>Starting order among the tiles of its group without a place (lower = nearer the group's end of the bar).</summary>
        public int Rank;
        /// <summary>Never left out.</summary>
        public bool Keep;
    }

    public static class BarLayout
    {
        /// <summary>Between tiles, and from the ends of the bar (DIPs).</summary>
        public const double Gap = 8, Margin = 8;

        /// <summary>Each tile's left edge; NaN = left out, no room. Tiles never overlap. When they don't fit as placed the
        /// gaps between them go first, then tiles from the end of the list.</summary>
        public static double[] Place(TileAsk[] tiles, double barWidth)
        {
            bool noBar = double.IsNaN(barWidth) || double.IsInfinity(barWidth) || barWidth <= 0;
            if (noBar) barWidth = 0;
            var used = Enumerable.Range(0, tiles.Length).Where(i => !noBar || tiles[i].Keep).ToList();
            while (true)
            {
                bool fits;
                var at = Lay(tiles, used, barWidth, false, out fits);
                if (fits) return at;
                at = Lay(tiles, used, barWidth, true, out fits);
                int last = used.FindLastIndex(i => !tiles[i].Keep);
                if (fits || last < 0) return at;
                used.RemoveAt(last);
            }
        }

        static double[] Lay(TileAsk[] tiles, List<int> used, double barWidth, bool closedUp, out bool fits)
        {
            var at = Enumerable.Repeat(double.NaN, tiles.Length).ToArray();
            // where each group ends, or would let the next one start when it is empty
            double leftEnd = Side(tiles, Row(tiles, used, Anchor.Left), closedUp, at);
            var right = Row(tiles, used, Anchor.Right);
            double rightStart = barWidth - Side(tiles, right, closedUp, at);
            foreach (int i in right) at[i] = barWidth - at[i] - Width(tiles[i]);   // laid out from the right end: mirror it

            var centre = Row(tiles, used, Anchor.Center);
            if (centre.Count == 0)
            {
                // an empty side already ends at the margin, so only two real neighbours need a gap between them
                bool both = leftEnd > 0 && rightStart < barWidth;
                fits = both ? leftEnd + Gap <= rightStart + 1e-6
                            : leftEnd <= barWidth - Margin + 1e-6 && rightStart >= Margin - 1e-6;
                return at;
            }
            double from = leftEnd > 0 ? leftEnd + Gap : Margin, to = rightStart < barWidth ? rightStart - Gap : barWidth - Margin;
            double row = centre.Sum(i => Width(tiles[i])) + Gap * (centre.Count - 1);
            double x = Math.Max(from, Math.Min((barWidth - row) / 2, to - row));
            fits = x + row <= to + 1e-6;
            foreach (int i in centre) { at[i] = x; x += Width(tiles[i]) + Gap; }
            return at;
        }

        /// <summary>A side group from its own end of the bar: fills in how far each tile starts from that end, and returns
        /// where the last one stops (0 when the group is empty).</summary>
        static double Side(TileAsk[] tiles, List<int> group, bool closedUp, double[] at)
        {
            double end = 0;
            foreach (int i in group)
            {
                double x = end > 0 ? end + Gap : Margin;
                if (!closedUp && !double.IsNaN(tiles[i].X)) x = Math.Max(x, Clean(tiles[i].X));
                at[i] = x;
                end = x + Width(tiles[i]);
            }
            return end;
        }

        /// <summary>One group in order: the tiles with a place by that place, then those without by their starting order. The
        /// two are never compared: a place worked out for an unplaced tile moves whenever a neighbour changes width, and it
        /// would hop over its neighbours.</summary>
        static List<int> Row(TileAsk[] tiles, List<int> used, Anchor anchor)
        {
            return used.Where(i => tiles[i].Anchor == anchor)
                       .OrderBy(i => double.IsNaN(tiles[i].X)).ThenBy(i => double.IsNaN(tiles[i].X) ? 0 : Clean(tiles[i].X))
                       .ThenBy(i => tiles[i].Rank).ThenBy(i => i).ToList();
        }

        /// <summary>The tiles of one group, from its end of the bar (the centre: from the left).</summary>
        public static List<int> Order(TileAsk[] tiles, Anchor anchor) { return Row(tiles, Enumerable.Range(0, tiles.Length).ToList(), anchor); }

        static double Width(TileAsk t) { return Clean(t.Width); }
        static double Clean(double v) { return double.IsNaN(v) || double.IsInfinity(v) || v < 0 ? 0 : v; }

        /// <summary>The group a tile let go here belongs to: left third, middle third, right third.</summary>
        public static Anchor AnchorAt(double middle, double barWidth)
        {
            return middle < barWidth / 3 ? Anchor.Left : middle > barWidth * 2 / 3 ? Anchor.Right : Anchor.Center;
        }

        /// <summary>What to remember (<see cref="TileAsk.X"/>) for a tile standing at this left edge.</summary>
        public static double XFor(Anchor a, double left, double width, double barWidth)
        {
            return a == Anchor.Right ? barWidth - left - width : left;
        }
    }
}
