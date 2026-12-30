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

        TileAsk Ask(SectionView s)
        {
            Anchor first;
            int rank = BarRules.FirstPlace(PerScreen.KindOf(s.Plugin), out first);
            return new TileAsk { Anchor = s.Anchor, X = s.X ?? double.NaN, Width = s.Width, Rank = rank, Keep = !CanLeaveScreen(s) };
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

        /// <summary>After a drag: where it was let go becomes its place, and the tiles of the group it joined keep the
        /// places the drop gave them, so what the owner sees is what is remembered.</summary>
        public void DropTile(SectionView s)
        {
            var bar = BarOf(s);
            Anchor group = BarLayout.AnchorAt(s.Left + s.Width / 2, bar.W);
            // not a tile that is here only while its own screen is away: its place is on that screen
            var others = Sections.Where(o => o != s && Standing(o, bar) && o.Anchor == group && !IsVisitor(o)).ToList();
            foreach (var o in others) KeepPlace(o, group, bar);
            KeepPlace(s, group, bar);
            Relayout();
            foreach (var o in others) if (Standing(o, bar)) KeepPlace(o, group, bar);
            if (Standing(s, bar)) KeepPlace(s, group, bar);
            Config.SaveSoon();
        }

        bool Standing(SectionView s, Bar bar) { return s.Root.Visibility == Visibility.Visible && BarOf(s) == bar; }

        static void KeepPlace(SectionView s, Anchor group, Bar bar)
        {
            s.Anchor = group;
            s.X = BarLayout.XFor(group, s.Left, s.Width, bar.W);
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
