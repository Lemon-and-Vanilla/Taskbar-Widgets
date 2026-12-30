// The new bar's checks (see docs/superpowers/plans). Same rules as SelfTest.cs, and one more: no window here ever
// has the real taskbar's class name, or it would catch the tray of the PC the test runs on.
using System;
using System.Collections.Generic;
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
    }
}
