// Network section: live download / upload speed and ping on the taskbar, coloured when the connection
// gets bad. The pop-up has speed and ping graphs, a plain-words diagnosis (your Wi-Fi / router or your
// provider), connection details and an on-demand speed test (speed.cloudflare.com).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskbarWidgets.Widgets
{
    /// <summary>Details of the connection in use. Never changed once published.</summary>
    public class NetInfo
    {
        public bool Connected;
        public string Adapter = "", Kind = "", LocalIp = "", Gateway = "", Dns = "";
        public bool Wireless;
        public long LinkBps;                     // bits per second, 0 = unknown
        public string Ssid, Band, Radio;         // Wi-Fi only, when Windows will tell
        public int? Signal;                      // percent
        public double? RxMbps;

        public NetInfo Copy() { return (NetInfo)MemberwiseClone(); }
    }

    /// <summary>Ping history for the router and the internet (null = no answer). Never changed once published.</summary>
    public class NetState
    {
        public NetInfo Info = new NetInfo();
        public double?[] Router = new double?[0], Internet = new double?[0];
    }

    public class NetPingStats
    {
        public double? Last, Avg, Jitter;
        public double LossPct;
        public int Count;
        public bool Down;                        // the last three all went unanswered
    }

    /// <summary>A speed test, finished or under way. Never changed once published.</summary>
    public class SpeedTestResult
    {
        public string Phase = "idle";            // idle, latency, download, upload, done, failed
        public double? DownBps, UpBps, PingMs;   // bits per second
        public double LiveBps;
        public long BytesUsed;
        public DateTime At;
        public string Error;
        public bool Running { get { return Phase == "latency" || Phase == "download" || Phase == "upload"; } }
        public SpeedTestResult Copy() { return (SpeedTestResult)MemberwiseClone(); }
    }

    /// <summary>Pure calculations, kept apart so they can be tested.</summary>
    public static class NetMath
    {
        public const int LossWindow = 30, RecentWindow = 5;

        static bool Finite(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }

        public static NetPingStats Stats(double?[] hist, int window)
        {
            var s = new NetPingStats();
            if (hist == null || hist.Length == 0 || window < 1) return s;
            var recent = hist.Skip(Math.Max(0, hist.Length - window)).ToArray();
            Func<double?, bool> good = v => v != null && Finite(v.Value) && v.Value >= 0;
            var ok = recent.Where(good).Select(v => v.Value).ToList();
            s.Count = recent.Length;
            s.LossPct = 100.0 * (recent.Length - ok.Count) / recent.Length;
            var last = recent[recent.Length - 1];
            s.Last = good(last) ? last : null;
            if (ok.Count > 0) s.Avg = ok.Average();
            if (ok.Count > 1)
            {
                double sum = 0;
                for (int i = 1; i < ok.Count; i++) sum += Math.Abs(ok[i] - ok[i - 1]);
                s.Jitter = sum / (ok.Count - 1);
            }
            s.Down = recent.Length >= 3 && recent.Skip(recent.Length - 3).All(v => !good(v));
            return s;
        }

        /// <summary>-1 checking, 0 good, 1 fair, 2 poor, 3 offline.</summary>
        public static int Quality(bool connected, NetPingStats recent, NetPingStats window)
        {
            if (!connected) return 3;
            if (recent == null || recent.Count == 0) return -1;
            if (recent.Down) return 3;
            double ms = recent.Avg ?? 9999, loss = window == null ? 0 : window.LossPct, jitter = window == null ? 0 : window.Jitter ?? 0;
            if (ms >= 150 || loss >= 10) return 2;
            if (ms >= 80 || loss >= 3 || jitter >= 30) return 1;
            return 0;
        }

        public static string QualityText(int q)
        {
            return q == 0 ? "Good" : q == 1 ? "Fair" : q == 2 ? "Poor" : q == 3 ? "Offline" : "Checking…";
        }

        public static Brush QualityColor(int q)
        {
            return q == 0 ? Theme.Good : q == 1 ? Theme.Warn : q >= 2 ? Theme.Danger : Theme.Dim;
        }

        /// <summary>What's wrong (or not), in plain words: is it the local link or past the router?</summary>
        public static string Diagnose(NetInfo info, NetPingStats router, NetPingStats net)
        {
            if (info == null || !info.Connected) return "Not connected to any network.";
            if (net == null || net.Count == 0) return "Checking the connection…";
            bool hasRouter = !string.IsNullOrEmpty(info.Gateway);
            bool routerAnswers = hasRouter && router != null && router.Avg != null;
            int q = Quality(true, net, net);
            string weak = info.Wireless && info.Signal != null && info.Signal < 40
                ? " The Wi-Fi signal is weak (" + info.Signal + "%)." : "";
            if (!hasRouter && net.Down) return "Connected, but there's no router on this network, so no internet.";
            if (routerAnswers)
            {
                bool routerBad = router.Avg >= 30 || router.LossPct >= 5 || router.Down;
                if (routerBad)
                    return "Your router is slow to answer (" + PingText(router.Avg) + (router.LossPct >= 5 ? ", " + Pct(router.LossPct) + " lost" : "") + "), so the problem is your "
                           + (info.Wireless ? "Wi-Fi. Moving closer to the router or switching to 5 GHz may help." : "local connection (cable or router).") + weak;
                if (net.Down) return "Your router answers, but the internet doesn't: the problem is past your router (your modem or provider)." + weak;
                if (q >= 1) return "Your router answers quickly, so the slowdown is past it: your provider or the wider internet." + weak;
                return "Everything looks good." + weak;
            }
            if (net.Down) return "No internet connection." + weak;
            if (q >= 1)
                return "The internet is slow to answer. Your router doesn't answer pings, so it's hard to tell whether it's the "
                       + (info.Wireless ? "Wi-Fi" : "local connection") + " or your provider." + weak;
            return "Everything looks good." + weak;
        }

        public static string PingText(double? ms)
        {
            if (ms == null || !Finite(ms.Value) || ms < 0) return "–";
            if (ms < 1) return "<1 ms";
            if (ms >= 999.5) return (ms.Value / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s";
            return Math.Round(ms.Value).ToString(CultureInfo.InvariantCulture) + " ms";
        }

        /// <summary>The speed test server said to wait (HTTP 429 with Retry-After).</summary>
        public static string BusyText(int minutes)
        {
            return "The speed test server is limiting tests from your connection right now. Try again in "
                   + (minutes <= 1 ? "a minute." : minutes < 90 ? "about " + minutes + " minutes." : "about " + (int)Math.Round(minutes / 60.0) + " hours.");
        }

        public static string Pct(double v) { return Math.Round(Math.Max(0, Math.Min(100, v))).ToString(CultureInfo.InvariantCulture) + "%"; }

        /// <summary>Bits per second as "850 kbps", "45.3 Mbps", "245 Mbps", "1.23 Gbps".</summary>
        public static string MbpsText(double? bps)
        {
            if (bps == null || !Finite(bps.Value) || bps < 0) return "–";
            double b = bps.Value;
            if (b < 1e6) return Math.Round(b / 1e3).ToString(CultureInfo.InvariantCulture) + " kbps";
            if (b < 99.95e6) return (b / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + " Mbps";
            if (b < 999.5e6) return Math.Round(b / 1e6).ToString(CultureInfo.InvariantCulture) + " Mbps";
            return (b / 1e9).ToString("0.00", CultureInfo.InvariantCulture) + " Gbps";
        }

        public static string BytesText(long bytes)
        {
            double mb = bytes / 1048576.0;
            return mb < 1 ? "under 1 MB" : mb < 1000 ? Math.Round(mb).ToString(CultureInfo.InvariantCulture) + " MB"
                 : (mb / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }

        /// <summary>The connected interface's fields from "netsh wlan show interfaces" (null if none is connected).</summary>
        public static Dictionary<string, string> ParseNetsh(string text)
        {
            Dictionary<string, string> cur = null, chosen = null;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int c = line.IndexOf(" : ", StringComparison.Ordinal);
                if (c < 0) continue;
                string k = line.Substring(0, c).Trim(), v = line.Substring(c + 3).Trim();
                if (k.Length == 0) continue;
                if (k == "Name") cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (cur == null) continue;
                cur[k] = v;
                if (chosen == null && k == "State" && v.Equals("connected", StringComparison.OrdinalIgnoreCase)) chosen = cur;
            }
            return chosen;
        }

        /// <summary>Fill the Wi-Fi fields of <paramref name="info"/> from parsed netsh output.</summary>
        public static void ApplyWifi(NetInfo info, Dictionary<string, string> d)
        {
            if (info == null || d == null) return;
            string v;
            if (d.TryGetValue("SSID", out v) && v.Length > 0) info.Ssid = v;
            int sig;
            if (d.TryGetValue("Signal", out v) && int.TryParse(v.TrimEnd('%').Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out sig) && sig >= 0 && sig <= 100) info.Signal = sig;
            if (d.TryGetValue("Band", out v) && v.Length > 0) info.Band = v;
            if (d.TryGetValue("Radio type", out v) && v.Length > 0) info.Radio = v;
            double rx;
            if (d.TryGetValue("Receive rate (Mbps)", out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out rx) && rx > 0) info.RxMbps = rx;
        }

        /// <summary>Did the data stop flowing well before the time was up (and before the data limit)? Then the
        /// connection dropped part-way, and the rate worked out would be far too low to report as a result.</summary>
        public static bool Stalled(List<KeyValuePair<double, long>> samples, double seconds, long cap)
        {
            if (samples == null || samples.Count < 2) return false;
            var last = samples[samples.Count - 1];
            if (last.Value >= cap) return false;
            // on a slow upload the count grows in steps (a whole 64 KB write at a time, all streams together), so a
            // pause is only a stall if it is much longer than the usual gap between steps
            var growth = new List<double>();
            for (int i = 1; i < samples.Count; i++) if (samples[i].Value > samples[i - 1].Value) growth.Add(samples[i].Key);
            double lastGrowth = growth.Count > 0 ? growth[growth.Count - 1] : 0;
            var gaps = new List<double>();
            for (int i = 1; i < growth.Count; i++) gaps.Add(growth[i] - growth[i - 1]);
            gaps.Sort();
            double usual = gaps.Count > 0 ? gaps[gaps.Count / 2] : 0;
            // ...but never more than a third of the test (a link that slow and then stopped still counts as stopped)
            return Math.Min(seconds, last.Key) - lastGrowth >= Math.Min(Math.Max(1.5, 3 * usual), Math.Max(1.5, seconds / 3));
        }

        /// <summary>Speed after the first second (TCP is still ramping up then); the overall average if
        /// the test was too short for that.</summary>
        public static double SteadyRate(List<KeyValuePair<double, long>> samples)
        {
            if (samples == null || samples.Count == 0) return 0;
            var last = samples[samples.Count - 1];
            var warm = samples.FirstOrDefault(s => s.Key >= 1.0);
            if (warm.Key >= 1.0 && last.Key - warm.Key >= 1.0) return (last.Value - warm.Value) / (last.Key - warm.Key);
            return last.Key > 0 ? last.Value / last.Key : 0;
        }

        public static double?[] Push(double?[] hist, double? v, int max)
        {
            var l = new List<double?>(hist ?? new double?[0]);
            l.Add(v);
            if (l.Count > max) l.RemoveRange(0, l.Count - max);
            return l.ToArray();
        }
    }

    public class NetSource
    {
        public const int HistoryLength = 90;     // 3 minutes at one ping every 2 s
        public const string InternetTarget = "1.1.1.1";
        public const string TestServer = "https://speed.cloudflare.com";
        static readonly Dictionary<Host, NetSource> Sources = new Dictionary<Host, NetSource>();

        public static NetSource For(Host host)
        {
            lock (Sources)
            {
                NetSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new NetSource(host); Sources[host] = s; }
                return s;
            }
        }

        readonly Host host;
        public NetSource(Host host) { this.host = host; }

        volatile NetState state;
        volatile SpeedTestResult speed = new SpeedTestResult();
        public NetState State { get { return state; } }
        public SpeedTestResult Speed { get { return speed; } }

        long lastPingTicks, infoTicks, wifiTicks;
        int pinging;
        bool testMode;

        /// <summary>Test hook: show these readings and never ping or read the real machine.</summary>
        public void SetTestState(NetState s, SpeedTestResult t)
        {
            testMode = true;
            state = s;
            if (t != null) speed = t;
        }

        /// <summary>Called every second: starts a ping round every 2 s (in the background).</summary>
        public void Tick(bool panelOpen)
        {
            if (testMode) return;
            long now = Host.Mono();
            if (now - Interlocked.Read(ref lastPingTicks) < TimeSpan.TicksPerMillisecond * 1900) return;
            if (Interlocked.CompareExchange(ref pinging, 1, 0) != 0) return;
            Interlocked.Exchange(ref lastPingTicks, now);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Round(panelOpen); }
                catch (Exception e) { Log.Error("network: ping round", e); }
                finally { Interlocked.Exchange(ref pinging, 0); }
            });
        }

        void Round(bool panelOpen)
        {
            long now = Host.Mono();
            var prev = state ?? new NetState();
            var info = prev.Info;
            if (state == null || now - infoTicks > TimeSpan.TicksPerSecond * 5)
            {
                infoTicks = now;
                var fresh = ReadInfo();
                if (fresh.Wireless && fresh.Adapter == info.Adapter)
                {
                    fresh.Ssid = info.Ssid; fresh.Signal = info.Signal; fresh.Band = info.Band; fresh.Radio = info.Radio; fresh.RxMbps = info.RxMbps;
                }
                info = fresh;
            }
            if (info.Wireless && panelOpen && now - wifiTicks > TimeSpan.TicksPerSecond * 6)
            {
                wifiTicks = now;
                info = info.Copy();
                NetMath.ApplyWifi(info, NetMath.ParseNetsh(Netsh()));
            }

            double? router = null, internet = null;
            bool hasRouter = info.Connected && info.Gateway.Length > 0;
            if (hasRouter) router = Ping(info.Gateway, 1000);
            if (info.Connected)
            {
                internet = Ping(InternetTarget, 1000);
                // some networks (campus, hotel) block pings: a quick TCP connect measures the same round trip
                if (internet == null) internet = Connect(InternetTarget, 443, 1500);
            }
            state = new NetState
            {
                Info = info,
                Router = hasRouter ? NetMath.Push(prev.Info.Gateway == info.Gateway ? prev.Router : new double?[0], router, HistoryLength) : new double?[0],   // another router: start its history afresh
                Internet = info.Connected ? NetMath.Push(prev.Internet, internet, HistoryLength) : new double?[0]
            };
        }

        static double? Ping(string address, int timeoutMs)
        {
            try
            {
                using (var p = new Ping())
                {
                    var r = p.Send(address, timeoutMs);
                    if (r.Status != IPStatus.Success) return null;
                    return r.RoundtripTime;
                }
            }
            catch { return null; }
        }

        static double? Connect(string address, int port, int timeoutMs)
        {
            try
            {
                using (var c = new TcpClient(AddressFamily.InterNetwork))
                {
                    var sw = Stopwatch.StartNew();
                    var ar = c.BeginConnect(IPAddress.Parse(address), port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return null;
                    c.EndConnect(ar);
                    return sw.Elapsed.TotalMilliseconds;
                }
            }
            catch { return null; }
        }

        static string Netsh()
        {
            try
            {
                string tool = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");
                using (var p = Process.Start(new ProcessStartInfo(tool, "wlan show interfaces")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                }))
                {
                    var read = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } return null; }
                    return read.Result;
                }
            }
            catch { return null; }
        }

        /// <summary>The adapter carrying the traffic: one with a router, then the busiest.</summary>
        public static NetInfo ReadInfo()
        {
            NetworkInterface best = null;
            IPInterfaceProperties bestProps = null;
            long bestTraffic = -1;
            bool bestGw = false;
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!SystemSource.CountsAsNetwork(n)) continue;
                    IPInterfaceProperties props;
                    try { props = n.GetIPProperties(); } catch { continue; }
                    bool gw = props.GatewayAddresses.Any(g => g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                    long traffic = 0;
                    try { var st = n.GetIPStatistics(); traffic = st.BytesReceived + st.BytesSent; } catch { }
                    if (best == null || (gw && !bestGw) || (gw == bestGw && traffic > bestTraffic))
                    {
                        best = n; bestProps = props; bestTraffic = traffic; bestGw = gw;
                    }
                }
            }
            catch (Exception e) { Log.Error("network: adapters", e); }
            if (best == null) return new NetInfo();
            var info = new NetInfo { Connected = true, Adapter = best.Description ?? best.Name ?? "" };
            var t = best.NetworkInterfaceType;
            info.Wireless = t == NetworkInterfaceType.Wireless80211;
            info.Kind = info.Wireless ? "Wi-Fi"
                : t == NetworkInterfaceType.Ethernet || t == NetworkInterfaceType.GigabitEthernet || t == NetworkInterfaceType.FastEthernetT
                  || t == NetworkInterfaceType.FastEthernetFx || t == NetworkInterfaceType.Ethernet3Megabit ? "Ethernet"
                : t == NetworkInterfaceType.Wwanpp || t == NetworkInterfaceType.Wwanpp2 ? "Mobile" : t.ToString();
            try { info.LinkBps = Math.Max(0, best.Speed); } catch { }
            try
            {
                var ip = bestProps.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ip != null) info.LocalIp = ip.Address.ToString();
                var gw = bestProps.GatewayAddresses.FirstOrDefault(g => g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                if (gw != null) info.Gateway = gw.Address.ToString();
                info.Dns = string.Join(", ", bestProps.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Take(2).Select(a => a.ToString()));
            }
            catch { }
            return info;
        }

        // ---- speed test -------------------------------------------------------------------------
        const double DownSeconds = 6, UpSeconds = 5;
        const long DownCap = 250L << 20, UpCap = 100L << 20;   // data limits, for fast connections
        // the server turns away big downloads for about an hour if it gets many of them: ask for small pieces
        const int DownChunk = 4000000;
        const int DownStreams = 4, UpStreams = 3;
        public const int LiveStepMs = 50;          // how often the live speed is worked out while testing
        const double LiveWindow = 0.5;             // ...over this much of the latest data
        readonly object testLock = new object();

        public bool StartSpeedTest()
        {
            lock (testLock)
            {
                if (testMode || speed.Running) return false;
                speed = new SpeedTestResult { Phase = "latency" };
            }
            var t = new Thread(RunSpeedTest) { IsBackground = true, Name = "speed test" };
            t.Start();
            return true;
        }

        void Publish(Action<SpeedTestResult> change)
        {
            var r = speed.Copy();
            change(r);
            speed = r;
        }

        HttpWebRequest Req(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = Http.UserAgent;
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            req.KeepAlive = true;
            return req;
        }

        void RunSpeedTest()
        {
            try
            {
                // can we reach it at all?
                try { using (Req(TestServer + "/__down?bytes=0").GetResponse()) { } }
                catch (Exception e) { throw new InvalidOperationException("Couldn't reach the speed test server.", e); }
                // latency: the quickest of a few bare connections (a web request adds the server's own time)
                double? best = null;
                try
                {
                    var addr = Dns.GetHostAddresses(new Uri(TestServer).Host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                    for (int i = 0; addr != null && i < 6; i++)
                    {
                        double? ms = Connect(addr.ToString(), 443, 2000);
                        if (ms != null && (best == null || ms < best)) best = ms;
                    }
                }
                catch { }
                Publish(r => { r.PingMs = best; r.Phase = "download"; });

                long used = 0;
                double down = Transfer(true, DownStreams, DownSeconds, DownCap, ref used);
                Publish(r => { r.DownBps = down; r.LiveBps = 0; r.BytesUsed = used; r.Phase = "upload"; });
                long usedUp = 0;
                double up = Transfer(false, UpStreams, UpSeconds, UpCap, ref usedUp);
                Publish(r => { r.UpBps = up; r.LiveBps = 0; r.BytesUsed = used + usedUp; r.Phase = "done"; r.At = DateTime.Now; });
            }
            catch (Exception e)
            {
                Log.Write("network: speed test failed (" + e.Message + ")");
                string msg = e is InvalidOperationException ? e.Message : "The speed test stopped: " + e.Message;
                Publish(r => { r.Phase = "failed"; r.Error = msg; r.LiveBps = 0; r.At = DateTime.Now; });
            }
        }

        /// <summary>Move data for about <paramref name="seconds"/> on several connections at once; returns bits per second.</summary>
        double Transfer(bool download, int streams, double seconds, long cap, ref long used)
        {
            long total = 0;
            int stop = 0, errors = 0, waitMinutes = 0;
            var sw = Stopwatch.StartNew();
            Func<bool> over = () => Volatile.Read(ref stop) == 1 || sw.Elapsed.TotalSeconds >= seconds || Interlocked.Read(ref total) >= cap;
            var threads = new List<Thread>();
            for (int i = 0; i < streams; i++)
            {
                var th = new Thread(delegate()
                {
                    var buf = new byte[65536];
                    while (!over())
                    {
                        HttpWebRequest req = null;
                        try
                        {
                            if (download)
                            {
                                req = Req(TestServer + "/__down?bytes=" + DownChunk);
                                using (var resp = req.GetResponse())
                                using (var s = resp.GetResponseStream())
                                {
                                    int n;
                                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                                    {
                                        Interlocked.Add(ref total, n);
                                        if (over()) { req.Abort(); break; }
                                    }
                                }
                            }
                            else
                            {
                                const long chunk = 4L << 20;
                                req = Req(TestServer + "/__up");
                                req.Method = "POST";
                                req.ContentType = "application/octet-stream";
                                req.ContentLength = chunk;
                                req.AllowWriteStreamBuffering = false;
                                bool aborted = false;
                                using (var s = req.GetRequestStream())
                                {
                                    long sent = 0;
                                    while (sent < chunk)
                                    {
                                        int n = (int)Math.Min(buf.Length, chunk - sent);
                                        s.Write(buf, 0, n);
                                        sent += n;
                                        Interlocked.Add(ref total, n);
                                        if (over()) { req.Abort(); aborted = true; break; }
                                    }
                                }
                                if (!aborted) using (req.GetResponse()) { }
                            }
                        }
                        catch (Exception e)
                        {
                            if (over()) break;
                            var we = e as WebException;
                            var hr = we == null ? null : we.Response as HttpWebResponse;
                            if (hr != null && (int)hr.StatusCode == 429)
                            {
                                int secs;
                                int.TryParse(hr.Headers["Retry-After"] ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out secs);
                                Interlocked.Exchange(ref waitMinutes, Math.Max(1, (secs + 59) / 60));
                                Volatile.Write(ref stop, 1);
                                break;
                            }
                            if (Interlocked.Increment(ref errors) > 6) break;
                            Thread.Sleep(200);
                        }
                    }
                }) { IsBackground = true };
                threads.Add(th);
                th.Start();
            }
            var samples = new List<KeyValuePair<double, long>>();
            while (threads.Any(t => t.IsAlive))
            {
                Thread.Sleep(LiveStepMs);
                double t0 = sw.Elapsed.TotalSeconds;
                long b0 = Interlocked.Read(ref total);
                samples.Add(new KeyValuePair<double, long>(t0, b0));
                var back = samples.LastOrDefault(s => s.Key <= t0 - LiveWindow);   // half a second ago (or the start)
                double live = t0 - back.Key > 0 ? (b0 - back.Value) / (t0 - back.Key) : 0;
                Publish(r => { r.LiveBps = live * 8; });
                if (t0 > seconds + 4) { Volatile.Write(ref stop, 1); break; }   // a stuck connection: give up on it
            }
            Volatile.Write(ref stop, 1);
            foreach (var t in threads) t.Join(2000);
            long final = Interlocked.Read(ref total);
            used += final;
            if (waitMinutes > 0 && final < 64 * 1024)
                throw new InvalidOperationException(NetMath.BusyText(waitMinutes));
            if (final < 64 * 1024) throw new InvalidOperationException("Couldn't " + (download ? "download from" : "upload to") + " the speed test server.");
            // only count up to when the time ran out (or the data limit was hit)
            var upTo = samples.Where(s => s.Key <= seconds + 0.3).ToList();
            if (upTo.Count == 0) upTo = samples;
            if (NetMath.Stalled(upTo, seconds, cap))
                throw new InvalidOperationException("The connection stopped part-way through the " + (download ? "download" : "upload") + " test, so there's no fair result. Try again.");
            return NetMath.SteadyRate(upTo) * 8;
        }

        // ---- the pop-up, updated in place every second -----------------------------------------------
        NetworkPanel panel;
        public NetworkPanel Panel { get { return panel; } }
        public void SetPanel(NetworkPanel p) { panel = p; }
    }

    // ---- taskbar item ----------------------------------------------------------------------------
    public class NetworkWidget : Widget
    {
        TextBlock down, up, ping, pingCap;

        public override string Id { get { return "network.speed"; } }
        public override string Title { get { return "Network"; } }
        public override string Plugin { get { return "network"; } }
        public override int Order { get { return 34; } }
        public override double IntervalSeconds { get { return 1; } }
        public override double PanelWidth { get { return 440; } }
        public override bool Ready { get { return Sys.Fast != null; } }

        SystemSource Sys { get { return SystemSource.For(Host); } }
        public NetSource Src { get { return NetSource.For(Host); } }
        bool PanelOpen { get { return Host.PanelWidget == this; } }

        public override void Update()
        {
            Sys.SampleFast();   // shared with the system section: download / upload counters
            Src.Tick(PanelOpen);
            Changed = false;    // the pop-up updates itself in place
        }

        public override void OnClick() { Host.TogglePanel(this); }
        public override void BuildPanel(PanelBuilder p) { Src.SetPanel(new NetworkPanel(this, p)); }

        public override void Refresh()
        {
            Show();
            var panel = Src.Panel;
            if (panel != null && PanelOpen) panel.Update();
        }

        public override List<MenuEntry> MenuItems()
        {
            return new List<MenuEntry>
            {
                MenuEntry.Item(Src.Speed.Running ? "Speed test running…" : "Run a speed test", delegate
                {
                    Src.StartSpeedTest();
                    if (!PanelOpen) Host.TogglePanel(this);
                })
            };
        }

        TextBlock pingUnit;
        readonly Rectangle[] signal = new Rectangle[4];

        /// <summary>How many of the 4 signal bars are lit (4 good, 3 fair, 2 poor, 0 offline / checking).</summary>
        public int SignalBars { get; private set; }
        /// <summary>The colour of the lit bars.</summary>
        public Brush SignalColor { get; private set; }

        /// <summary>Lit bars for a connection quality (see <see cref="NetMath.Quality"/>).</summary>
        public static int BarsFor(int q) { return q == 0 ? 4 : q == 1 ? 3 : q == 2 ? 2 : 0; }

        /// <summary>A ping split into its number and unit: "23 ms" → "23", "ms".</summary>
        public static void SplitPing(string text, out string number, out string unit)
        {
            int sp = text.LastIndexOf(' ');
            if (sp <= 0) { number = text; unit = ""; return; }
            number = text.Substring(0, sp); unit = text.Substring(sp + 1);
        }

        /// <summary>A rate in a few characters for a side taskbar: "52K", "1.2M", "45M".</summary>
        public static string ShortRate(double? bytesPerSecond)
        {
            if (bytesPerSecond == null || double.IsNaN(bytesPerSecond.Value) || double.IsInfinity(bytesPerSecond.Value)) return "–";
            double kb = Math.Max(0, bytesPerSecond.Value) / 1024, mb = kb / 1024;
            if (kb < 999.5) return Math.Round(kb).ToString(CultureInfo.InvariantCulture) + "K";
            if (mb < 9.95) return mb.ToString("0.0", CultureInfo.InvariantCulture) + "M";
            if (mb < 999.5) return Math.Round(mb).ToString(CultureInfo.InvariantCulture) + "M";
            return (mb / 1024).ToString("0.0", CultureInfo.InvariantCulture) + "G";
        }

        static double WidthOf(string text, double pt)
        {
            var probe = Theme.Text(text, Theme.Fg, pt, true);
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Width);
        }

        /// <summary>Four rising bars, like a signal-strength icon.</summary>
        FrameworkElement SignalIcon()
        {
            var c = new Canvas { Width = 15, Height = 13, Tag = "signal", VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 4; i++)
            {
                double hgt = 4 + i * 3;
                var r = new Rectangle { Width = 3, Height = hgt, RadiusX = 0.5, RadiusY = 0.5, Fill = Theme.PanelBorder };
                Canvas.SetLeft(r, i * 4);
                Canvas.SetTop(r, 13 - hgt);
                c.Children.Add(r);
                signal[i] = r;
            }
            return c;
        }

        protected override FrameworkElement CreateView()
        {
            bool v = Vertical;
            // design A: signal bars and the ping first, download over upload beside them
            var icon = SignalIcon();
            ping = Theme.Text("–", Theme.Dim, 10, true);
            ping.VerticalAlignment = VerticalAlignment.Bottom;
            pingUnit = Theme.Text("ms", Theme.Dim, 6.5, true);
            pingUnit.VerticalAlignment = VerticalAlignment.Bottom;
            pingUnit.Margin = new Thickness(2, 0, 0, 1.5);
            var num = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left };
            num.Children.Add(ping);
            num.Children.Add(pingUnit);
            if (!v) num.MinWidth = Math.Max(WidthOf("999", 10), WidthOf("888", 10)) + WidthOf("ms", 6.5) + 3;
            // only when something's wrong: LOSS 25% / NO INTERNET
            pingCap = Theme.Text("", Theme.Dim, 6, true);
            pingCap.HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            pingCap.Margin = new Thickness(0, -2, 0, 0);
            var pingStack = new StackPanel { Tag = "ping", VerticalAlignment = VerticalAlignment.Center };
            pingStack.Children.Add(num);
            pingStack.Children.Add(pingCap);

            double ratePt = v ? 7 : 7.5;
            down = Theme.Text("–", Theme.Dim, ratePt, true);
            up = Theme.Text("", Theme.Dim, ratePt, true);
            up.Margin = new Thickness(0, -1, 0, 0);
            var rates = new StackPanel { Tag = "rates", VerticalAlignment = VerticalAlignment.Center };
            rates.Children.Add(down);
            rates.Children.Add(up);

            if (v)
            {
                // a side taskbar: bars, ping, then ↓ / ↑ under them
                var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                col.Children.Add(icon);
                pingStack.Margin = new Thickness(0, 2, 0, 0);
                col.Children.Add(pingStack);
                down.HorizontalAlignment = up.HorizontalAlignment = HorizontalAlignment.Center;
                rates.Margin = new Thickness(0, 4, 0, 0);
                col.Children.Add(rates);
                Show();
                return col;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(icon);
            pingStack.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(pingStack);
            rates.Margin = new Thickness(7, 0, 0, 0);
            rates.MinWidth = Math.Max(WidthOf("↓ 999 KB/s", ratePt), WidthOf("↓ 99.9 MB/s", ratePt)) + 1;
            row.Children.Add(rates);
            Show();
            return row;
        }

        void Show()
        {
            if (down == null) return;
            var f = Sys.Fast;
            var st = Src.State;
            bool offline = st != null && !st.Info.Connected;
            if (offline)
            {
                down.Text = Vertical ? "OFF" : "OFFLINE";
                down.Foreground = Theme.Danger;
                up.Text = Vertical ? "LINE" : "NO NETWORK";
            }
            else
            {
                down.Text = Vertical ? "↓" + ShortRate(f == null ? null : f.Down) : "↓ " + SysMath.RateText(f == null ? null : f.Down);
                up.Text = Vertical ? "↑" + ShortRate(f == null ? null : f.Up) : "↑ " + SysMath.RateText(f == null ? null : f.Up);
                down.Foreground = f == null || f.Down == null ? Theme.Dim : Theme.Fg;
            }
            up.Foreground = Theme.Dim;
            var recent = NetMath.Stats(st == null ? null : st.Internet, NetMath.RecentWindow);
            var window = NetMath.Stats(st == null ? null : st.Internet, NetMath.LossWindow);
            int q = NetMath.Quality(st == null || st.Info.Connected, recent, window);
            string number, unit;
            SplitPing(q == 3 ? "–" : NetMath.PingText(recent.Avg), out number, out unit);
            ping.Text = number;
            pingUnit.Text = unit;
            ping.Foreground = q == 0 ? Theme.Fg : NetMath.QualityColor(q);
            string cap = q == 3 && !offline ? (Vertical ? "NO NET" : "NO INTERNET") : q == 2 && window.LossPct >= 10 ? "LOSS " + NetMath.Pct(window.LossPct) : "";
            pingCap.Text = cap;
            pingCap.Visibility = cap.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            pingCap.Foreground = NetMath.QualityColor(q);
            SignalBars = BarsFor(q);
            SignalColor = q == 3 ? Theme.Danger : NetMath.QualityColor(q);
            for (int i = 0; i < 4; i++) signal[i].Fill = i < SignalBars ? SignalColor : Theme.PanelBorder;
        }
    }

    // ---- pop-up -----------------------------------------------------------------------------------
    /// <summary>A thin bar with an even scale under it: 0 to 1 Gbps for speeds, 0 to 150 ms for latency.</summary>
    public class SpeedMeter : StackPanel
    {
        public const double W = 128, H = 5;
        readonly Border fill;
        readonly Func<double, double> scale;
        public double Fraction { get; private set; }

        SpeedMeter(string tag, Func<double, double> scale, double[] ticks, string[] labels)
        {
            Tag = tag;
            this.scale = scale;
            HorizontalAlignment = HorizontalAlignment.Left;
            var track = new Grid { Width = W, Height = H, ClipToBounds = true };
            track.Children.Add(new Border { Background = Lumen.Surface3, CornerRadius = new CornerRadius(H / 2) });
            fill = new Border { Width = 0, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(H / 2), Background = Lumen.Blue };
            track.Children.Add(fill);
            Children.Add(track);
            var marks = new Canvas { Width = W, Height = 13, Margin = new Thickness(0, 1, 0, 0) };
            for (int i = 0; i < ticks.Length; i++)
            {
                double x = Math.Max(0, Math.Min(W - 1, scale(ticks[i]) * W));
                var tick = new Rectangle { Width = 1, Height = 3, Fill = Lumen.Edge };
                Canvas.SetLeft(tick, x);
                marks.Children.Add(tick);
                var t = Lumen.Text(labels[i], Lumen.Muted, 6.5);
                t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double tw = t.DesiredSize.Width;
                Canvas.SetLeft(t, Math.Max(0, Math.Min(W - tw, x - tw / 2)));
                Canvas.SetTop(t, 2);
                marks.Children.Add(t);
            }
            Children.Add(marks);
        }

        public static double SpeedScale(double bps)
        {
            if (!(bps > 0) || double.IsInfinity(bps)) return bps > 0 ? 1 : 0;
            return Math.Min(1, bps / 1e9);
        }

        public static double LatencyScale(double ms) { return !(ms > 0) || double.IsInfinity(ms) ? (ms > 0 ? 1 : 0) : Math.Max(0, Math.Min(1, ms / 150)); }

        public static SpeedMeter Speed(string tag)
        {
            return new SpeedMeter(tag, SpeedScale, new[] { 0, 250e6, 500e6, 750e6, 1e9 }, new[] { "0", "250", "500", "750", "1G" });
        }

        public static SpeedMeter Latency(string tag)
        {
            return new SpeedMeter(tag, LatencyScale, new double[] { 0, 50, 100, 150 }, new[] { "0", "50", "100", "150" });
        }

        /// <summary>Set the bar to this value (null = empty); <paramref name="glide"/> while measuring, so it moves smoothly.</summary>
        public void Show(double? value, Brush color, bool glide)
        {
            double f = value == null ? 0 : scale(value.Value);
            if (value != null && value > 0 && f < 0.02) f = 0.02;   // something measured: show a sliver
            fill.Background = color;
            if (glide)
            {
                if (f == Fraction) return;
                Fraction = f;
                var a = new DoubleAnimation(f * W, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
                fill.BeginAnimation(WidthProperty, a);
            }
            else
            {
                Fraction = f;
                fill.BeginAnimation(WidthProperty, null);
                fill.Width = f * W;
            }
        }
    }

    public class NetworkPanel
    {
        readonly NetworkWidget w;
        readonly double width;
        readonly TextBlock status, diag, speedNow, pingNow, pingDetail, testDown, testUp, testPing, testNote, testLabel;
        readonly SpeedMeter downMeter, upMeter, pingMeter;
        readonly Graph speedGraph, pingGraph;
        readonly StackPanel conn;
        readonly Border testButton;
        DispatcherTimer fast;   // while a speed test runs: refresh its numbers several times a second
        string connSig;

        NetSource Src { get { return w.Src; } }

        public NetworkPanel(NetworkWidget w, PanelBuilder p)
        {
            this.w = w;
            width = p.Width;
            var top = new DockPanel { Margin = new Thickness(0, 0, 32, 2) };
            status = Lumen.Text("", Lumen.Muted, 9, true);
            status.VerticalAlignment = VerticalAlignment.Bottom;
            status.Tag = "quality";
            DockPanel.SetDock(status, Dock.Right);
            top.Children.Add(status);
            top.Children.Add(Lumen.Text("Network", Lumen.Ink, 13, true));
            p.Add(top);
            diag = Lumen.Text("", Lumen.Muted, 9);
            diag.TextWrapping = TextWrapping.Wrap;
            diag.Tag = "diagnosis";
            p.Add(diag);

            p.Add(Block("SPEED", Lumen.Warning, out speedNow, out speedGraph));
            var pingBlock = Block("PING", Lumen.Blue, out pingNow, out pingGraph);
            pingDetail = Lumen.Text("", Lumen.Muted, 9);
            pingDetail.TextTrimming = TextTrimming.CharacterEllipsis;
            pingBlock.Children.Insert(1, pingDetail);
            p.Add(pingBlock);

            p.Head("CONNECTION");
            conn = new StackPanel();
            p.Add(conn);

            p.Head("SPEED TEST");
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            downMeter = SpeedMeter.Speed("meter:down");
            upMeter = SpeedMeter.Speed("meter:up");
            pingMeter = SpeedMeter.Latency("meter:ping");
            grid.Children.Add(TestStat("DOWNLOAD", 0, out testDown, downMeter));
            grid.Children.Add(TestStat("UPLOAD", 1, out testUp, upMeter));
            grid.Children.Add(TestStat("LATENCY", 2, out testPing, pingMeter));
            p.Add(grid);

            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            testLabel = Lumen.Text("Run speed test", Lumen.OnAccent, 10);
            testButton = new Border
            {
                Child = testLabel, Padding = new Thickness(12, 0, 12, 0), Height = 36, CornerRadius = Lumen.RadiusMd, Background = Lumen.Accent, Cursor = Cursors.Hand, Tag = "speedtest", VerticalAlignment = VerticalAlignment.Center
            };
            testButton.MouseEnter += delegate { testButton.Background = Lumen.AccentHover; };
            testButton.MouseLeave += delegate { testButton.Background = Lumen.Accent; };
            testButton.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                Src.StartSpeedTest();
                Update();
            };
            DockPanel.SetDock(testButton, Dock.Left);
            row.Children.Add(testButton);
            testNote = Lumen.Text("", Lumen.Muted, 8);
            testNote.TextWrapping = TextWrapping.Wrap;
            testNote.VerticalAlignment = VerticalAlignment.Center;
            testNote.Margin = new Thickness(10, 0, 0, 0);
            testNote.Tag = "testnote";
            row.Children.Add(testNote);
            p.Add(row);
            Update();
        }

        static StackPanel Block(string head, Brush color, out TextBlock now, out Graph graph)
        {
            var block = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            var row = new DockPanel();
            now = Lumen.Text("–", Lumen.Ink, 10, true);
            DockPanel.SetDock(now, Dock.Right);
            row.Children.Add(now);
            row.Children.Add(Lumen.Overline(head, color));
            block.Children.Add(row);
            graph = new Graph(color) { Margin = new Thickness(0, 4, 0, 0) };
            block.Children.Add(graph);
            return block;
        }

        static StackPanel TestStat(string caption, int col, out TextBlock value, SpeedMeter meter)
        {
            var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            meter.Margin = new Thickness(0, 5, 0, 0);
            value = Lumen.Text("–", Lumen.Muted, 14, true);
            st.Children.Add(value);
            var c = Lumen.Text(caption, Lumen.Muted, 7, true);
            c.Margin = new Thickness(0, -2, 0, 0);
            st.Children.Add(c);
            st.Children.Add(meter);
            Grid.SetColumn(st, col);
            return st;
        }

        static bool Finite(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }

        /// <summary>UI thread: push the newest readings into the open pop-up.</summary>
        public void Update()
        {
            var f = SystemSource.For(w.Host).Fast;
            var st = Src.State ?? new NetState();
            var info = st.Info ?? new NetInfo();
            var router = NetMath.Stats(st.Router, NetMath.LossWindow);
            var recent = NetMath.Stats(st.Internet, NetMath.RecentWindow);
            var window = NetMath.Stats(st.Internet, NetMath.LossWindow);
            int q = Src.State == null ? -1 : NetMath.Quality(info.Connected, recent, window);
            status.Text = "● " + NetMath.QualityText(q);
            status.Foreground = Lumen.Of(NetMath.QualityColor(q));
            diag.Text = Src.State == null ? "Checking the connection…" : NetMath.Diagnose(info, router, window);

            if (f != null)
            {
                speedNow.Text = "↓ " + SysMath.RateText(f.Down) + "   ↑ " + SysMath.RateText(f.Up);
                double[] d = f.DownHist ?? new double[0], u = f.UpHist ?? new double[0];
                double topRate = Math.Max(100 * 1024, Math.Max(d.Where(Finite).DefaultIfEmpty(0).Max(), u.Where(Finite).DefaultIfEmpty(0).Max()));
                speedGraph.Set(d, topRate, u);
            }

            pingNow.Text = q == 3 ? "no answer" : NetMath.PingText(recent.Avg);
            pingNow.Foreground = q == 0 ? Lumen.Ink : Lumen.Of(NetMath.QualityColor(q));
            var bits = new List<string>();
            if (info.Gateway.Length > 0) bits.Add("Router " + (router.Count == 0 ? "…" : router.Avg == null ? "no answer" : NetMath.PingText(router.Avg)));
            if (window.Jitter != null) bits.Add("Jitter " + NetMath.PingText(window.Jitter));
            if (window.Count > 0) bits.Add("Loss " + NetMath.Pct(window.LossPct));
            bits.Add("internet = " + NetSource.InternetTarget);
            pingDetail.Text = string.Join("  ·  ", bits);
            var okPings = (st.Internet ?? new double?[0]).Where(v => v != null && Finite(v.Value)).Select(v => v.Value).ToList();
            double topPing = Math.Max(100, okPings.Count == 0 ? 0 : okPings.Max() * 1.15);
            // an unanswered ping shows as a spike to the top
            Func<double?[], double[]> plot = h => (h ?? new double?[0]).Select(v => v == null || !Finite(v.Value) ? topPing : v.Value).ToArray();
            pingGraph.Set(plot(st.Internet), topPing, st.Router != null && st.Router.Length > 1 ? plot(st.Router) : null, NetSource.HistoryLength);

            UpdateConnection(info);
            UpdateTest(Src.Speed ?? new SpeedTestResult());
            FastWhileTesting();
        }

        void UpdateConnection(NetInfo info)
        {
            var pairs = new List<string>();
            if (!info.Connected) pairs.AddRange(new[] { "Status", "Not connected" });
            else
            {
                pairs.AddRange(new[] { "Type", info.Kind });
                if (info.LinkBps > 0) pairs.AddRange(new[] { "Link", NetMath.MbpsText(info.LinkBps) });
                if (info.Wireless && info.Ssid != null) pairs.AddRange(new[] { "Wi-Fi", info.Ssid });
                if (info.Wireless && info.Signal != null) pairs.AddRange(new[] { "Signal", info.Signal + "%" });
                if (info.Wireless && (info.Band != null || info.Radio != null))
                    pairs.AddRange(new[] { "Band", string.Join(" · ", new[] { info.Band, info.Radio }.Where(x => !string.IsNullOrEmpty(x))) });
                if (info.LocalIp.Length > 0) pairs.AddRange(new[] { "Local IP", info.LocalIp });
                if (info.Gateway.Length > 0) pairs.AddRange(new[] { "Router", info.Gateway });
                if (info.Dns.Length > 0) pairs.AddRange(new[] { "DNS", info.Dns });
                pairs.AddRange(new[] { "Adapter", info.Adapter });
            }
            string sig = string.Join("\n", pairs);
            if (sig == connSig) return;
            connSig = sig;
            conn.Children.Clear();
            var tmp = new PanelBuilder(width);
            var grid = tmp.TableN(2, pairs.ToArray());
            tmp.Root.Children.Remove(grid);
            conn.Children.Add(grid);
        }

        public bool FastRefreshing { get { return fast != null && fast.IsEnabled; } }

        void FastWhileTesting()
        {
            bool want = (Src.Speed ?? new SpeedTestResult()).Running && w.Host.PanelWidget == w && Src.Panel == this;
            if (want && fast == null)
            {
                fast = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
                fast.Tick += delegate
                {
                    var r = Src.Speed ?? new SpeedTestResult();
                    if (!r.Running || w.Host.PanelWidget != w || Src.Panel != this) { fast.Stop(); fast = null; Update(); return; }
                    UpdateTest(r);
                };
                fast.Start();
            }
            else if (!want && fast != null) { fast.Stop(); fast = null; }
        }

        void UpdateTest(SpeedTestResult r)
        {
            bool running = r.Running;
            Action<TextBlock, string> set = (t, text) => { t.Text = text; t.Foreground = text == "–" ? Lumen.Muted : Lumen.Ink; };
            set(testPing, NetMath.PingText(r.PingMs));
            set(testDown, r.Phase == "download" ? NetMath.MbpsText(r.LiveBps) : NetMath.MbpsText(r.DownBps));
            set(testUp, r.Phase == "upload" ? NetMath.MbpsText(r.LiveBps) : NetMath.MbpsText(r.UpBps));
            // meters: amber while measuring, then the final result
            downMeter.Show(r.Phase == "download" ? r.LiveBps : r.DownBps, r.Phase == "download" ? Lumen.Warning : Lumen.Blue, r.Phase == "download");
            upMeter.Show(r.Phase == "upload" ? r.LiveBps : r.UpBps, r.Phase == "upload" ? Lumen.Warning : Lumen.Teal, r.Phase == "upload");
            pingMeter.Show(r.PingMs, r.PingMs == null ? Lumen.Muted : r.PingMs < 40 ? Lumen.Success : r.PingMs < 100 ? Lumen.Warning : Lumen.Danger, false);
            testLabel.Text = running ? "Testing…" : r.Phase == "done" || r.Phase == "failed" ? "Run again" : "Run speed test";
            testButton.Opacity = running ? 0.4 : 1;
            testButton.Cursor = running ? Cursors.Arrow : Cursors.Hand;
            if (r.Phase == "latency") testNote.Text = "Measuring latency…";
            else if (r.Phase == "download") testNote.Text = "Testing download…";
            else if (r.Phase == "upload") testNote.Text = "Testing upload…";
            else if (r.Phase == "failed") testNote.Text = r.Error ?? "The speed test didn't work.";
            else if (r.Phase == "done") testNote.Text = "Tested at " + r.At.ToString("h:mm tt", CultureInfo.InvariantCulture) + "  ·  used " + NetMath.BytesText(r.BytesUsed);
            else testNote.Text = "About 12 seconds, using speed.cloudflare.com. Can use up to about 350 MB on a fast connection.";
            testNote.Foreground = r.Phase == "failed" ? Lumen.Danger : Lumen.Muted;
        }
    }
}
