// SteelSeries section: mic mute, Sonar volume as a meter and a "REC" badge for what Moments is capturing
// on the taskbar; a pop-up with a slider and mute button for each Sonar channel (Master, Game, Chat, Media, Aux,
// Mic) and the apps routed to each.
// Talks only to SteelSeries GG / Sonar's own server on this PC (127.0.0.1), the same one the GG app uses.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskbarWidgets.Widgets
{
    public class SonarChannel
    {
        public double Volume;   // 0..1
        public bool Muted;
    }

    public class SonarApp
    {
        public string Name;
        public bool Active;     // playing (or recording) right now
    }

    /// <summary>One reading of Sonar. Never changed once published (local changes make a copy).</summary>
    public class SonarState
    {
        public bool Running;
        public string Error;               // why there is nothing to show
        public bool Stream;                // streamer mode: the monitoring mix is shown and changed
        public Dictionary<string, SonarChannel> Channels = new Dictionary<string, SonarChannel>();
        public Dictionary<string, List<SonarApp>> Apps = new Dictionary<string, List<SonarApp>>();

        public SonarChannel Get(string key) { SonarChannel c; return key != null && Channels.TryGetValue(key, out c) ? c : null; }

        public SonarState With(string key, double? volume, bool? muted)
        {
            var s = new SonarState { Running = Running, Error = Error, Stream = Stream, Apps = Apps };
            foreach (var kv in Channels) s.Channels[kv.Key] = new SonarChannel { Volume = kv.Value.Volume, Muted = kv.Value.Muted };
            var c = s.Get(key);
            if (c != null)
            {
                if (volume != null) c.Volume = volume.Value;
                if (muted != null) c.Muted = muted.Value;
            }
            return s;
        }
    }

    /// <summary>What SteelSeries Moments is doing. Never changed once published.</summary>
    public class MomentsInfo
    {
        public bool Running;       // Moments answered and is turned on
        public string Game;        // the game it's capturing ("" if none)
        public bool Desktop;       // desktop recording is on
    }

    /// <summary>Pure parsing and formatting, kept apart so it can be tested.</summary>
    public static class SonarLogic
    {
        public const string Master = "master", Mic = "chatCapture";
        /// <summary>Channel key, label, colour (Sonar's own channel names).</summary>
        public static readonly string[] Keys = { "master", "game", "chatRender", "media", "aux", "chatCapture" };

        public static string Label(string key)
        {
            switch (key)
            {
                case "master": return "Master";
                case "game": return "Game";
                case "chatRender": return "Chat";
                case "media": return "Media";
                case "aux": return "Aux";
                case "chatCapture": return "Mic";
            }
            return key;
        }

        public static Brush Color(string key)
        {
            switch (key)
            {
                case "game": return Theme.B("#ff8a3d");
                case "chatRender": return Theme.Good;
                case "media": return Theme.Accent;
                case "aux": return Theme.B("#c792ea");
                case "chatCapture": return Theme.Sea;
            }
            return Theme.Fg;
        }

        /// <summary>"127.0.0.1:6327" from GG's coreProps.json; only this PC is ever accepted.</summary>
        public static string GgAddress(string corePropsJson)
        {
            try
            {
                string a = J.Str(J.Parse(corePropsJson), "ggEncryptedAddress");
                return a != null && Regex.IsMatch(a, "^127\\.0\\.0\\.1:[0-9]{1,5}$") ? a : null;
            }
            catch { return null; }
        }

        /// <summary>Sonar's own address from GG's /subApps ("http://127.0.0.1:51376"); null unless it's running here.</summary>
        public static string SonarAddress(object subApps, out string why)
        {
            why = null;
            var sonar = J.Get(subApps, "subApps", "sonar");
            if (sonar == null) { why = "Sonar isn't installed in SteelSeries GG."; return null; }
            if (!(J.Get(sonar, "isEnabled") is bool && (bool)J.Get(sonar, "isEnabled"))) { why = "Sonar is turned off in SteelSeries GG."; return null; }
            if (!(J.Get(sonar, "isReady") is bool && (bool)J.Get(sonar, "isReady"))) { why = "Sonar is starting…"; return null; }
            string a = (J.Str(sonar, "metadata", "webServerAddress") ?? "").TrimEnd('/');
            if (!Regex.IsMatch(a, "^http://127\\.0\\.0\\.1:[0-9]{1,5}$")) { why = "Sonar is starting…"; return null; }
            return a;
        }

        static bool Bool(object v) { return v is bool && (bool)v; }

        /// <summary>Moments' own address from GG's /subApps ("127.0.0.1:51237", https); null unless it's running here.</summary>
        public static string MomentsAddress(object subApps)
        {
            var m = J.Get(subApps, "subApps", "moments");
            if (!Bool(J.Get(m, "isEnabled")) || !Bool(J.Get(m, "isRunning"))) return null;
            string a = J.Str(m, "metadata", "encryptedWebServerAddress") ?? "";
            return Regex.IsMatch(a, "^127\\.0\\.0\\.1:[0-9]{1,5}$") ? a : null;
        }

        /// <summary>From Moments' /moments/status: the game it's capturing (only when capture is on for it).</summary>
        public static MomentsInfo ParseMoments(object json)
        {
            var st = J.Get(json, "MomentsStatus");
            if (st == null) return null;
            var info = new MomentsInfo { Running = !string.Equals(J.Str(st, "status"), "disabled", StringComparison.OrdinalIgnoreCase), Game = "" };
            string name = (J.Str(st, "game", "name") ?? "").Trim();
            if (name.Length > 0 && Bool(J.Get(st, "game", "capture_enabled"))) info.Game = name;
            info.Desktop = Bool(J.Get(st, "desktop_mode_running"));
            return info;
        }

        /// <summary>The bar's Moments line: "ROBLOX", "DESKTOP"; null when it isn't capturing anything.</summary>
        public static string MomentsText(MomentsInfo m)
        {
            if (m == null || !m.Running) return null;
            if (!string.IsNullOrEmpty(m.Game)) return m.Game.ToUpperInvariant();
            return m.Desktop ? "DESKTOP" : null;
        }

        /// <summary>Channel volumes from /volumeSettings/classic (or /streamer: its monitoring mix).</summary>
        public static Dictionary<string, SonarChannel> ParseVolumes(object json, bool stream)
        {
            var d = new Dictionary<string, SonarChannel>();
            foreach (string key in Keys)
            {
                object node = key == Master ? J.Get(json, "masters") : J.Get(json, "devices", key);
                node = stream ? J.Get(node, "stream", "monitoring") : J.Get(node, "classic");
                double? v = J.Num(node, "volume");
                if (v == null) continue;
                d[key] = new SonarChannel { Volume = Math.Max(0, Math.Min(1, v.Value)), Muted = Bool(J.Get(node, "muted")) };
            }
            return d;
        }

        /// <summary>The apps routed to each channel, from /audioDeviceRouting (playing ones first).</summary>
        public static Dictionary<string, List<SonarApp>> ParseRouting(object json)
        {
            var d = new Dictionary<string, List<SonarApp>>();
            var list = json as System.Collections.IList;
            if (list == null) return d;
            foreach (object dev in list)
            {
                string role = J.Str(dev, "role");
                var sessions = J.Get(dev, "audioSessions") as System.Collections.IList;
                if (role == null || sessions == null) continue;
                var apps = new Dictionary<string, SonarApp>(StringComparer.OrdinalIgnoreCase);
                foreach (object s in sessions)
                {
                    if (Bool(J.Get(s, "isSystemSound"))) continue;
                    string name = (J.Str(s, "displayName") ?? "").Trim();
                    if (name.Length == 0) name = (J.Str(s, "processName") ?? "").Trim();
                    if (name.Length == 0 || name.Equals("Idle", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                    bool active = string.Equals(J.Str(s, "state"), "active", StringComparison.OrdinalIgnoreCase);
                    SonarApp a;
                    if (apps.TryGetValue(name, out a)) a.Active |= active;
                    else apps[name] = new SonarApp { Name = name, Active = active };
                }
                List<SonarApp> into;
                if (!d.TryGetValue(role, out into)) d[role] = into = new List<SonarApp>();
                foreach (var a in apps.Values) if (!into.Any(x => x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))) into.Add(a);
            }
            foreach (var k in d.Keys.ToList()) d[k] = d[k].OrderByDescending(a => a.Active).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return d;
        }

        /// <summary>The path that changes one channel.</summary>
        public static string WritePath(bool stream, string key, double? volume, bool? mute)
        {
            if (Array.IndexOf(Keys, key) < 0) return null;
            if (volume != null)
            {
                string v = Math.Max(0, Math.Min(1, volume.Value)).ToString("0.###", CultureInfo.InvariantCulture);
                return stream ? "/volumeSettings/streamer/monitoring/" + key + "/volume/" + v : "/volumeSettings/classic/" + key + "/Volume/" + v;
            }
            if (mute != null)
            {
                string m = mute.Value ? "true" : "false";
                return stream ? "/volumeSettings/streamer/monitoring/" + key + "/isMuted/" + m : "/volumeSettings/classic/" + key + "/Mute/" + m;
            }
            return null;
        }

        /// <summary>What Sonar is playing right now, for the bar: "ROBLOX PLAYER", "DISCORD +1"; null if nothing.</summary>
        public static string NowPlaying(SonarState s)
        {
            if (s == null || s.Apps == null) return null;
            var names = new List<string>();
            foreach (string key in new[] { "game", "chatRender", "media", "aux" })
            {
                List<SonarApp> apps;
                if (!s.Apps.TryGetValue(key, out apps) || apps == null) continue;
                foreach (var a in apps)
                    if (a.Active && !names.Any(n => n.Equals(a.Name, StringComparison.OrdinalIgnoreCase))) names.Add(a.Name);
            }
            if (names.Count == 0) return null;
            return names[0].ToUpperInvariant() + (names.Count > 1 ? " +" + (names.Count - 1) : "");
        }

        public static string Pct(double v) { return ((int)Math.Round(Math.Max(0, Math.Min(1, v)) * 100, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + "%"; }

        public static string AppsText(List<SonarApp> apps, int max)
        {
            if (apps == null || apps.Count == 0) return "";
            var names = apps.Take(max).Select(a => a.Name).ToList();
            if (apps.Count > max) names.Add("+" + (apps.Count - max));
            return string.Join("  ·  ", names);
        }
    }

    public class SonarSource
    {
        static readonly Dictionary<Host, SonarSource> Sources = new Dictionary<Host, SonarSource>();

        public static SonarSource For(Host host)
        {
            lock (Sources)
            {
                SonarSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new SonarSource(host); Sources[host] = s; }
                return s;
            }
        }

        readonly Host host;
        readonly object pollLock = new object();
        volatile SonarState state;
        string baseUrl;
        long lastPoll, lastRouting, lastFind;
        Dictionary<string, List<SonarApp>> apps = new Dictionary<string, List<SonarApp>>();
        bool testMode;
        readonly Dictionary<string, VolumeCommander> commanders = new Dictionary<string, VolumeCommander>();
        DateTime lastLocalChangeUtc = DateTime.MinValue;

        public SonarSource(Host host) { this.host = host; }
        public SonarState State { get { return state; } }
        volatile MomentsInfo moments;
        public MomentsInfo Moments { get { return moments; } }
        string momentsUrl;
        long lastMoments;

        /// <summary>Test hooks: show this reading; record changes instead of sending them.</summary>
        public void SetTestState(SonarState s) { testMode = true; state = s; }
        public void SetTestMoments(MomentsInfo m) { testMode = true; moments = m; }
        public Action<string> WriteHook;

        static string CorePropsPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SteelSeries", "GG", "coreProps.json"); }
        }

        static int ggChecked;   // Environment.TickCount of the last look; checked at most once a minute
        static bool ggThere;
        /// <summary>Is SteelSeries GG installed on this PC?</summary>
        public static bool GgInstalled
        {
            get
            {
                int now = Environment.TickCount;
                if (ggChecked == 0 || unchecked(now - ggChecked) > 60000) { ggThere = GgExe != null; ggChecked = now == 0 ? 1 : now; }
                return ggThere;
            }
        }

        public static string GgExe
        {
            get
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SteelSeries", "GG", "SteelSeriesGG.exe");
                return File.Exists(p) ? p : null;
            }
        }

        static string Fetch(string url, string method = "GET")
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            if (req.RequestUri.Host != "127.0.0.1") throw new InvalidOperationException("not this PC");
            req.Method = method;
            req.Timeout = 2000;
            req.ReadWriteTimeout = 2000;
            req.Proxy = null;   // straight to this PC, never through a proxy
            req.AllowAutoRedirect = false;   // and never sent on somewhere else
            // GG's own server uses its own certificate; this request only ever goes to 127.0.0.1
            if (req.RequestUri.Scheme == "https") req.ServerCertificateValidationCallback = delegate { return true; };
            if (method == "PUT") req.ContentLength = 0;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream()))
                    return r.ReadToEnd();
            }
            catch (WebException e)
            {
                if (e.Response != null) e.Response.Close();   // an error reply holds its connection until closed (only 12 are allowed)
                throw;
            }
        }

        /// <summary>Read Sonar at most about once a second (several widgets call this).</summary>
        public void Poll()
        {
            if (testMode) return;
            long now = Host.Mono();
            if (now - Interlocked.Read(ref lastPoll) < TimeSpan.TicksPerMillisecond * 900) return;
            if (!Monitor.TryEnter(pollLock)) return;
            try
            {
                Interlocked.Exchange(ref lastPoll, now);
                if (now - lastMoments > TimeSpan.TicksPerSecond * 3) { lastMoments = now; PollMoments(); }
                if (baseUrl == null)
                {
                    if (now - lastFind < TimeSpan.TicksPerSecond * 4 && state != null) return;
                    lastFind = now;
                    string why;
                    baseUrl = Find(out why);
                    if (baseUrl == null) { state = new SonarState { Error = why }; return; }
                }
                try
                {
                    string mode = (Fetch(baseUrl + "/mode/") ?? "").Trim().Trim('"');
                    bool stream = mode.Equals("stream", StringComparison.OrdinalIgnoreCase);
                    var ch = SonarLogic.ParseVolumes(J.Parse(Fetch(baseUrl + (stream ? "/volumeSettings/streamer" : "/volumeSettings/classic"))), stream);
                    if (now - lastRouting > TimeSpan.TicksPerSecond * 3)
                    {
                        lastRouting = now;
                        try { apps = SonarLogic.ParseRouting(J.Parse(Fetch(baseUrl + "/audioDeviceRouting"))); } catch { }
                    }
                    if ((DateTime.UtcNow - lastLocalChangeUtc).TotalSeconds < 1.2 && state != null && state.Running) return;   // a change of ours is on its way
                    state = new SonarState { Running = ch.Count > 0, Stream = stream, Channels = ch, Apps = apps, Error = ch.Count > 0 ? null : "Sonar didn't report any volumes." };
                }
                catch (Exception e)
                {
                    Log.Write("sonar: lost contact (" + e.Message + ")");
                    baseUrl = null;   // Sonar restarted (new port) or closed: look again
                    state = new SonarState { Error = "Can't reach Sonar. Is SteelSeries GG running?" };
                }
            }
            finally { Monitor.Exit(pollLock); }
        }

        void PollMoments()
        {
            try
            {
                if (momentsUrl == null)
                {
                    if (!File.Exists(CorePropsPath)) { moments = null; return; }
                    string gg = SonarLogic.GgAddress(File.ReadAllText(CorePropsPath));
                    string a = gg == null ? null : SonarLogic.MomentsAddress(J.Parse(Fetch("https://" + gg + "/subApps")));
                    if (a == null) { moments = null; return; }
                    momentsUrl = "https://" + a;
                }
                moments = SonarLogic.ParseMoments(J.Parse(Fetch(momentsUrl + "/moments/status")));
            }
            catch
            {
                momentsUrl = null;   // Moments restarted or closed: look again next time
                moments = null;
            }
        }

        static string Find(out string why)
        {
            why = "SteelSeries GG isn't running.";
            try
            {
                if (!File.Exists(CorePropsPath)) { why = "SteelSeries GG isn't installed."; return null; }
                string gg = SonarLogic.GgAddress(File.ReadAllText(CorePropsPath));
                if (gg == null) return null;
                return SonarLogic.SonarAddress(J.Parse(Fetch("https://" + gg + "/subApps")), out why);
            }
            catch { return null; }
        }

        /// <summary>Change a channel: shown at once, sent in the background (rapid changes are combined).</summary>
        public void Set(string key, double? volume, bool? mute)
        {
            var s = state;
            if (s == null || !s.Running || s.Get(key) == null) return;
            lastLocalChangeUtc = DateTime.UtcNow;
            state = s.With(key, volume, mute);
            bool stream = s.Stream;
            if (testMode)
            {
                var hook = WriteHook;
                if (hook != null)
                {
                    if (volume != null) hook(SonarLogic.WritePath(stream, key, volume, null));
                    if (mute != null) hook(SonarLogic.WritePath(stream, key, null, mute));
                }
                return;
            }
            VolumeCommander c;
            lock (commanders)
            {
                if (!commanders.TryGetValue(key, out c))
                {
                    string k = key;
                    commanders[key] = c = new VolumeCommander(delegate(float? level, bool? m)
                    {
                        string b = baseUrl;
                        if (b == null) return;
                        bool st = (state ?? new SonarState()).Stream;
                        if (level != null) Fetch(b + SonarLogic.WritePath(st, k, level, null), "PUT");
                        if (m != null) Fetch(b + SonarLogic.WritePath(st, k, null, m), "PUT");
                        lastLocalChangeUtc = DateTime.UtcNow;
                    });
                }
            }
            c.Request(volume == null ? (float?)null : (float)volume.Value, mute);
        }

        // ---- the pop-up, updated in place --------------------------------------------------------
        SonarPanel panel;
        public SonarPanel Panel { get { return panel; } }
        public void SetPanel(SonarPanel p) { panel = p; }
        public bool PanelOpen { get { var w = host.PanelWidget; return w != null && w.Plugin == "steelseries"; } }
    }

    // ---- taskbar items ---------------------------------------------------------------------------
    public abstract class SonarWidget : Widget
    {
        public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
        public const string MicOn = "", MicOff = "", Speaker = "", SpeakerOff = "";

        public override string Plugin { get { return "steelseries"; } }
        public override string PanelKey { get { return "steelseries"; } }
        public override double IntervalSeconds { get { return 1; } }
        public override double PanelWidth { get { return 420; } }
        public override double ItemPadding { get { return 6; } }
        public override bool Ready { get { return Src.State != null; } }
        public SonarSource Src { get { return SonarSource.For(Host); } }

        public override void Update()
        {
            Src.Poll();
            var s = Src.State;
            // a PC without SteelSeries GG: nothing to show (with GG installed, "Sonar off" is worth seeing)
            Visible = (s != null && s.Running) || SonarSource.GgInstalled;
            Changed = false;   // the pop-up updates itself in place
        }

        public override void BuildPanel(PanelBuilder p) { Src.SetPanel(new SonarPanel(this, p)); }

        public override void Refresh()
        {
            Show();
            var panel = Src.Panel;
            if (panel != null && Src.PanelOpen) panel.Update();
        }

        protected abstract void Show();

        /// <summary>Show a change straight away on both items and in the pop-up.</summary>
        public void RefreshAll()
        {
            foreach (var w in Host.Widgets.OfType<SonarWidget>()) w.Refresh();
        }

        public static TextBlock Icon(string glyph, Brush color, double pt)
        {
            var t = Theme.Text(glyph, color, pt);
            t.FontFamily = new FontFamily(IconFont);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            return t;
        }

        public override List<MenuEntry> MenuItems()
        {
            var list = new List<MenuEntry>();
            var s = Src.State;
            var mic = s == null ? null : s.Get(SonarLogic.Mic);
            if (mic != null) list.Add(MenuEntry.Check("Mute microphone", mic.Muted, delegate { Src.Set(SonarLogic.Mic, null, !mic.Muted); RefreshAll(); }));
            string gg = SonarSource.GgExe;
            if (gg != null) list.Add(MenuEntry.Item("Open SteelSeries GG", delegate { try { Process.Start(gg); } catch (Exception e) { Log.Error("sonar: opening GG", e); } }));
            return list;
        }
    }

    /// <summary>Mic, then Sonar's volume as a meter (what's playing above it), then a red "REC" badge with the
    /// game SteelSeries Moments is capturing. Click the mic to mute or unmute it; anywhere else for the mixer.</summary>
    public class SonarBar : SonarWidget
    {
        public const double MeterWidth = 92, MeterHeight = 4, VerticalMeterWidth = 34;
        double meterW = MeterWidth;
        TextBlock micIcon, value, caption, recText;
        Border micPart, recBadge, meterFill;

        public override string Id { get { return "steelseries.volume"; } }
        public override string Title { get { return "SteelSeries: mic and volume"; } }
        public override int Order { get { return 36; } }

        protected override FrameworkElement CreateView()
        {
            meterW = Vertical ? VerticalMeterWidth : MeterWidth;
            if (Vertical) return CreateVerticalView();
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Tag = "sonar" };

            micIcon = Icon(MicOn, Theme.Fg, 12);
            micIcon.VerticalAlignment = VerticalAlignment.Center;
            micPart = new Border { Child = micIcon, Background = Theme.Hit, Padding = new Thickness(2, 4, 2, 4), Margin = new Thickness(0, 0, 9, 0),
                                   VerticalAlignment = VerticalAlignment.Center, Tag = "mic", ToolTip = "Click to mute or unmute your mic" };
            row.Children.Add(micPart);

            // volume: what's playing (left) and the percentage (right) over a thin meter
            var vol = new StackPanel { Width = MeterWidth, VerticalAlignment = VerticalAlignment.Center, Tag = "volume" };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            caption = Theme.Text("SONAR", Theme.Dim, 6.5, true);
            caption.VerticalAlignment = VerticalAlignment.Bottom;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.Margin = new Thickness(0, 0, 4, 1);
            top.Children.Add(caption);
            value = Theme.Text("–", Theme.Dim, 9, true);
            value.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(value, 1);
            top.Children.Add(value);
            vol.Children.Add(top);
            var track = new Grid { Height = MeterHeight, Margin = new Thickness(0, 3, 0, 0), Tag = "meter" };
            track.Children.Add(new Border { Background = Theme.PanelBorder, CornerRadius = new CornerRadius(MeterHeight / 2) });
            meterFill = new Border { Background = Theme.Fg, CornerRadius = new CornerRadius(MeterHeight / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            track.Children.Add(meterFill);
            vol.Children.Add(track);
            row.Children.Add(vol);

            // Moments: a red outlined badge, only while it's capturing something
            recText = Theme.Text("", Theme.Danger, 6.5, true);
            recText.TextTrimming = TextTrimming.CharacterEllipsis;
            recText.MaxWidth = 110;
            recBadge = new Border { Child = recText, BorderBrush = Theme.Danger, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                                    Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = "moments" };
            row.Children.Add(recBadge);
            Show();
            return row;
        }

        /// <summary>A side taskbar: the mic, then the volume over a short meter (what's playing under it), then "● REC".</summary>
        FrameworkElement CreateVerticalView()
        {
            var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Tag = "sonar" };
            micIcon = Icon(MicOn, Theme.Fg, 12);
            micPart = new Border { Child = micIcon, Background = Theme.Hit, Padding = new Thickness(6, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Center, Tag = "mic", ToolTip = "Click to mute or unmute your mic" };
            col.Children.Add(micPart);
            var vol = new StackPanel { Width = meterW, Margin = new Thickness(0, 3, 0, 0), Tag = "volume" };
            value = Theme.Text("–", Theme.Dim, 9, true);
            value.HorizontalAlignment = HorizontalAlignment.Center;
            vol.Children.Add(value);
            var track = new Grid { Height = MeterHeight, Margin = new Thickness(0, 2, 0, 0), Tag = "meter" };
            track.Children.Add(new Border { Background = Theme.PanelBorder, CornerRadius = new CornerRadius(MeterHeight / 2) });
            meterFill = new Border { Background = Theme.Fg, CornerRadius = new CornerRadius(MeterHeight / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            track.Children.Add(meterFill);
            vol.Children.Add(track);
            caption = Theme.Text("SONAR", Theme.Dim, 6, true);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            caption.MaxWidth = 46;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.Margin = new Thickness(0, 1, 0, 0);
            vol.Children.Add(caption);
            col.Children.Add(vol);
            recText = Theme.Text("", Theme.Danger, 6, true);
            recBadge = new Border { Child = recText, BorderBrush = Theme.Danger, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                                    Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Tag = "moments" };
            col.Children.Add(recBadge);
            Show();
            return col;
        }

        protected override void Show()
        {
            if (value == null) return;
            var s = Src.State;
            var mic = s == null ? null : s.Get(SonarLogic.Mic);
            micPart.Visibility = mic == null ? Visibility.Collapsed : Visibility.Visible;
            if (mic != null)
            {
                bool micMuted = mic.Muted || mic.Volume <= 0.001;
                micIcon.Text = micMuted ? MicOff : MicOn;
                micIcon.Foreground = micMuted ? Theme.Danger : Theme.Fg;
                micPart.ToolTip = micMuted ? "Mic muted: click to unmute" : "Click to mute your mic";
            }

            var m = s == null ? null : s.Get(SonarLogic.Master);
            if (m == null)
            {
                value.Text = "OFF"; value.Foreground = Theme.Dim;
                caption.Text = "SONAR"; caption.Foreground = Theme.Dim; caption.ToolTip = null;
                meterFill.Width = 0;
            }
            else
            {
                bool muted = m.Muted || m.Volume <= 0.001;
                value.Text = SonarLogic.Pct(m.Volume);
                value.Foreground = muted ? Theme.Danger : Theme.Fg;
                string playing = SonarLogic.NowPlaying(s);
                caption.Text = m.Muted ? "MUTED" : playing ?? "VOLUME";
                caption.Foreground = m.Muted ? Theme.Danger : playing != null ? SonarLogic.Color("game") : Theme.Dim;
                caption.ToolTip = playing == null ? null : "Playing through Sonar: " + string.Join(", ", s.Apps.SelectMany(kv => kv.Value).Where(a => a.Active).Select(a => a.Name).Distinct());
                meterFill.Width = Math.Max(0, Math.Min(1, m.Volume)) * meterW;
                meterFill.Background = muted ? Theme.Danger : Theme.Fg;
                meterFill.Opacity = m.Muted ? 0.5 : 1;
            }

            var mo = Src.Moments;
            string mt = SonarLogic.MomentsText(mo);
            recText.Text = mt == null ? "" : Vertical ? "● REC" : "● REC " + mt;
            recBadge.Visibility = mt == null ? Visibility.Collapsed : Visibility.Visible;
            recBadge.ToolTip = mt == null ? null : "SteelSeries Moments is capturing " + (mo.Desktop && string.IsNullOrEmpty(mo.Game) ? "your desktop" : mo.Game);
        }

        /// <summary>Mute or unmute the mic (muted or turned all the way down: unmute, and bring it back up from 0).</summary>
        public void ToggleMic()
        {
            var s = Src.State;
            var mic = s == null ? null : s.Get(SonarLogic.Mic);
            if (mic == null) return;
            bool unmute = mic.Muted || mic.Volume <= 0.001;
            Src.Set(SonarLogic.Mic, unmute && mic.Volume <= 0.001 ? (double?)1.0 : null, !unmute);
            RefreshAll();
        }

        /// <summary>Was the click on the mic? (The bar reports clicks for the whole item.)</summary>
        bool CursorOnMic()
        {
            try
            {
                if (micPart == null || micPart.Visibility != Visibility.Visible || PresentationSource.FromVisual(micPart) == null) return false;
                POINT p;
                if (!Native.GetCursorPos(out p)) return false;
                var local = micPart.PointFromScreen(new Point(p.X, p.Y));
                // the mic, plus most of the gap to the meter, across the whole taskbar
                if (Vertical) return local.Y >= -3 && local.Y <= micPart.ActualHeight + 2;
                return local.X >= -6 && local.X <= micPart.ActualWidth + 6;
            }
            catch { return false; }
        }

        public override void OnClick()
        {
            if (CursorOnMic()) ToggleMic();
            else Host.TogglePanel(this);
        }
    }

    // ---- pop-up -----------------------------------------------------------------------------------
    public class SonarPanel
    {
        class Row
        {
            public string Key;
            public TextBlock Mute, Pct, Apps;
            public VolumeSlider Slider;
            public DateTime LastChangeUtc = DateTime.MinValue;
            public FrameworkElement Root;
        }

        readonly SonarWidget w;
        readonly List<Row> rows = new List<Row>();
        readonly TextBlock mode, note, momentsLine;
        SonarSource Src { get { return w.Src; } }

        public SonarPanel(SonarWidget w, PanelBuilder p)
        {
            this.w = w;
            var top = new DockPanel { Margin = new Thickness(0, 0, 32, 2) };
            mode = Lumen.Text("", Lumen.Muted, 8);
            mode.VerticalAlignment = VerticalAlignment.Bottom;
            mode.Tag = "mode";
            DockPanel.SetDock(mode, Dock.Right);
            top.Children.Add(mode);
            top.Children.Add(Lumen.Text("SteelSeries Sonar", Lumen.Ink, 13, true));
            p.Add(top);
            note = Lumen.Text("", Lumen.Muted, 9);
            note.TextWrapping = TextWrapping.Wrap;
            note.Tag = "note";
            p.Add(note);
            momentsLine = Lumen.Text("", Lumen.Muted, 9);
            momentsLine.Tag = "momentsline";
            momentsLine.TextTrimming = TextTrimming.CharacterEllipsis;
            p.Add(momentsLine);

            foreach (string key in SonarLogic.Keys)
            {
                if (key == SonarLogic.Mic) p.Head("MICROPHONE", SonarLogic.Color(key));
                else if (key == "game") p.Head("CHANNELS");
                var r = MakeRow(key);
                rows.Add(r);
                p.Add(r.Root);
            }

            string gg = SonarSource.GgExe;
            if (gg != null)
            {
                var open = Lumen.Link("Open SteelSeries GG ↗", "opengg", delegate
                {
                    try { Process.Start(gg); } catch (Exception ex) { Log.Error("sonar: opening GG", ex); }
                });
                open.Margin = new Thickness(0, 16, 0, 0);
                p.Add(open);
            }
            Update();
        }

        Row MakeRow(string key)
        {
            var r = new Row { Key = key };
            bool master = key == SonarLogic.Master;
            var block = new StackPanel { Margin = new Thickness(0, master ? 10 : 4, 0, 0), Tag = "row:" + key };
            var line = new DockPanel();
            r.Mute = SonarWidget.Icon(key == SonarLogic.Mic ? SonarWidget.MicOn : SonarWidget.Speaker, Lumen.Ink, master ? 12 : 10.5);
            r.Mute.Width = 24;
            r.Mute.Cursor = Cursors.Hand;
            r.Mute.Background = Brushes.Transparent;
            r.Mute.VerticalAlignment = VerticalAlignment.Center;
            r.Mute.Tag = "mute:" + key;
            r.Mute.ToolTip = "Mute " + SonarLogic.Label(key);
            r.Mute.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; ToggleMute(r); };
            DockPanel.SetDock(r.Mute, Dock.Left);
            line.Children.Add(r.Mute);
            var label = Lumen.Text(SonarLogic.Label(key), master ? Lumen.Ink : SonarLogic.Color(key), master ? 10.5 : 9.5, true);
            label.Width = 58;
            label.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(label, Dock.Left);
            line.Children.Add(label);
            r.Pct = Lumen.Text("–", Lumen.Ink, 9.5, true);
            r.Pct.Width = 48;
            r.Pct.TextAlignment = TextAlignment.Right;
            r.Pct.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(r.Pct, Dock.Right);
            line.Children.Add(r.Pct);
            r.Slider = new VolumeSlider { Margin = new Thickness(4, 0, 4, 0), Tag = "slider:" + key };
            r.Slider.FillColor = master ? Lumen.Ink : Lumen.Of(SonarLogic.Color(key));
            r.Slider.ValueChanged += delegate(double v) { OnSlide(r, v); };
            line.Children.Add(r.Slider);
            block.Children.Add(line);
            r.Apps = Lumen.Text("", Lumen.Muted, 8);
            r.Apps.Margin = new Thickness(95, -2, 52, 0);
            r.Apps.TextTrimming = TextTrimming.CharacterEllipsis;
            r.Apps.Tag = "apps:" + key;
            block.Children.Add(r.Apps);
            r.Root = block;
            return r;
        }

        void OnSlide(Row r, double v)
        {
            var c = (Src.State ?? new SonarState()).Get(r.Key);
            if (c == null) return;
            r.LastChangeUtc = DateTime.UtcNow;
            bool unmute = c.Muted && v > 0.001;   // like the Windows mixer: moving the slider up unmutes
            Src.Set(r.Key, v, unmute ? (bool?)false : null);
            w.RefreshAll();
        }

        void ToggleMute(Row r)
        {
            var c = (Src.State ?? new SonarState()).Get(r.Key);
            if (c == null) return;
            r.LastChangeUtc = DateTime.UtcNow;
            Src.Set(r.Key, null, !c.Muted);
            w.RefreshAll();
        }

        /// <summary>UI thread: show the newest reading (sliders you're using are left alone).</summary>
        public void Update()
        {
            var s = Src.State ?? new SonarState { Error = "Looking for SteelSeries Sonar…" };
            mode.Text = !s.Running ? "" : s.Stream ? "Streamer mode · monitoring mix" : "Classic mode";
            note.Text = s.Running ? "" : s.Error ?? "Sonar isn't running.";
            note.Visibility = s.Running ? Visibility.Collapsed : Visibility.Visible;
            var mo = Src.Moments;
            string mt = SonarLogic.MomentsText(mo);
            momentsLine.Text = mo == null ? "" : !mo.Running ? "Moments is turned off" : mt == null ? "Moments: not capturing (no game running)"
                             : "● Moments is capturing " + (!string.IsNullOrEmpty(mo.Game) ? mo.Game : "your desktop");
            momentsLine.Foreground = mt != null ? Lumen.Danger : Lumen.Muted;
            momentsLine.Visibility = mo == null ? Visibility.Collapsed : Visibility.Visible;
            foreach (var r in rows)
            {
                var c = s.Get(r.Key);
                r.Root.Opacity = c == null ? 0.4 : 1;
                r.Slider.IsEnabled = c != null;
                if (c == null) { r.Pct.Text = "–"; r.Apps.Text = ""; continue; }
                bool muted = c.Muted || c.Volume <= 0.001;
                bool mic = r.Key == SonarLogic.Mic;
                r.Mute.Text = mic ? (muted ? SonarWidget.MicOff : SonarWidget.MicOn) : (muted ? SonarWidget.SpeakerOff : SonarWidget.Speaker);
                r.Mute.Foreground = c.Muted ? Lumen.Danger : Lumen.Ink;
                r.Mute.ToolTip = (c.Muted ? "Unmute " : "Mute ") + SonarLogic.Label(r.Key);
                r.Pct.Text = c.Muted ? "muted" : SonarLogic.Pct(c.Volume);
                r.Pct.Foreground = c.Muted ? Lumen.Danger : Lumen.Ink;
                r.Slider.Opacity = c.Muted ? 0.45 : 1;
                if (SpotifyNowPlaying.ShouldSyncSlider(r.Slider.IsDragging, r.LastChangeUtc, DateTime.UtcNow)) r.Slider.Value = c.Volume;
                List<SonarApp> apps;
                r.Apps.Text = r.Key == SonarLogic.Master ? "" : s.Apps != null && s.Apps.TryGetValue(r.Key, out apps) ? SonarLogic.AppsText(apps, 4) : "";
                r.Apps.Visibility = r.Apps.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
        }
    }
}
