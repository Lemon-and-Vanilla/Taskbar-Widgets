// Clipper (the user's own instant replay app): is it running, and is it recording right now?
// Clipper's tray program keeps its status in the title of a hidden window ("ClipperAgent"), tab separated:
//     light (0 idle, 1 good, 2 warning, 3 bad) | word | detail | problem
// Its own library window reads the same title. Nothing is sent to Clipper, so this can't disturb a recording.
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

        public static void Open(string path)
        {
            try { if (path != null) Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true, WorkingDirectory = File.Exists(path) ? System.IO.Path.GetDirectoryName(path) : "" }); }
            catch (Exception e) { Log.Error("clipper: opening " + path, e); }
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
            var s = Src.State ?? new ClipperState();
            bool rec = s.Kind == ClipperKind.Recording;
            var color = Lumen.Of(ColorOf(s));

            var head = new DockPanel { Margin = new Thickness(0, 0, 32, 4) };
            var status = Lumen.Text(!s.Running ? "Closed" : rec ? "● Recording" : s.Word == "Idle" ? "Not recording" : s.Word, color, 9, true);
            status.VerticalAlignment = VerticalAlignment.Bottom;
            status.Tag = "status";
            DockPanel.SetDock(status, Dock.Right);
            head.Children.Add(status);
            head.Children.Add(Lumen.Text("Clipper", Lumen.Ink, 13, true));
            p.Add(head);

            string what = !s.Running ? "Clipper isn't running." : s.Name.Length > 0 ? s.Name : s.Detail;
            if (what.Length > 0) p.Line(what, rec ? Lumen.Ink : Lumen.Muted, 10, rec);
            if (s.Running && s.Word == "Game closed") p.Line("You can still save the ending.", Lumen.Muted, 9);
            if (s.Problem.Length > 0) p.Line(s.Problem, color, 9);

            if (s.Running && s.Hotkey.Length > 0)
            {
                p.Head("SAVE A CLIP");
                p.Table("Press", s.Hotkey, "Saves", s.Seconds.Length > 0 ? "last " + s.Seconds + " s" : "the last moments");
            }
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            string library = Src.Library, clips = s.ClipsFolder;
            if (library != null) links.Children.Add(Lumen.Link("Open library", "library", delegate { Host.ClosePanel(false); ClipperSource.Open(library); }));
            if (clips.Length > 0 && s.ClipsFolderFound)
            {
                var l = Lumen.Link("Open clips folder", "clips", delegate { Host.ClosePanel(false); ClipperSource.Open(clips); });
                if (links.Children.Count > 0) l.Margin = new Thickness(16, 0, 0, 0);
                links.Children.Add(l);
            }
            if (links.Children.Count > 0) p.Add(links);
        }
    }
}
