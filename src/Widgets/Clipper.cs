// Clipper (the user's own instant replay app): is it running, and is it recording right now?
// Clipper's tray program keeps its status in the title of a hidden window ("ClipperAgent"), tab separated:
//     light (0 idle, 1 good, 2 warning, 3 bad) | word | detail | problem
// Its own library window reads the same title. Reading sends nothing to Clipper, so it can't disturb a recording.
// The pop-up's buttons send Clipper only what it already answers: its save hotkey's message and "close" (as
// --quit does), and start its library. What to record is only shown: Clipper can't be switched from outside, and its
// own menu can't stay open over a game (the game takes the focus back and the menu closes).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskbarWidgets.Widgets
{
    public enum ClipperKind { Waiting, Recording, Problem }

    public class ClipperState
    {
        public bool Running;
        public ClipperKind Kind;
        /// <summary>Recording, but something needs attention (no microphone, for example).</summary>
        public bool Warning;
        /// <summary>The game or window being recorded ("" when there is none).</summary>
        public string Name = "";
        /// <summary>Clipper's own words.</summary>
        public string Word = "", Detail = "", Problem = "";
        // from its settings.ini
        public string Hotkey = "", Seconds = "", ClipsFolder = "";
        /// <summary>The folder Clipper runs from (null if Windows won't say).</summary>
        public string Folder;
        /// <summary>Looked up on the background thread (a clips folder on a sleeping or offline drive can take many
        /// seconds to answer, and the pop-up is drawn on the UI thread).</summary>
        public string LibraryExe;
        public bool ClipsFolderFound;

        /// <summary>Everything that is shown, to tell whether anything changed.</summary>
        public string Key { get { return string.Join("\t", Running, Kind, Warning, Name, Word, Detail, Problem, Hotkey, Seconds, ClipsFolder, Folder, LibraryExe, ClipsFolderFound); } }
    }

    public static class ClipperLogic
    {
        /// <summary>Read the window title. A title in any other shape (Clipper is just starting) means running, not recording.</summary>
        public static ClipperState Parse(string title)
        {
            var s = new ClipperState { Running = true, Word = "Starting" };
            var part = (title ?? "").Split('\t');
            int light;
            if (part.Length < 3 || !int.TryParse(part[0], out light)) return s;
            s.Word = part[1].Trim();
            s.Detail = part[2].Trim();
            if (part.Length > 3) s.Problem = part[3].Trim();
            bool buffering = s.Word == "Buffering";   // Clipper's word for "recording into memory"
            s.Kind = light >= 3 ? ClipperKind.Problem : buffering ? ClipperKind.Recording : ClipperKind.Waiting;
            s.Warning = light == 2;
            // the detail is "Name · last 30 s" while recording, just the name while starting or failing
            if (buffering || light >= 3 || s.Word == "Starting" || s.Word == "Game closed")
            {
                int dot = s.Detail.LastIndexOf(" · ", StringComparison.Ordinal);
                s.Name = dot > 0 ? s.Detail.Substring(0, dot) : s.Detail;
            }
            return s;
        }

        /// <summary>The settings the pop-up shows, from the lines of settings.ini.</summary>
        public static void ReadSettings(ClipperState s, IEnumerable<string> lines)
        {
            foreach (string raw in lines)
            {
                string line = (raw ?? "").Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
                string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                if (key == "hotkey") s.Hotkey = value;
                else if (key == "clip_seconds") s.Seconds = value;
                else if (key == "clips_folder") s.ClipsFolder = value;
            }
        }

        /// <summary>The small line on the taskbar.</summary>
        public static string Status(ClipperState s)
        {
            if (s.Kind == ClipperKind.Recording) return "recording";
            if (s.Word == "Idle") return "not recording";
            return s.Word.ToLowerInvariant();
        }
    }

    public class ClipperSource
    {
        static readonly Dictionary<Host, ClipperSource> Sources = new Dictionary<Host, ClipperSource>();
        public static ClipperSource For(Host host)
        {
            lock (Sources)
            {
                ClipperSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new ClipperSource(); Sources[host] = s; }
                return s;
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);   // the title Windows keeps: never waits for Clipper
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        volatile ClipperState state;
        bool testMode;
        uint knownPid;
        string knownFolder;

        public ClipperState State { get { return state; } }
        public void SetTestState(ClipperState s) { testMode = true; state = s; }

        /// <summary>Background thread. True if anything changed.</summary>
        public bool Read()
        {
            if (testMode) return true;
            var old = state;
            ClipperState s;
            IntPtr w = Native.FindWindow("ClipperAgent", null);
            if (w == IntPtr.Zero) s = new ClipperState();
            else
            {
                var title = new StringBuilder(1024);
                GetWindowText(w, title, title.Capacity);
                s = ClipperLogic.Parse(title.ToString());
                if (IsHungAppWindow(w))   // its last words may be long out of date
                {
                    s.Kind = ClipperKind.Problem;
                    s.Word = "Not responding";
                    s.Problem = "Clipper has stopped answering. Quit and start it again if this doesn't clear.";
                }
                s.Folder = FolderOf(w);
                ReadIni(s);
                try
                {
                    string exe = s.Folder == null ? null : System.IO.Path.Combine(s.Folder, "library.exe");
                    s.LibraryExe = exe != null && File.Exists(exe) ? exe : null;
                    // a folder on a sleeping or network drive can take seconds to answer: ask once a minute, not every second
                    if (s.ClipsFolder != clipsChecked || Host.Mono() - clipsCheckedAt > TimeSpan.TicksPerMinute)
                    {
                        clipsFound = s.ClipsFolder.Length > 0 && Directory.Exists(s.ClipsFolder);
                        clipsChecked = s.ClipsFolder; clipsCheckedAt = Host.Mono();
                    }
                    s.ClipsFolderFound = clipsFound;
                }
                catch { }
            }
            state = s;
            return old == null || old.Key != s.Key;
        }

        // settings.ini as last read: read again only when it changes (this runs every second, for weeks)
        string iniPath; DateTime iniTime; long iniLength = -1;
        string clipsChecked; long clipsCheckedAt; bool clipsFound;
        string iniHotkey = "", iniSeconds = "", iniClips = "";

        void ReadIni(ClipperState s)
        {
            try
            {
                string ini = s.Folder == null ? null : System.IO.Path.Combine(DataFolder(s.Folder), "settings.ini");
                var fi = ini == null ? null : new FileInfo(ini);
                if (fi != null && fi.Exists && fi.Length < 256 * 1024 && (ini != iniPath || fi.LastWriteTimeUtc != iniTime || fi.Length != iniLength))
                {
                    byte[] bytes = File.ReadAllBytes(ini);
                    string text;
                    try { text = new UTF8Encoding(false, true).GetString(bytes); }
                    catch (DecoderFallbackException) { text = Encoding.Default.GetString(bytes); }   // saved in the PC's old code page
                    var fresh = new ClipperState();
                    ClipperLogic.ReadSettings(fresh, text.TrimStart('\uFEFF').Split('\n'));
                    iniHotkey = fresh.Hotkey; iniSeconds = fresh.Seconds; iniClips = fresh.ClipsFolder;
                    iniPath = ini; iniTime = fi.LastWriteTimeUtc; iniLength = fi.Length;
                }
                // missing for a moment (being saved), too big, or unchanged: keep what was read last
            }
            catch (IOException) { }   // being saved right now: keep what was read last
            catch (UnauthorizedAccessException) { }
            catch (Exception e) { Log.Error("clipper: settings", e); }
            s.Hotkey = iniHotkey; s.Seconds = iniSeconds; s.ClipsFolder = iniClips;
        }

        string FolderOf(IntPtr w)
        {
            uint pid;
            GetWindowThreadProcessId(w, out pid);
            if (pid == knownPid) return knownFolder;
            knownPid = pid;
            knownFolder = null;
            // the "limited" query works even when Clipper runs as administrator (Process.MainModule doesn't)
            IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (h != IntPtr.Zero && QueryFullProcessImageName(h, 0, sb, ref size)) knownFolder = System.IO.Path.GetDirectoryName(sb.ToString());
                else Log.Write("clipper: can't tell where it runs from (error " + Marshal.GetLastWin32Error() + ")");
            }
            catch (Exception e) { Log.Write("clipper: can't tell where it runs from (" + e.Message + ")"); }
            finally { if (h != IntPtr.Zero) CloseHandle(h); }
            return knownFolder;
        }

        /// <summary>Same rule as Clipper: a "portable" file beside the program keeps its settings there.</summary>
        static string DataFolder(string folder)
        {
            return File.Exists(System.IO.Path.Combine(folder, "portable")) ? folder
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clipper");
        }

        public string Library { get { var s = state; return s == null ? null : s.LibraryExe; } }

        public static void Open(string path, string arguments = "")
        {
            if (OpenHook != null) { OpenHook(path, arguments); return; }
            try { if (path != null) Process.Start(new ProcessStartInfo { FileName = path, Arguments = arguments, UseShellExecute = true, WorkingDirectory = File.Exists(path) ? System.IO.Path.GetDirectoryName(path) : "" }); }
            catch (Exception e) { Log.Error("clipper: opening " + path, e); }
        }

        // the messages Clipper's window answers (src/agent/main.cpp in Clipper)
        public const int SaveClip = 0x0312 /* WM_HOTKEY, its save hotkey's id 1 */, Close = 0x0010 /* WM_CLOSE */;
        /// <summary>Tests only: see what would be sent or opened instead.</summary>
        public static Action<int> SendHook;
        public static Action<string, string> OpenHook;

        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);

        public static void Send(int message)
        {
            if (SendHook != null) { SendHook(message); return; }
            IntPtr w = Native.FindWindow("ClipperAgent", null);
            if (w == IntPtr.Zero) return;
            uint pid;
            GetWindowThreadProcessId(w, out pid);
            AllowSetForegroundWindow(pid);   // so its menu can come to the front
            PostMessage(w, (uint)message, (IntPtr)(message == SaveClip ? 1 : 0), IntPtr.Zero);
        }
    }

    public class ClipperWidget : Widget
    {
        System.Windows.Shapes.Path ring;
        Ellipse dot;
        /// <summary>The icon's colours: a light grey ring, and a dot that is grey while waiting and green while recording.</summary>
        public static readonly Brush RingColor = Theme.B("#e6e9ef"), RecordingColor = Theme.B("#3ddc97");
        FrameworkElement icon;
        TextBlock top, under;

        public override string Id { get { return "clipper.status"; } }
        public override string Title { get { return "Clipper"; } }
        public override string Plugin { get { return "clipper"; } }
        public override int Order { get { return 39; } }
        public override double IntervalSeconds { get { return 1; } }
        public override double PanelWidth { get { return 340; } }
        public override bool Ready { get { return Src.State != null; } }
        public ClipperSource Src { get { return ClipperSource.For(Host); } }

        public override void Update()
        {
            Changed = Src.Read();
            var s = Src.State;
            Visible = s != null && s.Running;
        }

        protected override FrameworkElement CreateView()
        {
            bool v = Vertical;
            var row = new StackPanel { Orientation = v ? Orientation.Vertical : Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                                       HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left, Tag = "clipper" };
            // Clipper's icon: a ring open at the top, like a power symbol, around a dot that turns green while recording
            ring = new System.Windows.Shapes.Path { Data = RingShape(16, 1.8), Stroke = RingColor, StrokeThickness = 1.8,
                                                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Tag = "ring" };
            dot = new Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Tag = "dot" };
            var g = new Grid { Width = 16, Height = 16, Background = Theme.Hit, VerticalAlignment = VerticalAlignment.Center, Margin = v ? new Thickness(0) : new Thickness(0, 0, 7, 0), Tag = "icon" };
            g.Children.Add(ring);
            g.Children.Add(dot);
            icon = g;
            row.Children.Add(g);
            // a side taskbar has no room for the name: it goes in the tooltip
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 140, Visibility = v ? Visibility.Collapsed : Visibility.Visible };
            top = Theme.Text("Clipper", Theme.Fg, 9.5, true);
            top.TextTrimming = TextTrimming.CharacterEllipsis;
            top.Tag = "top";
            under = Theme.Text("", Theme.Dim, 6.5, true);
            under.Margin = new Thickness(0, -1, 0, 0);
            under.Tag = "under";
            st.Children.Add(top);
            st.Children.Add(under);
            row.Children.Add(st);
            Refresh();
            return row;
        }

        /// <summary>A ring with a 60° gap at the top, fitting a size × size box.</summary>
        static Geometry RingShape(double size, double stroke)
        {
            double c = size / 2, r = c - stroke / 2, a = 30 * Math.PI / 180;
            var start = new Point(c - r * Math.Sin(a), c - r * Math.Cos(a));
            var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
            var fig = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, true, SweepDirection.Counterclockwise, true));
            var g = new PathGeometry();
            g.Figures.Add(fig);
            g.Freeze();
            return g;
        }

        /// <summary>The dot: red for a problem, amber for a warning, green while recording, grey while waiting.</summary>
        public static Brush DotColor(ClipperState s)
        {
            return s.Kind == ClipperKind.Problem ? Theme.Danger : s.Warning ? Theme.Warn : s.Kind == ClipperKind.Recording ? RecordingColor : Theme.Dim;
        }

        static Brush ColorOf(ClipperState s)
        {
            return s.Kind == ClipperKind.Problem ? Theme.Danger : s.Warning ? Theme.Warn : s.Kind == ClipperKind.Recording ? Theme.Good : Theme.Dim;
        }

        public override void Refresh()
        {
            if (top == null) return;
            var s = Src.State ?? new ClipperState();
            var color = ColorOf(s);
            dot.Fill = DotColor(s);
            top.Text = s.Name.Length > 0 ? s.Name : "Clipper";
            top.Foreground = s.Kind == ClipperKind.Recording ? Theme.Fg : Theme.Dim;
            under.Text = ClipperLogic.Status(s);
            under.Foreground = color;
            icon.ToolTip = "Clipper: " + ClipperLogic.Status(s) + (s.Name.Length > 0 ? "\n" + s.Name : "") + (s.Problem.Length > 0 ? "\n" + s.Problem : "");
        }

        public override void OnClick() { Host.TogglePanel(this); }

        public override void BuildPanel(PanelBuilder p)
        {
            // laid out like Clipper's own tray pop-up
            var s = Src.State ?? new ClipperState();
            var color = Lumen.Of(DotColor(s));

            var head = new DockPanel { Margin = new Thickness(0, 0, 32, 0) };
            var appName = Lumen.Text("Clipper", Lumen.Muted, 9.5);
            appName.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(appName, Dock.Right);
            head.Children.Add(appName);
            head.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = color, Margin = new Thickness(1, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center });
            var status = Lumen.Text(!s.Running ? "Closed" : s.Word, Lumen.Ink, 11, true);
            status.Tag = "status";
            head.Children.Add(status);
            p.Add(head);
            var detail = Lumen.Text(!s.Running ? "Clipper isn't running." : s.Detail, Lumen.Muted, 9.5);
            detail.Margin = new Thickness(18, 2, 0, 0);
            detail.TextWrapping = TextWrapping.Wrap;
            p.Add(detail);
            if (s.Problem.Length > 0)
            {
                var problem = Lumen.Text(s.Problem, color, 9);
                problem.Margin = new Thickness(18, 4, 0, 0);
                problem.TextWrapping = TextWrapping.Wrap;
                p.Add(problem);
            }
            if (!s.Running) return;

            // save: what the hotkey does (Clipper can save while recording, and just after a game closes)
            bool canSave = s.Kind == ClipperKind.Recording || s.Word == "Game closed";
            var label = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(Lumen.Text(s.Seconds.Length > 0 ? "Save last " + s.Seconds + " s" : "Save a clip", canSave ? Lumen.OnAccent : Lumen.Subtle, 10.5));
            if (s.Hotkey.Length > 0)
                label.Children.Add(new Border { BorderBrush = canSave ? Lumen.Line : Lumen.Edge, BorderThickness = new Thickness(1), CornerRadius = Lumen.RadiusMd,
                                                Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                                                Child = Lumen.Text(s.Hotkey, canSave ? Lumen.OnAccent : Lumen.Subtle, 9) });
            var save = Button(label, canSave ? Lumen.Accent : Lumen.Surface2, canSave ? Lumen.AccentHover : null, canSave ? (Action)delegate { ClipperSource.Send(ClipperSource.SaveClip); } : null);
            save.Height = 46;
            save.Margin = new Thickness(0, 14, 0, 0);
            save.CornerRadius = Lumen.RadiusLg;
            save.Tag = "save";
            p.Add(save);

            // what to record: shown, not switched (see the top of this file); changed from Clipper's tray icon.
            // shortcut: a window picked by hand reports itself like a game, so it lights Games; needs Clipper to say which
            bool monitor = s.Name == "Desktop", autoOff = s.Detail == "Automatic recording is off";
            var rec = Lumen.Overline("RECORD");
            rec.Margin = new Thickness(0, 16, 0, 6);
            p.Add(rec);
            var track = new Grid { Background = Lumen.Surface2 };
            var segments = new[] { new[] { "Games", Gamepad }, new[] { "Monitor", MonitorIcon }, new[] { "Window", WindowIcon } };
            for (int i = 0; i < segments.Length; i++)
            {
                track.ColumnDefinitions.Add(new ColumnDefinition());
                bool on = monitor ? i == 1 : i == 0;
                var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                var glyph = Lumen.Icon(segments[i][1], on ? Lumen.Ink : Lumen.Muted, 16);
                glyph.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(glyph);
                row.Children.Add(Lumen.Text(segments[i][0], on ? Lumen.Ink : Lumen.Muted, 10));
                var seg = Button(row, on ? Lumen.Surface3 : Brushes.Transparent, null, null);
                seg.Margin = new Thickness(3);
                seg.Height = 34;
                seg.Tag = on ? "segment-on" : "segment";
                seg.ToolTip = "Change this from Clipper's tray icon";
                Grid.SetColumn(seg, i);
                track.Children.Add(seg);
            }
            p.Add(new Border { Child = track, CornerRadius = Lumen.RadiusLg, Background = Lumen.Surface2, ClipToBounds = true });
            if (!monitor)
            {
                var hint = Lumen.Text(autoOff ? "Pick Games to record games again." : "Starts by itself when a game opens.", Lumen.Muted, 9);
                hint.Margin = new Thickness(0, 8, 0, 0);
                p.Add(hint);
            }

            // the tools along the bottom
            p.Add(new Border { Height = 1, Background = Lumen.Edge, Margin = new Thickness(0, 14, 0, 8) });
            var tools = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
            string library = Src.Library, clips = s.ClipsFolder;
            tools.Children.Add(Tool("Library", Film, library == null ? null : (Action)delegate { ClipperSource.Open(library); }));
            tools.Children.Add(Tool("Folder", Folder, clips.Length > 0 && s.ClipsFolderFound ? (Action)delegate { ClipperSource.Open(clips); } : null));
            tools.Children.Add(Tool("Settings", Sliders, library == null ? null : (Action)delegate { ClipperSource.Open(library, "--settings"); }));
            tools.Children.Add(Tool("Quit", Power, delegate { ClipperSource.Send(ClipperSource.Close); }));
            p.Add(tools);
        }

        // Lucide icons, as in Clipper's pop-up
        public const string Gamepad = "M4,6 L20,6 A2,2 0 0 1 22,8 L22,16 A2,2 0 0 1 20,18 L4,18 A2,2 0 0 1 2,16 L2,8 A2,2 0 0 1 4,6 Z M6,12 L10,12 M8,10 L8,14 M15,13 L15.01,13 M18,11 L18.01,11",
            MonitorIcon = "M4,3 L20,3 A2,2 0 0 1 22,5 L22,15 A2,2 0 0 1 20,17 L4,17 A2,2 0 0 1 2,15 L2,5 A2,2 0 0 1 4,3 Z M8,21 L16,21 M12,17 L12,21",
            WindowIcon = "M4,4 L20,4 A2,2 0 0 1 22,6 L22,18 A2,2 0 0 1 20,20 L4,20 A2,2 0 0 1 2,18 L2,6 A2,2 0 0 1 4,4 Z M2,9 L22,9 M6,6.5 L6.01,6.5 M9,6.5 L9.01,6.5",
            Film = "M5,3 L19,3 A2,2 0 0 1 21,5 L21,19 A2,2 0 0 1 19,21 L5,21 A2,2 0 0 1 3,19 L3,5 A2,2 0 0 1 5,3 Z M7,3 L7,21 M17,3 L17,21 M3,12 L21,12 M3,7.5 L7,7.5 M3,16.5 L7,16.5 M17,7.5 L21,7.5 M17,16.5 L21,16.5",
            Folder = "M20,20 A2,2 0 0 0 22,18 L22,8 A2,2 0 0 0 20,6 L12.1,6 A2,2 0 0 1 10.4,5.1 L9.6,3.9 A2,2 0 0 0 7.9,3 L4,3 A2,2 0 0 0 2,5 L2,18 A2,2 0 0 0 4,20 Z",
            Sliders = "M20,7 L11,7 M14,17 L5,17 M20,17 A3,3 0 1 1 14,17 A3,3 0 1 1 20,17 Z M10,7 A3,3 0 1 1 4,7 A3,3 0 1 1 10,7 Z",
            Power = "M12,2 L12,12 M18.4,6.6 A9,9 0 1 1 5.6,6.6";

        /// <summary>A flat button: closes the pop-up, then acts. No action: drawn, but does nothing.</summary>
        Border Button(UIElement content, Brush fill, Brush hover, Action act)
        {
            var b = new Border { Child = content, Background = fill, CornerRadius = Lumen.RadiusMd };
            if (act == null) return b;
            b.Cursor = System.Windows.Input.Cursors.Hand;
            b.MouseEnter += delegate { if (hover != null) b.Background = hover; };
            b.MouseLeave += delegate { b.Background = fill; };
            b.MouseLeftButtonUp += delegate(object o, System.Windows.Input.MouseButtonEventArgs e) { e.Handled = true; Host.ClosePanel(false); act(); };
            return b;
        }

        Border Tool(string text, string icon, Action act)
        {
            var c = act != null ? Lumen.Muted : Lumen.Edge;
            var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
            var glyph = Lumen.Icon(icon, c, 20);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            st.Children.Add(glyph);
            var t = Lumen.Text(text, c, 9.5);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = new Thickness(0, 5, 0, 0);
            st.Children.Add(t);
            var b = Button(st, Brushes.Transparent, Lumen.Surface2, act);
            b.Tag = "tool:" + text;
            b.Margin = new Thickness(2, 0, 2, 0);
            return b;
        }
    }
}
