// System section: CPU, RAM and GPU on the taskbar; a pop-up with live graphs, hardware names, VRAM,
// GPU temperature (NVIDIA), drives and uptime. No admin rights needed. The network counters sampled
// here are shown by the network section (Network.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace TaskbarWidgets.Widgets
{
    /// <summary>One reading of the fast stats (CPU, memory, network). Never changed once published.</summary>
    public class SysFast
    {
        public double? Cpu;                    // percent
        public double MemPercent;
        public ulong MemUsed, MemTotal;        // bytes
        public double? Down, Up;               // bytes per second
        public string Adapter = "";
        public double[] CpuHist = new double[0], MemHist = new double[0], DownHist = new double[0], UpHist = new double[0];
    }

    /// <summary>The colours of CPU, memory and GPU, like Task Manager: light blue, dark blue, purple.</summary>
    public static class SysColors
    {
        public static readonly Brush Cpu = Theme.B("#60cdff"), Ram = Theme.B("#3d7eea"), Gpu = Theme.B("#b17cf5");
    }

    /// <summary>One reading of the GPU. Never changed once published.</summary>
    public class SysGpu
    {
        public bool Available = true;
        public double? Usage;                  // percent
        public ulong? VramUsed, VramTotal;     // bytes
        public double? TempC;
        public double[] Hist = new double[0];
    }

    /// <summary>Pure calculations, kept apart so they can be tested.</summary>
    public static class SysMath
    {
        /// <summary>CPU busy percent from two GetSystemTimes readings (kernel time includes idle).</summary>
        public static double? CpuPercent(ulong idle0, ulong kernel0, ulong user0, ulong idle1, ulong kernel1, ulong user1)
        {
            if (idle1 < idle0 || kernel1 < kernel0 || user1 < user0) return null;   // counters reset / bad reading
            double idle = idle1 - idle0, total = (kernel1 - kernel0) + (double)(user1 - user0);
            if (total <= 0) return null;
            return Math.Max(0, Math.Min(100, (1 - idle / total) * 100));
        }

        /// <summary>Bytes per second between two counter readings; 0 if a counter went backwards (reset).</summary>
        public static double Rate(long before, long after, double seconds)
        {
            if (seconds <= 0 || after < before) return 0;
            return (after - before) / seconds;
        }

        /// <summary>"pid_1948_luid_0x00000000_0x0000edbf_phys_0_eng_0_engtype_3d" -> adapter "0x00000000_0x0000edbf", engine "3d".</summary>
        public static bool ParseGpuInstance(string name, out string adapter, out string engine)
        {
            adapter = engine = null;
            if (string.IsNullOrEmpty(name)) return false;
            int l = name.IndexOf("luid_", StringComparison.Ordinal), p = name.IndexOf("_phys_", StringComparison.Ordinal),
                e = name.LastIndexOf("engtype_", StringComparison.Ordinal);
            if (l < 0 || p < l || e < 0) return false;
            adapter = name.Substring(l + 5, p - l - 5);
            engine = name.Substring(e + 8).ToLowerInvariant();
            return adapter.Length > 0 && engine.Length > 0;
        }

        /// <summary>Overall GPU use the way Task Manager shows it: add up each engine type's use across
        /// all processes, then take the busiest engine on any adapter.</summary>
        public static double GpuPercent(IEnumerable<KeyValuePair<string, double>> perInstance)
        {
            var sums = new Dictionary<string, double>();
            foreach (var kv in perInstance)
            {
                string adapter, engine;
                if (!ParseGpuInstance(kv.Key, out adapter, out engine)) continue;
                double v = kv.Value;
                if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) continue;
                string key = adapter + "|" + engine;
                double cur;
                sums.TryGetValue(key, out cur);
                sums[key] = cur + v;
            }
            return sums.Count == 0 ? 0 : Math.Min(100, sums.Values.Max());
        }

        public static string RateText(double? bytesPerSecond)
        {
            if (bytesPerSecond == null || double.IsNaN(bytesPerSecond.Value) || double.IsInfinity(bytesPerSecond.Value)) return "–";
            double b = Math.Max(0, bytesPerSecond.Value);
            double kb = b / 1024, mb = kb / 1024, gb = mb / 1024;
            if (kb < 999.5) return kb.ToString("0", CultureInfo.InvariantCulture) + " KB/s";
            if (mb < 9.95) return mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
            if (mb < 999.5) return mb.ToString("0", CultureInfo.InvariantCulture) + " MB/s";
            return gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB/s";
        }

        public static string Gb(ulong bytes) { return (bytes / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB"; }

        public static string Percent(double? v)
        {
            return v == null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) ? "–" : ((int)Math.Round(Math.Max(0, Math.Min(100, v.Value)), MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + "%";
        }

        public static Brush LoadColor(double? v)
        {
            if (v == null || double.IsNaN(v.Value)) return Theme.Dim;
            return v >= 90 ? Theme.Danger : v >= 75 ? Theme.Warn : Theme.Fg;
        }

        public static string Uptime(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return "under a minute";
            if (t.TotalHours < 1) return (int)t.TotalMinutes + " min";
            if (t.TotalDays < 1) return (int)t.TotalHours + " h " + t.Minutes + " min";
            return (int)t.TotalDays + (t.Days == 1 ? " day " : " days ") + t.Hours + " h";
        }

        /// <summary>Add a value to a fixed-length history (oldest dropped).</summary>
        public static double[] Push(double[] hist, double v, int max)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
            var list = new List<double>(hist ?? new double[0]);
            list.Add(v);
            if (list.Count > max) list.RemoveRange(0, list.Count - max);
            return list.ToArray();
        }
    }

    public class SystemSource
    {
        const int HistoryLength = 60;
        static readonly Dictionary<Host, SystemSource> Sources = new Dictionary<Host, SystemSource>();

        public static SystemSource For(Host host)
        {
            lock (Sources)
            {
                SystemSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new SystemSource(host); Sources[host] = s; }
                return s;
            }
        }

        readonly Host host;
        readonly object fastLock = new object(), gpuLock = new object();
        volatile SysFast fast;
        volatile SysGpu gpu;
        public SysFast Fast { get { return fast; } }
        public SysGpu Gpu { get { return gpu; } }

        // fast-sample state
        long lastFastTicks;
        bool haveCpu;
        ulong idle0, kernel0, user0;
        Dictionary<string, long[]> net0 = new Dictionary<string, long[]>();
        long net0Ticks;
        string adapterName = "";

        // gpu-sample state
        long lastGpuTicks, lastTempTicks;
        PerformanceCounterCategory engineCat, memoryCat;
        Dictionary<string, CounterSample> engine0 = new Dictionary<string, CounterSample>();
        bool gpuBroken;
        int gpuFailures;   // in a row; the counters can be missing just after sign-in, or during a driver update

        /// <summary>How long to wait after the GPU counters failed this many times in a row: 1, 2, 4… minutes, at most 30.</summary>
        public static TimeSpan GpuRetryDelay(int failures) { return TimeSpan.FromMinutes(Math.Min(30, 1 << Math.Min(Math.Max(failures, 1) - 1, 5))); }
        double? tempC;
        bool noNvidiaTool;
        int tempErrors;

        public string CpuName, GpuName;
        public ulong? GpuVramFromRegistry;

        public SystemSource(Host host)
        {
            this.host = host;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    CpuName = k == null ? null : (k.GetValue("ProcessorNameString") as string ?? "").Trim();
            }
            catch { }
            ReadGpuName();
        }

        void ReadGpuName()
        {
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return;
                    foreach (string sub in cls.GetSubKeyNames())
                    {
                        if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                        using (var k = cls.OpenSubKey(sub))
                        {
                            string desc = k == null ? null : k.GetValue("DriverDesc") as string;
                            if (string.IsNullOrWhiteSpace(desc)) continue;
                            string d = desc.ToLowerInvariant();
                            if (d.Contains("virtual") || d.Contains("basic display") || d.Contains("remote") || d.Contains("parsec") || d.Contains("meta ")) continue;
                            ulong? mem = null;
                            object q = k.GetValue("HardwareInformation.qwMemorySize");
                            if (q is long) mem = (ulong)(long)q;
                            else if (q is byte[] && ((byte[])q).Length >= 8) mem = BitConverter.ToUInt64((byte[])q, 0);
                            object m32 = k.GetValue("HardwareInformation.MemorySize");
                            if (mem == null && m32 is int) mem = (uint)(int)m32;
                            else if (mem == null && m32 is byte[] && ((byte[])m32).Length >= 4) mem = BitConverter.ToUInt32((byte[])m32, 0);
                            // prefer the card with the most memory (a dedicated GPU over integrated graphics)
                            if (GpuName == null || (mem ?? 0) > (GpuVramFromRegistry ?? 0)) { GpuName = desc.Trim(); GpuVramFromRegistry = mem; }
                        }
                    }
                }
            }
            catch { }
        }

        // ---- CPU / memory / network ------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        public static TimeSpan Uptime() { return TimeSpan.FromMilliseconds(GetTickCount64()); }

        /// <summary>Returns true when a new reading was published. Several widgets call this every
        /// second; only one actually samples.</summary>
        bool testMode;

        /// <summary>Test hook: show these readings and never sample the real machine.</summary>
        public void SetTestState(SysFast f, SysGpu g)
        {
            testMode = true;
            fast = f;
            gpu = g;
        }

        public bool SampleFast()
        {
            if (testMode) return false;
            long now = Host.Mono();
            if (now - Interlocked.Read(ref lastFastTicks) < TimeSpan.TicksPerMillisecond * 900) return false;
            if (!Monitor.TryEnter(fastLock)) return false;
            try
            {
                if (now - Interlocked.Read(ref lastFastTicks) < TimeSpan.TicksPerMillisecond * 900) return false;
                Interlocked.Exchange(ref lastFastTicks, now);
                var prev = fast ?? new SysFast();
                var s = new SysFast();

                long i1, k1, u1;
                if (GetSystemTimes(out i1, out k1, out u1))
                {
                    if (haveCpu) s.Cpu = SysMath.CpuPercent(idle0, kernel0, user0, (ulong)i1, (ulong)k1, (ulong)u1);
                    idle0 = (ulong)i1; kernel0 = (ulong)k1; user0 = (ulong)u1;
                    haveCpu = true;
                }
                if (s.Cpu == null && prev.Cpu != null) s.Cpu = prev.Cpu;   // a bad reading: keep the last one

                var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref m) && m.ullTotalPhys > 0)
                {
                    s.MemTotal = m.ullTotalPhys;
                    s.MemUsed = m.ullTotalPhys - Math.Min(m.ullAvailPhys, m.ullTotalPhys);
                    s.MemPercent = 100.0 * s.MemUsed / s.MemTotal;
                }

                SampleNetwork(s, now);

                s.CpuHist = s.Cpu == null ? prev.CpuHist : SysMath.Push(prev.CpuHist, s.Cpu.Value, HistoryLength);
                s.MemHist = SysMath.Push(prev.MemHist, s.MemPercent, HistoryLength);
                s.DownHist = s.Down == null ? prev.DownHist : SysMath.Push(prev.DownHist, s.Down.Value, HistoryLength);
                s.UpHist = s.Up == null ? prev.UpHist : SysMath.Push(prev.UpHist, s.Up.Value, HistoryLength);
                fast = s;
                return true;
            }
            finally { Monitor.Exit(fastLock); }
        }

        public static bool CountsAsNetwork(NetworkInterface n)
        {
            if (n.OperationalStatus != OperationalStatus.Up) return false;
            var t = n.NetworkInterfaceType;
            if (t == NetworkInterfaceType.Loopback || t == NetworkInterfaceType.Tunnel || t == NetworkInterfaceType.Unknown) return false;
            // virtual adapters (VirtualBox, Hyper-V, VPN clients...) mostly carry traffic that the real
            // adapter also counts: leave them out so it isn't counted twice
            string d = ((n.Description ?? "") + " " + (n.Name ?? "")).ToLowerInvariant();
            return !(d.Contains("virtual") || d.Contains("hyper-v") || d.Contains("vpn") || d.Contains("tap-") || d.Contains("wireguard")
                     || d.Contains("vethernet") || d.Contains("loopback") || d.Contains("pseudo"));
        }

        List<NetworkInterface> netAdapters;
        long netListedTicks;
        void SampleNetwork(SysFast s, long now)
        {
            var current = new Dictionary<string, long[]>();
            string busiest = null;
            long busiestTotal = -1;
            try
            {
                // listing the adapters costs about 7 ms, reading one's counters 0.05 ms: list them every 15 seconds, read every second
                if (netAdapters == null || now - netListedTicks > TimeSpan.TicksPerSecond * 15)
                {
                    netAdapters = NetworkInterface.GetAllNetworkInterfaces().Where(CountsAsNetwork).ToList();
                    netListedTicks = now;
                }
                foreach (var n in netAdapters)
                {
                    try
                    {
                        var st = n.GetIPStatistics();
                        current[n.Id] = new[] { st.BytesReceived, st.BytesSent };
                        long total = st.BytesReceived + st.BytesSent;
                        if (total > busiestTotal) { busiestTotal = total; busiest = n.Description; }
                    }
                    catch { netAdapters = null; /* adapter went away while we read it: list them again next time */ }
                }
            }
            catch (Exception e) { Log.Error("system: network", e); return; }

            double seconds = net0Ticks == 0 ? 0 : (now - net0Ticks) / (double)TimeSpan.TicksPerSecond;
            if (seconds > 0)
            {
                double down = 0, up = 0;
                foreach (var kv in current)
                {
                    long[] before;
                    if (!net0.TryGetValue(kv.Key, out before)) continue;   // new adapter: no rate yet
                    down += SysMath.Rate(before[0], kv.Value[0], seconds);
                    up += SysMath.Rate(before[1], kv.Value[1], seconds);
                }
                s.Down = down;
                s.Up = up;
            }
            net0 = current;
            net0Ticks = now;
            if (busiest != null) adapterName = busiest;
            s.Adapter = current.Count == 0 ? "No connection" : adapterName;
        }

        // ---- GPU ---------------------------------------------------------------------------------
        public bool SampleGpu(bool panelOpen)
        {
            if (testMode) return false;
            long now = Host.Mono();
            if (gpuBroken && now - Interlocked.Read(ref lastGpuTicks) < GpuRetryDelay(gpuFailures).Ticks) return false;
            if (now - Interlocked.Read(ref lastGpuTicks) < TimeSpan.TicksPerMillisecond * 1800) return false;
            if (!Monitor.TryEnter(gpuLock)) return false;
            try
            {
                Interlocked.Exchange(ref lastGpuTicks, now);
                var prev = gpu ?? new SysGpu();
                var g = new SysGpu { VramTotal = GpuVramFromRegistry };
                try
                {
                    if (engineCat == null)
                    {
                        if (!PerformanceCounterCategory.Exists("GPU Engine")) throw new InvalidOperationException("no GPU Engine counters");
                        engineCat = new PerformanceCounterCategory("GPU Engine");
                    }
                    var data = engineCat.ReadCategory();   // the first read is slow (~0.5-5 s); later ones take ~1 ms
                    var util = data["Utilization Percentage"];
                    var now0 = new Dictionary<string, CounterSample>();
                    var values = new List<KeyValuePair<string, double>>();
                    if (util != null)
                    {
                        foreach (InstanceData inst in util.Values)
                        {
                            now0[inst.InstanceName] = inst.Sample;
                            CounterSample before;
                            if (engine0.TryGetValue(inst.InstanceName, out before))
                            {
                                try { values.Add(new KeyValuePair<string, double>(inst.InstanceName, CounterSample.Calculate(before, inst.Sample))); }
                                catch { }
                            }
                        }
                    }
                    if (engine0.Count > 0) g.Usage = SysMath.GpuPercent(values);
                    engine0 = now0;
                    if (gpuBroken) Log.Write("system: GPU usage is available again");
                    gpuBroken = false; gpuFailures = 0;
                }
                catch (Exception e)
                {
                    // counters missing or disabled: hide the GPU item, and look again later (they often appear a little
                    // after sign-in, and come back after a driver update)
                    engineCat = null; engine0.Clear();
                    gpuFailures++;
                    if (!gpuBroken) Log.Write("system: GPU usage isn't available right now (" + e.Message + "); the GPU item is hidden until it is");
                    gpuBroken = true;
                    g.Available = false;
                    gpu = g;
                    return true;
                }

                try
                {
                    if (memoryCat == null && PerformanceCounterCategory.Exists("GPU Adapter Memory")) memoryCat = new PerformanceCounterCategory("GPU Adapter Memory");
                    if (memoryCat != null)
                    {
                        var used = memoryCat.ReadCategory()["Dedicated Usage"];
                        ulong max = 0;
                        if (used != null) foreach (InstanceData inst in used.Values) max = Math.Max(max, (ulong)Math.Max(0, inst.RawValue));
                        if (max > 0) g.VramUsed = max;
                    }
                }
                catch { }

                if (panelOpen && !noNvidiaTool && now - lastTempTicks > TimeSpan.TicksPerSecond * 5)
                {
                    lastTempTicks = now;
                    tempC = ReadNvidiaTemp();
                }
                g.TempC = panelOpen ? tempC : null;
                g.Usage = g.Usage ?? prev.Usage;
                g.Hist = g.Usage == null ? prev.Hist : SysMath.Push(prev.Hist, g.Usage.Value, HistoryLength / 2);
                gpu = g;
                return true;
            }
            finally { Monitor.Exit(gpuLock); }
        }

        double? ReadNvidiaTemp()
        {
            string tool = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
            if (!File.Exists(tool)) { noNvidiaTool = true; return null; }
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(tool, "--query-gpu=temperature.gpu --format=csv,noheader,nounits")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                }))
                {
                    var read = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } return null; }
                    string first = (read.Result ?? "").Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0);
                    double t;
                    tempErrors = 0;
                    return first != null && double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out t) && t > 0 && t < 150 ? t : (double?)null;
                }
            }
            catch { if (++tempErrors >= 5) noNvidiaTool = true; return null; }   // one hiccup (a driver update, a busy GPU) mustn't end it for the run
        }

        // ---- the pop-up, updated in place every second ----------------------------------------------
        SystemPanel panel;
        public SystemPanel Panel { get { return panel; } }
        public void SetPanel(SystemPanel p) { panel = p; }
        public bool PanelOpen
        {
            get { var w = host.PanelWidget; return w != null && w.Plugin == "system"; }
        }
    }

    // ---- taskbar items ---------------------------------------------------------------------------
    public abstract class SysWidget : Widget
    {
        protected TextBlock label, value;

        public override string Plugin { get { return "system"; } }
        public override string PanelKey { get { return "system"; } }
        public override double IntervalSeconds { get { return 1; } }
        public override bool Ready { get { return Src.Fast != null; } }

        protected SystemSource Src { get { return SystemSource.For(Host); } }

        public override void Update()
        {
            Src.SampleFast();
            Changed = false;   // the pop-up updates itself in place; never rebuild it
        }

        public override void OnClick() { Host.TogglePanel(this); }
        public override void BuildPanel(PanelBuilder p) { Src.SetPanel(new SystemPanel(Src, p)); }

        public override void Refresh()
        {
            Show();
            ShowMeter();
            var panel = Src.Panel;
            if (panel != null && Src.PanelOpen) panel.Update();
        }

        protected abstract string LabelText { get; }
        protected abstract string Widest { get; }   // the widest the value can get: keeps the width steady
        protected abstract void Show();

        public override double ItemPadding { get { return 6; } }   // labels sit under the numbers: items can be closer

        /// <summary>A number with a small label under it, centred. The number keeps the width of
        /// <paramref name="widest"/> so the section doesn't change width as values change.</summary>
        protected static StackPanel Stat(string labelText, string widest, bool bold, out TextBlock number, out TextBlock caption)
        {
            number = Theme.Text("–", Theme.Dim, 10, bold);
            number.TextAlignment = TextAlignment.Center;
            var probe = Theme.Text(widest, Theme.Fg, 10, bold);
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            number.MinWidth = Math.Ceiling(probe.DesiredSize.Width);
            caption = Theme.Text(labelText, Theme.Dim, 6.5, true);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            caption.Margin = new Thickness(0, -2, 0, 0);
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(number);
            stack.Children.Add(caption);
            return stack;
        }

        public const double MeterWidth = 50, MeterHeight = 4, VerticalMeterWidth = 34;
        protected Border meterFill;
        double meterW = MeterWidth;

        /// <summary>Recent readings (oldest first), for the pop-up's graphs.</summary>
        protected abstract double[] History { get; }
        /// <summary>Its colour (the same as its graph in the pop-up).</summary>
        protected abstract Brush BarColor { get; }
        /// <summary>The reading now (percent), or null.</summary>
        protected abstract double? Current { get; }

        protected override FrameworkElement CreateView()
        {
            meterW = Vertical ? VerticalMeterWidth : MeterWidth;
            if (Vertical)
            {
                // a side taskbar: label, then the percentage, then the meter, centred
                var v = new StackPanel { Width = meterW, VerticalAlignment = VerticalAlignment.Center, Tag = "meter" };
                label = Theme.Text(LabelText, Theme.Dim, 6.5, true);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                value = Theme.Text("–", Theme.Dim, 9.5, true);
                value.HorizontalAlignment = HorizontalAlignment.Center;
                value.Margin = new Thickness(0, -2, 0, 0);
                v.Children.Add(label);
                v.Children.Add(value);
                var vtrack = new Grid { Height = MeterHeight, Margin = new Thickness(0, 2, 0, 0) };
                vtrack.Children.Add(new Border { Background = Theme.PanelBorder, CornerRadius = new CornerRadius(MeterHeight / 2) });
                meterFill = new Border { CornerRadius = new CornerRadius(MeterHeight / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = BarColor, Tag = "fill" };
                vtrack.Children.Add(meterFill);
                v.Children.Add(vtrack);
                Show();
                ShowMeter();
                return v;
            }
            // label and percentage on one line, a thin meter under them (the SteelSeries volume's look)
            var st = new StackPanel { Width = MeterWidth, VerticalAlignment = VerticalAlignment.Center, Tag = "meter" };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            label = Theme.Text(LabelText, Theme.Dim, 7.25, true);   // 1 px bigger than the other small labels
            label.VerticalAlignment = VerticalAlignment.Bottom;
            label.Margin = new Thickness(0, 0, 0, 1);
            top.Children.Add(label);
            value = Theme.Text("–", Theme.Dim, 9.75, true);
            value.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(value, 1);
            top.Children.Add(value);
            st.Children.Add(top);
            var track = new Grid { Height = MeterHeight, Margin = new Thickness(0, 3, 0, 0) };
            track.Children.Add(new Border { Background = Theme.PanelBorder, CornerRadius = new CornerRadius(MeterHeight / 2) });
            meterFill = new Border { CornerRadius = new CornerRadius(MeterHeight / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = BarColor, Tag = "fill" };
            track.Children.Add(meterFill);
            st.Children.Add(track);
            Show();
            ShowMeter();
            return st;
        }

        /// <summary>The meter: filled to the reading, in its colour; yellow from 75%, red from 90% (like the number).</summary>
        protected void ShowMeter()
        {
            if (meterFill == null) return;
            double? v = Current;
            double f = v == null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) ? 0 : Math.Max(0, Math.Min(100, v.Value)) / 100;
            meterFill.Width = f * meterW;
            meterFill.Background = v >= 90 ? Theme.Danger : v >= 75 ? Theme.Warn : BarColor;
        }

        protected void SetPercent(double? v)
        {
            if (value == null) return;
            value.Text = SysMath.Percent(v);
            value.Foreground = SysMath.LoadColor(v);
        }
    }

    public class SysCpu : SysWidget
    {
        public override string Id { get { return "system.cpu"; } }
        public override string Title { get { return "System: CPU"; } }
        public override int Order { get { return 30; } }
        protected override string LabelText { get { return "CPU"; } }
        protected override string Widest { get { return "100%"; } }
        protected override void Show() { var f = Src.Fast; SetPercent(f == null ? null : f.Cpu); }
        protected override double[] History { get { var f = Src.Fast; return f == null ? null : f.CpuHist; } }
        protected override Brush BarColor { get { return SysColors.Cpu; } }
        protected override double? Current { get { var f = Src.Fast; return f == null ? null : f.Cpu; } }
    }

    public class SysRam : SysWidget
    {
        public override string Id { get { return "system.ram"; } }
        public override string Title { get { return "System: memory"; } }
        public override int Order { get { return 31; } }
        protected override string LabelText { get { return "RAM"; } }
        protected override string Widest { get { return "100%"; } }
        protected override void Show() { var f = Src.Fast; SetPercent(f == null || f.MemTotal == 0 ? (double?)null : f.MemPercent); }
        protected override double[] History { get { var f = Src.Fast; return f == null ? null : f.MemHist; } }
        protected override Brush BarColor { get { return SysColors.Ram; } }
        protected override double? Current { get { var f = Src.Fast; return f == null || f.MemTotal == 0 ? (double?)null : f.MemPercent; } }
    }

    public class SysGpuItem : SysWidget
    {
        public override string Id { get { return "system.gpu"; } }
        public override string Title { get { return "System: GPU"; } }
        public override int Order { get { return 32; } }
        protected override string LabelText { get { return "GPU"; } }
        protected override string Widest { get { return "100%"; } }

        public override void Update()
        {
            base.Update();
            Src.SampleGpu(Src.PanelOpen);
            var g = Src.Gpu;
            Visible = g == null || g.Available;
        }

        protected override void Show() { var g = Src.Gpu; SetPercent(g == null ? null : g.Usage); }
        protected override double[] History { get { var g = Src.Gpu; return g == null ? null : g.Hist; } }
        protected override Brush BarColor { get { return SysColors.Gpu; } }
        protected override double? Current { get { var g = Src.Gpu; return g == null ? null : g.Usage; } }
    }

    // ---- pop-up -----------------------------------------------------------------------------------
    public class SystemPanel
    {
        readonly SystemSource src;
        readonly TextBlock uptime, cpuNow, memNow, memDetail, gpuNow, gpuDetail;
        readonly Graph cpuGraph, memGraph, gpuGraph;
        readonly StackPanel gpuBlock;

        public SystemPanel(SystemSource src, PanelBuilder p)
        {
            this.src = src;
            var top = new DockPanel { Margin = new Thickness(0, 0, 32, 4) };
            uptime = Lumen.Text("", Lumen.Muted, 8);
            uptime.VerticalAlignment = VerticalAlignment.Bottom;
            DockPanel.SetDock(uptime, Dock.Right);
            top.Children.Add(uptime);
            top.Children.Add(Lumen.Text("System", Lumen.Ink, 13, true));
            p.Add(top);

            p.Add(Block("CPU", src.CpuName ?? "Processor", Environment.ProcessorCount + " threads", out cpuNow, out cpuGraph, SysColors.Cpu));
            TextBlock memName;
            p.Add(Block("MEMORY", "", null, out memNow, out memGraph, SysColors.Ram, out memName));
            memDetail = memName;
            TextBlock gpuName;
            gpuBlock = Block("GPU", src.GpuName ?? "Graphics", null, out gpuNow, out gpuGraph, SysColors.Gpu, out gpuName);
            gpuDetail = gpuName;
            p.Add(gpuBlock);

            p.Head("DRIVES");
            try
            {
                // which drives there are is instant; their sizes are read in the background, because a sleeping or
                // failing disk can take seconds to answer and the whole bar would freeze meanwhile
                foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed))
                {
                    var drive = d;
                    string name = d.Name.TrimEnd('\\');
                    var slot = new Border { Child = DriveRow(name, 1, 1, true) };
                    p.Add(slot);
                    var disp = slot.Dispatcher;
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate
                    {
                        long total = 0, free = 0;
                        bool ok = false;
                        try { if (drive.IsReady) { total = drive.TotalSize; free = drive.AvailableFreeSpace; ok = total > 0; } } catch { }
                        try
                        {
                            disp.BeginInvoke(new Action(delegate
                            {
                                if (ok) slot.Child = DriveRow(name, total, free, false);
                                else slot.Visibility = Visibility.Collapsed;   // not ready (card reader, locked BitLocker drive…)
                            }));
                        }
                        catch { }
                    });
                }
            }
            catch (Exception e) { p.Line("Couldn't read the drives.", Lumen.Muted, 9); Log.Error("system: drives", e); }
            Update();
        }

        StackPanel Block(string head, string name, string extra, out TextBlock now, out Graph graph, Brush color)
        {
            TextBlock ignored;
            return Block(head, name, extra, out now, out graph, color, out ignored);
        }

        StackPanel Block(string head, string name, string extra, out TextBlock now, out Graph graph, Brush color, out TextBlock detail)
        {
            var block = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            var row = new DockPanel();
            now = Lumen.Text("–", Lumen.Ink, 10, true);
            DockPanel.SetDock(now, Dock.Right);
            row.Children.Add(now);
            var h = Lumen.Overline(head, color);
            row.Children.Add(h);
            block.Children.Add(row);
            detail = Lumen.Text(name + (extra != null ? "  ·  " + extra : ""), Lumen.Muted, 9);
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            block.Children.Add(detail);
            graph = new Graph(color) { Margin = new Thickness(0, 4, 0, 0) };
            block.Children.Add(graph);
            return block;
        }

        static FrameworkElement DriveRow(string name, long total, long free, bool reading)
        {
            double usedFrac = reading ? 0 : Math.Max(0, Math.Min(1, (total - free) / (double)total));
            var g = new Grid { Margin = new Thickness(0, 3, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });   // same for every drive: bars line up
            g.Children.Add(Lumen.Text(name, Lumen.Ink, 9, true));
            var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            track.Children.Add(new Border { Background = Lumen.Surface3, CornerRadius = new CornerRadius(3) });
            var fillCol = new Grid();
            fillCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(usedFrac, 0.0001), GridUnitType.Star) });
            fillCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - usedFrac, 0.0001), GridUnitType.Star) });
            if (!reading) fillCol.Children.Add(new Border { Background = usedFrac >= 0.9 ? Lumen.Danger : Lumen.Blue, CornerRadius = new CornerRadius(3) });
            track.Children.Add(fillCol);
            Grid.SetColumn(track, 1);
            g.Children.Add(track);
            var text = Lumen.Text(reading ? "reading…" : SysMath.Gb((ulong)Math.Max(0, free)) + " free of " + SysMath.Gb((ulong)total), Lumen.Muted, 8);
            text.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(text, 2);
            g.Children.Add(text);
            return g;
        }

        object drawnFast, drawnGpu;

        /// <summary>UI thread: push the newest readings into the open pop-up.</summary>
        public void Update()
        {
            uptime.Text = "up " + SysMath.Uptime(SystemSource.Uptime());
            var f = src.Fast;
            // the CPU, memory and GPU items each ask for this once a second: draw once per new reading
            var gNow = src.Gpu;
            if (f != null && ReferenceEquals(f, drawnFast) && ReferenceEquals(gNow, drawnGpu)) return;
            drawnFast = f; drawnGpu = gNow;
            if (f != null)
            {
                cpuNow.Text = SysMath.Percent(f.Cpu);
                cpuNow.Foreground = Lumen.Of(SysMath.LoadColor(f.Cpu));
                cpuGraph.Set(f.CpuHist, 100);
                memNow.Text = f.MemTotal == 0 ? "–" : SysMath.Percent(f.MemPercent);
                memNow.Foreground = Lumen.Of(SysMath.LoadColor(f.MemTotal == 0 ? (double?)null : f.MemPercent));
                memDetail.Text = f.MemTotal == 0 ? "" : SysMath.Gb(f.MemUsed) + " used of " + SysMath.Gb(f.MemTotal);
                memGraph.Set(f.MemHist, 100);
            }
            var g = src.Gpu;
            gpuBlock.Visibility = g != null && !g.Available ? Visibility.Collapsed : Visibility.Visible;
            if (g != null && g.Available)
            {
                gpuNow.Text = SysMath.Percent(g.Usage);
                gpuNow.Foreground = Lumen.Of(SysMath.LoadColor(g.Usage));
                var bits = new List<string> { src.GpuName ?? "Graphics" };
                // a total that is smaller than what's used is a wrong total (the registry keeps 4 GB for a bigger card)
                if (g.VramUsed != null && g.VramTotal != null && g.VramTotal >= g.VramUsed && g.VramTotal > 0) bits.Add(SysMath.Gb(g.VramUsed.Value) + " of " + SysMath.Gb(g.VramTotal.Value) + " VRAM");
                else if (g.VramUsed != null) bits.Add(SysMath.Gb(g.VramUsed.Value) + " VRAM used");
                if (g.TempC != null) bits.Add(Math.Round(g.TempC.Value).ToString(CultureInfo.InvariantCulture) + " °C");
                gpuDetail.Text = string.Join("  ·  ", bits);
                gpuGraph.Set(g.Hist, 100, null, 30);   // a reading every 2 s
            }
        }
    }

    /// <summary>A few thin bars rising from the bottom, one per recent reading (0-100%), newest on the right.
    /// Bars at 75% and over turn yellow, 90% and over red, like the numbers.</summary>
    public class UsageBars : FrameworkElement
    {
        public const int DefaultCount = 10;
        const double BarW = 2, Gap = 1.5, H = 20;
        readonly double[] values;
        Brush color = Theme.Accent;
        static readonly Brush Track = Theme.B("#33ffffff");

        public UsageBars(int count)
        {
            values = new double[Math.Max(1, count)];
            Width = values.Length * (BarW + Gap) - Gap;
            Height = H;
            SnapsToDevicePixels = true;
        }

        public double[] Values { get { return values; } }
        public Brush Color { get { return color; } }

        /// <summary>Show the newest readings (missing / odd ones count as 0); redraws only on a change.</summary>
        public void Set(double[] history, Brush c)
        {
            bool changed = c != color;
            color = c ?? Theme.Accent;
            int n = values.Length, have = history == null ? 0 : history.Length;
            for (int i = 0; i < n; i++)
            {
                int k = have - n + i;
                double v = k >= 0 && k < have ? history[k] : 0;
                if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
                v = Math.Max(0, Math.Min(100, v));
                if (v != values[i]) { values[i] = v; changed = true; }
            }
            if (changed) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            for (int i = 0; i < values.Length; i++)
            {
                double x = i * (BarW + Gap);
                dc.DrawRoundedRectangle(Track, null, new Rect(x, 0, BarW, H), 1, 1);
                double h = Math.Max(1, values[i] / 100 * H);
                Brush b = values[i] >= 90 ? Theme.Danger : values[i] >= 75 ? Theme.Warn : color;
                dc.DrawRoundedRectangle(b, null, new Rect(x, H - h, BarW, h), 1, 1);
            }
        }
    }

    /// <summary>A small filled line graph of recent values. Stretches to whatever width it is given.</summary>
    public class Graph : Grid
    {
        const double H = 30, FallbackWidth = 428;
        readonly Polygon area = new Polygon();
        readonly Polyline line = new Polyline(), line2 = new Polyline();
        double[] lastValues, lastSecond;
        double lastMax;
        int lastSlots = 60;

        public Graph(Brush color)
        {
            Height = H;
            Background = Lumen.Surface2;
            ClipToBounds = true;
            var c = ((SolidColorBrush)color).Color;
            var fill = new SolidColorBrush(Color.FromArgb(50, c.R, c.G, c.B));
            fill.Freeze();
            area.Fill = fill;
            line.Stroke = color;
            line.StrokeThickness = 1.4;
            line2.Stroke = Lumen.Muted;
            line2.StrokeThickness = 1;
            line2.StrokeDashArray = new DoubleCollection { 3, 2 };
            Children.Add(area);
            Children.Add(line);
            Children.Add(line2);
            SizeChanged += delegate { Draw(); };
        }

        /// <summary>Plot values (oldest first) scaled to <paramref name="max"/>; an optional second line too.</summary>
        /// <param name="slots">How many readings fill the full width (one minute's worth).</param>
        public void Set(double[] values, double max, double[] second = null, int slots = 60)
        {
            lastValues = values; lastSecond = second; lastMax = max; lastSlots = slots;
            Draw();
        }

        void Draw()
        {
            double w = ActualWidth > 1 ? ActualWidth : FallbackWidth;
            line.Points = Points(lastValues, lastMax, lastSlots, w);
            var pts = line.Points;
            var poly = new PointCollection();
            if (pts.Count > 1)
            {
                poly.Add(new Point(pts[0].X, H));
                foreach (var p in pts) poly.Add(p);
                poly.Add(new Point(pts[pts.Count - 1].X, H));
            }
            area.Points = poly;
            line2.Points = lastSecond == null ? new PointCollection() : Points(lastSecond, lastMax, lastSlots, w);
        }

        static PointCollection Points(double[] values, double max, int slots, double width)
        {
            var pc = new PointCollection();
            if (values == null || values.Length < 2 || !(max > 0) || slots < 2) return pc;
            double step = width / (slots - 1);
            int start = slots - values.Length;   // the newest value sits at the right edge
            for (int i = 0; i < values.Length; i++)
            {
                double v = values[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
                double y = H - 2 - Math.Max(0, Math.Min(1, v / max)) * (H - 4);
                pc.Add(new Point(Math.Max(0, start + i) * step, y));
            }
            return pc;
        }
    }
}
