// What the host does only in the new bar: each section is a tile, held by the left, the centre or the right of its bar,
// with places kept apart from today's strip.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TaskbarWidgets
{
    public partial class Host
    {
        /// <summary>The bar, and a tile inside it (4 above, 4 below), in DIPs.</summary>
        public const double BarHeight = 48, TileHeight = 40;

        /// <summary>The tiles a bar had no room for, in the order the layout was given them.</summary>
        public IList<SectionView> LeftOut(Bar bar) { return bar.NoRoom; }

        void MakeTileBar(Bar bar)
        {
            bar.Tiles = true;
            bar.H = TileHeight;
            if (!Headless) return;
            // no taskbar to follow in a test: the bottom of a screen 1080 high
            bar.HaveRect = true;
            bar.Rect = new RECT { Left = 0, Top = 1080 - (int)BarHeight, Right = (int)bar.W, Bottom = 1080 };
            bar.Mon = new RECT { Left = 0, Top = 0, Right = (int)bar.W, Bottom = 1080 };
        }

        void RelayoutTiles()
        {
            foreach (var s in Sections) PutOnBar(s);
            var shown = new HashSet<SectionView>();
            foreach (var bar in bars)
            {
                var tiles = SectionsInOrder().Where(s => s.HasVisible && s.Ready && BarOf(s) == bar).ToList();
                double[] left = BarLayout.Place(tiles.Select(s => Ask(s)).ToArray(), bar.W);
                bar.NoRoom = tiles.Where((s, i) => double.IsNaN(left[i])).ToList();
                for (int i = 0; i < tiles.Count; i++)
                {
                    if (double.IsNaN(left[i])) continue;
                    var s = tiles[i];
                    s.SetPos(left[i]);
                    s.LastShownWidth = s.Width;
                    Panel.SetZIndex(s.Root, 0);
                    s.Root.Visibility = Visibility.Visible;
                    shown.Add(s);
                }
            }
            foreach (var s in Sections)
                if (!shown.Contains(s)) { s.Root.Visibility = Visibility.Hidden; s.ClearHover(); }
        }

        /// <summary>By their widgets' usual order. Today's sections are made in that order; one made later (a copy for a
        /// screen just plugged in) is at the end of the list.</summary>
        public List<SectionView> SectionsInOrder() { return Sections.OrderBy(s => s.Widgets.Min(w => SafeOrder(w))).ToList(); }

        /// <summary>The ⋯ always counts as placed, at the very start: a drop gives the others places, and it would end up last.</summary>
        TileAsk Ask(SectionView s)
        {
            Anchor first;
            int rank = BarRules.FirstPlace(PerScreen.KindOf(s.Plugin), out first);
            return new TileAsk { Anchor = s.Anchor, X = s.X ?? (s.Widgets.Contains(handle) ? 0 : double.NaN), Width = s.Width, Rank = rank, Keep = !CanLeaveScreen(s) };
        }

        // ---- a copy on every screen --------------------------------------------------------
        /// <summary>What a widget's on / off is saved under: every copy of a per-screen tile shares one switch.</summary>
        static string SwitchId(Widget w) { var copy = w as PerScreenWidget; return copy != null ? copy.Kind : w.Id; }

        /// <summary>One widget for each switch (of a per-screen tile, the lowest copy there is).</summary>
        static IEnumerable<Widget> OnePerSwitch(IEnumerable<Widget> list)
        {
            return list.GroupBy(w => SwitchId(w)).Select(g => g.OrderBy(w => w is PerScreenWidget ? ((PerScreenWidget)w).Copy : 0).First());
        }

        /// <summary>One section for each tile Settings lists.</summary>
        public List<SectionView> SectionsToList()
        {
            var once = new HashSet<Widget>(OnePerSwitch(widgets));
            return SectionsInOrder().Where(s => s.Widgets.Any(w => once.Contains(w))).ToList();
        }

        /// <summary>A per-screen tile stays on its own screen: the others have theirs.</summary>
        public bool CanLeaveScreen(SectionView s) { return !s.Widgets.Any(w => w is PerScreenWidget); }

        static string CopyKey(string kind, int copy) { return "section:bar:" + kind + "#" + copy; }

        /// <summary>Give every screen its one copy of each per-screen tile, and take away the copies whose screen is gone
        /// (their places stay in the settings).</summary>
        public void SyncCopies()
        {
            if (!BarMode) return;
            bool changed = false;
            foreach (var kind in PerScreen.Kinds)
            {
                var screens = bars.Where(b => b.Primary || (!kind.MainOnly && !string.IsNullOrEmpty(b.Device))).Select(b => b.Primary ? null : b.Device).Distinct().ToList();
                int count = (int)Math.Max(0, Math.Min(PerScreen.MaxCopies, Config.GetNum("layout", kind.Kind, "copies") ?? 0));
                var names = new List<string>();
                for (int i = 1; i <= count; i++)
                {
                    string m = Config.GetStr("layout", CopyKey(kind.Kind, i), "monitor");
                    names.Add(m == "" ? null : m);
                }
                string[] now;
                int[] copyOn = PerScreen.Assign(screens, names, out now);
                for (int i = 0; i < now.Length; i++)
                {
                    if (i < count && now[i] == names[i]) continue;
                    Config.Set("layout", CopyKey(kind.Kind, i + 1), "monitor", now[i] ?? "");
                    changed = true;
                }
                if (now.Length != count) { Config.Set("layout", kind.Kind, "copies", now.Length); changed = true; }

                foreach (var w in widgets.OfType<PerScreenWidget>().Where(w => w.Kind == kind.Kind && !copyOn.Contains(w.Copy)).ToList()) RemoveWidget(w);
                foreach (int copy in copyOn)
                {
                    if (widgets.OfType<PerScreenWidget>().Any(w => w.Kind == kind.Kind && w.Copy == copy)) continue;
                    var made = kind.Make(copy);
                    if (AddWidget(made)) UpdateNow(made);   // so it shows at once
                }
            }
            if (!changed) return;
            Relayout();
            Config.SaveSoon();
        }

        /// <summary>Every tile back at its starting place. A copy keeps its screen; the copies whose screen is off just now
        /// are reset too.</summary>
        void ResetTiles()
        {
            foreach (var s in Sections) if (CanLeaveScreen(s)) s.ForgetPlace();
            foreach (var kind in PerScreen.Kinds)
                for (int i = 1; i <= Math.Min(PerScreen.MaxCopies, Config.GetNum("layout", kind.Kind, "copies") ?? 0); i++)
                    foreach (string k in new[] { "x", "anchor" }) Config.Set("layout", CopyKey(kind.Kind, i), k, null);
        }

        /// <summary>Here only for now: the ⋯, and a tile whose own screen is away. The others don't remember being pushed by it.</summary>
        bool Passing(SectionView s) { return s.Widgets.Contains(handle) || IsVisitor(s); }

        /// <summary>After a drag: where it was let go becomes its place. In the group it joined, a tile without a place gets
        /// the one where it stands; one that has a place keeps it unless the dropped tile pushes it along. What pushes tiles
        /// just for now (see Passing, a neighbour that is wide at the moment, a full bar's closed gaps) is not saved: each
        /// drop would send them a bit further down the bar.</summary>
        public void DropTile(SectionView s)
        {
            var bar = BarOf(s);
            Anchor group = BarLayout.AnchorAt(s.Left + s.Width / 2, bar.W);
            Func<SectionView, double> stands = o => o.Root.Visibility == Visibility.Visible ? BarLayout.XFor(group, o.Left, o.Width, bar.W) : double.NaN;
            var tiles = SectionsInOrder().Where(o => o != s && BarOf(o) == bar && o.HasVisible && o.Ready && o.Anchor == group).ToList();
            bool settled = bar.NoRoom.Count == 0 && !Passing(s) && !tiles.Any(o => Passing(o));   // they stand where they would by themselves
            tiles.RemoveAll(o => Passing(o));
            double drop = stands(s);
            var row = BarLayout.Order(tiles.Select(o => Ask(o)).ToArray(), group).Select(i => tiles[i]).ToList();
            // before the first tile standing beyond it, and before the left-out ones just ahead of that whose place is beyond it
            int at = row.FindIndex(o => stands(o) > drop);
            if (at < 0) at = row.Count;
            while (at > 0 && double.IsNaN(stands(row[at - 1])) && (row[at - 1].X ?? double.MaxValue) > drop) at--;
            row.Insert(at, s);

            double last = 0, end = BarLayout.Margin;   // of the tiles so far: the last one's place, and where the next can start
            bool pushing = false;
            for (int i = 0; i < row.Count; i++)
            {
                var o = row[i];
                double x, had = o.X ?? double.NaN, stood = i > 0 ? stands(row[i - 1]) : double.NaN;
                if (o == s)
                {
                    x = Math.Max(Math.Max(drop, BarLayout.Margin), last + 1);   // behind the one before it, even if that stands closer just now
                    if (settled && !double.IsNaN(stood)) x = Math.Max(x, stood + row[i - 1].Width + BarLayout.Gap);   // let go partly over it: where it lands
                    // the centre is one row, so places there only give the order: next to its neighbour's, wherever the row stands just now
                    if (group == Anchor.Center && i > 0) x = last + 1;
                    else if (group == Anchor.Center && i + 1 < row.Count && row[i + 1].X.HasValue) x = row[i + 1].X.Value - 1;
                    if (Passing(s) && i + 1 < row.Count) x = Math.Min(x, (row[i + 1].X ?? end) - 1);   // it pushes nobody, so it has to come first by its own place
                }
                else if (o.X.HasValue) x = !pushing ? o.X.Value : Math.Max(o.X.Value, group == Anchor.Center ? last + 1 : end);
                else x = Math.Max(settled && !double.IsNaN(stands(o)) ? stands(o) : 0, end);   // one that came up during the drag stands nowhere yet
                o.Monitor = o.Monitor;   // its screen too: until now that may be only what today's strip says
                o.Anchor = group;
                o.X = x;
                if (o == s && Passing(s)) continue;
                pushing = o == s || (pushing && x != had);   // as far as it reaches
                last = x;
                end = x + o.Width + BarLayout.Gap;
            }
            Relayout();
            Config.SaveSoon();
        }

        void MoveTileToBar(SectionView s, Bar b, double? x)
        {
            s.Monitor = b.Primary ? null : b.Device;
            s.Sync();
            PutOnBar(s);
            Log.Write("moved " + s.Plugin + " to the " + BarName(b));
            if (x.HasValue)
            {
                s.SetPos(Math.Max(0, Math.Min(x.Value, Math.Max(0, b.W - s.Width))));
                DropTile(s);
                return;
            }
            s.X = null;
            Relayout();
            Config.SaveSoon();
        }

        /// <summary>A tile's name in the menu: its widget's, or its plugin's when there are several in it.</summary>
        public string TileName(SectionView s)
        {
            return s.Widgets.Count == 1 ? s.Widgets[0].Title ?? s.Widgets[0].Id : SettingsView.PluginName(s.Plugin);
        }

        /// <summary>The menu says which tiles are not on a bar because it is full.</summary>
        void AddNoRoom(List<MenuEntry> list)
        {
            foreach (var b in bars)
            {
                if (b.NoRoom.Count == 0) continue;
                list.Add(MenuEntry.Separator());
                list.Add(MenuEntry.Header("NO ROOM ON THE " + BarName(b).ToUpperInvariant() + " FOR"));
                foreach (var s in b.NoRoom) list.Add(MenuEntry.Item(TileName(s), delegate { }));
            }
        }
    }
}
