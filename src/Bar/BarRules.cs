// The new bar's pure rules, kept apart so they can be tested.
using System;

namespace TaskbarWidgets
{
    /// <summary>What a start of the program does about the taskbar.</summary>
    public enum BarStart { Strip, GiveBackThenStrip, TakeOver, RefuseForeign }

    public static class BarRules
    {
        /// <summary>The glass and the rounded corners need Windows 11, which starts at build 22000.</summary>
        public static bool IsWindows11(Version v) { return v.Major > 10 || (v.Major == 10 && v.Build >= 22000); }

        /// <param name="weHidIt">The note says we hid Windows' taskbar and never gave it back (a crash, a power cut).</param>
        /// <param name="foreignFirst">Another program's taskbar window is first in line.</param>
        public static BarStart AtStart(bool switchOn, bool windows11, bool weHidIt, bool foreignFirst)
        {
            if (!switchOn || !windows11) return weHidIt ? BarStart.GiveBackThenStrip : BarStart.Strip;
            return foreignFirst ? BarStart.RefuseForeign : BarStart.TakeOver;
        }
    }
}
