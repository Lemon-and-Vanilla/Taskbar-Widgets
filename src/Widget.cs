// The widget API: subclass Widget in a .cs file under src\Widgets and run build.cmd.
// Every non-abstract Widget subclass is picked up automatically.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskbarWidgets
{
    public abstract class Widget
    {
        /// <summary>Set by the host before anything else is called.</summary>
        public Host Host;

        /// <summary>Unique, e.g. "weather.wind". Saved settings are keyed by it.</summary>
        public abstract string Id { get; }
        /// <summary>Name shown in the right-click menu.</summary>
        public abstract string Title { get; }
        /// <summary>Widgets with the same plugin name share one taskbar section and settings.</summary>
        public abstract string Plugin { get; }
        /// <summary>Order of sections / items when first placed (lower = further left).</summary>
        public virtual int Order { get { return 100; } }
        /// <summary>Seconds between Update() calls.</summary>
        public virtual double IntervalSeconds { get { return 60; } }
        /// <summary>Widgets with the same key share one pop-up.</summary>
        public virtual string PanelKey { get { return Id; } }
        /// <summary>Made only for the new bar: today's strip leaves it out.</summary>
        public virtual bool BarOnly { get { return false; } }
        /// <summary>Space on each side of this item inside its section.</summary>
        public virtual double ItemPadding { get { return SectionView.ItemPad; } }
        /// <summary>Width of this widget's pop-up content (0 = the host's default).</summary>
        public virtual double PanelWidth { get { return 0; } }
        /// <summary>False until there is something real to show (delays first placement).</summary>
        public virtual bool Ready { get { return true; } }

        /// <summary>Set false to drop off the taskbar (e.g. the app it mirrors isn't running).</summary>
        public volatile bool Visible = true;
        /// <summary>Set by Update(): false when nothing changed, so an open pop-up isn't rebuilt.</summary>
        public volatile bool Changed = true;

        /// <summary>Background thread: fetch / compute. Never touch UI elements here.</summary>
        public virtual void Update() { }
        /// <summary>UI thread, called once: build what sits on the taskbar.</summary>
        protected abstract FrameworkElement CreateView();
        /// <summary>UI thread, after each Update(): push new data into the view.</summary>
        public virtual void Refresh() { }
        /// <summary>UI thread: usually Host.TogglePanel(this).</summary>
        public virtual void OnClick() { }
        /// <summary>UI thread: fill the pop-up.</summary>
        public virtual void BuildPanel(PanelBuilder p) { }
        /// <summary>Extra right-click entries.</summary>
        public virtual List<MenuEntry> MenuItems() { return new List<MenuEntry>(); }
        /// <summary>UI thread: the whole bar faded out (taskbar hidden) or back in. Pause animations here.</summary>
        public virtual void OnBarShownChanged(bool shown) { }
        /// <summary>"Refresh now" was chosen: drop caches so the next Update() refetches.</summary>
        public virtual void ForceRefresh() { }

        /// <summary>Set by the host before the view is made: the item sits on a side (left / right) taskbar, so
        /// <see cref="CreateView"/> should build a narrow, stacked version (about 44 px wide).</summary>
        public bool Vertical { get; internal set; }

        /// <summary>Host: forget the view (the taskbar turned sideways or back), so the next one is made fresh.</summary>
        internal void ResetView() { view = null; }

        FrameworkElement view;
        public FrameworkElement View
        {
            get
            {
                if (view == null)
                {
                    try { view = CreateView(); }
                    catch (Exception e) { Log.Error(Id + ".CreateView", e); }
                    if (view == null) view = Theme.Text("⚠", Theme.Dim, 10, false, true);
                }
                return view;
            }
        }
    }

    public class MenuEntry
    {
        public string Label;
        public Action Action;
        public bool IsHeader, IsSeparator;
        public bool? Checked;

        public static MenuEntry Item(string label, Action action) { return new MenuEntry { Label = label, Action = action }; }
        public static MenuEntry Check(string label, bool on, Action action) { return new MenuEntry { Label = label, Action = action, Checked = on }; }
        public static MenuEntry Header(string label) { return new MenuEntry { Label = label, IsHeader = true }; }
        public static MenuEntry Separator() { return new MenuEntry { IsSeparator = true }; }
    }

    /// <summary>Helper for building pop-ups with a consistent look.</summary>
    public class PanelBuilder
    {
        public readonly StackPanel Root = new StackPanel();
        public readonly double Width;

        public PanelBuilder(double width) { Width = width; Root.Width = width; }

        public void Add(UIElement e) { Root.Children.Add(e); }

        /// <param name="color">Only for a section whose state matters (overdue work, an active alert).</param>
        public void Head(string text, Brush color = null)
        {
            var t = Lumen.Overline(text, color);
            t.Margin = new Thickness(0, 16, 0, 4);
            Root.Children.Add(t);
        }

        public void Line(string text, Brush color = null, double pt = 10, bool bold = false)
        {
            var t = Lumen.Text(text, color ?? Lumen.Ink, pt, bold);
            t.TextWrapping = TextWrapping.Wrap;
            Root.Children.Add(t);
        }

        /// <summary>Label / value pairs in two columns: Table("Wind", "NE 5 mph", "Gusts", "11 mph", ...).</summary>
        public void Table(params string[] labelValuePairs) { TableN(2, labelValuePairs); }

        /// <summary>Label / value pairs, <paramref name="columns"/> pairs per row (filled left to right).</summary>
        public Grid TableN(int columns, params string[] labelValuePairs)
        {
            columns = Math.Max(1, columns);
            labelValuePairs = labelValuePairs ?? new string[0];
            var g = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            for (int c = 0; c < columns * 2; c++)
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = c % 2 == 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            int n = labelValuePairs.Length / 2;
            for (int i = 0; i < n; i++)
            {
                int row = i / columns, col = (i % columns) * 2;
                while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = Lumen.Text(labelValuePairs[i * 2], Lumen.Muted, 9);
                k.Margin = new Thickness(0, 1, 8, 1);
                var v = Lumen.Text(labelValuePairs[i * 2 + 1], Lumen.Ink, 10);
                v.Margin = new Thickness(0, 1, 14, 1);
                v.TextTrimming = TextTrimming.CharacterEllipsis;
                System.Windows.Controls.Grid.SetRow(k, row); System.Windows.Controls.Grid.SetColumn(k, col);
                System.Windows.Controls.Grid.SetRow(v, row); System.Windows.Controls.Grid.SetColumn(v, col + 1);
                g.Children.Add(k); g.Children.Add(v);
            }
            Root.Children.Add(g);
            return g;
        }
    }

    /// <summary>Pure layout maths, kept separate so it can be tested.</summary>
    public static class LayoutMath
    {
        /// <summary>Given where each section wants to be and how wide it is, return where each goes:
        /// in order of wanted position, never overlapping (at least <paramref name="gap"/> apart) and
        /// inside [0, total] whenever they fit at all.</summary>
        public static double[] Place(double[] want, double[] width, double total, double gap)
        {
            int n = want.Length;
            var pos = new double[n];
            if (n == 0) return pos;
            var order = Enumerable.Range(0, n).OrderBy(i => Clean(want[i])).ThenBy(i => i).ToArray();
            double right = 0;
            for (int k = 0; k < n; k++)
            {
                int i = order[k];
                double x = Math.Max(0, Clean(want[i]));
                if (k > 0) x = Math.Max(x, right + gap);
                pos[i] = x;
                right = x + Math.Max(0, Clean(width[i]));
            }
            double limit = Math.Max(0, Clean(total));
            for (int k = n - 1; k >= 0; k--)
            {
                int i = order[k];
                double w = Math.Max(0, Clean(width[i]));
                if (pos[i] + w > limit) pos[i] = limit - w;
                if (pos[i] < 0) pos[i] = 0;
                limit = pos[i] - gap;
            }
            // if they could not all fit, the backward pass may have stacked the left ones at 0:
            // one more forward pass keeps them from overlapping (they run off the right edge instead)
            right = 0;
            for (int k = 0; k < n; k++)
            {
                int i = order[k];
                if (k > 0 && pos[i] < right + gap) pos[i] = right + gap;
                right = pos[i] + Math.Max(0, Clean(width[i]));
            }
            return pos;
        }

        static double Clean(double v) { return double.IsNaN(v) || double.IsInfinity(v) ? 0 : v; }

        /// <summary>Can the strip sit on this taskbar? One that another program has hidden keeps its rectangle, and the
        /// strip would be drawn over that program's own bar.</summary>
        public static bool TaskbarUsable(bool exists, bool visible, RECT r)
        {
            return exists && visible && r.Height > 0 && r.Width > 0 && Math.Max(r.Width, r.Height) > 2 * Math.Min(r.Width, r.Height);
        }

        /// <summary>Should the bar be hidden? Uses different thresholds for hiding and showing so the
        /// fade runs alongside an auto-hide taskbar's slide without flickering.</summary>
        /// <summary>Is this window (above the taskbar in z-order) a full-screen app hiding that monitor's taskbar?
        /// See-through overlays (Game Bar, GPU / Discord / Steam overlays), tool windows and Windows' own
        /// shell (Start, Task View, alt-tab: the taskbar stays usable under those) don't count.</summary>
        public static bool CoversTaskbar(RECT win, RECT mon, long exStyle, string cls, bool shell)
        {
            if (mon.Right <= mon.Left || mon.Bottom <= mon.Top) return false;
            if (shell) return false;
            if ((exStyle & (Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow") return false;
            return win.Left <= mon.Left && win.Top <= mon.Top && win.Right >= mon.Right && win.Bottom >= mon.Bottom;
        }

        /// <summary>The window found at one point on a taskbar.</summary>
        public struct Hit
        {
            public IntPtr Window;
            public bool TaskbarOrOurs, Shell;
            public long ExStyle;
            public string Class;
            public RECT Rect;
            public uint Pid;
        }

        public const int CoverSamples = 7;

        /// <summary>Is the taskbar covered along its whole length by one full-screen window? <paramref name="hits"/> are the
        /// windows at points spread along it. One point showing the taskbar itself (or Start, a flyout, one of our
        /// own windows, a different window) means it is not: something small on top of a taskbar doesn't hide it.</summary>
        public static bool CoveredAlong(IList<Hit> hits, RECT mon)
        {
            if (hits == null || hits.Count == 0) return false;
            foreach (var h in hits)
            {
                if (h.Window == IntPtr.Zero || h.TaskbarOrOurs || h.Window != hits[0].Window) return false;
                if (!CoversTaskbar(h.Rect, mon, h.ExStyle, h.Class, h.Shell)) return false;
            }
            return true;
        }

        public static bool ShouldHide(bool hiddenNow, bool taskbarOk, int onScreenPx, int taskbarHeightPx, bool fullscreenApp)
        {
            if (!taskbarOk || taskbarHeightPx <= 0 || fullscreenApp) return true;
            return hiddenNow ? onScreenPx <= taskbarHeightPx / 4 : onScreenPx < taskbarHeightPx - 2;
        }
    }
}
