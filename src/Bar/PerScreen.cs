// Tiles that every screen has a copy of (Start, the clock). Each copy is a widget and a tile of its own, so it has its own
// place; its number is only a name, and the screen it is on is its tile's "monitor" value.
using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskbarWidgets
{
    public abstract class PerScreenWidget : Widget
    {
        public readonly string Kind;
        public readonly int Copy;   // from 1
        protected PerScreenWidget(string kind, int copy) { Kind = kind; Copy = copy; }
        public override string Id { get { return Kind + "#" + Copy; } }
        public override string Plugin { get { return Id; } }
        public override bool BarOnly { get { return true; } }
    }

    public class PerScreenKind
    {
        public string Kind;
        public Func<int, PerScreenWidget> Make;
        /// <summary>Only the main screen has one.</summary>
        public bool MainOnly;
    }

    public static class PerScreen
    {
        public static readonly List<PerScreenKind> Kinds = new List<PerScreenKind>();
        public const int MaxCopies = 32;   // a damaged settings file could ask for any number

        /// <summary>"clock#2" gives "clock"; anything else is its own kind.</summary>
        public static string KindOf(string pluginOrId)
        {
            int i = pluginOrId.IndexOf('#');
            return i < 0 ? pluginOrId : pluginOrId.Substring(0, i);
        }

        /// <summary>Which copy each screen shows. A copy keeps the screen it names; a screen without one takes a copy left
        /// over (its own screen is gone, or a lower number has it); a new copy is made only when none is left over. A copy
        /// still left over is not shown, and keeps the name of its screen for when that comes back.</summary>
        /// <param name="screens">The main one first, as null.</param>
        /// <param name="names">The screen each copy names (null = the main one); copy 1 first.</param>
        /// <param name="newNames">The same afterwards, new copies included.</param>
        public static int[] Assign(IList<string> screens, IList<string> names, out string[] newNames)
        {
            var now = names.ToList();
            var copyOn = new int[screens.Count];   // 0 = none yet
            var free = new List<int>();
            for (int copy = 1; copy <= now.Count; copy++)
            {
                int at = screens.IndexOf(now[copy - 1]);
                if (at >= 0 && copyOn[at] == 0) copyOn[at] = copy;
                else free.Add(copy);
            }
            for (int s = 0; s < screens.Count; s++)
            {
                if (copyOn[s] != 0) continue;
                if (free.Count > 0) { copyOn[s] = free[0]; free.RemoveAt(0); now[copyOn[s] - 1] = screens[s]; }
                else { now.Add(screens[s]); copyOn[s] = now.Count; }
            }
            newNames = now.ToArray();
            return copyOn;
        }
    }
}
