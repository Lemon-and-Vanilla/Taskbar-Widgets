// Audio section: live visualizers for what you hear and your microphone, as scrolling bars on the
// taskbar and bigger in a pop-up. Levels come from Windows' own peak meters (the same ones the Sound
// settings show), read about 25 times a second on a background thread. Real devices only: virtual ones
// (Sonar's channels, VR headsets...) are skipped, since the real headset already carries their sound.
// Nothing is recorded or kept: only the loudness, a few seconds' worth, for drawing.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskbarWidgets.Widgets
{
    public static class LevelMath
    {
        public const double FloorDb = -45;
        /// <summary>A peak this close to full scale (about −0.2 dB) means the sound is clipping (distorting).</summary>
        public const float ClipPeak = 0.98f;

        public static bool Clipping(float peak) { return !float.IsNaN(peak) && peak >= ClipPeak; }

        /// <summary>A peak (0..1) as a bar height (0..1) on a decibel scale, the way ears hear it: −45 dB and quieter is empty.</summary>
        public static double Height(double peak)
        {
            if (double.IsNaN(peak) || peak <= 0) return 0;
            double db = 20 * Math.Log10(Math.Min(1, peak));
            return Math.Max(0, Math.Min(1, (db - FloorDb) / -FloorDb));
        }

        public static string DbText(double peak)
        {
            if (double.IsNaN(peak) || peak <= 0.0001) return "silent";
            return Math.Round(20 * Math.Log10(Math.Min(1, peak))).ToString(CultureInfo.InvariantCulture) + " dB";
        }

        /// <summary>Real hardware, not a virtual device (Sonar's channels, VR headsets, virtual cables...).</summary>
        public static bool IsReal(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            return n.Length > 0 && !n.Contains("virtual") && !n.Contains("vb-audio") && !n.Contains("cable") && !n.Contains("voicemeeter");
        }

        /// <summary>Add a reading at the end, dropping the oldest.</summary>
        public static void Push(float[] hist, float v)
        {
            if (hist == null || hist.Length == 0) return;
            Array.Copy(hist, 1, hist, 0, hist.Length - 1);
            hist[hist.Length - 1] = float.IsNaN(v) || v < 0 ? 0 : Math.Min(1, v);
        }
    }

    /// <summary>Reads the peak meters on its own thread (Core Audio wants a free-threaded one).</summary>
    public class LevelSource
    {
        public const int History = 96;   // about 4 seconds at 25 readings a second
        static readonly Dictionary<Host, LevelSource> Sources = new Dictionary<Host, LevelSource>();
        public static LevelSource For(Host host)
        {
            lock (Sources)
            {
                LevelSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new LevelSource(); Sources[host] = s; }
                return s;
            }
        }

        readonly object sync = new object();
        readonly float[] outHist = new float[History], micHist = new float[History];
        string outName = "", micName = "";
        volatile bool running, paused, testMode;
        Thread thread;

        public string OutName { get { lock (sync) return outName; } }
        public string MicName { get { lock (sync) return micName; } }

        /// <summary>Copies of the newest readings (oldest first).</summary>
        public void Copy(float[] outTo, float[] micTo)
        {
            lock (sync)
            {
                Array.Copy(outHist, Math.Max(0, History - outTo.Length), outTo, Math.Max(0, outTo.Length - History), Math.Min(History, outTo.Length));
                Array.Copy(micHist, Math.Max(0, History - micTo.Length), micTo, Math.Max(0, micTo.Length - History), Math.Min(History, micTo.Length));
            }
        }

        /// <summary>Test hook: these readings, and no real meters.</summary>
        public void SetTest(float output, float mic, string outDevice, string micDevice)
        {
            testMode = true;
            lock (sync) { LevelMath.Push(outHist, output); LevelMath.Push(micHist, mic); outName = outDevice; micName = micDevice; }
        }

        public void Start()
        {
            lock (sync)   // called from the UI thread and from Update on a pool thread: only one reader thread
            {
                if (running || testMode) return;
                running = true;
            }
            thread = new Thread(Loop) { IsBackground = true, Name = "audio levels" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        /// <summary>Taskbar hidden: read slowly, nothing is drawn anyway.</summary>
        public void Pause(bool p) { paused = p; }
        public bool Paused { get { return paused; } }

        // ---- Core Audio (method order must match the Windows headers) ----

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumerator { void EnumAudioEndpoints(int flow, int state, out ICollection devices); }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICollection { void GetCount(out int count); void Item(int i, out IDevice device); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice
        {
            void Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            void OpenPropertyStore(int access, out IProps props);
        }
        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IProps { void GetCount(out int c); void GetAt(int i, out PropKey k); void GetValue(ref PropKey k, out PropVar v); }
        [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Fmt; public int Pid; }
        [StructLayout(LayoutKind.Sequential)] struct PropVar { public short Vt; short r1, r2, r3; public IntPtr P; IntPtr p2; }
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMeter { void GetPeakValue(out float peak); }
        [DllImport("ole32.dll")] static extern void PropVariantClear(ref PropVar v);

        class Dev { public string Name; public IMeter Meter; public float Last; }

        /// <summary>Let go of a COM object now, instead of whenever the garbage collector gets to it: this thread lists
        /// the devices every 5 seconds for as long as the app runs.</summary>
        static void Release(object o) { try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { } }

        static void ReleaseAll(List<Dev> devs) { foreach (var d in devs) Release(d.Meter); }

        static string NameOf(IDevice d)
        {
            IProps ps = null;
            try
            {
                d.OpenPropertyStore(0, out ps);
                var key = new PropKey { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };   // friendly name
                PropVar v; ps.GetValue(ref key, out v);
                string s = v.Vt == 31 ? Marshal.PtrToStringUni(v.P) : "";
                PropVariantClear(ref v);
                return s ?? "";
            }
            catch { return ""; }
            finally { Release(ps); }
        }

        static List<Dev> Devices(IEnumerator en, int flow)
        {
            var list = new List<Dev>();
            ICollection col = null;
            try
            {
                en.EnumAudioEndpoints(flow, 1 /* active */, out col);
                int n; col.GetCount(out n);
                for (int i = 0; i < n; i++)
                {
                    IDevice d = null;
                    try
                    {
                        col.Item(i, out d);
                        string name = NameOf(d);
                        if (!LevelMath.IsReal(name)) continue;
                        var iid = typeof(IMeter).GUID; object o;
                        d.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o);
                        list.Add(new Dev { Name = name, Meter = (IMeter)o });
                    }
                    catch { /* a device that went away while listing */ }
                    finally { Release(d); }
                }
                return list;
            }
            catch { ReleaseAll(list); throw; }
            finally { Release(col); }
        }

        void Loop()
        {
            IEnumerator en = null;
            List<Dev> outs = new List<Dev>(), mics = new List<Dev>();
            DateTime listed = DateTime.MinValue;
            int failures = 0;
            while (running && !testMode)   // test readings set: stop touching the real meters
            {
                try
                {
                    if (en == null) en = (IEnumerator)AppVolume.NewDeviceEnumerator();
                    if (paused) { Thread.Sleep(250); continue; }   // not on screen: don't touch the devices at all
                    if ((DateTime.UtcNow - listed).TotalSeconds > 5)   // devices plugged in / out
                    {
                        var newOuts = Devices(en, 0);
                        List<Dev> newMics;
                        try { newMics = Devices(en, 1); } catch { ReleaseAll(newOuts); throw; }
                        ReleaseAll(outs); ReleaseAll(mics);   // the last list's meters, done with now
                        outs = newOuts; mics = newMics;
                        listed = DateTime.UtcNow;
                    }
                    float o = Read(outs), m = Read(mics);
                    // the device shown: the loudest one right now (or the one shown before, when all are quiet)
                    Dev ob = Loudest(outs), mb = Loudest(mics);
                    lock (sync)
                    {
                        if (testMode) break;
                        LevelMath.Push(outHist, o);
                        LevelMath.Push(micHist, m);
                        if (ob != null && (ob.Last > 0.001 || outName.Length == 0)) outName = ob.Name;
                        if (mb != null && (mb.Last > 0.001 || micName.Length == 0)) micName = mb.Name;
                        if (outs.Count == 0) outName = "";
                        if (mics.Count == 0) micName = "";
                    }
                    failures = 0;
                }
                catch (Exception e)
                {
                    if (++failures == 1) Log.Error("audio levels", e);
                    ReleaseAll(outs); ReleaseAll(mics);
                    outs = new List<Dev>(); mics = new List<Dev>();
                    Release(en);
                    en = null; listed = DateTime.MinValue;   // start over
                    Thread.Sleep(Math.Min(10000, 500 * failures));
                }
                Thread.Sleep(40);
            }
            ReleaseAll(outs); ReleaseAll(mics); Release(en);
        }

        static float Read(List<Dev> devs)
        {
            float best = 0;
            foreach (var d in devs)
            {
                float v = 0;
                try { d.Meter.GetPeakValue(out v); } catch { v = 0; }
                d.Last = v;
                if (v > best) best = v;
            }
            return best;
        }

        static Dev Loudest(List<Dev> devs) { return devs.OrderByDescending(d => d.Last).FirstOrDefault(); }
    }

    /// <summary>Thin rounded bars, mirrored around the middle like a waveform, newest on the right.</summary>
    public class LevelBars : FrameworkElement
    {
        readonly float[] values;
        readonly double barWidth, gap;
        public Brush Fill;
        public Brush Quiet = Theme.B("#4a4f5a");
        /// <summary>Bars of clipping readings in red (the mic); off for the output.</summary>
        public bool ShowClipping;

        /// <summary>The colour of a bar for this reading.</summary>
        public Brush BrushFor(float v)
        {
            if (ShowClipping && LevelMath.Clipping(v)) return Theme.Danger;
            if (LevelMath.Height(v) <= 0.02) return Quiet;
            // the meter look: green in the middle, orange then red toward the tips (only while in its usual colour,
            // so a muted mic stays plain red)
            return Meter != null && Fill == MeterBase ? Meter : Fill;
        }

        /// <summary>Use the green-orange-red meter look whenever the bars are drawn in <paramref name="baseColor"/>.</summary>
        public void UseMeterGradient(Brush baseColor)
        {
            MeterBase = baseColor;
            Meter = MeterGradient(Height);
        }

        public Brush Meter { get; private set; }
        Brush MeterBase;

        public static readonly Color MeterGreen = (Color)ColorConverter.ConvertFromString("#7ee787"),
                                     MeterOrange = (Color)ColorConverter.ConvertFromString("#ffa94d"),
                                     MeterRed = (Color)ColorConverter.ConvertFromString("#ff6b6b");

        /// <summary>Top to bottom over the whole height (bars are mirrored around the middle): red, orange, green,
        /// green, orange, red. A short bar only reaches the green; a loud one reaches orange and red at its tips.</summary>
        public static LinearGradientBrush MeterGradient(double height)
        {
            var g = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, Math.Max(1, height)) };
            g.GradientStops.Add(new GradientStop(MeterRed, 0.0));
            g.GradientStops.Add(new GradientStop(MeterOrange, 0.14));
            g.GradientStops.Add(new GradientStop(MeterGreen, 0.30));
            g.GradientStops.Add(new GradientStop(MeterGreen, 0.70));
            g.GradientStops.Add(new GradientStop(MeterOrange, 0.86));
            g.GradientStops.Add(new GradientStop(MeterRed, 1.0));
            g.Freeze();
            return g;
        }

        public LevelBars(int count, double barWidth, double gap, double height, Brush fill)
        {
            values = new float[count];
            this.barWidth = barWidth;
            this.gap = gap;
            Fill = fill;
            Width = count * (barWidth + gap) - gap;
            Height = height;
            SnapsToDevicePixels = true;
        }

        public float[] Values { get { return values; } }
        public int Count { get { return values.Length; } }

        /// <summary>Redraw only when something changed (silence costs nothing).</summary>
        public void Set(float[] newer)
        {
            bool same = true;
            for (int i = 0; i < values.Length && i < newer.Length; i++) if (values[i] != newer[i]) { same = false; values[i] = newer[i]; }
            if (!same) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double h = Height, mid = h / 2;
            for (int i = 0; i < values.Length; i++)
            {
                double f = LevelMath.Height(values[i]);
                double bh = Math.Max(barWidth, f * h);   // silence: a small dot
                double x = i * (barWidth + gap);
                dc.DrawRoundedRectangle(BrushFor(values[i]), null, new Rect(x, mid - bh / 2, barWidth, bh), barWidth / 2, barWidth / 2);
            }
        }
    }

    // ---- taskbar item ----------------------------------------------------------------------------
    public class AudioLevelsWidget : Widget
    {
        public static readonly Brush OutColor = Theme.Accent, MicColor = Theme.Good;
        const int BarCount = 14;
        LevelBars outBars, micBars;
        TextBlock micIcon;
        DispatcherTimer timer;
        float[] outBuf = new float[BarCount], micBuf = new float[BarCount];
        bool shown = true;

        public override string Id { get { return "audio.levels"; } }
        public override string Title { get { return "Audio visualizer"; } }
        public override string Plugin { get { return "audio"; } }
        public override int Order { get { return 35; } }
        public override double IntervalSeconds { get { return 2; } }
        public override double PanelWidth { get { return 400; } }
        public LevelSource Src { get { return LevelSource.For(Host); } }

        public override void Update() { Src.Start(); Changed = false; }

        protected override FrameworkElement CreateView()
        {
            // a side taskbar: the speaker row over the mic row, with fewer, shorter bars
            bool v = Vertical;
            int count = v ? 8 : BarCount;
            double h = v ? 16 : 22;
            outBuf = new float[count]; micBuf = new float[count];
            var row = new StackPanel { Orientation = v ? Orientation.Vertical : Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                                       HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left, Tag = "levels" };
            var spk = SonarWidget.Icon(SonarWidget.Speaker, Theme.Dim, 9.5);
            spk.VerticalAlignment = VerticalAlignment.Center;
            spk.Margin = new Thickness(0, 0, 5, 0);
            outBars = new LevelBars(count, 2, 1.5, h, OutColor) { VerticalAlignment = VerticalAlignment.Center, Tag = "outbars" };
            micIcon = SonarWidget.Icon(SonarWidget.MicOn, Theme.Dim, 9.5);
            micIcon.VerticalAlignment = VerticalAlignment.Center;
            micIcon.Margin = new Thickness(v ? 0 : 10, 0, 5, 0);
            micBars = new LevelBars(count, 2, 1.5, h, MicColor) { VerticalAlignment = VerticalAlignment.Center, Tag = "micbars", ShowClipping = true };
            micBars.UseMeterGradient(MicColor);
            if (v)
            {
                var a = new StackPanel { Orientation = Orientation.Horizontal };
                a.Children.Add(spk); a.Children.Add(outBars);
                var b = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
                b.Children.Add(micIcon); b.Children.Add(micBars);
                row.Children.Add(a); row.Children.Add(b);
            }
            else
            {
                row.Children.Add(spk); row.Children.Add(outBars); row.Children.Add(micIcon); row.Children.Add(micBars);
            }
            row.ToolTip = "What you hear and your microphone, live";
            if (timer != null) timer.Stop();   // a fresh view (the taskbar turned): only one timer
            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
            timer.Tick += delegate { Draw(); };
            timer.Start();
            Src.Start();
            return row;
        }

        /// <summary>UI thread, 25 times a second: copy the newest readings into the bars (and the open pop-up).</summary>
        public void Draw()
        {
            if (!shown || outBars == null) return;
            Src.Copy(outBuf, micBuf);
            outBars.Set(outBuf);
            micBars.Set(micBuf);
            // mic muted in Sonar: say so on the icon
            var sonar = SonarSource.For(Host).State;
            var m = sonar == null ? null : sonar.Get(SonarLogic.Mic);
            bool muted = m != null && (m.Muted || m.Volume <= 0.001);
            micIcon.Text = muted ? SonarWidget.MicOff : SonarWidget.MicOn;
            micIcon.Foreground = muted ? Theme.Danger : Theme.Dim;
            micBars.Fill = muted ? Theme.Danger : MicColor;
            var p = panel;
            if (p != null && Host.PanelWidget == this) p.Draw();
        }

        public override void OnBarShownChanged(bool barShown)
        {
            shown = barShown;
            Src.Pause(!barShown);
            // off screen: the drawing timer only wakes up rarely
            if (timer != null) timer.Interval = TimeSpan.FromMilliseconds(barShown ? 40 : 1000);
        }

        public bool Drawing { get { return shown && timer != null && timer.Interval.TotalMilliseconds < 100; } }

        public override void OnClick() { Host.TogglePanel(this); }

        LevelsPanel panel;
        public LevelsPanel PanelView { get { return panel; } }
        public override void BuildPanel(PanelBuilder p) { panel = new LevelsPanel(this, p); }
    }

    public class LevelsPanel
    {
        const int Bars = 64;
        readonly AudioLevelsWidget w;
        readonly LevelBars outBars, micBars;
        readonly TextBlock outName, micName, outDb, micDb;
        readonly float[] outBuf = new float[Bars], micBuf = new float[Bars];

        public LevelsPanel(AudioLevelsWidget w, PanelBuilder p)
        {
            this.w = w;
            var top = new DockPanel { Margin = new Thickness(0, 0, 32, 4) };
            top.Children.Add(Lumen.Text("Audio", Lumen.Ink, 13, true));
            p.Add(top);
            double bw = Math.Max(2, Math.Floor((p.Width - (Bars - 1) * 2) / Bars));
            Block(p, "WHAT YOU HEAR", Lumen.Blue, bw, out outBars, out outName, out outDb, "out");
            Block(p, "MICROPHONE", Lumen.Success, bw, out micBars, out micName, out micDb, "mic");
            micBars.ShowClipping = true;
            micBars.UseMeterGradient(Lumen.Success);
            var note = Lumen.Text("Levels only: nothing is recorded. Real devices are shown (the loudest one), not virtual ones like Sonar's channels.", Lumen.Muted, 8);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 10, 0, 0);
            p.Add(note);
            Draw();
        }

        static void Block(PanelBuilder p, string head, Brush color, double bw, out LevelBars bars, out TextBlock name, out TextBlock db, string tag)
        {
            var row = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
            db = Lumen.Text("silent", Lumen.Muted, 9, true);
            db.Tag = tag + "db";
            DockPanel.SetDock(db, Dock.Right);
            row.Children.Add(db);
            row.Children.Add(Lumen.Overline(head, color));
            p.Add(row);
            name = Lumen.Text("", Lumen.Muted, 8.5);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.Tag = tag + "name";
            p.Add(name);
            bars = new LevelBars(Bars, bw, 2, 44, color) { Quiet = Lumen.EdgeStrong, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Tag = tag + "bars" };
            p.Add(bars);
        }

        public void Draw()
        {
            var src = w.Src;
            src.Copy(outBuf, micBuf);
            outBars.Set(outBuf);
            micBars.Set(micBuf);
            string on = src.OutName, mn = src.MicName;
            outName.Text = on.Length > 0 ? on : "No output device found";
            micName.Text = mn.Length > 0 ? mn : "No microphone found";
            outDb.Text = LevelMath.DbText(outBuf[Bars - 1]);
            micDb.Text = LevelMath.DbText(micBuf[Bars - 1]);
            outDb.Foreground = outBuf[Bars - 1] > 0.0001 ? Lumen.Ink : Lumen.Muted;
            micDb.Foreground = micBuf[Bars - 1] > 0.0001 ? Lumen.Ink : Lumen.Muted;
            // clipped in the last couple of seconds: say so
            if (micBuf.Skip(Bars - 50).Any(LevelMath.Clipping)) { micDb.Text = "clipping"; micDb.Foreground = Lumen.Danger; }
        }
    }
}
