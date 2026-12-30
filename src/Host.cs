// The host: a transparent layer over the whole taskbar that holds the sections, follows the
// taskbar (fading with it), keeps itself on top of it, and owns the pop-up and the menu.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskbarWidgets
{
    public partial class Host
    {
        public const double SectionGap = 26;      // minimum space between sections (divider sits in the middle)
        public const double DividerMaxGap = 60;   // sections further apart than this get no divider
        public const double FadeSeconds = 0.15;
        public const double PanelWidth = 428;
        public static double HandleDelaySeconds = 8;   // wait this long after start before showing the fallback handle

        public readonly Config Config;
        public readonly bool Headless;
        /// <summary>The new bar: widgets are tiles with places of their own (see Bar\HostBar.cs). Set for the whole run.</summary>
        public readonly bool BarMode;
        public readonly Dispatcher Dispatcher;
        public readonly Canvas Root = new Canvas();   // the main taskbar's bar (Bars[0])
        public readonly List<SectionView> Sections = new List<SectionView>();
        /// <summary>The main taskbar's size (Bars[0]).</summary>
        public double TbW { get { return bars[0].W; } set { bars[0].W = value; } }
        public double TbH { get { return bars[0].H; } set { bars[0].H = value; } }

        /// <summary>One strip per taskbar: the main one, and one on each other monitor that has a taskbar.</summary>
        public class Bar
        {
            public bool Primary;
            public string Device;            // the monitor ("\\.\DISPLAY2"); null for the main taskbar
            public IntPtr Tray;              // the taskbar window it sits on
            public Canvas Root;
            public QuietWindow Win;
            public IntPtr Hwnd;
            public double W = 2560, H = 48, Scale = 1;
            /// <summary>Which side of the monitor the taskbar is on: bottom, top, left or right.</summary>
            public Edge Edge = Edge.Bottom;
            /// <summary>A side taskbar: sections go one under the other.</summary>
            public bool Vertical { get { return Edge == Edge.Left || Edge == Edge.Right; } }
            /// <summary>Its length: across a bottom / top taskbar, down a side one.</summary>
            public double Length { get { return Vertical ? H : W; } }
            /// <summary>Where its tray icons start along it (DIPs); sections stay before them. 0 = no tray.</summary>
            public double TrayLeft;
            /// <summary>Where the app icons are along it (DIPs); new sections are placed around them. 0, 0 = unknown.</summary>
            public double AppStart, AppEnd;
            /// <summary>The room sections may use.</summary>
            public double Usable { get { return TrayLeft > Length / 2 && TrayLeft < Length ? TrayLeft - 8 : Length; } }
            /// <summary>Space between sections (less on a side taskbar, where height is scarce).</summary>
            public double Gap { get { return Tiles ? BarLayout.Gap : Vertical ? 14 : SectionGap; } }
            /// <summary>A bar of the new kind; the tiles it had no room for, in the order they were laid out.</summary>
            public bool Tiles;
            public List<SectionView> NoRoom = new List<SectionView>();
            public RECT Rect, Mon;
            public bool HaveRect, TopDocked, Fullscreen, Hidden = true;
            public DateTime FadeStartedUtc = DateTime.UtcNow;
            public readonly List<Rectangle> Dividers = new List<Rectangle>();
        }

        readonly List<Bar> bars = new List<Bar>();
        public IList<Bar> Bars { get { return bars; } }
        Bar holdBar;
        public bool Verbose;
        public bool AutoSchedule = true;   // tests turn this off and drive updates themselves

        class WState { public int Busy, Pending; public long LastTicks; }   // LastTicks: Mono(), 0 = due now

        static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        /// <summary>A clock that only goes forward (the PC's own clock can be set back: then every widget would wait
        /// until it caught up again). Starts far from 0, so 0 always means "long ago".</summary>
        public static long Mono() { return TimeSpan.TicksPerDay * 3650 + Clock.Elapsed.Ticks; }

        readonly List<Widget> widgets = new List<Widget>();
        readonly Dictionary<Widget, WState> wstate = new Dictionary<Widget, WState>();
        readonly HandleWidget handle = new HandleWidget();
        readonly DateTime startedUtc = DateTime.UtcNow;

        MouseHook mouse;
        int movePending;   // a drag move is already queued for the UI thread
        DispatcherTimer tickTimer, schedTimer;
        long tick;

        // taskbar tracking
        DateTime lastRaiseLogUtc = DateTime.MinValue;

        // pop-up, menu, and holding the taskbar open while either is up
        QuietWindow panel, menu;
        Widget panelWidget;
        string panelKey;
        DateTime transientOpenedUtc = DateTime.MinValue;
        DateTime? menuOutSinceUtc;
        bool holdActive;
        IntPtr holdFg = IntPtr.Zero, lastApp = IntPtr.Zero;

        // test hooks
        public List<MenuEntry> LastMenu;
        public FrameworkElement LastPanelRoot, LastMenuRoot;

        public static string AppDir
        {
            get { return System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); }
        }

        public Host(Config config, bool headless, IEnumerable<Widget> customWidgets = null, bool barMode = false)
        {
            BarMode = barMode;
            Config = config;
            Headless = headless;
            Dispatcher = Dispatcher.CurrentDispatcher;
            bars.Add(new Bar { Primary = true, Root = Root, Hidden = headless ? false : true });
            if (barMode) MakeTileBar(bars[0]);
            Theme.Crisp(Root);
            Root.Width = TbW;
            Root.Height = TbH;

            var found = customWidgets != null ? customWidgets.ToList() : Discover();
            if (!barMode) found.RemoveAll(w => w.BarOnly);
            found.AddRange(CustomStore.Load(config).Select(d => (Widget)new CustomWidget(d)));   // the ones made in Settings
            var seen = new HashSet<string>();
            foreach (var w in found.OrderBy(x => SafeOrder(x)).ThenBy(x => x.Id, StringComparer.Ordinal))
            {
                if (string.IsNullOrEmpty(w.Id) || string.IsNullOrEmpty(w.Plugin) || !seen.Add(w.Id))
                {
                    Log.Write("skipping widget with a missing or duplicate id: " + w.GetType().Name);
                    continue;
                }
                widgets.Add(w);
            }
            widgets.Add(handle);
            widgetSnap = widgets.ToArray();
            handle.Visible = false;
            foreach (var w in widgets)
            {
                w.Host = this;
                wstate[w] = new WState();
            }
            foreach (var group in widgets.GroupBy(w => w.Plugin))
                Sections.Add(new SectionView(this, group.Key, group.ToList()));
            foreach (var s in Sections) { ApplySavedOrder(s); Root.Children.Add(s.Root); }
        }

        // ---- the order of the items inside a section ----------------------------------------
        /// <summary>Put a section's items in the order saved by <see cref="MoveItem"/> (items never moved keep their usual place).</summary>
        void ApplySavedOrder(SectionView s)
        {
            var usual = s.Widgets.OrderBy(x => SafeOrder(x)).ThenBy(x => x.Id, StringComparer.Ordinal).ToList();
            var sorted = usual.Select((w, i) => new { w, i }).OrderBy(x => Config.GetNum("layout", x.w.Id, "pos") ?? x.i).ThenBy(x => x.i).Select(x => x.w).ToList();
            s.Widgets.Clear();
            s.Widgets.AddRange(sorted);
        }

        bool OnBarNow(Widget w) { return IsItemEnabled(w) && w.Visible; }

        /// <summary>Use another profile on this PC: its widgets, places and order take over straight away.</summary>
        public bool SwitchProfile(string name)
        {
            if (name == Config.Profile) return true;
            if (!Config.SwitchProfile(name)) return false;
            Log.Write("profile: now using \"" + name + "\"");
            Config.Save();   // direct: the merge with the other PC's latest has to happen before the layout is drawn
            ReloadLayout();
            return true;
        }

        /// <summary>The layout in the config changed under us (another profile): show it.</summary>
        public void ReloadLayout()
        {
            ClosePanel(false);
            CloseMenu(false);
            SyncCopies();   // another profile may name other screens for them, or know none
            foreach (var s in Sections) ApplySavedOrder(s);
            foreach (var w in widgets.ToList())
            {
                if (w is HandleWidget) continue;
                var item = w;
                var sec = SectionOf(item);
                bool shown = IsItemEnabled(item) && (sec == null || !BarOf(sec).Hidden);
                Try(item.Id + ".OnBarShownChanged", delegate { item.OnBarShownChanged(shown); });
                WState st;
                if (shown && wstate.TryGetValue(item, out st)) Interlocked.Exchange(ref st.LastTicks, 0);
            }
            UpdateHandle();
            Relayout();
            foreach (var w in widgets.ToList()) { var item = w; Try(item.Id + ".Refresh", item.Refresh); }
            Relayout();
            if (!Headless) PublishHitAreas();
            if (schedTimer != null) Try("schedule", Schedule);
        }

        /// <summary>Where the item would go: the index of the neighbour it swaps past, or -1 if it's already at that end.
        /// With <paramref name="visibleOnly"/> it jumps over items that aren't on the bar, so the move can be seen.</summary>
        int MoveTarget(SectionView sec, Widget w, int dir, bool visibleOnly)
        {
            if (sec == null || w is HandleWidget || dir == 0) return -1;
            int j = sec.Widgets.IndexOf(w) + (dir < 0 ? -1 : 1);
            while (visibleOnly && j >= 0 && j < sec.Widgets.Count && !OnBarNow(sec.Widgets[j])) j += dir < 0 ? -1 : 1;
            return j >= 0 && j < sec.Widgets.Count ? j : -1;
        }

        public bool CanMoveItem(Widget w, int dir, bool visibleOnly = true) { return w != null && MoveTarget(SectionOf(w), w, dir, visibleOnly) >= 0; }

        /// <summary>Move an item one place left (dir -1) or right (+1) inside its section, and remember the new order.</summary>
        public bool MoveItem(Widget w, int dir, bool visibleOnly = true)
        {
            if (w == null) return false;
            var sec = SectionOf(w);
            int j = MoveTarget(sec, w, dir, visibleOnly);
            if (j < 0) return false;
            sec.Widgets.Remove(w);
            sec.Widgets.Insert(j, w);
            for (int i = 0; i < sec.Widgets.Count; i++) Config.Set("layout", sec.Widgets[i].Id, "pos", i);
            Config.SaveSoon();   // not on the UI thread: a held file would freeze the bar (the save at quit is direct)
            Relayout();
            // some items draw differently when they come first (spacing): redraw them all in their new places
            foreach (var x in sec.Widgets.ToList()) { var item = x; Try(item.Id + ".Refresh", item.Refresh); }
            Relayout();
            if (!Headless) PublishHitAreas();
            return true;
        }

        static int SafeOrder(Widget w) { try { return w.Order; } catch { return 100; } }

        // ---- widgets made in the Settings window -------------------------------------------
        public IEnumerable<CustomWidget> CustomWidgets { get { return widgets.OfType<CustomWidget>(); } }

        /// <summary>Put a new widget on the bar while running (a section of its own). False if its id is taken.</summary>
        public bool AddWidget(Widget w)
        {
            if (w == null || string.IsNullOrEmpty(w.Id) || string.IsNullOrEmpty(w.Plugin) || widgets.Any(x => x.Id == w.Id)) return false;
            widgets.Insert(Math.Max(0, widgets.IndexOf(handle)), w);
            widgetSnap = widgets.ToArray();
            w.Host = this;
            wstate[w] = new WState();
            var sec = Sections.FirstOrDefault(s => s.Plugin == w.Plugin);
            if (sec != null) sec.Widgets.Add(w);
            else
            {
                sec = new SectionView(this, w.Plugin, new List<Widget> { w });
                Sections.Add(sec);
                Root.Children.Add(sec.Root);
            }
            UpdateHandle();
            Relayout();
            if (!Headless) PublishHitAreas();
            if (schedTimer != null) Try("schedule", Schedule);
            return true;
        }

        /// <summary>Take a widget off the bar for good (its section goes too when it was the only one in it).</summary>
        public void RemoveWidget(Widget w)
        {
            if (w == null || w is HandleWidget || !widgets.Contains(w)) return;
            if (panelWidget == w) ClosePanel(false);
            CloseMenu(false);
            Try(w.Id + ".OnBarShownChanged", delegate { w.OnBarShownChanged(false); });
            var sec = SectionOf(w);
            widgets.Remove(w);
            widgetSnap = widgets.ToArray();
            wstate.Remove(w);
            if (sec != null)
            {
                sec.Widgets.Remove(w);
                if (sec.Widgets.Count == 0)
                {
                    Sections.Remove(sec);
                    var parent = sec.Root.Parent as Panel;
                    if (parent != null) parent.Children.Remove(sec.Root);
                }
            }
            UpdateHandle();
            Relayout();
            if (!Headless) PublishHitAreas();
        }

        /// <summary>Add a custom widget, or change the one with the same id. Saved straight away.</summary>
        public CustomWidget SaveCustom(CustomDef def)
        {
            if (def == null) return null;
            def = def.Clone();
            def.Clean();
            if (def.Id.Length == 0) def.Id = CustomStore.NewId();
            var w = CustomWidgets.FirstOrDefault(x => x.Def.Id == def.Id);
            if (w == null)
            {
                if (CustomWidgets.Count() >= CustomStore.Max || CustomStore.Load(Config).Count >= CustomStore.Max) return null;   // full here, or with the other PC's
                w = new CustomWidget(def);
                if (!AddWidget(w)) return null;
                Log.Write("custom widget added: " + def.Kind);
            }
            else
            {
                w.Apply(def);
                Interlocked.Exchange(ref wstate[w].LastTicks, 0);
                Interlocked.Exchange(ref wstate[w].Pending, 1);   // an update running now is for the old settings: run again after it
                OnUpdated(w, true);
                if (schedTimer != null) Try("schedule", Schedule);
            }
            var saved = w.Def;
            StoreCustom(list =>
            {
                int i = list.FindIndex(d => d.Id == saved.Id);
                if (i >= 0) list[i] = saved; else list.Add(saved);
            });
            return w;
        }

        /// <summary>Change the saved list of custom widgets. Starts from what is saved, with what the other PC saved
        /// brought in first, so a widget added there isn't dropped because this PC hasn't loaded it.</summary>
        void StoreCustom(Action<List<CustomDef>> change)
        {
            Config.Save();   // brings in the other PC's latest changes
            var list = CustomStore.Load(Config);
            change(list);
            CustomStore.Save(Config, list.Take(CustomStore.Max));
        }

        public void DeleteCustom(string defId)
        {
            var w = CustomWidgets.FirstOrDefault(x => x.Def.Id == defId);
            if (w == null) return;
            RemoveWidget(w);
            StoreCustom(list => list.RemoveAll(d => d.Id == defId));
            Log.Write("custom widget removed");
        }

        /// <summary>Self-test: the widget id the Settings window was last asked to open on ("" = none in particular).</summary>
        public string LastSettingsRequest;

        /// <summary>Open the Settings window (on a custom widget's editor when its id is given).</summary>
        public void OpenSettings(string widgetId)
        {
            LastSettingsRequest = widgetId ?? "";
            if (Headless) return;
            ClosePanel(false);
            CloseMenu(false);
            SettingsWindow.Open(this, widgetId);
        }

        static List<Widget> Discover()
        {
            var list = new List<Widget>();
            foreach (var t in Assembly.GetExecutingAssembly().GetTypes())
            {
                if (t.IsAbstract || t.IsNested || !typeof(Widget).IsAssignableFrom(t) || t == typeof(HandleWidget)) continue;
                if (t.GetConstructor(Type.EmptyTypes) == null) continue;
                try { list.Add((Widget)Activator.CreateInstance(t)); }
                catch (Exception e) { Log.Error("creating widget " + t.Name, e); }
            }
            return list;
        }

        // ---- start ---------------------------------------------------------------------
        public void Start()
        {
            foreach (var s in Sections) s.Sync();
            if (!Headless)
            {
                bars[0].Tray = Native.Taskbar();
                OpenWindow(bars[0]);
                RefreshBars();
                SyncCopies();
                mouse = new MouseHook();
                mouse.OnAction = OnHook;
                mouse.Start();
                if (Verbose) InstallTestHook();
                tickTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(40) };
                tickTimer.Tick += delegate { try { Tick(); } catch (Exception e) { Log.Error("tick", e); } };
                tickTimer.Start();
            }
            if (AutoSchedule)
            {
                schedTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
                schedTimer.Tick += delegate { try { Schedule(); } catch (Exception e) { Log.Error("schedule", e); } };
                schedTimer.Start();
                Schedule();
            }
            Relayout();
            Log.Write("started: " + (widgets.Count - 1) + " widgets in " + (Sections.Count - 1) + " sections");
        }

        /// <summary>Verbose mode only: lets a test script open the real pop-up / menu without a mouse.
        /// Message "TaskbarWidgets.Test": wParam 1 = toggle pop-up, 2 = show menu, 3 = close menu,
        /// 4 = write the layout to the log; lParam = which widget (0, 1, 2...).</summary>
        void InstallTestHook()
        {
            uint testMsg = Native.RegisterWindowMessage("TaskbarWidgets.Test");
            var src = HwndSource.FromHwnd(bars[0].Hwnd);
            if (src == null || testMsg == 0) return;
            src.AddHook(delegate(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if ((uint)msg != testMsg) return IntPtr.Zero;
                handled = true;
                int action = wParam.ToInt32(), index = lParam.ToInt32();
                var list = widgets.Where(x => !(x is HandleWidget)).ToList();
                var w = index >= 0 && index < list.Count ? list[index] : null;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    Try("test hook", delegate
                    {
                        if (action == 1 && w != null) OnItemClick(w);
                        else if (action == 2 && w != null) ShowMenu(w);
                        else if (action == 3) CloseMenu(true);
                        else if (action == 4)
                        {
                            Log.Write("layout: " + string.Join("; ", bars.Select(b => (b.Device ?? "main") + " " + b.W + "x" + b.H + " scale " + b.Scale + " hidden=" + b.Hidden + " opacity=" + (b.Win == null ? "-" : b.Win.Opacity.ToString("0.00"))))
                                      + " | " + string.Join("; ", Sections.Select(s => s.Plugin + "@" + (BarOf(s).Device ?? "main") + " x=" + s.X + " left=" + s.Left + " w=" + s.Width + " " + s.Root.Visibility))
                                      + " | panel=" + (panel != null ? panel.Left + "," + panel.Top + " " + panel.ActualWidth + "x" + panel.ActualHeight : "none")
                                      + " menu=" + (menu != null ? menu.Left + "," + menu.Top + " " + menu.ActualWidth + "x" + menu.ActualHeight : "none")
                                      + " hold=" + holdActive);
                        }
                    });
                }));
                return IntPtr.Zero;
            });
        }

        static void ReadScale(Bar b)
        {
            try
            {
                var src = b.Win == null ? null : PresentationSource.FromVisual(b.Win);
                if (src != null && src.CompositionTarget != null)
                {
                    double m = src.CompositionTarget.TransformToDevice.M11;
                    if (m > 0.2 && m < 10) b.Scale = m;
                }
            }
            catch { }
        }

        /// <summary>A click-through window over a bar's taskbar.</summary>
        void OpenWindow(Bar b)
        {
            var made = new QuietWindow { Title = "Taskbar Widgets", Content = b.Root, Opacity = 0 };
            b.Win = made;
            // Owned by the taskbar, the window is closed by Windows if the taskbar goes away (Explorer
            // restarting). Let go of the strip so a new window can show it; RefreshBars makes that window.
            made.Closed += delegate
            {
                made.Content = null;
                if (b.Win != made) return;
                b.Win = null; b.Hwnd = IntPtr.Zero; b.HaveRect = false; b.Hidden = true;
                if (!shuttingDown) Log.Write("the bar's window on " + (b.Device ?? "the main taskbar") + " was closed (Explorer restarting?): it will be made again");
            };
            RECT r;
            if (b.Tray != IntPtr.Zero && Native.GetWindowRect(b.Tray, out r) && r.Width > 0 && r.Height > 0)
            {
                b.Win.Left = r.Left; b.Win.Top = r.Top; b.Win.Width = r.Width; b.Win.Height = r.Height;
            }
            else { b.Win.Left = 0; b.Win.Top = -200; b.Win.Width = 800; b.Win.Height = 48; }
            b.Win.Show();
            b.Hwnd = b.Win.Hwnd;
            Native.AddExStyle(b.Hwnd, Native.WS_EX_TRANSPARENT);  // always click-through: see MouseHook.cs
            if (b.Tray != IntPtr.Zero) Native.SetOwner(b.Hwnd, b.Tray);   // stays above the taskbar even while Start is open
            ReadScale(b);
        }

        /// <summary>Find the taskbars on the other monitors: add a bar for a new one, drop the bar of one that's gone.</summary>
        void RefreshBars()
        {
            if (Headless) return;
            IntPtr main = Native.Taskbar();
            bool changed = false;
            if (main != IntPtr.Zero && main != bars[0].Tray)
            {
                // a new taskbar (Explorer restarted): follow it, and be owned by it
                bars[0].Tray = main; bars[0].HaveRect = false;
                if (bars[0].Win != null) Native.SetOwner(bars[0].Hwnd, main);
            }
            if (main != IntPtr.Zero && bars[0].Win == null)
            {
                OpenWindow(bars[0]);
                Log.Write("bar window on the main taskbar made again");
                changed = true;
            }
            var trays = Native.SecondaryTaskbars();
            for (int i = bars.Count - 1; i >= 1; i--)
            {
                var b = bars[i];
                if (b.Win != null && trays.Contains(b.Tray) && Native.IsWindow(b.Tray)) continue;
                Log.Write("taskbar on " + b.Device + " is gone");
                foreach (var s in Sections) if (s.Root.Parent == b.Root) b.Root.Children.Remove(s.Root);
                if (b.Win != null) Try("closing a bar", b.Win.Close);
                bars.RemoveAt(i);
                changed = true;
            }
            foreach (var t in trays)
            {
                if (bars.Any(b => b.Tray == t)) continue;
                var nb = new Bar { Tray = t, Root = new Canvas(), Device = Native.MonitorDevice(t) };
                Theme.Crisp(nb.Root);
                bars.Add(nb);
                OpenWindow(nb);
                Log.Write("taskbar found on " + nb.Device);
                changed = true;
            }
            // the main bar's own monitor name (so a section moved back there is recognised either way)
            if (bars[0].Tray != IntPtr.Zero) bars[0].Device = Native.MonitorDevice(bars[0].Tray);
            SyncCopies();   // each time, not only when a bar came or went: another PC on the same profile may have named other screens
            if (changed) Relayout();
        }

        /// <summary>Test hook: another monitor's taskbar, without a window. Screen position in physical pixels.</summary>
        public Bar AddTestBar(string device, double width, int screenLeft)
        {
            var b = new Bar { Device = device, Root = new Canvas(), W = width, H = TbH, Tiles = BarMode, Hidden = false, HaveRect = true,
                              Rect = new RECT { Left = screenLeft, Top = 1032, Right = screenLeft + (int)width, Bottom = 1080 },
                              Mon = new RECT { Left = screenLeft, Top = 0, Right = screenLeft + (int)width, Bottom = 1080 } };
            b.Root.Width = width; b.Root.Height = TbH;
            bars.Add(b);
            Relayout();
            return b;
        }

        /// <summary>On the main taskbar only because its own monitor's taskbar isn't there right now.</summary>
        bool IsVisitor(SectionView s)
        {
            string dev = s.Monitor;
            if (dev == null || dev == bars[0].Device) return false;
            return !bars.Any(b => !b.Primary && b.Device == dev);
        }

        /// <summary>The bar a section belongs on: the one on its monitor, or the main one.</summary>
        public Bar BarOf(SectionView s)
        {
            string dev = s == null ? null : s.Monitor;
            if (dev != null)
                foreach (var b in bars) if (!b.Primary && b.Device == dev) return b;
            return bars[0];
        }

        /// <summary>"main monitor", "monitor on the left"...</summary>
        public string BarName(Bar b)
        {
            if (b.Primary) return "main monitor";
            var main = bars[0];
            bool left = b.HaveRect && main.HaveRect ? b.Rect.Left < main.Rect.Left : true;
            var same = bars.Where(x => !x.Primary && (x.HaveRect && main.HaveRect ? x.Rect.Left < main.Rect.Left : true) == left).OrderBy(x => x.Rect.Left).ToList();
            string side = left ? "left" : "right";
            return same.Count > 1 ? "monitor " + (same.IndexOf(b) + 1) + " on the " + side : "monitor on the " + side;
        }

        /// <summary>Put a section on another taskbar (x: where on it, or null for the next free spot).</summary>
        public void MoveToBar(SectionView s, Bar b, double? x)
        {
            if (s == null || b == null || !CanLeaveScreen(s)) return;
            if (BarMode) { MoveTileToBar(s, b, x); return; }
            s.Monitor = b.Primary ? null : b.Device;
            s.SetVertical(b.Vertical);
            s.Sync();
            if (x.HasValue) { s.X = Math.Max(0, Math.Min(x.Value, Math.Max(0, b.Usable - s.Width))); s.Auto = false; }
            else { s.X = null; s.Auto = false; }
            Log.Write("moved " + s.Plugin + " to the " + BarName(b));
            Relayout();
            Config.SaveSoon();   // not on the UI thread: a held file would freeze the bar (the save at quit is direct)
        }

        /// <summary>A section dragged and let go over another monitor's taskbar moves there.
        /// <paramref name="grab"/>: where on the section it was held (DIPs from its left edge).</summary>
        public bool DropOnOtherBar(SectionView s, double grab)
        {
            if (Headless || !CanLeaveScreen(s)) return false;
            POINT p;
            if (!Native.GetCursorPos(out p)) return false;
            var from = BarOf(s);
            foreach (var b in bars)
            {
                if (b == from || b.Hidden || !b.HaveRect || !b.Rect.Contains(p.X, p.Y, 0)) continue;
                MoveToBar(s, b, (b.Vertical ? p.Y - b.Rect.Top : p.X - b.Rect.Left) / b.Scale - grab);
                return true;
            }
            return false;
        }

        static bool OnMonitor(Bar b, int x, int y)
        {
            return b.Mon.Right > b.Mon.Left ? b.Mon.Contains(x, y, 0) : b.Rect.Contains(x, y, 0);
        }

        /// <summary>Mid-drag: the cursor has gone onto another monitor that has a taskbar, so the section hops
        /// onto it right away and keeps following the cursor there (x, y: physical screen pixels).
        /// False if it stays where it is.</summary>
        public bool DragAcross(SectionView s, int x, int y)
        {
            if (s == null || !s.Dragging || !CanLeaveScreen(s)) return false;
            var from = BarOf(s);
            if (from.HaveRect && OnMonitor(from, x, y)) return false;
            foreach (var b in bars)
            {
                if (b == from || b.Hidden || !b.HaveRect || !OnMonitor(b, x, y)) continue;
                double grab = s.Grab((from.Vertical ? from.Rect.Top : from.Rect.Left) / from.Scale);
                s.Monitor = b.Primary ? null : b.Device;
                s.SetVertical(b.Vertical);
                s.Sync();
                PutOnBar(s);
                s.Root.Visibility = Visibility.Visible;
                OnDragStart(s);
                grab = Math.Min(grab, s.Width);   // turned sideways: it may be shorter now
                int along = b.Vertical ? y : x, start = b.Vertical ? b.Rect.Top : b.Rect.Left;
                s.ContinueDrag(along / b.Scale, (along - start) / b.Scale - grab);
                PublishHitAreas();
                return true;
            }
            return false;
        }

        /// <summary>Where a section's bar starts on screen, in DIPs (for drags).</summary>
        public double BarLeftDip(SectionView s) { var b = BarOf(s); return Headless ? 0 : (b.Vertical ? b.Rect.Top : b.Rect.Left) / b.Scale; }

        /// <summary>Test hook: make a bar a side taskbar of this size (DIPs), on the left or right.</summary>
        public void SetTestEdge(Bar b, Edge edge, double thickness, double length)
        {
            b.Edge = edge;
            if (b.Vertical) { b.W = thickness; b.H = length; } else { b.W = length; b.H = thickness; }
            b.Root.Width = b.W; b.Root.Height = b.H;
            Relayout();
        }

        public bool Try(string what, Action a)
        {
            try { a(); return true; }
            catch (Exception e) { Log.Error(what, e); return false; }
        }

        // ---- widgets: updates ------------------------------------------------------------
        public bool IsItemEnabled(Widget w)
        {
            return w is HandleWidget || Config.GetBool("layout", SwitchId(w), "enabled", true);
        }

        public SectionView SectionOf(Widget w) { return Sections.FirstOrDefault(s => s.Widgets.Contains(w)); }
        /// <summary>A copy, safe to loop over from any thread (updates run on pool threads while Settings adds or
        /// removes custom widgets on the UI thread).</summary>
        public IList<Widget> Widgets { get { return widgetSnap ?? (widgetSnap = widgets.ToArray()); } }
        volatile Widget[] widgetSnap;

        void Schedule()
        {
            long now = Mono();
            foreach (var w in widgets)
            {
                if (w is HandleWidget || !IsItemEnabled(w)) continue;
                var st = wstate[w];
                double interval = 60;
                try { interval = w.IntervalSeconds; } catch { }
                if (double.IsNaN(interval) || interval < 0.2) interval = 0.2;
                if (Interlocked.Read(ref st.LastTicks) + (long)(interval * TimeSpan.TicksPerSecond) > now) continue;
                if (Interlocked.CompareExchange(ref st.Busy, 1, 0) != 0) continue;
                Interlocked.Exchange(ref st.Pending, 0);   // this run will see the latest anyway
                RunUpdate(w, st);
            }
            UpdateHandle();
        }

        void RunUpdate(Widget w, WState st)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool changed = false;
                try { w.Update(); changed = w.Changed; }
                catch (Exception e) { Log.Error(w.Id + ".Update", e); }
                finally
                {
                    Interlocked.Exchange(ref st.LastTicks, Mono());
                    Interlocked.Exchange(ref st.Busy, 0);
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            OnUpdated(w, changed);   // this run's answer: a later run may already have reset w.Changed
                            // a request arrived while this update was running: run once more now
                            if (Interlocked.CompareExchange(ref st.Pending, 0, 0) == 1) Try("update request", delegate { Kick(w); });
                        }));
                    }
                    catch { /* shutting down */ }
                }
            });
        }

        /// <summary>Ask for an update of this widget right away, not at its next interval (e.g. its app just
        /// reported a change). Safe from any thread. Several requests in a row become at most one extra update.</summary>
        public void RequestUpdate(Widget w)
        {
            if (w == null) return;
            // the widget list is only touched on the UI thread (a plain Dictionary read while Settings adds a widget
            // can throw, or never return), so look the widget up there
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    WState st;
                    if (!wstate.TryGetValue(w, out st)) return;
                    Interlocked.Exchange(ref st.Pending, 1);
                    Try("update request", delegate { Kick(w); });
                }));
            }
            catch { /* shutting down */ }
        }

        void Kick(Widget w)
        {
            WState st;
            if (!wstate.TryGetValue(w, out st)) return;   // removed meanwhile
            if (!IsItemEnabled(w)) { Interlocked.Exchange(ref st.Pending, 0); return; }
            if (Interlocked.CompareExchange(ref st.Busy, 1, 0) != 0) return;   // running: it re-runs when done (Pending)
            Interlocked.Exchange(ref st.Pending, 0);
            RunUpdate(w, st);
        }

        /// <summary>Test hook: run one widget's Update + Refresh right now on this thread.</summary>
        public void UpdateNow(Widget w)
        {
            try { w.Update(); } catch (Exception e) { Log.Error(w.Id + ".Update", e); }
            OnUpdated(w, w.Changed);
        }

        /// <summary>Test hook: act as if <paramref name="w"/> just finished an update.</summary>
        public void NotifyUpdated(Widget w, bool changed) { w.Changed = changed; OnUpdated(w, changed); }

        void OnUpdated(Widget w, bool changed)
        {
            Try(w.Id + ".Refresh", w.Refresh);
            if (changed)
            {
                // widgets of one plugin often share their data (weather): when one brings in new data,
                // show it in all of them now rather than at each one's next update
                foreach (var other in widgets)
                {
                    if (other == w || other.Plugin != w.Plugin) continue;
                    var o = other;
                    Try(o.Id + ".Refresh", o.Refresh);
                }
            }
            UpdateHandle();
            Relayout();
            // the widget behind the open pop-up left the bar (its app closed): close the pop-up too
            if (panelWidget != null && (!panelWidget.Visible || !IsItemEnabled(panelWidget))) ClosePanel(true);
            if (panelWidget != null && panelKey == SafePanelKey(w) && changed) RebuildPanel();
        }

        static string SafePanelKey(Widget w) { try { return w.PanelKey ?? w.Id; } catch { return w.Id; } }

        public void RefreshNow(string plugin)
        {
            foreach (var w in widgets)
            {
                if (plugin != null && w.Plugin != plugin) continue;
                var ww = w;
                Try(w.Id + ".ForceRefresh", ww.ForceRefresh);
                Interlocked.Exchange(ref wstate[w].LastTicks, 0);
            }
            try { Schedule(); } catch (Exception e) { Log.Error("schedule", e); }
        }

        /// <summary>Run slow work off the UI thread, then (optionally) continue on the UI thread.</summary>
        public void RunInBackground(string what, Action work, Action thenOnUi = null)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { work(); } catch (Exception e) { Log.Error(what, e); }
                if (thenOnUi != null)
                {
                    try { Dispatcher.BeginInvoke(new Action(delegate { Try(what + " (ui)", thenOnUi); })); } catch { }
                }
            });
        }

        // ---- layout ----------------------------------------------------------------------
        void UpdateHandle()
        {
            // a small "⋯" so the menu stays reachable when nothing else is on the bar
            // "on the bar" = already placed, or about to be (has data, just not laid out yet)
            bool anyOther = Sections.Any(s => s.Plugin != handle.Plugin && s.HasVisible && ((!BarMode && s.X.HasValue) || s.Ready));   // a tile shows only once it is ready
            bool update = Updater.Available != null;   // and while an update waits, with a dot, so it gets noticed
            bool want = update || (!anyOther && (DateTime.UtcNow - startedUtc).TotalSeconds > HandleDelaySeconds);
            handle.ShowDot(update);
            if (handle.Visible != want)
            {
                handle.Visible = want;
                Relayout();
            }
        }

        double NextFreeX(SectionView self)
        {
            // A section with a saved spot keeps it reserved even while it's hidden (Spotify paused /
            // not started yet), so a newcomer never lands on top of it. Only sections on the same taskbar count.
            var bar = BarOf(self);
            double right = 12 - bar.Gap;
            foreach (var s in Sections)
            {
                if (s == self || s.Plugin == handle.Plugin || !s.X.HasValue || BarOf(s) != bar) continue;
                double w = s.Placed ? s.Width : (s.LastShownWidth > 0 ? s.LastShownWidth : ReservedWidth);
                right = Math.Max(right, s.X.Value + w);
            }
            double x = right + bar.Gap;
            // would land on the app icons: go past them instead
            if (bar.AppEnd > bar.AppStart && x < bar.AppEnd && x + Math.Max(self.Width, 1) > bar.AppStart) x = Math.Max(x, bar.AppEnd + bar.Gap);
            return x;
        }

        const double ReservedWidth = 250;   // for a hidden section we haven't seen yet this run

        public void Relayout()
        {
            foreach (var s in Sections) s.Sync();
            if (Sections.Any(s => s.Dragging)) return;   // finish the drag first; Release() lays out again
            if (BarMode) { RelayoutTiles(); return; }

            bool changed = false;
            foreach (var s in Sections)
            {
                if (s.HasVisible && !s.X.HasValue && s.Ready)
                {
                    s.X = s.Plugin == handle.Plugin ? 12 : NextFreeX(s);
                    s.Auto = true;
                    changed = true;
                }
            }
            // each section lives on its own taskbar's strip, turned the same way as it
            foreach (var s in Sections)
            {
                if (s.Vertical != BarOf(s).Vertical) { s.SetVertical(BarOf(s).Vertical); s.Sync(); }
                PutOnBar(s);
            }
            bool allReady = Sections.All(s => !s.HasVisible || s.Ready);
            foreach (var bar in bars)
            {
                var placed = Sections.Where(s => s.Placed && BarOf(s) == bar).ToList();
                // sections whose own monitor's taskbar is gone for now (asleep, unplugged, Explorer restarting) are shown
                // here meanwhile; while they are, nothing on this taskbar is saved, so all go back where they were
                bool visitors = placed.Any(s => IsVisitor(s));
                if (!visitors && KeepJoined(placed)) changed = true;
                double[] want = placed.Select(s => s.X.GetValueOrDefault()).ToArray();   // X reads the live config: another thread's merge can clear it between the filter and here
                double[] pos = LayoutMath.Place(want, placed.Select(s => s.Width).ToArray(), bar.Usable, bar.Gap);
                for (int i = 0; i < placed.Count; i++)
                {
                    var s = placed[i];
                    s.SetPos(pos[i]);
                    s.LastShownWidth = s.Width;
                    Panel.SetZIndex(s.Root, 0);
                    s.Root.Visibility = Visibility.Visible;
                    // placed automatically next to a section that has since grown: remember the new spot
                    if (s.Auto && allReady && !visitors && pos[i] > want[i] + 0.5) { s.X = pos[i]; changed = true; }
                }

                // thin gray line between neighbours
                var ordered = Enumerable.Range(0, placed.Count).OrderBy(i => pos[i]).ToList();
                int used = 0;
                for (int k = 1; k < ordered.Count; k++)
                {
                    var a = placed[ordered[k - 1]];
                    double aRight = pos[ordered[k - 1]] + a.Width, bLeft = pos[ordered[k]];
                    double gap = bLeft - aRight;
                    if (gap < 0 || gap > DividerMaxGap) continue;
                    if (used == bar.Dividers.Count)
                    {
                        var d = new Rectangle { Width = 1, Fill = Theme.Divider, IsHitTestVisible = false, SnapsToDevicePixels = true };
                        bar.Dividers.Add(d);
                        bar.Root.Children.Add(d);
                    }
                    var div = bar.Dividers[used++];
                    double mid = Math.Round((aRight + bLeft) / 2);
                    if (bar.Vertical)
                    {
                        // a short line across a side taskbar
                        div.Height = 1; div.Width = Math.Round(bar.W * 0.5);
                        Canvas.SetTop(div, mid);
                        Canvas.SetLeft(div, Math.Round((bar.W - div.Width) / 2));
                    }
                    else
                    {
                        div.Width = 1; div.Height = Math.Round(bar.H * 0.5);
                        Canvas.SetLeft(div, mid);
                        Canvas.SetTop(div, Math.Round((bar.H - div.Height) / 2));
                    }
                    div.Visibility = Visibility.Visible;
                }
                for (int i = used; i < bar.Dividers.Count; i++) bar.Dividers[i].Visibility = Visibility.Collapsed;
            }
            foreach (var s in Sections)
                if (!s.Placed) { s.Root.Visibility = Visibility.Hidden; s.ClearHover(); }
            if (changed) Config.SaveSoon();
        }

        /// <summary>A section's view belongs in its own bar's strip.</summary>
        void PutOnBar(SectionView s)
        {
            var root = BarOf(s).Root;
            if (s.Root.Parent == root) return;
            var old = s.Root.Parent as Panel;
            if (old != null) old.Children.Remove(s.Root);
            root.Children.Add(s.Root);
        }

        /// <summary>Sections joined by a divider stay joined: when one grows or shrinks, the ones joined after it
        /// move by the same amount, keeping the same gap. True if any moved (their new spots are remembered).</summary>
        static bool KeepJoined(List<SectionView> placed)
        {
            var order = placed.Where(s => s.LastShownWidth > 0 && s.Root.Visibility == Visibility.Visible).OrderBy(s => s.Left).ToList();
            double shift = 0;   // how far the current section moves
            bool moved = false;
            for (int k = 1; k < order.Count; k++)
            {
                var a = order[k - 1];
                var b = order[k];
                double gap = b.Left - (a.Left + a.LastShownWidth);
                bool joined = gap >= -0.5 && gap <= DividerMaxGap;
                shift = joined ? shift + (a.Width - a.LastShownWidth) : 0;
                if (Math.Abs(shift) > 0.5)
                {
                    b.X = Math.Max(0, b.Left + shift);
                    moved = true;
                }
            }
            return moved;
        }

        public void OnDragStart(SectionView s)
        {
            foreach (var d in BarOf(s).Dividers) d.Visibility = Visibility.Collapsed;
            Panel.SetZIndex(s.Root, 10);
            CloseMenu(true);
        }

        public void OnItemClick(Widget w)
        {
            CloseMenu(false);
            if (w is HandleWidget) { ShowMenu(w); return; }
            Try(w.Id + ".OnClick", w.OnClick);
        }

        public void SetEnabled(Widget w, bool on)
        {
            if (w is HandleWidget) return;
            if (!on && OnePerSwitch(widgets).Count(x => !(x is HandleWidget) && IsItemEnabled(x)) <= 1 && IsItemEnabled(w))
            {
                Log.Write("kept \"" + w.Title + "\" on: it is the last item enabled");
                return;
            }
            Log.Write((on ? "showing" : "hiding") + " item: " + w.Title);
            Config.Set("layout", SwitchId(w), "enabled", on);
            Config.SaveSoon();   // not on the UI thread: a held file would freeze the bar (the save at quit is direct)
            foreach (var x in widgets.Where(x => SwitchId(x) == SwitchId(w)).ToList())   // just the one, or every copy of a per-screen tile
            {
                var item = x;
                if (on) Interlocked.Exchange(ref wstate[item].LastTicks, 0);
                if (!on && panelWidget == item) ClosePanel(true);
                // turned off: it's no longer on screen, so its animations and live readers stop (turned on: they go again)
                var sec = SectionOf(item);
                bool visibleNow = on && (sec == null || !BarOf(sec).Hidden);
                Try(item.Id + ".OnBarShownChanged", delegate { item.OnBarShownChanged(visibleNow); });
            }
            UpdateHandle();
            Relayout();
            if (on) Try("schedule", Schedule);
        }

        public void ResetLayout()
        {
            if (BarMode) ResetTiles();
            else foreach (var s in Sections) { s.X = null; s.Auto = false; s.Monitor = null; }
            Config.SaveSoon();   // not on the UI thread: a held file would freeze the bar (the save at quit is direct)
            Relayout();
        }

        long lastMouseTicks;   // Mono() of the last mouse event handled (press, move, release)

        /// <summary>A section still "pressed" though no mouse event has come for 5 s: its release never came (let go on
        /// the Ctrl+Alt+Del or UAC screen, or another program's hook ate it). Let go now, or the layout would stay
        /// frozen and the section would follow the mouse. (Not by asking Windows whether the button is down: our own
        /// hook swallows the press, so Windows says "up" through every normal drag.)</summary>
        public void CheckStrayPress(long now = 0)
        {
            if (now == 0) now = Mono();
            var stuck = Sections.FirstOrDefault(s => s.Pressed);
            if (stuck == null || now - lastMouseTicks < 5 * TimeSpan.TicksPerSecond) return;
            Log.Write("a press on " + stuck.Plugin + " never got its release: let go");
            stuck.Release(true);
        }

        // ---- following the taskbars ---------------------------------------------------------
        void Tick()
        {
            tick++;
            if (tick % 50 == 0) RefreshBars();   // a monitor plugged in / out, or "show taskbar on all displays" changed
            if (tick % 50 == 25 && mouse != null) mouse.Watch();   // the click hook still there?
            if (tick % 10 == 3) Try("stray press", delegate { CheckStrayPress(); });
            IntPtr fg = Native.GetForegroundWindow();
            if (tick % 10 == 1)
            {
                // a full-screen window on top of a taskbar hides the widgets on that taskbar only. Checked by asking
                // what is actually on top of each taskbar, so they come back the moment Windows shows the taskbar
                // over a game (Start key), and taskbars on other monitors are never affected.
                bool check = !holdActive && !Native.TaskbarAutoHides();
                foreach (var b in bars)
                {
                    ReadScale(b);
                    string what = null;
                    bool covered = check && b.HaveRect && Native.FullscreenOver(b.Tray, b.Rect, b.Mon, out what);
                    if (covered != b.Fullscreen)
                    {
                        b.Fullscreen = covered;
                        string name = b.Device ?? "the main monitor";
                        Log.Write(covered ? "taskbar on " + name + " is covered by a full-screen window (" + Native.Describe(what) + "): its widgets are hidden"
                                          : "taskbar on " + name + " is showing again: its widgets are back");
                    }
                }
            }
            foreach (var b in bars) Follow(b);

            // focus: remember the app in use, and close pop-ups when another app takes over
            if (!Native.IsOursOrTaskbar(fg))
            {
                lastApp = fg;
                if (holdActive && fg != holdFg) CloseTransient(false, "another app took focus");
            }
            else if (holdActive && fg != IntPtr.Zero && Native.IsTaskbarWindow(fg)) holdFg = IntPtr.Zero;

            PublishHitAreas();
            UpdateHover();
            if (panel != null || menu != null) WatchTransient();
        }

        /// <summary>Keep one bar on top of its taskbar: same place and size, faded out while the taskbar is hidden.</summary>
        void Follow(Bar bar)
        {
            var win = bar.Win;
            if (win == null) return;
            if (!win.IsVisible) { win.Show(); Log.Write("self-check: a bar's window was hidden; shown again"); }

            IntPtr tray = bar.Tray;
            RECT r = new RECT();
            bool ok = LayoutMath.TaskbarUsable(tray != IntPtr.Zero && Native.GetWindowRect(tray, out r), Native.IsWindowVisible(tray), r);
            int onScreen = 0;
            if (ok)
            {
                RECT mon = Native.MonitorRect(tray);
                bool side = r.Height > r.Width;
                // how much of it is on screen, across its thickness (an auto-hidden taskbar slides off the edge)
                onScreen = side ? Math.Min(r.Right, mon.Right) - Math.Max(r.Left, mon.Left) : Math.Min(r.Bottom, mon.Bottom) - Math.Max(r.Top, mon.Top);
                Edge edge = side ? ((r.Left + r.Right) / 2 < (mon.Left + mon.Right) / 2 ? Edge.Left : Edge.Right)
                                 : ((r.Top + r.Bottom) / 2 < (mon.Top + mon.Bottom) / 2 ? Edge.Top : Edge.Bottom);
                bar.TopDocked = edge == Edge.Top;
                bar.Mon = mon;
                if (edge != bar.Edge)
                {
                    Log.Write("taskbar on " + (bar.Device ?? "the main monitor") + " is now at the " + edge.ToString().ToLowerInvariant());
                    bar.Edge = edge;
                    bar.HaveRect = false;   // re-size below, then lay out the new way
                }
                if (tick % 25 == 1 || !bar.HaveRect)
                {
                    // the tray icons and clock: keep sections out of them
                    RECT? area = Native.TrayArea(tray);
                    double tl = area.HasValue ? ((side ? area.Value.Top - r.Top : area.Value.Left - r.Left) / bar.Scale) : 0;
                    if (Math.Abs(tl - bar.TrayLeft) > 0.5) { bar.TrayLeft = tl; Relayout(); }
                    // the app icons: new sections go around them
                    RECT? apps = Native.AppIconArea(tray);
                    bar.AppStart = apps.HasValue ? (side ? apps.Value.Top - r.Top : apps.Value.Left - r.Left) / bar.Scale : 0;
                    bar.AppEnd = apps.HasValue ? (side ? apps.Value.Bottom - r.Top : apps.Value.Right - r.Left) / bar.Scale : 0;
                }
                if (!bar.HaveRect || !r.Same(bar.Rect))
                {
                    bool resized = !bar.HaveRect || r.Width != bar.Rect.Width || r.Height != bar.Rect.Height;
                    bar.Rect = r;
                    bar.HaveRect = true;
                    Native.SetWindowPos(bar.Hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    if (resized)
                    {
                        bar.W = r.Width / bar.Scale;
                        bar.H = r.Height / bar.Scale;
                        bar.Root.Width = bar.W;
                        bar.Root.Height = bar.H;
                        Relayout();
                    }
                }
            }

            bool hide = LayoutMath.ShouldHide(bar.Hidden, ok, onScreen, Math.Min(r.Width, r.Height), bar.Fullscreen);
            if (hide != bar.Hidden)
            {
                bar.Hidden = hide;
                if (Verbose) Log.Write("taskbar on " + (bar.Device ?? "main") + " " + (hide ? "hiding" : "showing") + " (rect " + r + ", fullscreen app: " + bar.Fullscreen + ")");
                var mine = Sections.Where(s => BarOf(s) == bar).ToList();
                if (hide) foreach (var s in mine) { if (s.Pressed) s.Release(true); s.ClearHover(); }
                FadeTo(bar, hide ? 0 : 1);
                foreach (var s in mine)
                    foreach (var w in s.Widgets)
                    {
                        var ww = w;
                        if (!IsItemEnabled(w)) continue;   // turned off: stays stopped when the taskbar comes back
                        Try(w.Id + ".OnBarShownChanged", delegate { ww.OnBarShownChanged(!hide); });
                    }
            }

            if (!bar.Hidden && ok && Native.IsAbove(tray, bar.Hwnd))
            {
                // Windows re-raises the taskbar while it is in use: go straight back on top of it.
                // (The pop-up and menu are owned by a bar's window, so they stay above it.)
                Native.SetWindowPos(bar.Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                if (Verbose && (DateTime.UtcNow - lastRaiseLogUtc).TotalSeconds > 5)
                {
                    lastRaiseLogUtc = DateTime.UtcNow;
                    Log.Write("taskbar was on top of the bar: raised it back");
                }
            }

            if (tick % 25 == 0)
            {
                // opacity stuck part-way (should never happen): put it where it belongs
                double target = bar.Hidden ? 0 : 1;
                if ((DateTime.UtcNow - bar.FadeStartedUtc).TotalSeconds > 1 && Math.Abs(win.Opacity - target) > 0.01)
                {
                    Log.Write("self-check: opacity was stuck at " + win.Opacity.ToString("0.00") + ", reset to " + target);
                    win.BeginAnimation(UIElement.OpacityProperty, null);
                    win.Opacity = target;
                }
            }
        }

        // ---- mouse (from the hook) -------------------------------------------------------------
        HitRect[] hitAreas = new HitRect[0];
        /// <summary>Which section each index in <see cref="hitAreas"/> meant when it was published: a click is queued to
        /// the UI thread, and a section added or removed meanwhile would shift the indexes.</summary>
        volatile SectionView[] hitOwners = new SectionView[0];

        /// <summary>Tell the hook where the sections are, in physical screen pixels.</summary>
        /// <summary>Where a section is on the screen, in physical pixels: the taskbar's own rectangle (physical), plus the
        /// section's spot along it (in WPF units, so times the monitor's scale).</summary>
        public static HitRect HitArea(RECT bar, bool vertical, double scale, double left, double width, int index)
        {
            int start = (vertical ? bar.Top : bar.Left) + (int)Math.Round(left * scale), end = start + (int)Math.Round(width * scale);
            return vertical ? new HitRect { Left = bar.Left, Right = bar.Right, Top = start, Bottom = end, Section = index }
                            : new HitRect { Left = start, Right = end, Top = bar.Top, Bottom = bar.Bottom, Section = index };
        }

        void PublishHitAreas()
        {
            var list = new List<HitRect>();
            for (int i = 0; i < Sections.Count; i++)
            {
                var s = Sections[i];
                var b = BarOf(s);
                if (b.Hidden || !b.HaveRect || b.Win == null || b.Win.Opacity <= 0.5) continue;
                if (!s.Placed || s.Root.Visibility != Visibility.Visible || s.Width <= 0) continue;
                list.Add(HitArea(b.Rect, b.Vertical, b.Scale, s.Left, s.Width, i));
            }
            var arr = list.ToArray();
            hitOwners = Sections.ToArray();
            hitAreas = arr;
            if (mouse != null) mouse.Rects = arr;
        }

        int SectionAt(POINT p)
        {
            foreach (var r in hitAreas) if (r.Contains(p.X, p.Y)) return r.Section;
            return -1;
        }

        /// <summary>Is the cursor on a section (visibly, i.e. with the taskbar under it)?</summary>
        public bool IsOverSection(POINT p) { return SectionAt(p) >= 0 && Native.IsTaskbarAt(p); }

        void UpdateHover()
        {
            POINT p;
            int over = -1;
            if (Native.GetCursorPos(out p)) { over = SectionAt(p); if (over >= 0 && !Native.IsTaskbarAt(p)) over = -1; }
            for (int i = 0; i < Sections.Count; i++) Sections[i].SetHover(i == over);
        }

        /// <summary>Hook thread: queue the event for the UI thread (moves are coalesced).</summary>
        void OnHook(HookAction action, int section, int x, int y)
        {
            if (action == HookAction.Move && Interlocked.Exchange(ref movePending, 1) == 1) return;
            var owners = hitOwners;
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    section = SectionNow(owners, section);
                    if (action == HookAction.Move) Interlocked.Exchange(ref movePending, 0);
                    // a dialog of ours is open (rename, location…): its loop would run this click too, so a menu, Settings
                    // or Quit could start from inside it. Wait until it's closed.
                    if (action != HookAction.Move && System.Windows.Interop.ComponentDispatcher.IsThreadModal)
                    {
                        // but let go of a press made before the dialog opened (no click), or the section would follow the mouse
                        if (action == HookAction.LeftUp && section >= 0 && section < Sections.Count) Try("mouse release", delegate { Sections[section].Release(true); });
                        return;
                    }
                    Try("mouse " + action, delegate { HandleMouse(action, section, x, y); });
                }));
            }
            catch { /* shutting down */ }
        }

        /// <summary>The index, now, of the section the hook meant (-1 if it has gone).</summary>
        public int SectionNow(SectionView[] owners, int section)
        {
            if (section < 0 || owners == null) return section;
            if (section >= owners.Length) return -1;
            return Sections.IndexOf(owners[section]);
        }

        /// <summary>UI thread. Also used by the self-test (x in physical screen pixels).</summary>
        public void HandleMouse(HookAction action, int section, int x, int y)
        {
            lastMouseTicks = Mono();
            if (section < 0 || section >= Sections.Count) return;
            var s = Sections[section];
            var bar = BarOf(s);
            double scale = bar.Scale;
            int along = bar.Vertical ? y : x;   // the position along the taskbar
            if (action == HookAction.Move)
            {
                POINT cur = new POINT();   // use the newest position, not the one this (coalesced) event carried
                bool have = !Headless && Native.GetCursorPos(out cur);
                int cx = have ? cur.X : x, cy = have ? cur.Y : y;
                if (DragAcross(s, cx, cy)) return;   // onto another monitor's taskbar: already under the cursor
                double sx = bar.Vertical ? cy : cx;
                s.MoveTo(sx / scale);
                return;
            }
            double local = (along - (Headless ? 0 : (bar.Vertical ? bar.Rect.Top : bar.Rect.Left))) / scale - s.Left;
            if (action == HookAction.LeftDown) s.Press(along / scale, s.WidgetAtX(local));
            else if (action == HookAction.LeftUp) s.Release(false);
            else if (action == HookAction.RightClick) ShowMenu(s.WidgetAtX(local));
        }

        static void FadeTo(Bar bar, double target)
        {
            bar.FadeStartedUtc = DateTime.UtcNow;
            var anim = new DoubleAnimation(target, new Duration(TimeSpan.FromSeconds(FadeSeconds)));
            bar.Win.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        // ---- pop-up panel ---------------------------------------------------------------------
        public bool PanelOpen { get { return panelWidget != null; } }
        public Widget PanelWidget { get { return panelWidget; } }
        public bool MenuOpen { get { return Headless ? LastMenu != null : menu != null; } }

        /// <summary>Open this widget's pop-up, or close it if it is already open.</summary>
        public void TogglePanel(Widget w)
        {
            if (w == null) return;
            string key = SafePanelKey(w);
            if (panelWidget != null && panelKey == key) { ClosePanel(true); return; }
            if (panel != null) { var old = panel; panel = null; Try("closing pop-up", old.Close); }
            panelWidget = w;
            panelKey = key;
            if (Verbose) Log.Write("opening pop-up: " + key);
            holdBar = BarOf(SectionOf(w));
            RebuildPanel();
            transientOpenedUtc = DateTime.UtcNow;
            BeginHold();
        }

        /// <summary>The widget's own pop-up width when it asks for a sensible one, else the default.</summary>
        public static double WidthFor(Widget w)
        {
            double want = 0;
            try { want = w == null ? 0 : w.PanelWidth; } catch (Exception e) { Log.Error("panel width", e); }
            return double.IsNaN(want) || want < 200 || want > 1200 ? PanelWidth : want;
        }

        FrameworkElement BuildPanelRoot(Widget w)
        {
            var pb = new PanelBuilder(WidthFor(w));
            try { w.BuildPanel(pb); }
            catch (Exception e)
            {
                Log.Error(w.Id + ".BuildPanel", e);
                pb.Root.Children.Clear();
                pb.Line("This pop-up couldn't be built (details are in widget.log).", Lumen.Muted, 9);
            }
            var bar = BarOf(SectionOf(w));
            double maxH = !bar.HaveRect ? 900 : (bar.Vertical ? bar.Mon.Height : bar.Mon.Height - bar.Rect.Height) / bar.Scale - 12;
            return Chrome.Panel(pb.Root, maxH, delegate { ClosePanel(true); });
        }

        void RebuildPanel()
        {
            if (panelWidget == null) return;
            var root = BuildPanelRoot(panelWidget);
            LastPanelRoot = root;
            if (Headless) return;
            var bar = BarOf(SectionOf(panelWidget));
            if (panel != null && panel.Owner != bar.Win) { var old = panel; panel = null; Try("closing pop-up", old.Close); }
            if (panel == null)
            {
                var pw = new QuietWindow { Owner = bar.Win, SizeToContent = SizeToContent.WidthAndHeight };
                // Windows closes it along with its taskbar (a monitor unplugged, Explorer restarting): forget it then too,
                // or the next click on the widget would only "close" it, and full-screen checks would stay paused
                pw.Closed += delegate { if (panel == pw) { panel = null; ClosePanel(false); } };   // already closed: don't close it again
                panel = pw;
            }
            // an open pop-up rebuilt with new data (live scores, a click inside it) stays scrolled where it was
            var oldScroll = Chrome.ScrollOf(panel.Content as FrameworkElement);
            double keepOffset = oldScroll != null ? oldScroll.VerticalOffset : 0;
            panel.Content = root;
            var newScroll = Chrome.ScrollOf(root);
            if (newScroll != null && keepOffset > 0)
                root.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(delegate { newScroll.ScrollToVerticalOffset(keepOffset); }));
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = root.DesiredSize;

            double scale = bar.Scale;
            double monL = bar.Mon.Left / scale, monT = bar.Mon.Top / scale, monR = bar.Mon.Right / scale, monB = bar.Mon.Bottom / scale;
            double tbH = bar.Rect.Height / scale;
            var sec = SectionOf(panelWidget);
            double at = sec != null ? sec.Left + sec.OffsetOf(panelWidget) : 0;   // where the item is along the taskbar
            double x, y;
            if (bar.Vertical)
            {
                // beside a side taskbar, level with the item
                x = bar.Edge == Edge.Left ? bar.Rect.Right / scale + 6 : bar.Rect.Left / scale - 6 - size.Width;
                y = bar.Rect.Top / scale + at;
            }
            else
            {
                x = bar.Rect.Left / scale + at;
                y = bar.TopDocked ? monT + tbH + 6 : monB - tbH - 6 - size.Height;
            }
            x = Math.Max(monL, Math.Min(x, monR - size.Width));
            y = Math.Max(monT, Math.Min(y, monB - size.Height));
            panel.Left = x;
            panel.Top = y;
            if (!panel.IsVisible) panel.Show();
        }

        public void ClosePanel(bool restoreFocus)
        {
            if (panelWidget == null && panel == null) return;
            var old = panel;
            panel = null;
            panelWidget = null;
            panelKey = null;
            LastPanelRoot = null;
            if (old != null) Try("closing pop-up", old.Close);
            EndHold(restoreFocus);
        }

        // ---- right-click menu -----------------------------------------------------------------
        List<MenuEntry> BuildMenu(Widget w)
        {
            var list = new List<MenuEntry>();
            bool isHandle = w is HandleWidget;
            list.Add(MenuEntry.Header(isHandle ? "TASKBAR WIDGETS" : (w.Title ?? w.Id).ToUpperInvariant()));
            if (!isHandle)
            {
                List<MenuEntry> own = null;
                Try(w.Id + ".MenuItems", delegate { own = w.MenuItems(); });
                if (own != null) list.AddRange(own.Where(e => e != null));
                var sec = SectionOf(w);
                if (sec != null && bars.Count > 1 && CanLeaveScreen(sec))
                {
                    var here = BarOf(sec);
                    foreach (var b in bars)
                    {
                        if (b == here) continue;
                        var target = b;
                        list.Add(MenuEntry.Item("Move to " + BarName(b), delegate { MoveToBar(sec, target, null); }));
                    }
                }
                if (sec != null)
                {
                    bool down = sec.Vertical;
                    if (CanMoveItem(w, -1)) list.Add(MenuEntry.Item(down ? "Move up" : "Move left", delegate { MoveItem(w, -1); }));
                    if (CanMoveItem(w, 1)) list.Add(MenuEntry.Item(down ? "Move down" : "Move right", delegate { MoveItem(w, 1); }));
                }
                string plugin = w.Plugin;
                list.Add(MenuEntry.Item("Refresh now", delegate { RefreshNow(plugin); }));
            }
            if (BarMode) AddNoRoom(list);
            list.Add(MenuEntry.Separator());
            list.Add(MenuEntry.Header("SHOW ON TASKBAR"));
            foreach (var x in OnePerSwitch(widgets.Where(x => !(x is HandleWidget))))
            {
                var item = x;
                list.Add(MenuEntry.Check(item.Title ?? item.Id, IsItemEnabled(item), delegate { SetEnabled(item, !IsItemEnabled(item)); }));
            }
            list.Add(MenuEntry.Separator());
            var update = Updater.Available;
            if (update != null)
                list.Add(MenuEntry.Item(Updater.Failed != null ? "Update failed: try again" : "Update to version " + update.Version, Updater.Apply));
            list.Add(MenuEntry.Item("Settings…", delegate { OpenSettings(null); }));
            list.Add(MenuEntry.Item("Reset layout", ResetLayout));
            list.Add(MenuEntry.Check("Start with Windows", Startup.IsOn(), Startup.Toggle));
            list.Add(MenuEntry.Item("Open app folder", delegate { Process.Start(AppDir); }));
            list.Add(MenuEntry.Item("Restart", Program.Restart));
            list.Add(MenuEntry.Item("Quit", Program.Quit));
            return list;
        }

        public void ShowMenu(Widget w)
        {
            if (w == null) return;
            CloseMenuWindow();
            var entries = BuildMenu(w);
            LastMenu = entries;
            var root = Chrome.Menu(entries, PickMenu);
            LastMenuRoot = root;
            if (Headless) return;

            POINT p;
            if (!Native.GetCursorPos(out p)) { p.X = bars[0].Rect.Left; p.Y = bars[0].Rect.Top; }
            var bar = bars.FirstOrDefault(b => b.HaveRect && b.Mon.Contains(p.X, p.Y, 0)) ?? BarOf(SectionOf(w));
            double scale = bar.Scale;
            var mw = new QuietWindow { Owner = bar.Win, SizeToContent = SizeToContent.WidthAndHeight, Content = root };
            mw.Closed += delegate { if (menu == mw) { menu = null; CloseMenu(false); } };   // closed along with its taskbar
            menu = mw;
            RECT mon = Native.MonitorRectAt(p);
            Size size = Chrome.FitMenu(root, (mon.Bottom - mon.Top) / scale - 16);
            double x = bar.Edge == Edge.Right ? p.X / scale - size.Width : p.X / scale;
            double y = bar.TopDocked || bar.Vertical ? p.Y / scale : p.Y / scale - size.Height;
            x = Math.Max(mon.Left / scale, Math.Min(x, mon.Right / scale - size.Width));
            y = Math.Max(mon.Top / scale, Math.Min(y, mon.Bottom / scale - size.Height));
            menu.Left = x;
            menu.Top = y;
            menu.Show();
            menuOutSinceUtc = null;
            transientOpenedUtc = DateTime.UtcNow;
            // No focus changes for the menu: it closes by itself when the cursor leaves, and Windows
            // only lets an app move focus right after a real click, so it could not be handed back.
        }

        void PickMenu(MenuEntry e)
        {
            CloseMenu(true);
            if (e == null || e.Action == null) return;
            // run after the menu is really gone
            Dispatcher.BeginInvoke(new Action(delegate { Try("menu: " + e.Label, e.Action); }));
        }

        /// <summary>Test hook: choose a menu entry by its label.</summary>
        public bool PickMenuByLabel(string label)
        {
            var e = LastMenu == null ? null : LastMenu.FirstOrDefault(m => m.Label == label && m.Action != null);
            if (e == null) return false;
            CloseMenu(true);
            Try("menu: " + label, e.Action);
            return true;
        }

        void CloseMenuWindow()
        {
            var old = menu;
            menu = null;
            LastMenu = null;
            LastMenuRoot = null;
            menuOutSinceUtc = null;
            if (old != null) Try("closing menu", old.Close);
        }

        public void CloseMenu(bool restoreFocus)
        {
            if (menu == null && LastMenu == null) return;
            CloseMenuWindow();
            EndHold(restoreFocus);
        }

        void CloseTransient(bool restoreFocus, string why)
        {
            if (panel == null && menu == null && panelWidget == null) return;
            if (Verbose) Log.Write("closing pop-up/menu: " + why);
            CloseMenuWindow();
            ClosePanel(restoreFocus);
            EndHold(restoreFocus);
        }

        /// <summary>While a pop-up or menu is open: close on a click anywhere else, and close the
        /// menu once the cursor has left it for a moment.</summary>
        bool transientButtonWasDown;
        void WatchTransient()
        {
            POINT p;
            if (!Native.GetCursorPos(out p)) return;
            bool settled = (DateTime.UtcNow - transientOpenedUtc).TotalMilliseconds > 250;
            // a click is a button going down outside: dragging the pop-up's scroll bar out past its edge, or releasing a
            // press that began inside, must not close it
            bool down = Native.AnyMouseButtonDown(), pressedNow = down && !transientButtonWasDown;
            transientButtonWasDown = down;
            if (settled && pressedNow && !Native.IsOurWindowAt(p) && !IsOverSection(p))
            {
                CloseTransient(false, "clicked elsewhere");
                return;
            }
            if (menu != null)
            {
                RECT mr;
                int margin = (int)Math.Ceiling(8 * bars[0].Scale);
                bool inside = menu.Hwnd != IntPtr.Zero && Native.GetWindowRect(menu.Hwnd, out mr) && mr.Contains(p.X, p.Y, margin);
                if (inside) menuOutSinceUtc = null;
                else if (menuOutSinceUtc == null) menuOutSinceUtc = DateTime.UtcNow;
                else if ((DateTime.UtcNow - menuOutSinceUtc.Value).TotalSeconds > 0.3) CloseMenu(true);
            }
        }

        // ---- holding the taskbar open ---------------------------------------------------------
        /// <summary>An auto-hide taskbar stays up while it has keyboard focus (like Win+T). Our windows
        /// never take focus, so giving it to the taskbar holds it open until the user clicks away.
        /// Windows allows this because the pop-up is opened by a click on the bar: an app may move
        /// focus right after it receives a real click, and at almost no other time.</summary>
        void BeginHold()
        {
            if (Headless) return;
            if (!holdActive)
            {
                holdActive = true;
                IntPtr fg = Native.GetForegroundWindow();
                holdFg = Native.IsOursOrTaskbar(fg) ? IntPtr.Zero : fg;
            }
            IntPtr tray = holdBar != null && holdBar.Tray != IntPtr.Zero ? holdBar.Tray : Native.Taskbar();
            bool ok = Native.ForceForeground(tray);
            if (ok) holdFg = IntPtr.Zero;
            if (Verbose || !ok) Log.Write("holding taskbar open: " + (ok ? "ok" : "focus change refused"));
        }

        void EndHold(bool restoreFocus)
        {
            if (!holdActive || panel != null || menu != null || panelWidget != null) return;
            holdActive = false;
            holdFg = IntPtr.Zero;
            if (Headless || !restoreFocus) return;
            if (!Native.IsOursOrTaskbar(Native.GetForegroundWindow())) return;   // already somewhere else
            // only ever back to the app you were in; if it's gone, the desktop (never a guessed app)
            IntPtr target = Native.IsUsableAppWindow(lastApp) ? lastApp : Native.Desktop();
            bool ok = Native.ForceForeground(target) || Native.ForceForegroundWithAlt(target);
            // Allowed after a real click on the bar or pop-up (the usual way it closes). If Windows refuses
            // (e.g. the pop-up closed by itself), the taskbar keeps focus until the next click anywhere,
            // just like after Win+T. No delayed "Alt+Tab" fallback: it can land seconds later and steal
            // focus from whatever you have moved on to.
            if (Verbose || !ok)
                Log.Write("handing focus back to " + (target == lastApp ? "the app you were in" : "the desktop") + ": "
                          + (ok ? "ok" : "refused (no recent click); the taskbar keeps focus until you click somewhere") + " [" + Native.LastForegroundDetail + "]");
        }

        bool shuttingDown;

        public void Shutdown()
        {
            shuttingDown = true;
            SettingsWindow.CloseIfOpen();
            if (mouse != null) { mouse.Dispose(); mouse = null; }
            if (tickTimer != null) tickTimer.Stop();
            if (schedTimer != null) schedTimer.Stop();
            Config.SaveFinal();
        }
    }

    /// <summary>Which side of its monitor a taskbar is on.</summary>
    public enum Edge { Bottom, Top, Left, Right }

    /// <summary>The "⋯" that appears only when nothing else is on the bar.</summary>
    public class HandleWidget : Widget
    {
        public override string Id { get { return "core.handle"; } }
        public override string Title { get { return "Taskbar Widgets"; } }
        public override string Plugin { get { return "core"; } }
        public override int Order { get { return -1000; } }
        Ellipse dot;
        bool dotOn;
        /// <summary>A small dot beside the "⋯" while an update is waiting.</summary>
        public void ShowDot(bool on) { dotOn = on; if (dot != null) dot.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }
        protected override FrameworkElement CreateView()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Theme.Text("⋯", Theme.Dim, 12, true));
            dot = new Ellipse { Width = 6, Height = 6, Fill = Theme.Accent, Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "An update is ready: click for the menu" };
            ShowDot(dotOn);
            row.Children.Add(dot);
            return row;
        }
    }

    /// <summary>"Start with Windows": a per-user Run entry pointing at this exe.</summary>
    public static class Startup
    {
        const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "TaskbarWidgets";

        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; } }

        static string LegacyScript
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "TaskbarWidgets.cmd"); }
        }

        public static bool IsOn()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(KeyPath))
                    return k != null && k.GetValue(Name) is string;
            }
            catch { return false; }
        }

        public static void Toggle() { Set(Assembly.GetExecutingAssembly().Location, !IsOn()); }

        /// <summary>Turn the Run entry on (pointing at exe) or off. The installer uses it for the copy it installs.</summary>
        public static void Set(string exe, bool on)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (k == null) return;
                    if (!on) { k.DeleteValue(Name, false); Log.Write("start with Windows: off"); }
                    else { k.SetValue(Name, "\"" + exe + "\""); Log.Write("start with Windows: on"); }
                }
                // the old Python version used a script in the Startup folder; never leave both
                if (File.Exists(LegacyScript)) File.Delete(LegacyScript);
            }
            catch (Exception e) { Log.Error("start with Windows", e); }
        }

        /// <summary>The old Python version started from a script in the Startup folder. If that is
        /// still there, "Start with Windows" was on: carry the choice over to this version.</summary>
        public static void MigrateLegacy()
        {
            try
            {
                if (!File.Exists(LegacyScript)) return;
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(KeyPath))
                    if (k != null) k.SetValue(Name, Command);
                File.Delete(LegacyScript);
                Log.Write("start with Windows: carried over from the old version");
            }
            catch (Exception e) { Log.Error("migrating start-with-Windows", e); }
        }

        /// <summary>If the app was moved, keep an existing entry pointing at the current exe.</summary>
        public static void FixPath()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(KeyPath, true))
                {
                    if (k == null) return;
                    var v = k.GetValue(Name) as string;
                    // only the installed copy: a test build (TaskbarWidgets.new.exe) started by hand must not take over
                    // the entry, or after the next install Windows would start a file that is gone
                    if (!string.Equals(System.IO.Path.GetFileName(Assembly.GetExecutingAssembly().Location), "TaskbarWidgets.exe", StringComparison.OrdinalIgnoreCase)) return;
                    if (v != null && !string.Equals(v, Command, StringComparison.OrdinalIgnoreCase)) k.SetValue(Name, Command);
                }
            }
            catch { }
        }
    }

    /// <summary>A shortcut in the Start menu, so Windows search finds "Taskbar Widgets". Kept pointing at the running exe.</summary>
    public static class StartMenu
    {
        public const string Name = "Taskbar Widgets";

        public static string DefaultFolder { get { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); } }

        /// <summary>Make or repair the shortcut. Only the installed copy (TaskbarWidgets.exe) does this, so a
        /// test build never takes it over. Returns true if it wrote the shortcut.</summary>
        public static bool Ensure(string folder, string exe)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !string.Equals(System.IO.Path.GetFileName(exe), "TaskbarWidgets.exe", StringComparison.OrdinalIgnoreCase)) return false;
                string lnk = System.IO.Path.Combine(folder, Name + ".lnk");
                if (File.Exists(lnk) && string.Equals(Target(lnk), exe, StringComparison.OrdinalIgnoreCase)) return false;
                Directory.CreateDirectory(folder);
                var link = (IShellLinkW)new ShellLink();
                link.SetPath(exe);
                link.SetWorkingDirectory(System.IO.Path.GetDirectoryName(exe));
                link.SetDescription("Widgets on the Windows taskbar");
                ((IPersistFile)link).Save(lnk, true);
                Log.Write("start menu: shortcut " + (File.Exists(lnk) ? "made" : "not made") + ", so search finds Taskbar Widgets");
                return true;
            }
            catch (Exception e) { Log.Error("start menu shortcut", e); return false; }
        }

        /// <summary>The program a shortcut opens, or null.</summary>
        public static string Target(string lnk)
        {
            try
            {
                var link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.ToString();
            }
            catch { return null; }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, int flags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int icon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
            void Resolve(IntPtr hwnd, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPersistFile
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, int mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }
    }
}
