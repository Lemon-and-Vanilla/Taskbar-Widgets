// The new bar's checks (see docs/superpowers/plans). Same rules as SelfTest.cs, and one more: no window here ever
// has the real taskbar's class name, or it would catch the tray of the PC the test runs on.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TaskbarWidgets
{
    public static partial class SelfTest
    {
        static RECT Rc(int l, int t, int r, int b) { return new RECT { Left = l, Top = t, Right = r, Bottom = b }; }

        static void TestShellTaskbar()
        {
            Group("Windows' own taskbar, never just the first one");
            Func<int, uint, KeyValuePair<IntPtr, uint>> P = (h, pid) => new KeyValuePair<IntPtr, uint>(new IntPtr(h), pid);
            var stack = new List<KeyValuePair<IntPtr, uint>> { P(11, 700), P(22, 500), P(33, 500) };
            var none = new List<KeyValuePair<IntPtr, uint>>();
            Check(Native.PickTaskbar(stack, 500) == new IntPtr(22), "another program's taskbar window is first in line: the shell's own is picked");
            Check(Native.PickTaskbar(stack, 900) == IntPtr.Zero, "none of them is the shell's: none is picked, never someone else's");
            Check(Native.PickTaskbar(none, 500) == IntPtr.Zero && Native.PickTaskbar(stack, 0) == IntPtr.Zero, "no taskbar window, or no shell right now: none");
            Check(Native.FirstIsForeign(stack, 500), "first in line is another program's: foreign");
            Check(!Native.FirstIsForeign(new List<KeyValuePair<IntPtr, uint>> { P(22, 500), P(11, 700) }, 500) && !Native.FirstIsForeign(none, 500), "the shell's own first, or none at all: not foreign");
            Check(!Native.FirstIsForeign(stack, 0), "no shell right now (sign-in, the shell restarting): nothing is called foreign");
            var real = Native.TaskbarWindows();   // reads this PC's real taskbar; changes nothing
            IntPtr tb = Native.Taskbar();
            Check(real.Count == 0 || Native.ShellPid() == 0 || tb != IntPtr.Zero, "on this PC there are taskbar windows and a shell: one of them is the shell's own");
            Check(tb == IntPtr.Zero || (Native.ClassName(tb) == "Shell_TrayWnd" && Native.PidOf(tb) == Native.ShellPid()), "…and that is the one found");
            Check(Native.SecondaryTaskbars().All(h => Native.PidOf(h) == Native.ShellPid()), "…and so is every other screen's");
            RECT bar = Rc(0, 1032, 1920, 1080);
            Check(LayoutMath.TaskbarUsable(true, true, bar), "a taskbar that is there and showing: the strip can sit on it");
            Check(!LayoutMath.TaskbarUsable(true, false, bar) && !LayoutMath.TaskbarUsable(false, true, bar) && !LayoutMath.TaskbarUsable(true, true, Rc(0, 0, 0, 0)) && !LayoutMath.TaskbarUsable(true, true, Rc(0, 0, 100, 100)),
                  "hidden by another program, gone, empty, or not the shape of a taskbar: the strip stays out of sight");
        }

        static void TestBarSwitch()
        {
            Group("the new bar's switch: per PC, off by default");
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Check(BarSwitch.DefaultDir.StartsWith(local, StringComparison.OrdinalIgnoreCase) && !BarSwitch.DefaultDir.StartsWith(Host.AppDir, StringComparison.OrdinalIgnoreCase),
                  "its folder is this PC's own, not the app's folder (which two PCs may share)");
            Check(BarSwitch.Dir != BarSwitch.DefaultDir, "the self-test never uses the real folder");
            Check(!BarSwitch.IsOn, "a PC that never turned it on: off");
            Check(BarSwitch.Set(true) && BarSwitch.IsOn && File.Exists(Path.Combine(BarSwitch.Dir, "newbar.on")), "on: one small file in that folder");
            Check(BarSwitch.Set(true) && BarSwitch.IsOn, "on twice is still on");
            Check(BarSwitch.Set(false) && !BarSwitch.IsOn && BarSwitch.Set(false), "off, and off twice");
            Check(BarSwitch.TakeNotice() == null, "no reason waiting");
            BarSwitch.LeaveNotice("why it stopped");
            Check(BarSwitch.TakeNotice() == "why it stopped" && BarSwitch.TakeNotice() == null, "a reason left for the next start is read once");
            string realDir = BarSwitch.Dir;
            string blocker = Path.Combine(realDir, "a-file"); File.WriteAllText(blocker, "");
            BarSwitch.Dir = Path.Combine(blocker, "under-a-file");
            Check(!BarSwitch.Set(true) && !BarSwitch.IsOn, "the folder cannot be made: it says so and stays off");
            BarSwitch.LeaveNotice("x");
            Check(BarSwitch.TakeNotice() == null, "…and a reason that cannot be written is simply lost, nothing throws");
            BarSwitch.Dir = realDir; File.Delete(blocker);
            Check(!BarRules.IsWindows11(new Version(10, 0, 19045)) && BarRules.IsWindows11(new Version(10, 0, 22000)) && BarRules.IsWindows11(new Version(10, 0, 26300)), "Windows 11 starts at build 22000");

            Group("what a start does about the taskbar");
            Check(BarRules.AtStart(false, true, false, false) == BarStart.Strip && BarRules.AtStart(false, true, false, true) == BarStart.Strip, "off, nothing hidden: today's strip");
            Check(BarRules.AtStart(false, true, true, false) == BarStart.GiveBackThenStrip, "off, but the note says we hid the taskbar (a crash, a power cut): give it back first");
            Check(BarRules.AtStart(false, true, true, true) == BarStart.GiveBackThenStrip, "…whoever is first in line: what we hid, we give back");
            Check(BarRules.AtStart(true, true, false, false) == BarStart.TakeOver && BarRules.AtStart(true, true, true, false) == BarStart.TakeOver, "on: take over, with or without the note");
            Check(BarRules.AtStart(true, true, false, true) == BarStart.RefuseForeign && BarRules.AtStart(true, true, true, true) == BarStart.RefuseForeign, "on, but another program's taskbar is first: refuse");
            Check(BarRules.AtStart(true, false, false, false) == BarStart.Strip && BarRules.AtStart(true, false, true, false) == BarStart.GiveBackThenStrip, "on, but not Windows 11: as if it were off");
        }

        static void TestBarLayout()
        {
            Group("the new bar's layout: anchors, pushing, a full bar");
            Func<Anchor, double, double, TileAsk> T = (a, x, w) => new TileAsk { Anchor = a, X = x, Width = w };              // has a place
            Func<Anchor, int, double, TileAsk> U = (a, rank, w) => new TileAsk { Anchor = a, X = double.NaN, Width = w, Rank = rank };   // no place yet
            Func<TileAsk, TileAsk> K = t => { t.Keep = true; return t; };
            Func<TileAsk[], string> at = t => string.Join(",", BarLayout.Place(t, 1000).Select(v => double.IsNaN(v) ? "-" : v.ToString("0", CultureInfo.InvariantCulture)));
            Check(BarLayout.Place(new TileAsk[0], 1000).Length == 0, "no tiles");
            Check(at(new[] { T(Anchor.Left, 8, 100) }) == "8" && at(new[] { T(Anchor.Left, 0, 100) }) == "8" && at(new[] { U(Anchor.Left, 0, 100) }) == "8", "held left: at its place, never inside the margin; with no place, at the start");
            Check(at(new[] { U(Anchor.Left, 1, 120), U(Anchor.Left, 0, 100) }) == "116,8", "tiles nobody has placed: side by side from the left, in their starting order");
            Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 300, 80) }) == "8,300", "with room, each stays where it was put");
            Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 50, 80) }) == "8,116", "a neighbour in the way is pushed to the right");
            Check(at(new[] { T(Anchor.Left, 40, 100), T(Anchor.Left, 116, 120) }) == "40,148", "a tile nudged to the right pushes its neighbour; they do not swap");
            Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 116, 120), T(Anchor.Left, 3, 60) }) == "76,184,8", "dropped at the very start: it goes first and the others move over");
            Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 116, 120), T(Anchor.Left, 100, 60) }) == "8,184,116", "dropped onto a tile: it lands after it, before the next");
            Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 116, 120), T(Anchor.Left, 500, 60) }) == "8,116,500", "dropped in open space: nothing else moves");
            Check(at(new[] { U(Anchor.Left, 0, 100), U(Anchor.Left, 1, 120), T(Anchor.Left, 300, 60) }) == "368,476,300", "tiles that turn up later come after the placed ones of their group, in their starting order");
            Check(at(new[] { T(Anchor.Right, 8, 100) }) == "892" && at(new[] { T(Anchor.Right, 0, 100) }) == "892", "held right: counted from the right end");
            Check(at(new[] { T(Anchor.Right, 8, 100), T(Anchor.Right, 20, 50) }) == "892,834", "…and pushed to the left");
            Check(at(new[] { U(Anchor.Right, 3, 80), U(Anchor.Right, 0, 10), U(Anchor.Right, 1, 70) }) == "816,982,904", "…in their starting order, counted from the right end");
            Check(at(new[] { T(Anchor.Center, 1, 200), T(Anchor.Center, 0, 40) }) == "424,376" && at(new[] { U(Anchor.Center, 0, 40) }) == "480", "held in the centre: one row in their order, centred together");
            Check(at(new[] { T(Anchor.Center, 480, 40), T(Anchor.Center, 600, 60) }) == "446,494" && at(new[] { T(Anchor.Center, 480, 40), T(Anchor.Center, 300, 60) }) == "514,446", "dropped right or left of a centre tile: it joins the row on that side");
            Check(at(new[] { U(Anchor.Center, 0, 40), T(Anchor.Center, 600, 60) }) == "514,446", "…and a centre tile that turns up later goes to the end of the row");
            Check(at(new[] { T(Anchor.Left, 8, 400), T(Anchor.Center, 0, 40), T(Anchor.Center, 1, 200) }) == "8,416,464", "a long left group pushes the centre row to the right");
            Check(at(new[] { T(Anchor.Right, 8, 400), T(Anchor.Center, 0, 40), T(Anchor.Center, 1, 200) }) == "592,336,384", "a long right group pushes it to the left");
            Check(at(new[] { T(Anchor.Left, 8, 300), T(Anchor.Left, 500, 300), T(Anchor.Right, 8, 300) }) == "8,316,692", "no room as placed: the gaps go first, nothing is left out");
            Check(at(new[] { T(Anchor.Left, 950, 100) }) == "8", "a place past the end of the bar: brought back in");
            Check(at(new[] { T(Anchor.Left, 8, 400), T(Anchor.Right, 8, 400), K(T(Anchor.Center, 0, 40)), K(T(Anchor.Center, 1, 200)) }) == "8,-,416,464", "still no room: the last tile that may go is left out; Start and the clock never are");
            Check(at(new[] { T(Anchor.Left, 8, 600), T(Anchor.Left, 9, 600), T(Anchor.Left, 10, 600) }) == "8,-,-", "…one after another, from the end");
            Check(at(new[] { K(T(Anchor.Left, 8, 600)), K(T(Anchor.Left, 9, 600)) }) == "8,616", "only tiles that must stay: they stay, even past the edge");
            Check(at(new[] { T(Anchor.Left, -50, 100), T(Anchor.Left, double.PositiveInfinity, 100) }) == "8,116" && at(new[] { T(Anchor.Left, 8, double.NaN) }) == "8", "a place or a width that is no number: counted as 0, nothing throws");
            var rnd = new Random(20261229);
            string odd = null;
            for (int round = 0; round < 5000 && odd == null; round++)
            {
                var ts = Enumerable.Range(0, rnd.Next(1, 9)).Select(i => rnd.Next(3) == 0 ? U((Anchor)rnd.Next(3), rnd.Next(4), rnd.Next(10, 400)) : T((Anchor)rnd.Next(3), rnd.Next(-50, 2000), rnd.Next(10, 400))).ToArray();
                double w = rnd.Next(60, 1800) + rnd.Next(4) / 7.0;   // 125 % and 175 % scaling give widths with a fraction
                var pos = BarLayout.Place(ts, w);
                var on = Enumerable.Range(0, ts.Length).Where(i => !double.IsNaN(pos[i])).OrderBy(i => pos[i]).ToList();
                bool apart = Enumerable.Range(1, Math.Max(0, on.Count - 1)).All(k => pos[on[k]] >= pos[on[k - 1]] + ts[on[k - 1]].Width + BarLayout.Gap - 1e-6);
                bool inside = on.All(i => pos[i] >= BarLayout.Margin - 1e-6 && pos[i] + ts[i].Width <= w - BarLayout.Margin + 1e-6);
                bool groups = on.Zip(on.Skip(1), (i, j) => ts[i].Anchor <= ts[j].Anchor).All(x => x);
                bool needed = on.Count == ts.Length || ts.Sum(t => t.Width + BarLayout.Gap) + BarLayout.Margin > w + 1e-6;
                if (!apart || !inside || !groups || !needed) odd = "round " + round + ": bar " + w + ", " + string.Join(" ", ts.Select((t, i) => t.Anchor + "/" + t.X + "/" + t.Width + "@" + pos[i]));
            }
            Check(odd == null, "5000 random bars: never overlapping, inside both ends, left before centre before right, and none left out while all would fit" + (odd == null ? "" : " (" + odd + ")"));
            Check(double.IsNaN(BarLayout.Place(new[] { T(Anchor.Left, 8, 100) }, 0)[0]) && double.IsNaN(BarLayout.Place(new[] { T(Anchor.Left, 8, 100) }, double.NaN)[0]), "a bar with no width yet: nothing is placed");
            Check(BarLayout.AnchorAt(299, 900) == Anchor.Left && BarLayout.AnchorAt(300, 900) == Anchor.Center && BarLayout.AnchorAt(600, 900) == Anchor.Center && BarLayout.AnchorAt(601, 900) == Anchor.Right, "dropped in the left third, the middle, the right third");
            Check(BarLayout.XFor(Anchor.Left, 120, 50, 1000) == 120 && BarLayout.XFor(Anchor.Right, 800, 50, 1000) == 150 && BarLayout.XFor(Anchor.Center, 430, 50, 1000) == 430, "what is remembered for a drop");
            Check(at(new[] { T(Anchor.Right, BarLayout.XFor(Anchor.Right, 800, 50, 1000), 50) }) == "800", "a tile dropped at the right comes back where it was dropped");
        }

        /// <summary>A widget made only for the new bar.</summary>
        class BarFake : Fake
        {
            public BarFake(string id, string plugin, int order, double width) : base(id, plugin, order, width) { }
            public override bool BarOnly { get { return true; } }
        }

        static Host NewBarHost(params Widget[] ws)
        {
            var h = new Host(new Config(null), true, ws, true) { AutoSchedule = false };
            h.Start();
            return h;
        }

        static void TestBarHost()
        {
            Group("bar mode: today's widgets as tiles");
            string B = "\\\\.\\DISPLAY2";
            var cfg = new Config(null);
            Func<bool, Host> make = barMode =>
            {
                var ws = new Widget[] { new Fake("weather.now", "weather", 1, 100), new Fake("system.cpu", "system", 2, 120), new Fake("spotify.now", "spotify", 3, 80),
                                        new Fake("x.one", "x", 4, 60), new BarFake("only.one", "only", 5, 30) };
                var n = new Host(cfg, true, ws, barMode) { AutoSchedule = false };
                n.Start(); n.AddTestBar(B, 1920, -1920);
                foreach (var w in n.Widgets.ToList()) if (!(w is HandleWidget)) n.UpdateNow(w);
                return n;
            };
            var strip = make(false);
            Check(strip.Widgets.All(w => w.Id != "only.one"), "a widget made for the new bar is not in today's strip");
            strip.MoveToBar(Sec(strip, "x"), strip.Bars[1], null);               // in today's strip the owner keeps "x" on the other screen
            Func<object> stripX = () => cfg.Get("layout", "section:weather", "x");
            object stripWas = stripX();

            var h = make(true);
            var bar = h.Bars[0]; var left = h.Bars[1];
            SectionView a = Sec(h, "weather"), b = Sec(h, "system"), c = Sec(h, "spotify"), d = Sec(h, "x"), o = Sec(h, "only");
            var onlyW = (Fake)o.Widgets[0];
            Func<string, object> placeOf = plugin => cfg.Get("layout", "section:bar:" + plugin, "x");
            Func<List<string>> noRoom = () =>      // the entries under the menu's "no room" heading for the main screen
            {
                var l = h.LastMenu.Select(m => m.Label ?? "").ToList();
                int i = l.IndexOf("NO ROOM ON THE MAIN MONITOR FOR");
                return i < 0 ? new List<string>() : l.Skip(i + 1).TakeWhile(t => t != "").ToList();
            };
            Check(bar.H == Host.TileHeight && left.H == Host.TileHeight, "a tile is 40 high inside the 48 bar");
            Check(a.Left == 8 && b.Left == 8 + a.Width + 8 && o.Left == b.Left + b.Width + 8, "starting order on the left: weather, system, then the rest");
            Check(Math.Abs(c.Left + c.Width - (bar.W - 8)) < 0.01 && c.Anchor == Anchor.Right, "music starts at the right end");
            Check(h.BarOf(d) == left && d.Left == 8, "a widget of today's starts on the screen it is on now");
            Check(placeOf("weather") == null && Equals(stripX(), stripWas), "nothing is remembered until the owner puts a tile somewhere; the strip's places are untouched");
            o.Press(o.Left + 5, onlyW); o.MoveTo(bar.W / 2); o.Release(false);
            Check(o.Anchor == Anchor.Center && Math.Abs(o.Left + o.Width / 2 - bar.W / 2) < 1 && o.X.HasValue, "dropped in the middle: held in the centre, centred, and remembered");
            Check(a.Left == 8 && b.Left == 8 + a.Width + 8 && placeOf("weather") == null, "the group it left stays as it was, with nothing remembered");
            o.Press(o.Left + 5, onlyW); o.MoveTo(bar.W + 500); o.Release(false);
            Check(o.Anchor == Anchor.Right && Math.Abs(o.Left + o.Width - (bar.W - 8)) < 0.01 && Math.Abs(c.Left + c.Width - (o.Left - 8)) < 0.01, "dropped at the right end: it takes the end, and music moves over");
            Check(placeOf("spotify") != null && onlyW.Clicks == 0, "the tile it landed beside remembers its place too; a drag is never a click");
            double was = o.Left, musicWas = c.Left, full = bar.W, tight = 8 + a.Width + 8 + b.Width + 8;
            h.Relayout();
            Check(Math.Abs(o.Left - was) < 0.01 && Math.Abs(c.Left - musicWas) < 0.01, "laid out again: nothing moves");
            h.SetTestEdge(bar, Edge.Bottom, Host.TileHeight, tight);
            Check(Shown(a) && Shown(b) && !Shown(c) && !Shown(o) && h.LeftOut(bar).Count == 2, "a bar with room for two: the last tiles are left out");
            Check(NoOverlap(h) && a.Left >= 8 && b.Left + b.Width <= tight - 8 + 0.01, "…nothing overlaps, nothing runs off either end");
            h.ShowMenu(a.Widgets[0]);
            Check(noRoom().SequenceEqual(new[] { "Item spotify.now", "Item only.one" }), "…and the menu says which, and why");
            h.CloseMenu(false);
            h.ShowMenu(d.Widgets[0]);
            Check(noRoom().Count == 2, "…from a tile on the other screen too");
            h.CloseMenu(false);
            h.SetTestEdge(bar, Edge.Bottom, Host.TileHeight, full);
            h.ShowMenu(a.Widgets[0]);
            Check(Shown(o) && Shown(c) && h.LeftOut(bar).Count == 0 && Math.Abs(o.Left - was) < 0.01 && noRoom().Count == 0, "room again: each is back where it was, and the menu says nothing");
            h.CloseMenu(false);
            h.MoveToBar(d, bar, null);                                            // the menu's "Move to main monitor"
            Check(h.BarOf(d) == bar && d.Monitor == null, "moved to the main screen in the new bar");
            var h2 = make(true);
            Check(h2.BarOf(Sec(h2, "x")) == h2.Bars[0] && Sec(make(false), "x").Monitor == B, "…it is still there after a restart, and today's strip still has it on the other screen");
            int ix = h.Sections.IndexOf(d);
            h.HandleMouse(HookAction.LeftDown, ix, (int)d.Left + 10, 1050);
            h.HandleMouse(HookAction.Move, ix, (int)d.Left + 40, 1050);
            h.HandleMouse(HookAction.Move, ix, -1000, 1050);                      // the pointer is on the other screen now
            Check(d.Dragging && h.BarOf(d) == left, "dragged onto the other screen: the tile is on that bar right away");
            h.HandleMouse(HookAction.LeftUp, ix, -1000, 1050);
            Check(h.BarOf(d) == left && d.Anchor == Anchor.Center && d.X.HasValue && NoOverlap(h), "…and let go in its middle: it lives there now, held in the centre");
            var layout = new Dictionary<string, object> { { "section:bar:weather", new Dictionary<string, object> { { "x", 8.0 }, { "anchor", "right" }, { "monitor", B } } } };
            var cleaned = (Dictionary<string, object>)Config.WithoutPlaces(layout)["section:bar:weather"];
            Check(!cleaned.ContainsKey("x") && !cleaned.ContainsKey("monitor"), "a layout copied for another PC loses the bar's places and screens (the existing rule, unchanged)");
            cfg.Set("layout", "section:bar:weather", "anchor", "right");          // all such a copy leaves behind
            h.Relayout();
            Check(a.Anchor == Anchor.Left && a.Left == 8, "an anchor without a place means nothing: the tile is at its starting place");
            h.ResetLayout();
            Check(o.Anchor == Anchor.Left && c.Anchor == Anchor.Right && !o.X.HasValue && h.BarOf(d) == left && NoOverlap(h), "Reset layout: every tile back at its starting place and screen");
            Check(Equals(stripX(), stripWas) && Sec(make(false), "x").Monitor == B, "back to today's strip: everything where it was");

            Group("bar mode: a tile that is only visiting");
            var va = new Fake("va.one", "va", 1, 100); var vb = new Fake("vb.one", "vb", 2, 60);
            var v = NewBarHost(va, vb);
            var away = v.AddTestBar(B, 1920, -1920);
            v.UpdateNow(va); v.UpdateNow(vb);
            v.MoveToBar(Sec(v, "vb"), away, 300);
            double? vbX = Sec(v, "vb").X;
            v.Bars.Remove(away); v.Relayout();
            Check(v.BarOf(Sec(v, "vb")) == v.Bars[0] && Shown(Sec(v, "vb")) && NoOverlap(v), "its screen is gone: it shows on the main one meanwhile");
            Sec(v, "va").Press(Sec(v, "va").Left + 10, va); Sec(v, "va").MoveTo(298);   // just left of the visitor, so it is pushed
            Sec(v, "va").Release(false);
            Check(Sec(v, "va").X == 288 && Sec(v, "vb").Left > 300 && Sec(v, "vb").X == vbX && NoOverlap(v), "a drop beside it is remembered for the tile dropped, not for the visitor");
            v.AddTestBar(B, 1920, -1920);
            Check(v.BarOf(Sec(v, "vb")).Device == B && Math.Abs(Sec(v, "vb").Left - 300) < 0.01, "…so it is back in its place when its screen returns");

        }

        static void TestBarDrops()
        {
            string B = "\\\\.\\DISPLAY2";
            Group("bar mode: a drop saves only what the drop did");
            var ta = new Fake("ta.one", "ta", 1, 100); var tb = new Fake("tb.one", "tb", 2, 100); var tc = new Fake("tc.one", "tc", 3, 60); var tm = new Fake("tm.one", "tm", 4, 80);
            var t = NewBarHost(tm, tc, tb, ta);                                   // made in the wrong order on purpose
            var away = t.AddTestBar(B, 1920, -1920);
            foreach (var w in new[] { ta, tb, tc, tm }) t.UpdateNow(w);
            SectionView sa = Sec(t, "ta"), sb = Sec(t, "tb"), sc = Sec(t, "tc"), sm = Sec(t, "tm");
            t.MoveToBar(sm, away, 8);
            Action<SectionView, double> drop = (s, x) => { s.Press(s.Left + 5, s.Widgets[0]); s.MoveTo(x + 5); s.Release(false); };
            drop(sc, 300);
            double bPlace = sb.Left;
            Check(sa.Left < sb.Left && sb.Left < sc.Left && sb.X == bPlace, "a drop at the end of the row: the others remember where they stand");
            t.Bars.Remove(away); t.Relayout();
            Check(sm.Left > sa.Left && sb.Left > bPlace, "a visitor pushes a tile aside");
            drop(sc, 420);
            Check(sb.X == bPlace, "…a drop meanwhile does not save where the visitor pushed it");
            t.AddTestBar(B, 1920, -1920); t.Relayout();
            Check(sb.Left == bPlace && sc.X.HasValue && NoOverlap(t), "…so when the visitor goes home there is no hole");

            foreach (string plugin in new[] { "ta", "tb", "tc" }) t.Config.Set("layout", "section:bar:" + plugin, "x", null);
            t.Relayout();
            double aStart = sa.Left;
            var handleTile = t.Sections.First(s => s.Widgets[0] is HandleWidget);
            ((HandleWidget)handleTile.Widgets[0]).Visible = true; t.Relayout();
            Check(sa.Left > aStart, "the menu button stands first while an update waits");
            drop(sc, 420);
            ((HandleWidget)handleTile.Widgets[0]).Visible = false; t.Relayout();
            Check(sa.Left == aStart, "…a drop meanwhile does not save the room it took");

            var fa = new Fake("fa.one", "fa", 1, 100); var fb = new Fake("fb.one", "fb", 2, 100); var fc = new Fake("fc.one", "fc", 3, 500);
            var f = NewBarHost(fa, fb, fc);
            foreach (var w in new[] { fa, fb, fc }) f.UpdateNow(w);
            SectionView xa = Sec(f, "fa"), xb = Sec(f, "fb"), xc = Sec(f, "fc");
            foreach (var p in new[] { Tuple.Create(xa, 8.0), Tuple.Create(xc, 200.0), Tuple.Create(xb, 720.0) }) { p.Item1.Anchor = Anchor.Left; p.Item1.X = p.Item2; }
            double roomy = f.Bars[0].W;
            f.SetTestEdge(f.Bars[0], Edge.Bottom, Host.TileHeight, 700);
            Check(!Shown(xc) && xb.Left < 200, "a full bar: the gaps are closed and one tile is left out");
            drop(xa, 25);
            f.SetTestEdge(f.Bars[0], Edge.Bottom, Host.TileHeight, roomy);
            Check(xa.Left < xc.Left && xc.Left < xb.Left && NoOverlap(f), "…a drop there keeps the order, with the left-out tile where it belongs");
            f.SetTestEdge(f.Bars[0], Edge.Bottom, Host.TileHeight, 700);
            drop(xa, 160);
            Check(xb.Left < xa.Left, "…a tile dropped behind another on a full bar stays behind it");
            f.SetTestEdge(f.Bars[0], Edge.Bottom, Host.TileHeight, roomy);
            Check(xc.Left < xb.Left && xb.Left < xa.Left && NoOverlap(f), "…also when there is room again");

            Group("bar mode: places do not creep");
            Func<string, int, double, Fake> mk = (n, order, width) => new Fake(n + ".one", n, order, width);
            Func<Host, string, double> placeOf = (h, n) => Sec(h, n).X ?? double.NaN;
            Action<Host, Anchor, string, double> put = (h, an, n, x) => { Sec(h, n).Anchor = an; Sec(h, n).X = x; };
            Func<Widget[], Host> bar = ws => { var h = NewBarHost(ws); foreach (var w in ws) h.UpdateNow(w); return h; };

            var w1 = bar(new Widget[] { mk("p", 1, 100), mk("q", 2, 100), mk("r", 3, 60) });
            double q0 = Sec(w1, "q").Left;
            drop(Sec(w1, "p"), 450);
            Check(Sec(w1, "q").Left == q0 && Sec(w1, "r").Left > q0, "a tile dragged out of the row: the others stay where they stand");

            foreach (Anchor side in new[] { Anchor.Left, Anchor.Right })
            {
                w1 = bar(new Widget[] { mk("p", 1, 150), mk("q", 2, 100), mk("r", 3, 60) });
                put(w1, side, "p", 8); put(w1, side, "q", 116); put(w1, side, "r", 400); w1.Relayout();   // "p" is wider just now than when "q" was placed
                double r0 = Sec(w1, "r").Left;
                drop(Sec(w1, "r"), side == Anchor.Left ? r0 + 100 : r0 - 100);
                Check(placeOf(w1, "p") == 8 && placeOf(w1, "q") == 116 && placeOf(w1, "r") == 500, "a neighbour that is wide just now: its push is not saved (" + side + ")");
            }

            w1 = bar(new Widget[] { mk("p", 1, 40), mk("q", 2, 300), mk("r", 3, 60), mk("s", 4, 400) });
            put(w1, Anchor.Center, "p", 900); put(w1, Anchor.Center, "q", 948); put(w1, Anchor.Center, "r", 1256);
            ((Fake)Sec(w1, "r").Widgets[0]).IsReady = false; w1.Relayout();
            for (int i = 0; i < 3; i++)
            {
                drop(Sec(w1, "p"), Sec(w1, "q").Left + 200); Check(Sec(w1, "q").Left < Sec(w1, "p").Left, "centre: dropped behind, it stands behind");
                drop(Sec(w1, "q"), Sec(w1, "p").Left + 10); Check(Sec(w1, "p").Left < Sec(w1, "q").Left && Sec(w1, "q").Anchor == Anchor.Center, "…and the other way round");
            }
            drop(Sec(w1, "s"), Sec(w1, "q").Left - 10);
            Check(Sec(w1, "p").Left < Sec(w1, "s").Left && Sec(w1, "s").Left < Sec(w1, "q").Left, "…a wide one dropped between them stands between them");
            ((Fake)Sec(w1, "r").Widgets[0]).IsReady = true; w1.Relayout();
            Check(Sec(w1, "r").Left > Sec(w1, "p").Left && Sec(w1, "r").Left > Sec(w1, "q").Left, "…and the hidden tile that was last comes back last");

            w1 = bar(new Widget[] { mk("p", 1, 100), mk("q", 2, 100), mk("r", 3, 100), mk("z", 4, 100) });
            put(w1, Anchor.Left, "p", 8); put(w1, Anchor.Left, "q", 300); put(w1, Anchor.Left, "r", 600); put(w1, Anchor.Right, "z", 8);
            double wide = w1.Bars[0].W;
            w1.SetTestEdge(w1.Bars[0], Edge.Bottom, Host.TileHeight, 700);
            for (int i = 0; i < 3; i++) { drop(Sec(w1, "p"), 120); drop(Sec(w1, "q"), 120); }
            Check(placeOf(w1, "p") < 320 && placeOf(w1, "q") < 320 && placeOf(w1, "r") == 600 && Sec(w1, "p").Left < Sec(w1, "q").Left && Sec(w1, "q").Left < Sec(w1, "r").Left,
                  "a full bar: swapping two tiles again and again does not send them down the bar");
            w1.SetTestEdge(w1.Bars[0], Edge.Bottom, Host.TileHeight, wide);

            w1 = bar(new Widget[] { mk("p", 1, 100), mk("v", 2, 80) });
            var gone = w1.AddTestBar(B, 1920, -1920);
            w1.MoveToBar(Sec(w1, "v"), gone, 300); w1.Bars.Remove(gone); w1.Relayout();
            drop(Sec(w1, "v"), 0);
            Check(Sec(w1, "v").Left < Sec(w1, "p").Left, "a visitor can be dropped in front");
            drop(Sec(w1, "v"), 200);
            Check(Sec(w1, "p").Left == 8 && Sec(w1, "v").Left == 200, "…and behind a tile that was never placed");
            drop(Sec(w1, "v"), 0);
            w1.AddTestBar(B, 1920, -1920); w1.Relayout();
            Check(Sec(w1, "p").Left == 8, "…and leaves no hole when it goes home");

            w1 = bar(new Widget[] { mk("p", 1, 100), mk("q", 2, 60) });
            var dots = w1.Sections.First(s => s.Widgets[0] is HandleWidget);
            ((HandleWidget)dots.Widgets[0]).Visible = true; w1.Relayout();
            drop(Sec(w1, "q"), 420);
            Check(dots.Left == 8 && dots.Left < Sec(w1, "p").Left, "the menu button stays first after a drop");
            drop(dots, 40);
            ((HandleWidget)dots.Widgets[0]).Visible = false; w1.Relayout();
            Check(Sec(w1, "p").Left == 8, "…and dropped itself, it leaves no hole when it goes");

            var lateOne = mk("n", 2, 100); lateOne.IsReady = false;
            w1 = bar(new Widget[] { mk("p", 1, 100), lateOne, mk("q", 3, 100), mk("s", 4, 100) });
            var moved = Sec(w1, "s");
            moved.Press(moved.Left + 5, moved.Widgets[0]); moved.MoveTo(605);
            lateOne.IsReady = true; w1.UpdateNow(lateOne);
            moved.Release(false);
            Check(moved.Left == 600 && placeOf(w1, "s") == 600 && placeOf(w1, "q") > 0 && Shown(Sec(w1, "n")) && NoOverlap(w1), "a tile that comes up during a drag does not undo the drop");

            w1 = bar(new Widget[] { mk("q", 1, 150), mk("r", 2, 100), mk("s", 3, 100) });
            put(w1, Anchor.Left, "q", 300); put(w1, Anchor.Left, "r", 408); w1.Relayout();   // "q" is wider just now than when "r" was placed
            drop(Sec(w1, "s"), 0);
            Check(placeOf(w1, "s") == 8 && placeOf(w1, "q") == 300 && placeOf(w1, "r") == 408, "a drop in front that reaches nobody moves nobody's place");

            foreach (Anchor side in new[] { Anchor.Left, Anchor.Right })
            {
                w1 = bar(new Widget[] { mk("p", 1, 100), mk("s", 2, 100) });
                put(w1, side, "p", 8); put(w1, side, "s", 400); w1.Relayout();
                double over = Sec(w1, "p").Left + (side == Anchor.Left ? 40 : -40);
                drop(Sec(w1, "s"), over);
                double landed = Sec(w1, "s").Left;
                drop(Sec(w1, "p"), side == Anchor.Left ? 450 : w1.Bars[0].W - 600);
                Check(landed != over && Sec(w1, "s").Left == landed, "dropped partly over its neighbour: it remembers where it landed, also when that one leaves (" + side + ")");
            }

            w1 = bar(new Widget[] { mk("p", 1, 100), mk("q", 3, 100) });
            var added = mk("n", 2, 100); w1.AddWidget(added); w1.UpdateNow(added);
            Check(Sec(w1, "p").Left < Sec(w1, "n").Left && Sec(w1, "n").Left < Sec(w1, "q").Left, "a tile made while running stands where it would after a restart");

            Group("bar mode: a tile dropped remembers its screen");
            var keepCfg = new Config(null);
            Func<bool, Host> makeOne = barMode =>
            {
                var n = new Host(keepCfg, true, new Widget[] { new Fake("ka.one", "ka", 1, 100), new Fake("kb.one", "kb", 2, 100) }, barMode) { AutoSchedule = false };
                n.Start(); n.AddTestBar(B, 1920, -1920);
                foreach (var w in n.Widgets.ToList()) if (!(w is HandleWidget)) n.UpdateNow(w);
                return n;
            };
            var today = makeOne(false); today.MoveToBar(Sec(today, "ka"), today.Bars[1], null);
            var k = makeOne(true);
            Check(k.BarOf(Sec(k, "ka")) == k.Bars[1], "it starts on the screen today's strip has it on");
            drop(Sec(k, "ka"), 1000);
            today = makeOne(false); today.MoveToBar(Sec(today, "ka"), today.Bars[0], null);
            k = makeOne(true);
            Check(k.BarOf(Sec(k, "ka")) == k.Bars[1] && Sec(k, "ka").X.HasValue, "dropped there in the new bar, it stays there whatever today's strip does later");

            Group("bar mode: the menu button");
            var late = new Fake("late.one", "late", 1, 100) { IsReady = false };
            var e = NewBarHost(late);
            Sec(e, "late").X = 300;
            double delay = Host.HandleDelaySeconds;
            Host.HandleDelaySeconds = -1;   // 0 would need the clock to have moved since the start
            try { e.SetEnabled(late, true); } finally { Host.HandleDelaySeconds = delay; }
            Check(e.Sections.First(s => s.Widgets[0] is HandleWidget).HasVisible, "a tile that has a place but nothing to show yet does not count: the menu can be reached");
            late.IsReady = true; e.UpdateNow(late); e.SetEnabled(late, true);
            Check(!e.Sections.First(s => s.Widgets[0] is HandleWidget).HasVisible, "…once it shows, the button goes");
        }

        /// <summary>A per-screen tile with a fixed width.</summary>
        class FakeCopy : PerScreenWidget
        {
            readonly double width;
            public FakeCopy(string kind, int copy, double width) : base(kind, copy) { this.width = width; }
            public override string Title { get { return "Item " + Kind; } }
            protected override FrameworkElement CreateView() { return new Border { Width = width, Height = 20 }; }
        }

        static void TestPerScreen()
        {
            Group("a tile on every screen: which copy goes where");
            string B = "\\\\.\\DISPLAY2", C = "\\\\.\\DISPLAY3"; string[] nn;
            Func<string[], string[], string> run = (screens, names) => string.Join(",", PerScreen.Assign(screens, names, out nn)) + " | " + string.Join(",", nn.Select(n => n ?? "main"));
            Check(run(new string[] { null }, new string[0]) == "1 | main", "one screen, nothing yet: the first copy, on the main screen");
            Check(run(new string[] { null, B }, new string[0]) == "1,2 | main," + B, "two screens: a copy each");
            Check(run(new string[] { null, B }, new string[] { null, null }) == "1,2 | main," + B, "a layout from another PC (no screens named): the second copy takes the other screen");
            Check(run(new string[] { null }, new string[] { null, B }) == "1 | main," + B, "its screen is gone: the copy is kept, and still names it");
            Check(run(new string[] { null, B }, new string[] { null, B }) == "1,2 | main," + B, "…so it is back in place when the screen returns");
            Check(run(new string[] { null, C }, new string[] { null, B }) == "1,2 | main," + C, "the screen comes back under another name, or the main display changed: the left-over copy takes it");
            Check(run(new string[] { null, B }, new string[] { null, B, B }) == "1,2 | main," + B + "," + B, "two copies name one screen: the lower number has it, the other waits");
            Check(run(new string[] { null, B, C }, new string[] { null, B }) == "1,2,3 | main," + B + "," + C, "a third screen: a new copy only now");
            Check(PerScreen.KindOf("clock#2") == "clock" && PerScreen.KindOf("weather") == "weather", "the kind of a copy");

            Group("a tile on every screen: in the host");
            var kinds = PerScreen.Kinds.ToList();                                  // the real kinds stay out of this check
            PerScreen.Kinds.Clear();
            PerScreen.Kinds.Add(new PerScreenKind { Kind = "tk", Make = n => new FakeCopy("tk", n, 50) });
            try
            {
                var once = new Fake("a.one", "a", 1, 100);
                var h = NewBarHost(once); h.UpdateNow(once); h.SyncCopies();
                Check(h.Sections.Count(s => s.Plugin.StartsWith("tk#")) == 1 && h.BarOf(Sec(h, "tk#1")) == h.Bars[0] && Shown(Sec(h, "tk#1")), "one screen: one copy, on it, showing");
                var left = h.AddTestBar(B, 1920, -1920); h.SyncCopies();
                Check(h.BarOf(Sec(h, "tk#2")) == left && h.Config.GetNum("layout", "tk", "copies") == 2, "a second screen gets a copy of its own");
                Func<Widget, List<string>> menuOf = w => { h.ShowMenu(w); return h.LastMenu.Select(m => m.Label ?? "").ToList(); };
                var c2 = Sec(h, "tk#2");
                Check(!menuOf(c2.Widgets[0]).Any(t => t.StartsWith("Move to")) && menuOf(once).Any(t => t.StartsWith("Move to")), "a copy cannot be sent to another screen; a tile that exists once can");
                Check(menuOf(once).Count(t => t == "Item tk") == 1, "the menu's list names it once");
                h.CloseMenu(false);
                h.MoveToBar(c2, h.Bars[0], null);
                Check(!h.CanLeaveScreen(c2) && h.CanLeaveScreen(Sec(h, "a")) && h.BarOf(c2) == left, "…nor by any other way of moving a tile");
                int i2 = h.Sections.IndexOf(c2);
                h.HandleMouse(HookAction.LeftDown, i2, -1920 + (int)c2.Left + 10, 1050);
                h.HandleMouse(HookAction.Move, i2, -1920 + (int)c2.Left + 40, 1050);
                h.HandleMouse(HookAction.Move, i2, 500, 1050);                    // the pointer is on the main screen now
                Check(c2.Dragging && h.BarOf(c2) == left, "dragged onto the other screen: the copy stays on its own bar");
                h.HandleMouse(HookAction.LeftUp, i2, 500, 1050);
                Check(h.BarOf(c2) == left && c2.Anchor == Anchor.Right && c2.Left + c2.Width <= left.W - 8 + 0.01, "…and is dropped at the end of it");
                double keep = c2.Left;
                h.MoveToBar(Sec(h, "a"), left, null);
                h.Bars.Remove(left); h.SyncCopies(); h.Relayout();
                Check(h.Sections.All(s => s.Plugin != "tk#2") && h.Config.GetNum("layout", "section:bar:tk#2", "x") != null, "its screen goes away: the copy is not shown, its place is kept");
                Check(h.BarOf(Sec(h, "a")) == h.Bars[0] && Shown(Sec(h, "a")), "…and a tile that exists once shows on the main screen until its own is back");
                left = h.AddTestBar(B, 1920, -1920); h.SyncCopies();
                Check(Math.Abs(Sec(h, "tk#2").Left - keep) < 0.01 && h.BarOf(Sec(h, "a")) == left, "the screen comes back: both are where they were left");
                h.SetTestEdge(left, Edge.Bottom, Host.TileHeight, 30);
                Check(Shown(Sec(h, "tk#2")) && !Shown(Sec(h, "a")) && h.LeftOut(left).Count == 1, "a bar with no room at all: the per-screen tile stays, the other is left out");
                h.SetTestEdge(left, Edge.Bottom, Host.TileHeight, 1920);
                h.SetEnabled(Sec(h, "tk#1").Widgets[0], false);
                Check(!Shown(Sec(h, "tk#1")) && !Shown(Sec(h, "tk#2")), "switched off once: off on every screen");
                h.SetEnabled(Sec(h, "tk#1").Widgets[0], true);
                h.ResetLayout();
                Check(h.BarOf(Sec(h, "tk#2")) == left && h.BarOf(Sec(h, "tk#1")) == h.Bars[0], "Reset layout: each copy stays on its own screen");
                Check(h.Sections.Count(s => s.Plugin.StartsWith("tk#")) == 2, "…and nothing doubles up");
                var before = h.Sections.ToList();
                h.SyncCopies();
                Check(h.Sections.SequenceEqual(before), "asked again with nothing changed: nothing is remade");

                h.SetEnabled(once, false);
                h.SetEnabled(Sec(h, "tk#2").Widgets[0], false);
                Check(h.IsItemEnabled(Sec(h, "tk#1").Widgets[0]) && h.IsItemEnabled(Sec(h, "tk#2").Widgets[0]), "the last thing on the bar cannot be switched off, and two copies count as one thing");
                h.SetEnabled(once, true);

                h.Config.Set("layout", "section:bar:tk#2", "x", 500);
                string spare = h.Config.NewProfile("Spare");
                h.Config.Set("layout", "tk", "copies", null);           // a profile from before there were copies
                h.Config.Set("layout", "section:bar:tk#2", "monitor", null);
                h.ReloadLayout();
                Check(h.Sections.Count(s => s.Plugin.StartsWith("tk#")) == 2 && h.BarOf(Sec(h, "tk#1")) == h.Bars[0] && h.BarOf(Sec(h, "tk#2")) == left, "a profile that knows no copies: every screen still has exactly one");
                Check(h.SwitchProfile(spare) && h.BarOf(Sec(h, "tk#2")) == left && Sec(h, "tk#2").X == 500, "…and switching to one that does puts each in its place");

                PerScreen.Kinds[0].MainOnly = true; h.SyncCopies();
                Check(h.Sections.Count(s => s.Plugin.StartsWith("tk#")) == 1 && h.BarOf(Sec(h, "tk#1")) == h.Bars[0], "a tile for the main screen only: no copy elsewhere");
                PerScreen.Kinds[0].MainOnly = false; h.SyncCopies();

                var page = new SettingsView(h); page.Show(SettingsView.WidgetsPage);
                Check(ByTag<UiToggle>(page.Root, "show:tk#1") != null && ByTag<UiToggle>(page.Root, "show:tk#2") == null && ByTag<UiToggle>(page.Root, "show:a.one") != null, "Settings lists it once too");
                h.Bars.Remove(left); h.SyncCopies();
                var nameless = h.AddTestBar("", 1920, 2560); h.SyncCopies();
                Check(h.Config.GetNum("layout", "tk", "copies") == 2 && h.BarOf(Sec(h, "tk#1")) == h.Bars[0] && h.Sections.Count(s => s.Plugin.StartsWith("tk#")) == 1,
                      "a screen Windows gives no name: no copy for it (its name could never be remembered, and the settings would be written over and over)");
                h.Bars.Remove(nameless);
                h.ResetLayout();
                Check(h.Config.GetNum("layout", "section:bar:tk#2", "x") == null, "Reset layout also resets the copy whose screen is off just now");
            }
            finally { PerScreen.Kinds.Clear(); PerScreen.Kinds.AddRange(kinds); }
        }
    }
}
