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

        /// <summary>Where a tile goes until the owner puts it somewhere: its group, and its rank there (lower = nearer the
        /// group's end of the bar).</summary>
        public static int FirstPlace(string kind, out Anchor anchor)
        {
            switch (kind)
            {
                case "core": anchor = Anchor.Left; return -1;   // the ⋯ handle
                case "weather": anchor = Anchor.Left; return 0;
                case "system": anchor = Anchor.Left; return 1;
                case "start": anchor = Anchor.Center; return 0;
                case "desktop": anchor = Anchor.Right; return 0;
                case "clock": anchor = Anchor.Right; return 1;
                case "quick": anchor = Anchor.Right; return 2;
                case "spotify": anchor = Anchor.Right; return 3;
                default: anchor = Anchor.Left; return 10;
            }
        }
    }
}
