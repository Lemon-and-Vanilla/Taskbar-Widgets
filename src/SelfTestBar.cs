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
                double w = rnd.Next(60, 1800);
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
