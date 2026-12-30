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
                var tiles = Sections.Where(s => s.HasVisible && s.Ready && BarOf(s) == bar).ToList();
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

        static TileAsk Ask(SectionView s)
        {
            Anchor first;
            int rank = BarRules.FirstPlace(s.Plugin, out first);
            return new TileAsk { Anchor = s.Anchor, X = s.X ?? double.NaN, Width = s.Width, Rank = rank };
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
