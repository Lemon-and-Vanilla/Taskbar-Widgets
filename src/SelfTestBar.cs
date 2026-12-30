// The new bar's checks (see docs/superpowers/plans). Same rules as SelfTest.cs, and one more: no window here ever
// has the real taskbar's class name, or it would catch the tray of the PC the test runs on.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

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
    }
}
