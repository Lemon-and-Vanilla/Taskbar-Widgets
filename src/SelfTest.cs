// Built-in checks:  TaskbarWidgets.exe --selftest            (logic and edge cases, no windows)
//                   TaskbarWidgets.exe --snapshot <folder>   (renders the bar, pop-ups and menu to PNGs)
// Neither touches the mouse, the keyboard focus, the real config, or the running copy.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TaskbarWidgets.Widgets;

namespace TaskbarWidgets
{
    public static partial class SelfTest
    {
        static readonly List<string> Lines = new List<string>();
        static int passed, failed;

        /// <summary>A stand-in Canvas server on this PC: a wrong token gets 401, a token it can't parse 500, a feed link 404.
        /// Points Canvas's API at it (http) until the caller stops it.</summary>
        static HttpListener CanvasStandIn(out string school)
        {
            var standIn = new HttpListener();
            int standInPort = 0;
            for (int tries = 0; tries < 20 && !standIn.IsListening; tries++)
            {
                standInPort = new Random().Next(42000, 52000);
                standIn = new HttpListener();
                standIn.Prefixes.Add("http://localhost:" + standInPort + "/");
                try { standIn.Start(); } catch (HttpListenerException) { }
            }
            var listener = standIn;
            new System.Threading.Thread(() =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = listener.GetContext(); } catch { return; }
                    string auth = c.Request.Headers["Authorization"] ?? "";
                    c.Response.StatusCode = c.Request.Url.AbsolutePath.StartsWith("/feeds/") ? 404 : auth.StartsWith("Bearer 0000~") ? 500 : 401;
                    c.Response.Close();
                }
            }) { IsBackground = true }.Start();
            school = "localhost:" + standInPort;
            CanvasSource.ApiScheme = "http://";
            return standIn;
        }

        static void Group(string name) { Lines.Add(""); Lines.Add("== " + name); }
        /// <summary>The whole text of a TextBlock, also when it is made of coloured pieces (Runs).</summary>
        static string RunText(TextBlock t) { return t == null ? null : t.Inlines.Count == 0 ? t.Text : string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)); }

        static void Check(bool ok, string what)
        {
            if (ok) passed++; else failed++;
            Lines.Add((ok ? "  ok    " : "  FAIL  ") + what);
        }

        static void NoThrow(string what, Action a)
        {
            try { a(); Check(true, what); }
            catch (Exception e) { Check(false, what + "  -> threw " + e.GetType().Name + ": " + e.Message); }
        }

        static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
            t.Tick += delegate { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }

        class Fake : Widget
        {
            readonly string id, plugin; readonly int order; readonly double width;
            public string ThrowIn = "";
            public bool IsReady = true;
            public int Clicks, Updates, Refreshes, PanelBuilds;

            public Fake(string id, string plugin, int order, double width) { this.id = id; this.plugin = plugin; this.order = order; this.width = width; }
            void Maybe(string where) { if (ThrowIn == where) throw new InvalidOperationException("test failure in " + where); }

            public override string Id { get { return id; } }
            public override string Title { get { return "Item " + id; } }
            public override string Plugin { get { return plugin; } }
            public override int Order { get { return order; } }
            public override double IntervalSeconds { get { Maybe("Interval"); return 1; } }
            public override bool Ready { get { Maybe("Ready"); return IsReady; } }
            public int SlowMs;
            public override void Update() { System.Threading.Interlocked.Increment(ref Updates); if (SlowMs > 0) System.Threading.Thread.Sleep(SlowMs); Maybe("Update"); }
            protected override FrameworkElement CreateView() { Maybe("CreateView"); return new Border { Width = width, Height = 20 }; }
            public override void Refresh() { Refreshes++; Maybe("Refresh"); }
            public override void OnClick() { Clicks++; Maybe("OnClick"); Host.TogglePanel(this); }
            public override void BuildPanel(PanelBuilder p) { PanelBuilds++; Maybe("BuildPanel"); p.Line("panel of " + id); }
            public override List<MenuEntry> MenuItems() { Maybe("MenuItems"); return new List<MenuEntry> { MenuEntry.Item("Do " + id, delegate { }), null }; }
            public List<bool> ShownCalls = new List<bool>();
            public override void OnBarShownChanged(bool shown) { ShownCalls.Add(shown); }
        }

        static Host NewHost(params Widget[] ws)
        {
            var h = new Host(new Config(null), true, ws) { AutoSchedule = false };
            h.Start();
            return h;
        }

        static SectionView Sec(Host h, string plugin) { return h.Sections.First(s => s.Plugin == plugin); }
        static bool Shown(SectionView s) { return s.Root.Visibility == Visibility.Visible; }

        static bool NoOverlap(Host h)
        {
            var vis = h.Sections.Where(Shown).OrderBy(s => s.Left).ToList();
            foreach (var group in vis.GroupBy(s => h.BarOf(s)))   // each taskbar on its own
            {
                var g = group.ToList();
                for (int i = 1; i < g.Count; i++)
                    if (g[i].Left < g[i - 1].Left + g[i - 1].Width + group.Key.Gap - 0.01) return false;
            }
            // the width used for layout must be the width the section really has right now
            foreach (var s in vis)
            {
                s.Root.UpdateLayout();
                if (Math.Abs(Math.Ceiling(s.Vertical ? s.Root.DesiredSize.Height : s.Root.DesiredSize.Width) - s.Width) > 0.01) return false;
            }
            return vis.All(s => s.Left >= 0);
        }

        // ------------------------------------------------------------------------------------
        /// <summary>The groups can be run in parts, side by side, each from a folder of its own (most of a run is waiting):
        /// --only TestA,TestB for some of them, --except TestA,TestB for all the others.</summary>
        public static int RunTests(string dir, string[] only = null, string[] except = null)
        {
            int ran = 0;
            dir_ = dir;
            BarSwitch.Dir = Path.Combine(Path.GetTempPath(), "tbw-selftest-bar-" + Guid.NewGuid().ToString("N"));   // never this PC's real one
            try
            {
                Host.HandleDelaySeconds = 0;
                foreach (var group in new Action[]
                {
                    TestLayoutMath, TestJson, TestConfig, TestWeatherFormatting, TestWeatherRendering, TestHost,
                    TestMonitors, TestTurnedOff, TestSideTaskbar, TestShellTaskbar, TestBarSwitch, TestBarLayout, TestBarHost, TestBarDrops, TestPerScreen, TestKeepJoined,
                    TestFootballField, TestLumen, TestProfiles, TestMoveItems, TestHumidity, TestCustomWidgets,
                    TestSettingsWindow, TestDetach, TestCanvas, TestCanvasFeed, TestWeatherCharts, TestEnso,
                    TestSports, TestUpdateRequests, TestInstantPlayPause, TestNwsAlerts, TestHookLogic, TestHookClicks,
                    TestWeatherSection, TestSystem, TestNetwork, TestSonar, TestDiscord, TestClipper,
                    TestAudioLevels, TestSpotifyView, TestUpdates
                })
                {
                    string name = group.Method.Name;
                    if ((only == null || only.Contains(name)) && (except == null || !except.Contains(name))) { group(); ran++; }
                }
                if (only != null && ran != only.Length) { failed++; Lines.Add("  FAIL  --only names a group that does not exist"); }
            }
            catch (Exception e)
            {
                failed++;
                Lines.Add("TEST RUN ABORTED: " + e);
            }
            try { if (Directory.Exists(BarSwitch.Dir)) Directory.Delete(BarSwitch.Dir, true); } catch { }
            Lines.Insert(0, "passed " + passed + ", failed " + failed);
            try { File.WriteAllLines(Path.Combine(dir, "selftest-results.txt"), Lines, Encoding.UTF8); } catch { }
            return failed;
        }

        /// <summary>Updates from GitHub releases and the friends' installer, against a stand-in GitHub on this PC.</summary>
        static void TestUpdates()
        {
            Group("updates: reading GitHub's latest release");
            string ok = Updater.RepoUrl + "/releases/download/v7/" + Updater.AssetName;
            Func<string, string, string, string> rel = (tag, name, url) =>
                "{\"tag_name\":\"" + tag + "\",\"assets\":[{\"name\":\"notes.txt\",\"browser_download_url\":\"" + ok + "\"},{\"name\":\"" + name + "\",\"browser_download_url\":\"" + url + "\"}]}";
            var r = Updater.Parse(rel("v7", Updater.AssetName, ok));
            Check(r != null && r.Version == 7 && r.Url == ok, "version 7 and its setup file");
            Check(Updater.Parse(rel("7", Updater.AssetName, ok)) == null && Updater.Parse(rel("v7.1", Updater.AssetName, ok)) == null
                  && Updater.Parse(rel("v-7", Updater.AssetName, ok)) == null && Updater.Parse("not json") == null && Updater.Parse("{}") == null, "…a tag that isn't v<number>, or no release, gives nothing");
            Check(Updater.Parse(rel("v7", "Other.exe", ok)) == null, "…a release without the setup file gives nothing");
            Check(Updater.Parse(rel("v7", Updater.AssetName, ok.Replace("https://", "http://"))) == null
                  && Updater.Parse(rel("v7", Updater.AssetName, "https://example.com/Lemon-and-Vanilla/Taskbar-Widgets/releases/download/v7/x.exe")) == null
                  && Updater.Parse(rel("v7", Updater.AssetName, "https://github.com/someone/else/releases/download/v7/x.exe")) == null
                  && Updater.Parse(rel("v7", Updater.AssetName, "http://localhost:1/x.exe")) == null, "…and only ever downloads from this repo on GitHub over https");

            // a stand-in GitHub: /latest describes a release, /dl/good is this exe, /dl/bad an error page
            string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            byte[] exeBytes = File.ReadAllBytes(self);
            int latest = Updater.Version + 1;
            // a throwaway key stands in for the owner's (whose private half never leaves their PC), and a stranger's key
            var testKey = new System.Security.Cryptography.RSACryptoServiceProvider(2048);
            var strangerKey = new System.Security.Cryptography.RSACryptoServiceProvider(2048);
            string goodSig = Convert.ToBase64String(testKey.SignData(exeBytes, "SHA256"));
            string strangerSig = Convert.ToBase64String(strangerKey.SignData(exeBytes, "SHA256"));
            byte[] tampered = (byte[])exeBytes.Clone();
            tampered[tampered.Length / 2] ^= 0xFF;
            var served = new Dictionary<string, byte[]>
            {
                { "/dl/good", exeBytes }, { "/dl/good.sig", Encoding.ASCII.GetBytes(goodSig) },
                { "/dl/stranger", exeBytes }, { "/dl/stranger.sig", Encoding.ASCII.GetBytes(strangerSig) },
                { "/dl/tampered", tampered }, { "/dl/tampered.sig", Encoding.ASCII.GetBytes(goodSig) },
                { "/dl/unsigned", exeBytes },
            };
            HttpListener standIn = null;
            int port = 0;
            for (int tries = 0; tries < 20 && (standIn == null || !standIn.IsListening); tries++)
            {
                port = new Random().Next(42000, 52000);
                standIn = new HttpListener();
                standIn.Prefixes.Add("http://localhost:" + port + "/");
                try { standIn.Start(); } catch (HttpListenerException) { }
            }
            var listener = standIn;
            string baseUrl = "http://localhost:" + port;
            new System.Threading.Thread(() =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = listener.GetContext(); } catch { return; }
                    try
                    {
                        string p = c.Request.Url.AbsolutePath;
                        byte[] body = p == "/latest" ? Encoding.UTF8.GetBytes(rel("v" + latest, Updater.AssetName, baseUrl + "/dl/good"))
                                    : served.ContainsKey(p) ? served[p] : null;
                        if (body == null) c.Response.StatusCode = 404;
                        else c.Response.OutputStream.Write(body, 0, body.Length);
                    }
                    catch { }
                    c.Response.Close();
                }
            }) { IsBackground = true }.Start();

            string savedApi = Updater.ApiUrl, ownerKey = Updater.PublicKey;
            Group("updates: the owner's release key");
            NoThrow("the public key built into the app reads", delegate { using (var k = new System.Security.Cryptography.RSACryptoServiceProvider()) { k.FromXmlString(ownerKey); if (k.KeySize < 3072 || !k.PublicOnly) throw new Exception("weak or private key"); } });
            Updater.PublicKey = testKey.ToXmlString(false);
            string tmp = Path.Combine(Path.GetTempPath(), "tbw-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                Updater.AllowLocalhost = true;
                Updater.ApiUrl = baseUrl + "/latest";
                var found = Updater.Check();
                Check(found != null && found.Version == latest && Updater.Available == found, "a newer release is found");
                latest = Updater.Version;
                Check(Updater.Check() == null && Updater.Available == null, "…the same version as this build is not offered");
                latest = Updater.Version + 1;
                Updater.Check();

                string dl = Path.Combine(tmp, "dl.exe");
                Updater.Download(Updater.Available, dl);
                Check(File.ReadAllBytes(dl).Length == exeBytes.Length, "a release signed with the owner's key downloads whole");
                Func<string, Type> refused = name => { File.Delete(dl); var t = ThrownBy(delegate { Updater.Download(new Updater.Release { Version = latest, Url = baseUrl + "/dl/" + name }, dl); }); return File.Exists(dl) ? typeof(void) : t; };
                Check(refused("stranger") == typeof(InvalidDataException), "…one signed with anyone else's key is refused (someone who got into the GitHub account)");
                Check(refused("tampered") == typeof(InvalidDataException), "…so is an exe changed after it was signed");
                Check(refused("unsigned") == typeof(WebException) && refused("missing") == typeof(WebException), "…and one with no signature, or an error page instead of an exe");
                Check(ThrownBy(delegate { Updater.Download(new Updater.Release { Version = latest, Url = "https://example.com/x.exe" }, dl); }) == typeof(InvalidOperationException), "…and an address that isn't GitHub is never fetched");

                Group("updates: putting the new exe in place");
                string exe = Path.Combine(tmp, "TaskbarWidgets.exe"), fresh = Path.Combine(tmp, "TaskbarWidgets.update.exe"), prev = Path.Combine(tmp, "TaskbarWidgets.prev.exe");
                File.WriteAllText(exe, "old"); File.WriteAllText(fresh, "new"); File.WriteAllText(prev, "older");
                Updater.Swap(exe, fresh, prev);
                Check(File.ReadAllText(exe) == "new" && File.ReadAllText(prev) == "old" && !File.Exists(fresh), "the new exe in place, the old one kept as .prev");
                Check(Throws(delegate { Updater.Swap(exe, fresh, prev); }) && File.ReadAllText(exe) == "new", "…a missing download leaves the app as it was");
                Check(Updater.ReplacedSinceStart(exe) && !Updater.ReplacedSinceStart(self),
                      "an exe already replaced (by the other PC through OneDrive) is just restarted into; the one running isn't");

                Group("updates: going back when a new version won't start");
                string marker = Path.Combine(tmp, "update.pending"), skip = Path.Combine(tmp, "update.skip");
                File.WriteAllText(prev, "old");
                Updater.NoStartInTests = true;
                Check(!Updater.GoBackIfBroken(exe) && File.ReadAllText(exe) == "new", "no update just done: nothing happens");
                File.WriteAllText(marker, "pending");
                Check(!Updater.GoBackIfBroken(exe) && File.ReadAllText(marker) == "tried" && File.ReadAllText(exe) == "new", "the new version's first start: it carries on, marked as tried");
                Check(Updater.GoBackIfBroken(exe) && File.ReadAllText(exe) == "old" && !File.Exists(marker) && File.ReadAllText(skip) == Updater.Version.ToString(),
                      "…a second start without it having run a minute: the previous version is back, and this one won't be offered again");
                Check(!Updater.GoBack(exe), "…and a failed start with no update just done never swaps anything");
                Updater.Skip = latest;
                Check(Updater.Check() == null, "a release that was skipped is not offered");
                Updater.Skip = 0;
                Updater.Check();

                Group("updates: offered on the bar");
                var w = new Fake("a.one", "a", 1, 40);
                var h = NewHost(w);
                h.UpdateNow(w);
                Check(Shown(Sec(h, "core")), "with an update waiting, the ⋯ shows beside the widgets");
                h.ShowMenu(w);
                Check(h.LastMenu.Any(m => m.Label == "Update to version " + latest), "…and the menu offers 'Update to version " + latest + "'");
                h.CloseMenu(false);
                Updater.Available = null;
                h.UpdateNow(w);
                Check(!Shown(Sec(h, "core")), "no update: the ⋯ goes away again");
                h.ShowMenu(w);
                Check(!h.LastMenu.Any(m => m.Label != null && m.Label.StartsWith("Update")), "…and so does the menu entry");
                h.CloseMenu(false);
                h.Shutdown();

                Group("installer (TaskbarWidgets-Setup.exe)");
                Check(Installer.IsSetup(@"C:\Downloads\TaskbarWidgets-Setup.exe") && Installer.IsSetup(@"C:\Downloads\TaskbarWidgets-Setup (1).exe")
                      && !Installer.IsSetup(@"C:\x\TaskbarWidgets.exe") && !Installer.IsSetup(@"C:\x\TaskbarWidgets.new.exe"), "only the setup download installs; the app itself just runs");
                string folder = Path.Combine(tmp, "Taskbar Widgets");
                string installed = Installer.Install(self, folder);
                Check(installed == Path.Combine(folder, "TaskbarWidgets.exe") && File.ReadAllBytes(installed).Length == exeBytes.Length, "copies itself in as TaskbarWidgets.exe");
                Check(new[] { "Montserrat-Regular.ttf", "Montserrat-Medium.ttf", "Montserrat-SemiBold.ttf", "OFL.txt" }.All(f => File.Exists(Path.Combine(folder, "fonts", f))
                      && new FileInfo(Path.Combine(folder, "fonts", f)).Length > 1000), "…with the fonts and their licence");
                var friend = new Host(new Config(Path.Combine(folder, "config.json")), true);
                Func<string, bool> on = plugin => friend.Widgets.Where(x => x.Plugin == plugin).All(x => friend.IsItemEnabled(x)) && friend.Widgets.Any(x => x.Plugin == plugin);
                Check(on("weather") && on("system") && on("network") && on("spotify"), "a friend starts with weather, system, network and Spotify");
                Check(new[] { "canvas", "clipper", "steelseries", "discord", "sports", "audio" }.All(p => friend.Widgets.Where(x => x.Plugin == p).All(x => !friend.IsItemEnabled(x))),
                      "…and Canvas, Clipper, Sonar, Discord, sports and the visualizer start off");
                friend.Config.Set("layout", friend.Widgets.First(x => x.Plugin == "sports").Id, "enabled", true);
                friend.Config.SaveFinal();
                Installer.Install(self, folder);
                Check(new Host(new Config(Path.Combine(folder, "config.json")), true).Widgets.Where(x => x.Plugin == "sports").Any(x => new Config(Path.Combine(folder, "config.json")).GetBool("layout", x.Id, "enabled", false)),
                      "installing again keeps the friend's own settings");
            }
            finally
            {
                Updater.ApiUrl = savedApi;
                Updater.PublicKey = ownerKey;
                Updater.AllowLocalhost = false;
                Updater.NoStartInTests = false;
                Updater.Skip = 0;
                Updater.Available = null;
                Updater.Failed = null;
                try { standIn.Stop(); } catch { }
                try { Directory.Delete(tmp, true); } catch { }
            }
        }

        static Type ThrownBy(Action a) { try { a(); return null; } catch (Exception e) { return e.GetType(); } }
        static bool Throws(Action a) { return ThrownBy(a) != null; }

        static void TestLayoutMath()
        {
            Group("layout maths");
            Check(LayoutMath.Place(new double[0], new double[0], 1000, 26).Length == 0, "no sections");
            var p = LayoutMath.Place(new[] { 12.0 }, new[] { 100.0 }, 1000, 26);
            Check(p[0] == 12, "one section stays where it is");
            p = LayoutMath.Place(new[] { -50.0 }, new[] { 100.0 }, 1000, 26);
            Check(p[0] == 0, "negative position is pulled to 0");
            p = LayoutMath.Place(new[] { 950.0 }, new[] { 100.0 }, 1000, 26);
            Check(p[0] == 900, "section past the right edge is pulled back in");
            p = LayoutMath.Place(new[] { 12.0, 50.0 }, new[] { 100.0, 80.0 }, 1000, 26);
            Check(p[0] == 12 && p[1] == 138, "overlapping neighbour is pushed right by the gap");
            p = LayoutMath.Place(new[] { 300.0, 12.0 }, new[] { 80.0, 100.0 }, 1000, 26);
            Check(p[0] == 300 && p[1] == 12, "results keep the input order");
            p = LayoutMath.Place(new[] { 800.0, 850.0 }, new[] { 100.0, 100.0 }, 1000, 26);
            Check(p[1] == 900 && p[0] == 774, "two sections at the right edge both shift left");
            p = LayoutMath.Place(new[] { 0.0, 0.0, 0.0 }, new[] { 200.0, 200.0, 200.0 }, 300, 26);
            Check(p[0] == 0 && p[1] == 226 && p[2] == 452, "too many to fit: still no overlap");
            p = LayoutMath.Place(new[] { double.NaN, double.PositiveInfinity }, new[] { 50.0, double.NaN }, 1000, 26);
            Check(!p.Any(double.IsNaN) && !p.Any(double.IsInfinity), "NaN / infinity inputs give finite output");
            p = LayoutMath.Place(new[] { 10.0 }, new[] { 500.0 }, 100, 26);
            Check(p[0] == 0, "section wider than the taskbar sits at 0");
            p = LayoutMath.Place(new[] { 10.0 }, new[] { 50.0 }, -5, 26);
            Check(p[0] == 0, "nonsense taskbar width is survived");

            var rnd = new Random(12345);
            bool allGood = true;
            for (int round = 0; round < 2000 && allGood; round++)
            {
                int n = rnd.Next(1, 7);
                var want = new double[n]; var width = new double[n];
                double sum = 0;
                for (int i = 0; i < n; i++) { want[i] = rnd.Next(-100, 2700); width[i] = rnd.Next(20, 300); sum += width[i]; }
                double total = 2560;
                var pos = LayoutMath.Place(want, width, total, 26);
                var order = Enumerable.Range(0, n).OrderBy(i => pos[i]).ToArray();
                for (int k = 0; k < n; k++)
                {
                    int i = order[k];
                    if (pos[i] < 0) allGood = false;
                    if (k > 0 && pos[i] < pos[order[k - 1]] + width[order[k - 1]] + 26 - 1e-6) allGood = false;
                    if (sum + 26 * (n - 1) <= total && pos[i] + width[i] > total + 1e-6) allGood = false;
                }
                // sections keep their left-to-right order
                var wantOrder = Enumerable.Range(0, n).OrderBy(i => want[i]).ThenBy(i => i).ToArray();
                if (!wantOrder.SequenceEqual(Enumerable.Range(0, n).OrderBy(i => pos[i]).ThenBy(i => Array.IndexOf(wantOrder, i)))) allGood = false;
            }
            Check(allGood, "2000 random layouts: never overlapping, in order, inside the taskbar when they fit");

            Group("hide / show decision");
            Check(LayoutMath.ShouldHide(false, true, 48, 48, false) == false, "fully visible taskbar: shown");
            Check(LayoutMath.ShouldHide(false, true, 40, 48, false), "taskbar starts sliding away: hide at once");
            Check(LayoutMath.ShouldHide(true, true, 2, 48, false), "only a sliver left: stay hidden");
            Check(LayoutMath.ShouldHide(true, true, 12, 48, false), "a quarter visible while hidden: still hidden");
            Check(LayoutMath.ShouldHide(true, true, 13, 48, false) == false, "sliding back up: show");
            Check(LayoutMath.ShouldHide(false, false, 48, 48, false), "no taskbar found (Explorer restarting): hidden");
            Check(LayoutMath.ShouldHide(false, true, 48, 48, true), "full-screen app: hidden");
            Check(LayoutMath.ShouldHide(false, true, 48, 0, false), "zero-height taskbar: hidden");

            Group("full-screen app on top of the taskbar (even when not in use)");
            var mon1 = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
            var whole = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
            Check(LayoutMath.CoversTaskbar(whole, mon1, 0, "UnityWndClass", false), "a game covering the whole monitor, above the taskbar: hides the widgets there");
            Check(LayoutMath.CoversTaskbar(new RECT { Left = -8, Top = -8, Right = 1928, Bottom = 1088 }, mon1, 0, "Chrome_WidgetWin_1", false), "…also when it spills past the edges a little");
            Check(!LayoutMath.CoversTaskbar(new RECT { Left = -8, Top = -8, Right = 1928, Bottom = 1040 }, mon1, 0, "Chrome_WidgetWin_1", false), "a maximized window (stops at the taskbar): doesn't");
            Check(!LayoutMath.CoversTaskbar(new RECT { Left = 1920, Top = 0, Right = 3840, Bottom = 1080 }, mon1, 0, "UnityWndClass", false), "a full-screen game on another monitor: doesn't");
            Check(!LayoutMath.CoversTaskbar(whole, mon1, Native.WS_EX_TRANSPARENT, "CEF-OSC-WIDGET", false), "a see-through overlay (GPU / Discord / Steam): doesn't");
            Check(!LayoutMath.CoversTaskbar(whole, mon1, Native.WS_EX_TOOLWINDOW, "x", false) && !LayoutMath.CoversTaskbar(whole, mon1, Native.WS_EX_NOACTIVATE, "x", false), "…nor tool / no-activate windows");
            Check(!LayoutMath.CoversTaskbar(whole, mon1, 0, "XamlExplorerHostIslandWindow", true), "Windows' own shell (Task View, alt-tab): doesn't");
            Check(!LayoutMath.CoversTaskbar(whole, mon1, 0, "Windows.UI.Core.CoreWindow", false) && !LayoutMath.CoversTaskbar(whole, mon1, 0, "WorkerW", false), "…nor Start / search, nor the desktop");
            Check(!LayoutMath.CoversTaskbar(whole, new RECT(), 0, "UnityWndClass", false), "monitor unknown: doesn't");

            Group("what is really on top of the taskbar");
            var game = new LayoutMath.Hit { Window = new IntPtr(100), Rect = whole, Class = "UnityWndClass" };
            var tray = new LayoutMath.Hit { Window = new IntPtr(200), TaskbarOrOurs = true, Rect = new RECT { Left = 0, Top = 1032, Right = 1920, Bottom = 1080 }, Class = "Shell_TrayWnd", Shell = true };
            var start = new LayoutMath.Hit { Window = new IntPtr(300), Rect = whole, Class = "Windows.UI.Core.CoreWindow" };
            var small = new LayoutMath.Hit { Window = new IntPtr(400), Rect = new RECT { Left = 500, Top = 700, Right = 900, Bottom = 1080 }, Class = "TaskManagerWindow" };
            var game2 = new LayoutMath.Hit { Window = new IntPtr(101), Rect = whole, Class = "UnityWndClass" };
            Func<LayoutMath.Hit, int, List<LayoutMath.Hit>> all = delegate(LayoutMath.Hit x, int n) { return Enumerable.Repeat(x, n).ToList(); };
            Func<List<LayoutMath.Hit>, int, LayoutMath.Hit, List<LayoutMath.Hit>> with = delegate(List<LayoutMath.Hit> l, int at, LayoutMath.Hit x) { l[at] = x; return l; };
            Check(LayoutMath.CoveredAlong(all(game, LayoutMath.CoverSamples), mon1), "a game on top of the whole taskbar: covered");
            Check(!LayoutMath.CoveredAlong(all(tray, LayoutMath.CoverSamples), mon1), "Start key pressed in a game (Windows brings the taskbar forward): not covered, widgets show");
            Check(!LayoutMath.CoveredAlong(with(all(game, 7), 3, tray), mon1) && !LayoutMath.CoveredAlong(with(all(game, 7), 0, tray), mon1), "the taskbar showing at even one point: not covered");
            Check(!LayoutMath.CoveredAlong(all(start, 7), mon1) && !LayoutMath.CoveredAlong(with(all(tray, 7), 2, start), mon1), "Start / search over the taskbar: not covered");
            Check(!LayoutMath.CoveredAlong(with(all(tray, 7), 2, small), mon1) && !LayoutMath.CoveredAlong(all(small, 7), mon1), "a small always-on-top window over part of it: not covered");
            Check(!LayoutMath.CoveredAlong(with(all(game, 7), 5, game2), mon1), "two different windows: not one full-screen app");
            Check(!LayoutMath.CoveredAlong(all(game, 7), new RECT { Left = -1920, Top = 0, Right = 0, Bottom = 1080 }), "a game on one monitor never covers another monitor's taskbar");
            Check(!LayoutMath.CoveredAlong(all(new LayoutMath.Hit(), 7), mon1) && !LayoutMath.CoveredAlong(new List<LayoutMath.Hit>(), mon1) && !LayoutMath.CoveredAlong(null, mon1), "nothing found: not covered");
            string what;
            Check(!Native.FullscreenOver(IntPtr.Zero, whole, mon1, out what) && !Native.FullscreenOver(new IntPtr(1), new RECT(), mon1, out what) && what == null, "no taskbar / no size: not covered");
            Check(Native.Describe(System.Diagnostics.Process.GetCurrentProcess().Id + "|UnityWndClass") == System.Diagnostics.Process.GetCurrentProcess().ProcessName + ", window class UnityWndClass"
                  && Native.Describe(null) == "?" && Native.Describe("99999999|X") == "?, window class X", "the program over the taskbar is named only when it's logged");
        }

        static void TestJson()
        {
            Group("JSON handling");
            object o = J.Parse("{'a': {'b': [1, 2.5, 'x', null, true]}, 's': '12.5', 'n': null}");
            Check(J.Num(o, "a", "b", 0) == 1 && J.Num(o, "a", "b", 1) == 2.5, "numbers by path");
            Check(J.Num(o, "a", "b", 2) == null, "text that isn't a number -> no number");
            Check(J.Num(o, "s") == 12.5, "numeric text is accepted as a number");
            Check(J.Num(o, "a", "b", 4) == null, "true/false is not a number");
            Check(J.Num(o, "a", "b", 99) == null && J.Num(o, "a", "b", -1) == null, "index out of range");
            Check(J.Get(o, "missing", "deeper", 3) == null, "missing path");
            Check(J.Get(null, "a") == null && J.Str(null) == null, "null root");
            Check(J.Get(o, "a", 0) == null && J.Get(o, "a", "b", "key") == null, "wrong kind of step");
            Check(J.List(o, "n").Count == 0 && J.List(o, "s").Count == 0 && J.List(o, "a", "b").Count == 5, "List() is never null");
            Check(J.Str(o, "a") == null && J.Str(o, "a", "b", 0) == "1", "Str() of object / number");
            Check(J.ToNum(double.NaN) == null && J.ToNum(double.PositiveInfinity) == null, "NaN / infinity are not numbers");

            var d = new Dictionary<string, object>
            {
                { "text", "quote \" slash \\ newline \n tab \t ünïcödé ♫ \u0001" }, { "int", 5 }, { "neg", -3.25 }, { "big", 1234567890123.0 },
                { "yes", true }, { "nothing", null }, { "list", new object[] { 1, "two", null } },
                { "nested", new Dictionary<string, object> { { "empty", new Dictionary<string, object>() } } }
            };
            object back = null;
            NoThrow("write then read back", delegate { back = J.Parse(J.Write(d)); });
            Check(J.Str(back, "text") == (string)d["text"], "text survives a round trip (quotes, unicode, control chars)");
            Check(J.Num(back, "int") == 5 && J.Num(back, "neg") == -3.25 && J.Num(back, "big") == 1234567890123.0, "numbers survive");
            Check(J.Bool(back, "yes") == true && J.Get(back, "nothing") == null && J.List(back, "list").Count == 3, "bool / null / list survive");
            Check(J.Get(back, "nested", "empty") is Dictionary<string, object>, "empty object survives");
        }

        static void TestConfig()
        {
            string dir = dir_;
            Group("config file");
            string tmp = Path.Combine(Path.GetTempPath(), "tbw-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string f = Path.Combine(tmp, "config.json");
                Config c = null;
                {
                    // a save must survive config.json being held open for a moment (OneDrive, antivirus)
                    string lf = Path.Combine(tmp, "locked.json"), lt = lf + ".tmp";
                    File.WriteAllText(lf, "old"); File.WriteAllText(lt, "new");
                    var held = new FileStream(lf, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var releaser = new System.Threading.Thread(delegate() { System.Threading.Thread.Sleep(150); held.Dispose(); });
                    releaser.Start();
                    bool replaced = false;
                    try { Config.ReplaceWithRetry(lt, lf); replaced = true; } catch { }
                    releaser.Join();
                    Check(replaced && File.ReadAllText(lf) == "new" && !File.Exists(lt), "saving waits out a briefly locked config.json");
                    File.Delete(lf);
                }
                NoThrow("missing file -> defaults", delegate { c = new Config(f); });
                Check(c.GetBool("layout", "x.y", "enabled", true) && c.GetNum("layout", "x.y", "x") == null, "defaults for unknown items");
                c.Set("layout", "section:a", "x", 123.0);
                c.Set("layout", "a.one", "enabled", false);
                c.Set("settings", "weather", "place", "Zürich \"test\"");
                c.Set("settings", "weather", "lat", 47.37);
                c.Save();
                var c2 = new Config(f);
                Check(c2.GetNum("layout", "section:a", "x") == 123 && !c2.GetBool("layout", "a.one", "enabled", true)
                      && c2.GetStr("settings", "weather", "place") == "Zürich \"test\"" && c2.GetNum("settings", "weather", "lat") == 47.37,
                      "saved values load back");
                Check(Directory.GetFiles(Path.GetDirectoryName(f), "*.tmp").Length == 0, "no temp file left behind");
                {
                    // a save interrupted after Windows set config.json aside: only this PC's finished copy is left
                    string good = File.ReadAllText(f);
                    var probe = new Config(f) { ReadOnly = true };
                    File.Move(f, probe.TmpPath);
                    var back = new Config(f);
                    Check(back.GetNum("layout", "section:a", "x") == 123 && File.Exists(f) && !File.Exists(probe.TmpPath), "config.json missing after an interrupted save: this PC's last save is put back");
                    Check(new Config(f, "LAPTOP").TmpPath != new Config(f, "DESK").TmpPath && new Config(f, "A/B:C").TmpPath.EndsWith("config.json.A_B_C.tmp"),
                          "each PC writes its own temp file, so two PCs saving at once never mix them up");
                    if (File.ReadAllText(f) != good) File.WriteAllText(f, good);
                }

                {
                    // a sync client holding the file for a moment must not reset the settings to defaults
                    var held = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
                    var release = new System.Threading.Timer(delegate { held.Dispose(); }, null, 400, System.Threading.Timeout.Infinite);
                    Config c3 = null;
                    NoThrow("briefly locked file", delegate { c3 = new Config(f); });
                    release.Dispose(); held.Dispose();
                    Check(c3 != null && c3.GetNum("layout", "section:a", "x") == 123 && !File.Exists(f + ".bad"), "briefly locked file: settings load once it is free, nothing marked bad");
                }

                {
                    // OneDrive part-way through writing config.json at startup: empty or cut short for a moment
                    string good = File.ReadAllText(f);
                    File.WriteAllText(f, good.Substring(0, good.Length / 2));
                    var fixer = new System.Threading.Timer(delegate { File.WriteAllText(f, good); }, null, 400, System.Threading.Timeout.Infinite);
                    Config c4 = null;
                    NoThrow("half-written file", delegate { c4 = new Config(f); });
                    fixer.Dispose();
                    Check(c4 != null && c4.GetNum("layout", "section:a", "x") == 123 && !File.Exists(f + ".bad"), "half-written file at startup: waits for the sync and loads the real settings");
                    // still broken when the app starts, finished syncing before the first save: the real file must survive
                    File.WriteAllText(f, "");
                    c4 = new Config(f);
                    Check(c4.GetNum("layout", "section:a", "x") == null, "file still empty after the wait: starts with defaults");
                    File.WriteAllText(f, good);
                    int told = 0;
                    c4.ReadableAgain += delegate { told++; };
                    c4.Set("layout", "zzz", "x", 1);
                    c4.Save();
                    c4.Save();
                    Check(File.ReadAllText(f) == good, "…and once the real file is back, saving doesn't overwrite it with those defaults");
                    Check(told == 1, "…and the app is told once, so it can restart and load the real settings (" + told + ")");
                    File.Delete(f + ".bad");
                }

                File.WriteAllText(f, "{ this is not json");
                NoThrow("corrupt file -> defaults", delegate { c = new Config(f); });
                Check(File.Exists(f + ".bad") && c.GetNum("layout", "section:a", "x") == null, "corrupt file is kept as .bad and ignored");
                File.WriteAllText(f, "");
                NoThrow("empty file", delegate { c = new Config(f); });
                File.WriteAllText(f, "[1,2,3]");
                NoThrow("file with the wrong shape (a list)", delegate { c = new Config(f); });
                File.WriteAllText(f, "{\"layout\": 5, \"settings\": \"nope\"}");
                NoThrow("layout / settings of the wrong type", delegate { c = new Config(f); c.Set("layout", "a", "x", 1); c.Save(); });
                File.WriteAllText(f, "{\"layout\": {\"a\": 7, \"b\": {\"x\": \"40\", \"enabled\": \"yes\"}}, \"settings\": {}}");
                c = new Config(f);
                Check(c.GetNum("layout", "a", "x") == null && c.GetNum("layout", "b", "x") == 40 && c.GetBool("layout", "b", "enabled", true),
                      "mistyped entries fall back safely");

                string before = File.ReadAllText(f);
                c = new Config(f) { ReadOnly = true };
                c.Set("layout", "zzz", "x", 9);
                c.Save();
                Check(File.ReadAllText(f) == before, "read-only config never writes");
                NoThrow("config with no file at all", delegate { var n = new Config(null); n.Set("layout", "a", "x", 1); n.Save(); });
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        static void TestWeatherFormatting()
        {
            Group("weather formatting");
            Check(Wx.Compass(null) == "" && Wx.Compass(0) == "N" && Wx.Compass(360) == "N" && Wx.Compass(-10) == "N"
                  && Wx.Compass(46) == "NE" && Wx.Compass(725) == "N" && Wx.Compass(348.75) == "N" && Wx.Compass(180) == "S", "compass directions");
            Check(Wx.R(null) == "–" && Wx.R(2.5) == "3" && Wx.R(-0.4) == "0" && Wx.R(-2.5) == "-3" && Wx.R(71.49) == "71", "rounding");
            Check(Wx.Time("2026-11-13T06:52") == "6:52 AM" && Wx.Time("garbage") == "?" && Wx.Time(null) == "?", "times");
            Check(Wx.Day("2026-11-14") == "Sat" && Wx.Day("") == "?", "day names");
            string icon, desc;
            Wx.Code(null, out icon, out desc); Check(desc == "Unknown", "missing weather code");
            Wx.Code(1234, out icon, out desc); Check(desc == "Unknown", "unknown weather code");
            Wx.Code(95, out icon, out desc); Check(desc == "Thunderstorm", "known weather code");

            double lat, lon;
            Check(WeatherSource.TryParseLatLon("39.8, -89.6", out lat, out lon) && lat == 39.8 && lon == -89.6, "\"39.8, -89.6\" is a position");
            Check(WeatherSource.TryParseLatLon(" -33.9,151.2 ", out lat, out lon), "no space, extra spaces");
            Check(!WeatherSource.TryParseLatLon("91, 0", out lat, out lon), "latitude out of range is not a position");
            Check(!WeatherSource.TryParseLatLon("10, 181", out lat, out lon), "longitude out of range is not a position");
            Check(!WeatherSource.TryParseLatLon("Austin, TX", out lat, out lon), "\"Austin, TX\" is a city");
            Check(!WeatherSource.TryParseLatLon("1,2,3", out lat, out lon) && !WeatherSource.TryParseLatLon("", out lat, out lon)
                  && !WeatherSource.TryParseLatLon(null, out lat, out lon) && !WeatherSource.TryParseLatLon("12", out lat, out lon)
                  && !WeatherSource.TryParseLatLon("NaN, 5", out lat, out lon), "other shapes are not positions");
            Check(Math.Abs(WeatherSource.HaversineKm(39.8, -89.6, 39.8, -89.6)) < 1e-9
                  && Math.Abs(WeatherSource.HaversineKm(0, 0, 0, 180) - 20015) < 2, "distances (same point, half the globe)");
            Check(!WeatherSource.ValidLatLon(null, 5) && !WeatherSource.ValidLatLon(double.NaN, 5) && WeatherSource.ValidLatLon(-90, 180), "position validity");
        }

        public static WxState CannedWeather(bool busy)
        {
            var s = new WxState { Imperial = true, Place = "Springfield, Illinois", LocKey = "x", MarineDistKm = 222 };
            s.Wx = J.Parse("{'current': {'temperature_2m': 67.4, 'apparent_temperature': 65.1, 'relative_humidity_2m': 41, 'dew_point_2m': 43.2,"
                + "'wind_speed_10m': 5.2, 'wind_direction_10m': 62, 'wind_gusts_10m': 13.4, 'weather_code': 2, 'pressure_msl': 1015.2,"
                + "'uv_index': 0.4, 'visibility': 24140, 'cloud_cover': 35},"
                + "'daily': {'time': ['2026-11-13','2026-11-14','2026-11-15','2026-11-16'], 'weather_code': [2, 61, 95, 0],"
                + "'temperature_2m_max': [76.1, 71.3, 64.9, 68.2], 'temperature_2m_min': [51.2, 55.8, 47.1, 44.0],"
                + "'precipitation_probability_max': [0, 55, null, 5], 'wind_speed_10m_max': [9.1, 14.6, 22.3, 8.8], 'wind_gusts_10m_max': [15, 24, 38.5, 13], 'wind_direction_10m_dominant': [62, 180, 270, 315],"
                + "'sunrise': ['2026-11-13T06:52','x','x','x'], 'sunset': ['2026-11-13T17:27','x','x','x']}}");
            s.Marine = J.Parse("{'current': {'sea_surface_temperature': 73.7, 'wave_height': 0.9, 'wave_period': 4.4, 'wave_direction': 121, 'swell_wave_height': 0.3}}");
            s.Storms = J.Parse(busy ? "{'activeStorms': [{'name': 'Sara', 'classification': 'HU', 'intensity': '85', 'movementDir': 290, 'movementSpeed': 12}, {'name': null}]}"
                                    : "{'activeStorms': []}");
            s.LocalAlerts = J.Parse(busy ? "{'features': [{'properties': {'event': 'Tornado Warning', 'severity': 'Extreme', 'headline': 'Tornado Warning issued November 13 at 6:41PM CST until 7:15PM CST by NWS Springfield IL'}},"
                + "{'properties': {'event': 'Wind Advisory', 'severity': 'Minor', 'headline': null}}, {'properties': null}, {}, 7, {'properties': {'event': 'Flood Watch'}}]}" : "{'features': []}");
            s.NaAlerts = J.Parse(busy ? "{'features': [{'properties': {'event': 'Winter Storm Warning', 'severity': 'Severe', 'geocode': {'UGC': ['AKZ101', 'AKZ111']}}},"
                + "{'properties': {'event': 'Winter Storm Warning', 'severity': 'Severe', 'geocode': {'UGC': ['MTZ001', 5, null, 'X']}}},"
                + "{'properties': {'event': 'Tornado Warning', 'severity': 'Extreme', 'geocode': null}}, {'properties': {'severity': 'Severe'}}, null]}" : "{'features': []}");
            s.Quakes = J.Parse(busy ? "{'features': [{'geometry': {'coordinates': [-150.1, 61.2, 30]}, 'properties': {'mag': 5.3, 'place': '12 km N of Anchorage, Alaska', 'time': 1794600000000}},"
                + "{'geometry': {'coordinates': [140, 35, 10]}, 'properties': {'mag': 6.1, 'place': 'Japan'}},"
                + "{'geometry': null, 'properties': {'mag': 9}}, {'geometry': {'coordinates': [-100, 20]}, 'properties': {'mag': null, 'place': null, 'time': 'soon'}}]}" : "{'features': []}");
            if (busy) s.Errors.Add("marine");
            return s;
        }

        static void TestWeatherRendering()
        {
            Group("weather with good, missing and broken data");
            var widgets = new WeatherBase[] { new WeatherNow(), new WeatherWind(), new WeatherOcean(), new WeatherAlerts() };
            var states = new Dictionary<string, WxState>();
            states["no data yet"] = null;
            states["empty reply"] = new WxState();
            states["normal"] = CannedWeather(false);
            states["alerts, storms, quakes, odd entries"] = CannedWeather(true);
            var metric = CannedWeather(true); metric.Imperial = false; metric.Place = null; metric.MarineDistKm = null;
            states["metric, no place name"] = metric;
            var broken = new WxState { Place = "   " };
            broken.Wx = J.Parse("{'current': {'temperature_2m': 'hot', 'weather_code': 'sunny', 'wind_speed_10m': null, 'wind_gusts_10m': [1], 'visibility': {}},"
                + "'daily': {'time': 'tomorrow', 'temperature_2m_max': 5, 'sunrise': [null], 'sunset': 12}}");
            broken.Marine = J.Parse("[1, 2, 3]");
            broken.LocalAlerts = J.Parse("{'features': 'none'}");
            broken.NaAlerts = J.Parse("{'features': [1, 'two', [3], {'properties': 'x'}]}");
            broken.Storms = J.Parse("'text'");
            broken.Quakes = J.Parse("{'features': [{'geometry': {'coordinates': 'here'}}, {'geometry': {'coordinates': [-100]}}]}");
            broken.Errors.AddRange(new[] { "wx", "something-new", "wx" });
            states["wrong types everywhere"] = broken;
            var unsupported = CannedWeather(false);
            unsupported.LocalAlerts = J.Parse("{'features': [], 'unsupported': true}");
            states["outside the US"] = unsupported;
            var partial = new WxState { Place = "Nowhere" };
            partial.Wx = J.Parse("{'current': {'temperature_2m': -0.3}}");
            states["only a temperature"] = partial;

            foreach (var kv in states)
            {
                var st = kv.Value;
                foreach (var w in widgets)
                {
                    var ww = w;
                    List<Seg> segs = null;
                    NoThrow(kv.Key + ": " + w.Id + " on the taskbar", delegate { segs = ww.Segs(st); Seg.Fill(new StackPanel(), segs); });
                    Check(segs != null && segs.Count > 0 && segs.All(x => x != null && x.Text != null), kv.Key + ": " + w.Id + " shows something");
                }
                NoThrow(kv.Key + ": pop-up", delegate
                {
                    var pb = new PanelBuilder(Host.PanelWidth);
                    WeatherPanel.Build(pb, st);
                    var root = Chrome.Panel(pb.Root, 900, null);
                    root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (root.DesiredSize.Width < 100 || root.DesiredSize.Height < 30) throw new Exception("pop-up came out empty");
                });
            }
            Func<List<Seg>, StackPanel> drawSegs = sg => { var sp = new StackPanel { Orientation = Orientation.Horizontal }; Seg.Fill(sp, sg); return sp; };
            Func<FrameworkElement, string, TextBlock> tagged = (root, tag) => FindAll<TextBlock>(root).FirstOrDefault(t => tag.Equals(t.Tag as string));
            var wind = new WeatherWind().Segs(CannedWeather(false));
            var windRow = drawSegs(wind);
            Check(tagged(windRow, "windspeed").Text == "5 mph ENE" && RunText(tagged(windRow, "gust")) == "GUST 13"
                  && ((System.Windows.Documents.Run)tagged(windRow, "gust").Inlines.LastInline).Foreground == Theme.Warn,
                  "wind: '5 mph ENE' over 'GUST 13' (13 in yellow: well over the wind) [" + tagged(windRow, "windspeed").Text + " / " + RunText(tagged(windRow, "gust")) + "]");
            var arrowBox = FindAll<Viewbox>(windRow).FirstOrDefault(v => "windarrow".Equals(v.Tag));
            double from = J.Num(CannedWeather(false).Wx, "current", "wind_direction_10m") ?? -1;
            Check(arrowBox != null && Math.Abs(((RotateTransform)arrowBox.RenderTransform).Angle - ((from + 180) % 360)) < 1e-9, "…with an arrow pointing where the wind blows (" + from + "° from, drawn " + ((from + 180) % 360) + "°)");
            Check(!windRow.Children.OfType<FrameworkElement>().Any(e => "divider".Equals(e.Tag)), "…no divider");
            var calm = drawSegs(new WeatherWind().Segs(new WxState { Imperial = true, Wx = J.Parse("{'current': {'wind_speed_10m': 4, 'wind_gusts_10m': 8, 'wind_direction_10m': null}}") }));
            Check(tagged(calm, "windspeed").Text == "4 mph" && ((System.Windows.Documents.Run)tagged(calm, "gust").Inlines.LastInline).Foreground == Theme.Dim
                  && !FindAll<Viewbox>(calm).Any(), "no direction: '4 mph', no arrow; a gust under 5 over the wind stays grey");
            var metricWind = drawSegs(new WeatherWind().Segs(new WxState { Imperial = false, Wx = J.Parse("{'current': {'wind_speed_10m': 12, 'wind_direction_10m': 270}}") }));
            Check(tagged(metricWind, "windspeed").Text == "12 km/h W" && RunText(tagged(metricWind, "gust")) == "wind", "metric: '12 km/h W'; no gust reading: 'wind' [" + tagged(metricWind, "windspeed").Text + " / " + RunText(tagged(metricWind, "gust")) + "]");
            var nodata = drawSegs(new WeatherWind().Segs(new WxState { Wx = J.Parse("{'current': {'wind_gusts_10m': 30}}") }));
            Check(tagged(nodata, "windspeed").Text == "–" && tagged(nodata, "windspeed").Foreground == Theme.Dim, "no wind speed: a dim dash");
            var windStack = FindAll<StackPanel>(windRow).First(x => "wind".Equals(x.Tag));
            Check(windStack.Children.Count == 2 && ((TextBlock)windStack.Children[1]).FontSize < ((TextBlock)windStack.Children[0]).FontSize, "drawn as the speed with a smaller line under it");
            var narrow = new StackPanel(); var wide = new StackPanel();
            Seg.Fill(narrow, new WeatherWind().Segs(new WxState { Wx = J.Parse("{'current': {'wind_speed_10m': 3, 'wind_direction_10m': 0}}") }));
            Seg.Fill(wide, new WeatherWind().Segs(new WxState { Wx = J.Parse("{'current': {'wind_speed_10m': 38, 'wind_direction_10m': 0}}") }));
            narrow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); wide.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(wide.DesiredSize.Width > narrow.DesiredSize.Width, "the wind only takes the room its text needs (no gap after '3 mph N')");
            var nowRow = drawSegs(new WeatherNow().Segs(partial));
            Check(tagged(nowRow, "temp").Text == "0°", "-0.3° is shown as 0°, not -0°");
            Check(RunText(tagged(nowRow, "hilo")) == "NOW", "…no daily forecast: 'NOW' instead of a high / low [" + RunText(tagged(nowRow, "hilo")) + "]");
            var canned = drawSegs(new WeatherNow().Segs(CannedWeather(false)));
            Check(RunText(tagged(canned, "hilo")) == WeatherNow.HighLowText(CannedWeather(false)) && WeatherNow.HighLowText(CannedWeather(false)) != null
                  && ((System.Windows.Documents.Run)tagged(canned, "hilo").Inlines.FirstInline).Foreground == WeatherNow.HighColor
                  && ((System.Windows.Documents.Run)tagged(canned, "hilo").Inlines.LastInline).Foreground == WeatherNow.LowColor,
                  "today's high / low under the temperature, high in red, low in blue (" + RunText(tagged(canned, "hilo")) + ")");
            Check(!FindAll<TextBlock>(canned).Any(t => t.Text.IndexOf("cloud", StringComparison.OrdinalIgnoreCase) >= 0 || t.Text.IndexOf("clear", StringComparison.OrdinalIgnoreCase) >= 0), "…and no sky description");
            var alertRow = drawSegs(new WeatherAlerts().Segs(CannedWeather(true)));
            var badge = FindAll<Border>(alertRow).First(b => "alertbadge".Equals(b.Tag));
            Check(((TextBlock)badge.Child).Text == "⚠ Tornado Warning +2" && badge.BorderBrush == ((TextBlock)badge.Child).Foreground,
                  "alerts on the bar: an outlined badge with the most serious one (NWS priority) and how many more (" + ((TextBlock)badge.Child).Text + ")");
            Check(((string)badge.ToolTip).Contains("Wind Advisory") && ((string)badge.ToolTip).Contains("Flood Watch"), "…all of them in its tooltip");
            Group("night icons");
            Func<string, object> jj = js => J.Parse(js);
            Check(Wx.IsNight(jj("{'current': {'is_day': 0}}")) && !Wx.IsNight(jj("{'current': {'is_day': 1}}")), "the forecast's own day / night flag");
            string sun = "'daily': {'sunrise': ['2026-11-13T06:49'], 'sunset': ['2026-11-13T17:29']}";
            Check(Wx.IsNight(jj("{'current': {'time': '2026-11-13T05:30'}, " + sun + "}")) && !Wx.IsNight(jj("{'current': {'time': '2026-11-13T12:00'}, " + sun + "}"))
                  && Wx.IsNight(jj("{'current': {'time': '2026-11-13T22:45'}, " + sun + "}")) && !Wx.IsNight(jj("{'current': {'time': '2026-11-13T06:49'}, " + sun + "}"))
                  && Wx.IsNight(jj("{'current': {'time': '2026-11-13T17:29'}, " + sun + "}")), "flag missing: before sunrise / after sunset is night (sunrise minute is day, sunset minute is night)");
            Check(!Wx.IsNight(null) && !Wx.IsNight(jj("{}")) && !Wx.IsNight(jj("{'current': {'is_day': 'yes', 'time': 'x'}, 'daily': {'sunrise': [5]}}")),
                  "nothing usable: treated as day (never a moon at noon)");
            Check(Wx.NightDrawing(0) == "moon" && Wx.NightDrawing(1) == "moon" && Wx.NightDrawing(2) == "moon-cloud" && Wx.NightDrawing(3) == null && Wx.NightDrawing(null) == null,
                  "clear / mostly clear: moon; partly cloudy: moon behind a cloud; others: normal symbol");
            Check(Wx.Symbol(61, true) == "🌧" && Wx.Symbol(61, false) == "🌦" && Wx.Symbol(80, true) == "🌧" && Wx.Symbol(95, true) == "⛈" && Wx.Symbol(3, true) == "☁"
                  && Wx.Symbol(0, false) == "☀" && Wx.Symbol(999, true) == "?", "sun-behind-rain loses its sun at night; storms, overcast etc. unchanged; day unchanged");
            var wn2 = new WeatherNow();
            Func<string, List<Seg>> nowSegs = js => wn2.Segs(new WxState { Imperial = true, Wx = jj(js) });
            var clearNight = nowSegs("{'current': {'is_day': 0, 'weather_code': 0, 'temperature_2m': 58}}");
            var cloudyNight = nowSegs("{'current': {'is_day': 0, 'weather_code': 2, 'temperature_2m': 58}}");
            var rainyNight = nowSegs("{'current': {'is_day': 0, 'weather_code': 61, 'temperature_2m': 58}}");
            var clearDay = nowSegs("{'current': {'is_day': 1, 'weather_code': 0, 'temperature_2m': 58}}");
            Check(clearNight[0].Make != null && ((FrameworkElement)clearNight[0].Make()).Tag as string == "moon", "on the bar, clear night: the drawn moon");
            Check(cloudyNight[0].Make != null && ((FrameworkElement)cloudyNight[0].Make()).Tag as string == "moon-cloud", "partly cloudy night: moon behind a cloud");
            Check(rainyNight[0].Make == null && rainyNight[0].Text == "🌧" && rainyNight[0].Color == Wx.RainColor, "light rain at night: a blue rain cloud");
            Check(clearDay[0].Make == null && clearDay[0].Text == "☀" && clearDay[0].Color == Theme.Warn, "clear day: the sun, as before");
            Check(Wx.SymbolColor(61, false) == Wx.RainColor && Wx.SymbolColor(80, false) == Wx.RainColor && Wx.SymbolColor(3, false) == Wx.CloudColor && Wx.SymbolColor(45, false) == Wx.CloudColor
                  && Wx.SymbolColor(2, false) == Wx.CloudColor && Wx.SymbolColor(1, false) == Wx.SunColor && Wx.SymbolColor(73, true) == Wx.SnowColor && Wx.SymbolColor(95, false) == Wx.StormColor
                  && Wx.SymbolColor(82, false) == Wx.StormColor && Wx.SymbolColor(3, true) == WxIcons.NightTint && Wx.SymbolColor(null, false) == Wx.CloudColor,
                  "symbol colours by weather: rain blue (not yellow), clouds / fog grey, sun yellow, snow white, storms violet; clear or cloudy nights pale");
            var rainyDay = nowSegs("{'current': {'is_day': 1, 'weather_code': 61, 'temperature_2m': 58}}");
            Check(rainyDay[0].Color == Wx.RainColor, "light rain by day: a blue rain cloud");
            var row2 = new StackPanel();
            NoThrow("drawing them on the bar, twice (a fresh icon each time)", delegate { Seg.Fill(row2, cloudyNight); Seg.Fill(row2, cloudyNight); });
            Check(row2.Children.OfType<Viewbox>().Count() == 1, "…one icon, not stacked up");
            row2.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var dayRow = new StackPanel(); Seg.Fill(dayRow, clearDay); dayRow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(Math.Abs(row2.DesiredSize.Width - dayRow.DesiredSize.Width) < 6, "night icon about the same width as the day one (no jump at dusk): " + row2.DesiredSize.Width.ToString("0") + " vs " + dayRow.DesiredSize.Width.ToString("0"));
            NoThrow("pop-up at night (clear, partly cloudy, rain)", delegate
            {
                foreach (int code in new[] { 0, 2, 61 })
                {
                    var stN = CannedWeather(false);
                    ((Dictionary<string, object>)J.Get(stN.Wx, "current"))["is_day"] = 0;
                    ((Dictionary<string, object>)J.Get(stN.Wx, "current"))["weather_code"] = code;
                    WeatherPanel.Build(new PanelBuilder(Host.PanelWidth), stN);
                }
            });

            Group("sunrise / sunset item");
            Func<string, object> sunj = js => J.Parse(js);
            string days = "'daily': {'sunrise': ['2026-11-13T06:49', '2026-11-14T06:50'], 'sunset': ['2026-11-13T17:29', '2026-11-14T17:28']}";
            bool isRise; DateTime at;
            Check(WeatherSun.Next(sunj("{'current': {'time': '2026-11-13T05:10'}, " + days + "}"), out isRise, out at) && isRise && at == new DateTime(2026, 11, 13, 6, 49, 0), "before sunrise: today's sunrise");
            Check(WeatherSun.Next(sunj("{'current': {'time': '2026-11-13T12:00'}, " + days + "}"), out isRise, out at) && !isRise && WeatherSun.TimeText(at) == "5:29 PM", "daytime: today's sunset (5:29 PM)");
            Check(WeatherSun.Next(sunj("{'current': {'time': '2026-11-13T22:45'}, " + days + "}"), out isRise, out at) && isRise && at.Day == 14, "after sunset: tomorrow's sunrise");
            Check(WeatherSun.Next(sunj("{'current': {'time': '2026-11-13T17:29'}, " + days + "}"), out isRise, out at) && isRise && at.Day == 14, "exactly at sunset: on to the next one");
            Check(!WeatherSun.Next(sunj("{'current': {'time': '2026-11-14T23:00'}, " + days + "}"), out isRise, out at), "past the last day in the forecast: none");
            Check(!WeatherSun.Next(sunj("{'current': {'time': '2026-11-13T12:00'}, 'daily': {'sunrise': [null, null], 'sunset': ['', 'x']}}"), out isRise, out at)
                  && !WeatherSun.Next(sunj("{'current': {'time': 'bad'}, " + days + "}"), out isRise, out at) && !WeatherSun.Next(null, out isRise, out at),
                  "polar day / night (no times), bad clock, no data: none");
            var sunItem = new WeatherSun().Segs(new WxState { Wx = sunj("{'current': {'time': '2026-11-13T12:00'}, " + days + "}") });
            Check(sunItem.Count == 2 && sunItem[0].Make != null && sunItem[1].Text == "5:29", "on the bar: a drawn icon with the time beside it (no AM / PM: the icon says rise or set)");
            var holderSun = new StackPanel { Orientation = Orientation.Horizontal };
            Seg.Fill(holderSun, sunItem);
            Check(holderSun.Children.OfType<Viewbox>().Any(v => "sunset".Equals(v.Tag)) && holderSun.Children.OfType<TextBlock>().Any(t => t.Text == "5:29"),
                  "drawn as the sunset icon, then '5:29'");
            var hsun = NewHost(new WeatherNow(), new WeatherSun());
            var sunW = (WeatherSun)hsun.Widgets.First(x => x is WeatherSun);
            WeatherSource.For(hsun).SetTestState(new WxState { Wx = sunj("{'current': {'time': '2026-11-13T12:00', 'temperature_2m': 60}, " + days + "}") });
            hsun.UpdateNow(sunW);
            Check(sunW.Visible && Sec(hsun, "weather").VisibleWidgets().Contains(sunW), "shown when there is a next sunrise / sunset");
            hsun.UpdateNow(hsun.Widgets.First(x => x is WeatherNow));
            hsun.UpdateNow(sunW);
            Check(!FindAll<System.Windows.Shapes.Rectangle>(sunW.View).Any(r => "divider".Equals(r.Tag)), "…with no divider before it");
            WeatherSource.For(hsun).SetTestState(new WxState { Wx = sunj("{'current': {'time': '2026-11-13T12:00', 'temperature_2m': 60}, 'daily': {}}") });
            hsun.UpdateNow(sunW);
            Check(!sunW.Visible, "hidden when the forecast has none (polar day / night)");
            hsun.Shutdown();

            Group("temperature trend arrow");
            Func<string, object> wxj = js => J.Parse(js);
            string cur = "'current': {'time': '2026-11-13T21:45', 'temperature_2m': 59.1, 'weather_code': 0}";
            double? proj; DateTime? when;
            int tr = Wx.Trend(wxj("{" + cur + ", 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00','2026-11-13T23:00','2026-11-14T00:00'], 'temperature_2m': [60.1, 58.6, 57.6, 55.9]}}"), true, out proj, out when);
            Check(tr == -1 && Math.Abs(proj.Value - 56.325) < 0.01 && when == new DateTime(2026, 11, 13, 23, 45, 0), "tonight's real numbers: falling, about 56° by 11:45 PM (" + Wx.R(proj) + "°)");
            tr = Wx.Trend(wxj("{" + cur + ", 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00','2026-11-13T23:00','2026-11-14T00:00'], 'temperature_2m': [59, 60, 61, 62]}}"), true, out proj, out when);
            Check(tr == 1, "rising 2-3° in two hours: up");
            tr = Wx.Trend(wxj("{" + cur + ", 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00','2026-11-13T23:00','2026-11-14T00:00'], 'temperature_2m': [59, 59.4, 59.6, 59.9]}}"), true, out proj, out when);
            Check(tr == 0 && proj != null, "under 1°F of change: steady, no arrow");
            tr = Wx.Trend(wxj("{'current': {'time': '2026-11-13T21:45', 'temperature_2m': 15.0}, 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00','2026-11-13T23:00','2026-11-14T00:00'], 'temperature_2m': [15, 15.1, 15.2, 15.4]}}"), false, out proj, out when);
            Check(tr == 0, "Celsius: +0.35° in two hours is steady (" + Wx.F(proj - 15.0, "0.00") + "°)");
            tr = Wx.Trend(wxj("{'current': {'time': '2026-11-13T21:45', 'temperature_2m': 15.0}, 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00','2026-11-13T23:00','2026-11-14T00:00'], 'temperature_2m': [15, 15.2, 15.5, 15.8]}}"), false, out proj, out when);
            Check(tr == 1, "Celsius: +0.6° in two hours is rising");
            tr = Wx.Trend(wxj("{" + cur + ", 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00'], 'temperature_2m': [60, 50]}}"), true, out proj, out when);
            Check(tr == 0 && proj == null, "forecast too short to reach 2 hours ahead: no arrow (not a guess)");
            tr = Wx.Trend(wxj("{" + cur + ", 'hourly': {'time': ['2026-11-14T00:00','2026-11-13T23:00','2026-11-13T22:00','2026-11-13T21:00'], 'temperature_2m': [55.9, 57.6, 58.6, 60.1]}}"), true, out proj, out when);
            Check(tr == -1 && Math.Abs(proj.Value - 56.325) < 0.01, "forecast hours out of order: still right");
            tr = Wx.Trend(wxj("{" + cur + ", 'hourly': {'time': ['2026-11-13T21:00', 'garbage', '2026-11-13T23:00', '2026-11-14T00:00'], 'temperature_2m': [60.1, 99, null, 55.9]}}"), true, out proj, out when);
            Check(tr == -1 && Math.Abs(proj.Value - (60.1 + (55.9 - 60.1) * (165.0 / 180))) < 0.01, "bad hours are skipped and the rest still used");
            NoThrow("missing / malformed data never throws", delegate
            {
                foreach (var js in new[] { "{}", "{'current': {}}", "{'current': {'temperature_2m': 60}}", "{" + cur + "}", "{" + cur + ", 'hourly': 5}",
                                           "{" + cur + ", 'hourly': {'time': [], 'temperature_2m': []}}", "{'current': {'time': 'x', 'temperature_2m': 'hot'}, 'hourly': {'time': [1], 'temperature_2m': ['a']}}" })
                    if (Wx.Trend(wxj(js), true, out proj, out when) != 0) throw new Exception("arrow from bad data: " + js);
                Wx.Trend(null, true, out proj, out when);
            });
            var wn = new WeatherNow();
            var rising = new WxState { Imperial = true, Wx = wxj("{" + cur + ", 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00','2026-11-13T23:00','2026-11-14T00:00'], 'temperature_2m': [59, 60, 61, 62]}}") };
            var falling = new WxState { Imperial = true, Wx = wxj("{" + cur + ", 'hourly': {'time': ['2026-11-13T21:00','2026-11-13T22:00','2026-11-13T23:00','2026-11-14T00:00'], 'temperature_2m': [60.1, 58.6, 57.6, 55.9]}}") };
            Func<List<Seg>, StackPanel> drawNow = sg => { var sp = new StackPanel { Orientation = Orientation.Horizontal }; Seg.Fill(sp, sg); return sp; };
            Func<StackPanel, TextBlock> trendOf = sp => FindAll<TextBlock>(sp).FirstOrDefault(t => "trend".Equals(t.Tag as string));
            var up = drawNow(wn.Segs(rising)); var down = drawNow(wn.Segs(falling)); var flat = drawNow(wn.Segs(new WxState { Imperial = true, Wx = wxj("{" + cur + "}") }));
            var upTop = (StackPanel)FindAll<StackPanel>(up).First(x => "now".Equals(x.Tag)).Children[0];
            Check(trendOf(up) != null && trendOf(up).Text == "↑" && trendOf(up).Foreground == Theme.TrendUp && ((TextBlock)upTop.Children[0]).Text == "59°" && upTop.Children.IndexOf(trendOf(up)) == 1,
                  "on the bar: red ↑ right after the temperature");
            Check(trendOf(down) != null && trendOf(down).Text == "↓" && trendOf(down).Foreground == Theme.TrendDown, "on the bar: blue ↓");
            Check(trendOf(flat) == null, "no forecast / steady: no arrow");
            NoThrow("pop-up with each trend", delegate
            {
                foreach (var st in new[] { rising, falling, CannedWeather(false) })
                {
                    st.Place = "Test";
                    WeatherPanel.Build(new PanelBuilder(Host.PanelWidth), st);
                }
            });

            var ocean = new WeatherOcean().Segs(metric);
            Check(ocean.Any(x => x.Text == "0.9 m waves"), "metric wave height label");
        }

        static void TestHost()
        {
            Group("host: placing sections");
            var a1 = new Fake("a.one", "a", 1, 50); var a2 = new Fake("a.two", "a", 2, 30); var b1 = new Fake("b.one", "b", 3, 80);
            var h = NewHost(b1, a2, a1, new Fake("a.one", "zzz", 9, 10), new Fake("", "q", 1, 10));
            var sa = Sec(h, "a"); var sb = Sec(h, "b");
            Check(h.Widgets.Count == 4, "duplicate and empty ids are skipped (3 widgets + the built-in handle)");
            Check(sa.Widgets.Count == 2 && sa.Widgets[0] == a1, "widgets grouped by plugin, in order");
            Check(sa.Width == 50 + 30 + 4 * SectionView.ItemPad + 2 && sb.Width == 80 + 2 * SectionView.ItemPad + 2, "section widths");
            Check(sa.Left == 12 && sb.Left == 12 + sa.Width + Host.SectionGap, "first placement: left to right with the gap (a at " + sa.Left + ", b at " + sb.Left + ", a width " + sa.Width + ")");
            Check(Shown(sa) && Shown(sb) && !Shown(Sec(h, "core")), "both shown, handle hidden");
            Check(sa.Auto && sb.Auto, "marked as auto-placed");

            Group("host: a widget that misbehaves");
            foreach (string where in new[] { "Update", "Refresh", "Ready", "Interval", "OnClick", "BuildPanel", "MenuItems" })
            {
                a2.ThrowIn = where;
                string w = where;
                NoThrow("widget throwing in " + w + " is contained", delegate
                {
                    h.UpdateNow(a2);
                    h.Relayout();
                    sa.Press(100, a2); sa.Release(false);
                    h.ClosePanel(false);
                    h.ShowMenu(a2);
                    h.CloseMenu(false);
                    h.RefreshNow(null);
                    Pump(30);
                });
                a2.ThrowIn = "";
            }
            h.ClosePanel(false);
            var bad = new Fake("bad.view", "bad", 5, 10) { ThrowIn = "CreateView" };
            Host hb = null;
            NoThrow("widget whose view can't be built gets a placeholder", delegate { hb = NewHost(bad); });
            Check(hb != null && Shown(Sec(hb, "bad")) && Sec(hb, "bad").Width > 0, "…and its section still appears (" + (hb == null ? "no host" : Sec(hb, "bad").Root.Visibility + ", width " + Sec(hb, "bad").Width + ", x " + Sec(hb, "bad").X) + ")");
            hb.Shutdown();

            Group("host: click versus drag");
            int clicks = a1.Clicks;
            sa.Press(500, a1); sa.Release(false);
            Check(a1.Clicks == clicks + 1 && h.PanelOpen && h.PanelWidget == a1, "press + release = click (opens its pop-up)");
            sa.Press(500, a1); sa.MoveTo(503); sa.MoveTo(497); sa.Release(false);
            Check(a1.Clicks == clicks + 2 && !h.PanelOpen && sa.Left == 12, "a 3px wobble is still a click (closes the pop-up), nothing moved");
            sa.Press(500, a1); sa.MoveTo(520); sa.MoveTo(700);
            Check(sa.Dragging && sa.Left == 212, "dragging follows the cursor");
            h.Relayout();
            Check(sa.Left == 212, "an update arriving mid-drag doesn't yank the section back");
            sa.Release(false);
            Check(a1.Clicks == clicks + 2 && !sa.Auto && !sa.Dragging, "drop is not a click, and the section is no longer auto-placed");
            Check(NoOverlap(h) && sa.Left == sb.Left + sb.Width + Host.SectionGap && sa.X == sa.Left,
                  "dropped on top of a neighbour: lands beside it and remembers that spot (a at " + sa.Left + ", b at " + sb.Left + ")");
            sa.Press(500, a1); sa.MoveTo(1500); sa.Release(false);
            Check(sa.X == sa.Left && sa.Left > 1000 && sb.Left == 156, "dropped on empty taskbar: stays exactly there (a at " + sa.Left + ")");
            sa.Press(500, a1); sa.MoveTo(-5000); sa.Release(false);
            Check(sa.X == 0, "can't be dragged off the left edge");
            sa.Press(500, a1); sa.MoveTo(99999); sa.Release(false);
            Check(sa.X == h.TbW - sa.Width && NoOverlap(h), "can't be dragged off the right edge");
            sa.Press(500, a1); sa.MoveTo(300); sa.Release(true);
            Check(a1.Clicks == clicks + 2 && !sa.Dragging && sa.X.HasValue, "drag interrupted (taskbar hid): dropped where it was, no click");
            sa.Press(500, a1); sa.Release(true);
            Check(a1.Clicks == clicks + 2, "press interrupted without moving: not a click");
            sa.MoveTo(900); sa.Release(false);
            Check(!sa.Dragging, "stray move / release with no press is ignored");
            sb.Press(0, b1); sb.MoveTo(-3000); sb.Release(false);
            sa.Press(0, a1); sa.MoveTo(-3000); sa.Release(false);
            Check(NoOverlap(h), "two sections dropped on the same spot don't overlap");

            Group("host: narrow or changing taskbar");
            h.TbW = 150; NoThrow("taskbar narrower than the content", h.Relayout);
            Check(h.Sections.Where(Shown).All(s => s.Left >= 0), "…positions stay non-negative");
            h.TbW = 0; NoThrow("zero-width taskbar", h.Relayout);
            h.TbW = 2560; h.Relayout();
            Check(NoOverlap(h), "back to full width: laid out normally");

            Group("host: showing / hiding items");
            h.ResetLayout();
            Check(sa.Left == 12 && sa.Auto && NoOverlap(h), "reset layout puts everything back in order");
            double wide = sa.Width;
            h.SetEnabled(a2, false);
            Check(sa.Width == wide - 30 - 2 * SectionView.ItemPad && !h.IsItemEnabled(a2), "hiding an item shrinks its section (was " + wide + ", now " + sa.Width + ")");
            Check(sb.Left == 12 + sa.Width + Host.SectionGap, "…the joined neighbour moves up with it (" + sb.Left + ")");
            double bLeft = sb.Left;
            h.SetEnabled(a1, false);
            Check(!Shown(sa) && Shown(sb) && sb.Left == bLeft, "hiding every item removes the section; others stay put");
            h.SetEnabled(b1, false);
            Check(h.IsItemEnabled(b1) && Shown(sb), "the last enabled item can't be hidden");
            h.SetEnabled(a1, true); h.SetEnabled(a2, true);
            Check(Shown(sa) && sa.Width == wide && sb.Left == 12 + wide + Host.SectionGap && NoOverlap(h), "showing them again restores the section, still joined (" + sb.Left + ")");
            h.TogglePanel(a1);
            h.SetEnabled(a1, false);
            Check(!h.PanelOpen, "hiding an item closes its open pop-up");
            h.SetEnabled(a1, true);

            Group("host: widgets that come and go (like Spotify)");
            b1.Visible = false; h.UpdateNow(b1);
            Check(!Shown(sb), "invisible widget: section gone");
            a1.Visible = false; a2.Visible = false; h.UpdateNow(a1);
            Check(!Shown(sa) && Shown(Sec(h, "core")), "nothing left on the bar: the ⋯ handle appears so the menu stays reachable");
            NoThrow("clicking the handle opens the menu", delegate { var hs = Sec(h, "core"); hs.Press(5, hs.Widgets[0]); hs.Release(false); });
            Check(h.MenuOpen && h.LastMenu.Any(m => m.Label == "Quit") && h.LastMenu.Any(m => m.Label == "Item a.one" && m.Checked == true), "…with the item list and Quit");
            h.CloseMenu(false);
            b1.Visible = true; h.UpdateNow(b1);
            Check(Shown(sb) && !Shown(Sec(h, "core")), "a widget returns: handle goes away");
            a1.Visible = true; a2.Visible = true; h.UpdateNow(a1);

            Group("host: first placement waits for data");
            var late = new Fake("late.one", "late", 1, 40) { IsReady = false };
            var early = new Fake("early.one", "early", 2, 40);
            var h2 = NewHost(late, early);
            Check(!Shown(Sec(h2, "late")) && Shown(Sec(h2, "early")) && Sec(h2, "early").Left == 12, "a section with no data yet isn't placed");
            late.IsReady = true; h2.UpdateNow(late);
            Check(Shown(Sec(h2, "late")) && Sec(h2, "late").Left == 12 + Sec(h2, "early").Width + Host.SectionGap, "…and goes after the others once it has data");
            h2.Shutdown();

            Group("host: a hidden section keeps its spot");
            var cfg3 = new Config(null);
            cfg3.Set("layout", "section:sp", "x", 300.0);
            var sp1 = new Fake("sp.one", "sp", 1, 120) { Visible = false };
            var first = new Fake("w.one", "w", 0, 60);
            var newcomer = new Fake("n.one", "n", 2, 200);
            cfg3.Set("layout", "section:w", "x", 12.0);
            var h3 = new Host(cfg3, true, new Widget[] { first, sp1, newcomer }) { AutoSchedule = false };
            h3.Start();
            Check(!Shown(Sec(h3, "sp")) && Sec(h3, "n").X >= 300 + 250 + Host.SectionGap,
                  "newcomer placed after the hidden section's reserved spot, not on it (at " + Sec(h3, "n").X + ")");
            sp1.Visible = true; h3.UpdateNow(sp1);
            Check(Sec(h3, "sp").Left == 300 && NoOverlap(h3), "when it reappears it is exactly where it was");
            h3.Shutdown();

            Group("host: pop-ups and menu");
            h.ClosePanel(false);
            h.TogglePanel(a1);
            Check(h.PanelOpen && h.PanelWidget == a1 && h.LastPanelRoot != null, "open");
            h.TogglePanel(b1);
            Check(h.PanelOpen && h.PanelWidget == b1, "clicking another section switches the pop-up");
            int builds = b1.PanelBuilds;
            b1.Changed = false; h.UpdateNow(b1);
            Check(b1.PanelBuilds == builds, "an update with nothing new doesn't rebuild the open pop-up");
            b1.Changed = true; h.UpdateNow(b1);
            Check(b1.PanelBuilds == builds + 1, "an update with new data does");
            h.TogglePanel(b1);
            Check(!h.PanelOpen, "clicking the same section closes it");
            NoThrow("closing twice / toggling nothing", delegate { h.ClosePanel(true); h.ClosePanel(false); h.TogglePanel(null); h.CloseMenu(true); });
            h.ShowMenu(a1);
            var labels = h.LastMenu.Where(m => !m.IsSeparator).Select(m => m.Label).ToList();
            Check(labels.Contains("Do a.one") && labels.Contains("Refresh now") && labels.Contains("Reset layout") && labels.Contains("Start with Windows")
                  && labels.Contains("Restart") && labels.Contains("Quit") && labels.Contains("Item b.one"), "menu has the widget's own entries and the standard ones");
            Check(h.LastMenu.All(m => m != null), "a null entry from a widget is dropped");
            NoThrow("menu can be drawn", delegate
            {
                h.LastMenuRoot.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (h.LastMenuRoot.DesiredSize.Height < 100) throw new Exception("menu came out empty");
            });
            {
                var rows = Enumerable.Range(0, 60).Select(i => MenuEntry.Item("Row " + i, delegate { })).ToList();
                var tall = Chrome.Menu(rows, e => { });
                var natural = Chrome.FitMenu(tall, 5000);
                var fitted = Chrome.FitMenu(Chrome.Menu(rows, e => { }), 500);
                Check(natural.Height > 1200 && fitted.Height <= 500 && fitted.Height > 300, "a menu taller than the screen is cut to fit and scrolls (" + natural.Height.ToString("0") + " -> " + fitted.Height.ToString("0") + ")");
                var shortMenu = Chrome.Menu(rows.Take(3).ToList(), e => { });
                Check(Math.Abs(Chrome.FitMenu(shortMenu, 500).Height - Chrome.FitMenu(Chrome.Menu(rows.Take(3).ToList(), e => { }), 5000).Height) < 0.5, "a short menu is left as it is");
            }
            Check(h.PickMenuByLabel("Item b.one") && !h.IsItemEnabled(b1) && !h.MenuOpen, "ticking an item in the menu hides it and closes the menu");
            h.ShowMenu(a1);
            Check(h.PickMenuByLabel("Item b.one") && h.IsItemEnabled(b1), "ticking it again shows it");
            int ups = a1.Updates;
            h.ShowMenu(a1); h.PickMenuByLabel("Refresh now"); Pump(300);
            Check(a1.Updates > ups, "Refresh now triggers an update");
            h.Shutdown();
        }

        static void TestDetach()
        {
            Group("staying alive when the app that started it closes");
            var none = new string[0]; var det = new[] { "--detached" };
            Check(Detach.Decide(false, none, null, -1) == Detach.Step.Stay, "not inside anyone's group (normal start): stays");
            Check(Detach.Decide(true, none, null, -1) == Detach.Step.BreakAway && Detach.Decide(true, new[] { "--verbose" }, "explorer", 300) == Detach.Step.BreakAway,
                  "inside a group (e.g. started from the Claude app): breaks away");
            Check(Detach.Decide(true, det, "breakaway", 2) == Detach.Step.ViaExplorer, "still inside an outer group after breaking away: has Explorer start it");
            Check(Detach.Decide(true, none, "explorer", 2) == Detach.Step.Stay, "Explorer's copy: stays (finished, no loop)");
            Check(Detach.Decide(false, det, "breakaway", 2) == Detach.Step.Stay, "broke away cleanly: stays");
            Check(Detach.Decide(true, det, "breakaway", 60) == Detach.Step.Stay && Detach.Decide(true, det, null, -1) == Detach.Step.Stay,
                  "a moved copy with no recent break-away (e.g. old marker): stays, never loops");
            Check(Detach.Decide(true, none, "breakaway", 3) == Detach.Step.Stay, "a fresh start right after a break-away: stays (loop guard)");
            Check(Detach.Decide(true, new[] { "--no-detach" }, null, -1) == Detach.Step.Stay, "--no-detach turns it off");
        }

        static void TestCanvas()
        {
            Group("Canvas: addresses and links");
            Check(CanvasLogic.NormalizeDomain("canvas.example.edu") == "canvas.example.edu" && CanvasLogic.NormalizeDomain(" https://Canvas.Example.edu/courses/12?x=1 ") == "canvas.example.edu"
                  && CanvasLogic.NormalizeDomain("http://school.instructure.com/") == "school.instructure.com", "addresses are cleaned up (https://, paths, capitals, spaces)");
            Check(CanvasLogic.NormalizeDomain("") == null && CanvasLogic.NormalizeDomain(null) == null && CanvasLogic.NormalizeDomain("canvas") == null
                  && CanvasLogic.NormalizeDomain("my canvas.edu") == null && CanvasLogic.NormalizeDomain("canvas..edu") == null && CanvasLogic.NormalizeDomain("-x.edu") == null
                  && CanvasLogic.NormalizeDomain("javascript:alert(1)") == null, "nonsense addresses are refused");
            const string D = "canvas.example.edu";
            Check(CanvasLogic.SafeUrl("/courses/1/assignments/2", D) == "https://canvas.example.edu/courses/1/assignments/2"
                  && CanvasLogic.SafeUrl("https://canvas.example.edu/x", D) == "https://canvas.example.edu/x", "links on your Canvas site are opened");
            Check(CanvasLogic.SafeUrl("https://evil.com/x", D) == null && CanvasLogic.SafeUrl("http://canvas.example.edu/x", D) == null
                  && CanvasLogic.SafeUrl("//evil.com/x", D) == null && CanvasLogic.SafeUrl("https://canvas.example.edu.evil.com/", D) == null
                  && CanvasLogic.SafeUrl("https://canvas.example.edu@evil.com/", D) == null && CanvasLogic.SafeUrl("javascript:alert(1)", D) == null
                  && CanvasLogic.SafeUrl("file:///c:/windows", D) == null && CanvasLogic.SafeUrl(null, D) == null, "links anywhere else are never opened (other sites, http, tricks)");
            Check(CanvasLogic.NextPage("<https://canvas.example.edu/api/v1/x?page=1>; rel=\"current\",<https://canvas.example.edu/api/v1/x?page=2&per_page=100>; rel=\"next\",<https://canvas.example.edu/api/v1/x?page=9>; rel=\"last\"", D)
                  == "https://canvas.example.edu/api/v1/x?page=2&per_page=100", "Canvas's next-page link is followed");
            Check(CanvasLogic.NextPage("<https://canvas.example.edu/api/v1/x?page=9>; rel=\"last\"", D) == null && CanvasLogic.NextPage(null, D) == null
                  && CanvasLogic.NextPage("<https://evil.com/steal>; rel=\"next\"", D) == null, "…no next page, or one pointing at another site (the token would go with it): stop");

            Group("Canvas: assignments");
            var now = new DateTime(2026, 11, 13, 22, 0, 0, DateTimeKind.Local);
            Func<DateTime, string> iso = t => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string json = "[" + string.Join(",", new[]
            {
                "{'plannable_type':'assignment','plannable_id':1,'course_id':10,'html_url':'/courses/10/assignments/1','plannable':{'title':'HW 7','due_at':'" + iso(now.AddHours(2)) + "','points_possible':10},'submissions':{'submitted':false,'missing':false}}",
                "{'plannable_type':'assignment','plannable_id':2,'course_id':10,'html_url':'/courses/10/assignments/2','plannable':{'title':'Lab report','due_at':'" + iso(now.AddDays(-2)) + "'},'submissions':{'submitted':false,'missing':true}}",
                "{'plannable_type':'quiz','plannable_id':3,'course_id':11,'plannable':{'title':'Quiz 4','due_at':'" + iso(now.AddDays(3)) + "'},'submissions':{'submitted':false}}",
                "{'plannable_type':'assignment','plannable_id':4,'course_id':11,'plannable':{'title':'Essay','due_at':'" + iso(now.AddDays(1)) + "'},'submissions':{'submitted':true}}",
                "{'plannable_type':'assignment','plannable_id':5,'course_id':11,'plannable':{'title':'Excused one','due_at':'" + iso(now.AddDays(1)) + "'},'submissions':{'excused':true}}",
                "{'plannable_type':'assignment','plannable_id':6,'course_id':11,'plannable':{'title':'Marked done','due_at':'" + iso(now.AddDays(1)) + "'},'submissions':false,'planner_override':{'marked_complete':true}}",
                "{'plannable_type':'discussion_topic','plannable_id':7,'course_id':99,'context_name':'Unknown Course Name','plannable':{'title':'Discussion','due_at':'" + iso(now.AddDays(12)) + "'},'submissions':false}",
                "{'plannable_type':'planner_note','plannable_id':8,'plannable':{'title':'My note','todo_date':'" + iso(now.AddDays(1)) + "'}}",
                "{'plannable_type':'calendar_event','plannable_id':9,'plannable':{'title':'Office hours'},'plannable_date':'" + iso(now.AddDays(1)) + "'}",
                "{'plannable_type':'assignment','plannable_id':1,'course_id':10,'plannable':{'title':'HW 7 (duplicate)','due_at':'" + iso(now.AddHours(2)) + "'}}",
                "{'plannable_type':'assignment','plannable_id':10,'course_id':10,'plannable':{'title':'No due date'}}",
                "{'plannable_type':'assignment','plannable_id':11,'html_url':'https://evil.com/x','plannable':{'title':'Bad link','due_at':'" + iso(now.AddDays(4)) + "'}}",
                "5", "null", "{'plannable':null}"
            }) + "]";
            var courses = new Dictionary<string, string> { { "10", "CHEM 101" }, { "11", "MATH 151" } };
            var items = CanvasLogic.ParsePlanner(((System.Collections.IList)J.Parse(json)).Cast<object>(), courses, D);
            Check(items.Count == 8, "assignments, quizzes and discussions kept; notes, events, duplicates and undated ones left out (" + items.Count + ")");
            Func<string, CanvasItem> item = t => items.First(i => i.Title == t);
            Check(item("HW 7").Course == "CHEM 101" && item("Discussion").Course == "Unknown Course Name" && item("HW 7").Points == 10, "course names from your course list, or Canvas's own name");
            Check(item("HW 7").Url == "https://canvas.example.edu/courses/10/assignments/1" && item("Bad link").Url == null, "links: yours completed, a foreign one dropped");
            Check(CanvasLogic.Bucket(item("HW 7"), now) == DueBucket.Week || CanvasLogic.Bucket(item("HW 7"), now) == DueBucket.Today, "due in 2 hours (just past midnight is tomorrow): this week");
            Check(CanvasLogic.Bucket(item("Lab report"), now) == DueBucket.Overdue && item("Lab report").Missing, "past due, not submitted: overdue");
            Check(CanvasLogic.Bucket(item("Essay"), now) == DueBucket.Done && CanvasLogic.Bucket(item("Excused one"), now) == DueBucket.Done
                  && CanvasLogic.Bucket(item("Marked done"), now) == DueBucket.Done, "submitted, excused, or marked done in Canvas: done");
            Check(CanvasLogic.Bucket(item("Quiz 4"), now) == DueBucket.Week && CanvasLogic.Bucket(item("Discussion"), now) == DueBucket.Later, "3 days out: this week; 12 days: later");
            Check(CanvasLogic.Bucket(new CanvasItem { Due = now.AddHours(1) }, now) == DueBucket.Today, "later today: today");
            NoThrow("garbage instead of a list", delegate { CanvasLogic.ParsePlanner(null, null, D); CanvasLogic.ParsePlanner(new object[] { "x", 3, null }, null, null); });

            Check(CanvasLogic.DueText(now.AddMinutes(-10), now) == "due 10 min ago" && CanvasLogic.DueText(now.AddHours(-5), now) == "5 h late"
                  && CanvasLogic.DueText(now.AddDays(-1.2), now) == "1 day late" && CanvasLogic.DueText(now.AddDays(-3), now) == "3 days late", "late wording");
            Check(CanvasLogic.DueText(now.AddMinutes(90), now) == "Today 11:30 PM" && CanvasLogic.DueText(now.AddHours(13), now) == "Tomorrow 11:00 AM"
                  && CanvasLogic.DueText(now.AddDays(3), now) == "Mon 10:00 PM" && CanvasLogic.DueText(now.AddDays(10), now) == "Nov 23", "due wording (today, tomorrow, weekday, date)");
            Check(CanvasLogic.ShortCourse("CHEM-101-501", null) == "CHEM 101" && CanvasLogic.ShortCourse("math 151", null) == "MATH 151"
                  && CanvasLogic.ShortCourse(null, "Introduction to Very Long Course Names") == "Introduction to V…" && CanvasLogic.ShortCourse(null, null) == "", "course labels");

            Group("Canvas: the access token");
            string tok = "1234~AbCdEfGhIjKlMnOpQrStUvWxYz0123456789";
            string stored = CanvasToken.Protect(tok);
            Check(!stored.Contains(tok) && !stored.Contains("AbCdEf") && CanvasToken.Unprotect(stored) == tok, "stored encrypted for your Windows account; reads back exactly");
            Check(CanvasToken.Unprotect("not base64!") == null && CanvasToken.Unprotect(Convert.ToBase64String(new byte[40])) == null && CanvasToken.Unprotect(null) == null,
                  "a damaged or foreign stored token reads as 'none' (asks to set up again)");
            string realLog = Log.CurrentFile;   // this run's log (selftest.log): the token was made up here, so only this run could have written it
            Log.Write("canvas self-test: token handling checked");
            Check(realLog != null && File.Exists(realLog) && !File.ReadAllText(realLog).Contains(tok) && !File.ReadAllText(realLog).Contains("AbCdEf"), "never in the log");

            Group("Canvas: on the bar");
            var cv = new CanvasDue { Now = () => now };
            var hc = NewHost(cv);
            var src = CanvasSource.For(hc);
            var sm = CanvasDue.Summarize(src, null, now);
            Check(sm.Line1 == "Set up Canvas" && !sm.ShowCount && Shown(Sec(hc, "canvas")), "not connected: 'Set up Canvas' on the bar");
            var st = new CanvasState { Items = items };
            src.SetTestState(st, D);
            sm = CanvasDue.Summarize(src, st, now);
            Check(sm.Count == 4 && sm.Overdue == 1 && sm.Next.Title == "Lab report" && sm.Color == Theme.Danger,
                  "with an overdue one: shows it first, in red; count 4 = 1 late + 3 due this week (" + sm.Count + ", " + sm.Overdue + " late)");
            var noLate = new CanvasState { Items = items.Where(i => i.Title != "Lab report").ToList() };
            sm = CanvasDue.Summarize(src, noLate, now);
            Check(sm.Next.Title == "HW 7" && sm.Color == Theme.Warn && sm.Line2 == "CHEM 101 · TOMORROW 12:00 AM", "next one due within 24 h: yellow, with course and time (" + sm.Line2 + ")");
            sm = CanvasDue.Summarize(src, new CanvasState { Items = new List<CanvasItem> { new CanvasItem { Title = "Far", Due = now.AddDays(12) } } }, now);
            Check(sm.Line1 == "All caught up" && sm.Count == 0 && sm.Line2.StartsWith("NEXT:"), "nothing this week: all caught up, with when the next one is");
            sm = CanvasDue.Summarize(src, new CanvasState { AuthFailed = true }, now);
            Check(sm.Line1 == "Reconnect Canvas" && sm.Color == Theme.Warn, "token refused: asks to reconnect");
            hc.UpdateNow(cv);
            Check(Shown(Sec(hc, "canvas")) && NoOverlap(hc), "drawn on the bar");
            var opened = new List<string>();
            cv.OpenUrlHook = u => opened.Add(u);
            NoThrow("pop-up in every state", delegate
            {
                foreach (var state in new[] { st, noLate, new CanvasState(), new CanvasState { AuthFailed = true, Error = "x" }, new CanvasState { Error = "offline", Items = items },
                                              new CanvasState { Items = items, Grades = new List<CanvasGrade> { new CanvasGrade { Course = "CHEM 101", Score = 93.5, Letter = "A" }, new CanvasGrade { Course = "MATH 151", Score = 67 } } } })
                {
                    src.SetTestState(state, D);
                    hc.ClosePanel(false); hc.TogglePanel(cv);
                }
            });
            var rowsWithLinks = FindAll<DockPanel>(hc.LastPanelRoot).Where(d => d.ToolTip as string == "Open in Canvas").ToList();
            rowsWithLinks.First().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Check(opened.Count == 1 && opened[0].StartsWith("https://canvas.example.edu/"), "clicking an assignment opens it on your Canvas site (" + (opened.Count > 0 ? opened[0] : "nothing") + ")");
            Check(FindAll<DockPanel>(hc.LastPanelRoot).Count(d => d.ToolTip as string == "Open in Canvas") == items.Count(i => i.Url != null && !i.IsDone), "only assignments with a safe link are clickable");
            Check(FindAll<TextBlock>(hc.LastPanelRoot).Any(t => t.Text.StartsWith("93.5%")), "grades listed");
            hc.ClosePanel(false);
            hc.Shutdown();

            Group("Canvas: a stand-in school server on this PC (fake token, nothing leaves the machine)");
            string school;
            var standIn = CanvasStandIn(out school);
            Exception refused = null; string who = null;
            try { who = CanvasSource.Check(school, "12345~aBcDeFgHiJkLmNoPqRsTuVwXyZaBcDeFgHiJkLmNoPqRsTuVwXyZaBcDeFgHiJkLmN"); } catch (Exception e) { refused = e; }
            Check(refused is CanvasSource.AuthException, "a wrong token is reported as refused, not as a crash (" + (refused == null ? "accepted?! " + who : refused.GetType().Name) + ")");
            Exception bad = null;
            try { CanvasSource.Check("no-such-host.invalid", "12345~aBcDeFgHiJkLmNoPqRsTuVwXyZaBcDeFgHiJkLmNoPqRsTuVwXyZaBcDeFgHiJkLmN"); } catch (Exception e) { bad = e; }
            Check(bad is WebException && !(bad.Message ?? "").Contains("aBcDeF"), "an unreachable address is reported as unreachable, without the token in the message");
            Exception odd = null;
            try { CanvasSource.Check(school, "0000~ThisIsNotARealTokenItIsOnlyForTheSelfTest0000"); } catch (Exception e) { odd = e; }
            Check(odd is WebException && CanvasSetupDialog.Explain("canvas.example.edu", odd).Contains("whole token"),
                  "a malformed token that makes Canvas error out is explained as a token problem: \"" + CanvasSetupDialog.Explain("canvas.example.edu", odd) + "\"");
            CanvasSource.ApiScheme = "https://";
            try { standIn.Stop(); standIn.Close(); } catch { }
        }

        public const string SampleFeed =
            "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:icalendar-ruby\r\nX-WR-CALNAME:Student Calendar (Canvas)\r\n"
          + "BEGIN:VEVENT\r\nUID:event-assignment-101\r\nDTSTART:20261121T055900Z\r\nSUMMARY:Lab 3: Acids\\, Bases \r\n and Buffers [CHEM-101-501]\r\n"
          + "URL;VALUE=URI:https://canvas.example.edu/courses/77/assignments/101\r\nEND:VEVENT\r\n"
          + "BEGIN:VEVENT\r\nUID:event-assignment-102\r\nDTSTART;VALUE=DATE:20261125\r\nSUMMARY:Reading response [ENGL 104]\r\nEND:VEVENT\r\n"
          + "BEGIN:VEVENT\r\nUID:event-calendar-event-55\r\nDTSTART:20261118T150000Z\r\nSUMMARY:Lecture [CHEM-101-501]\r\nEND:VEVENT\r\n"
          + "BEGIN:VEVENT\r\nUID:event-assignment-101\r\nDTSTART:20261121T055900Z\r\nSUMMARY:Duplicate [CHEM-101-501]\r\nEND:VEVENT\r\n"
          + "BEGIN:VEVENT\r\nUID:event-assignment-103\r\nSUMMARY:No date [MATH-151]\r\nEND:VEVENT\r\n"
          + "BEGIN:VEVENT\r\nUID:event-assignment-104\r\nDTSTART:20261119T120000\r\nSUMMARY:Quiz 5\r\nURL:https://evil.example.com/steal\r\nEND:VEVENT\r\n"
          + "BEGIN:VEVENT\r\nUID:event-sub_assignment-105\r\nDTSTART:20261120T230000Z\r\nSUMMARY:Checkpoint: outline [HIST-105]\r\nEND:VEVENT\r\n"
          + "END:VCALENDAR\r\n";

        static void TestCanvasFeed()
        {
            Group("Canvas calendar feed: reading it");
            const string D = "canvas.example.edu";
            Check(CanvasLogic.NormalizeFeedUrl("https://canvas.example.edu/feeds/calendars/user_AbC123xyz.ics") == "https://canvas.example.edu/feeds/calendars/user_AbC123xyz.ics"
                  && CanvasLogic.NormalizeFeedUrl(" webcal://Canvas.Example.edu/feeds/calendars/user_AbC123xyz.ics ") == "https://canvas.example.edu/feeds/calendars/user_AbC123xyz.ics"
                  && CanvasLogic.NormalizeFeedUrl("\"https://canvas.example.edu/feeds/calendars/user_AbC123xyz.ics\"") != null, "feed links accepted (webcal://, quotes, spaces, capitals)");
            Check(CanvasLogic.NormalizeFeedUrl("http://canvas.example.edu/feeds/calendars/user_a.ics") == null && CanvasLogic.NormalizeFeedUrl("https://canvas.example.edu/calendar") == null
                  && CanvasLogic.NormalizeFeedUrl("https://canvas.example.edu/feeds/calendars/../../x.ics") == null && CanvasLogic.NormalizeFeedUrl("user_a.ics") == null
                  && CanvasLogic.NormalizeFeedUrl("") == null && CanvasLogic.NormalizeFeedUrl("https://canvas.example.edu/feeds/calendars/user_a.ics.exe") == null,
                  "anything else refused (http, other pages, path tricks, fragments)");
            var items = CanvasLogic.ParseIcs(SampleFeed, D);
            Check(items.Count == 4, "assignments kept; class meetings, duplicates and undated ones left out (" + items.Count + ")");
            var lab = items.FirstOrDefault(i => i.Uid == "event-assignment-101");
            Check(lab != null && lab.Title == "Lab 3: Acids, Bases and Buffers" && lab.Course == "CHEM 101", "a wrapped, escaped title is put back together; course from its [code] (" + (lab == null ? "-" : lab.Title + " / " + lab.Course) + ")");
            Check(lab != null && lab.Due == new DateTime(2026, 11, 21, 5, 59, 0, DateTimeKind.Utc).ToLocalTime() && lab.Url == "https://canvas.example.edu/courses/77/assignments/101",
                  "due time converted from UTC to your time; link kept");
            var rr = items.FirstOrDefault(i => i.Uid == "event-assignment-102");
            Check(rr != null && rr.Due == new DateTime(2026, 11, 25, 23, 59, 0) && rr.Course == "ENGL 104", "an all-day due date counts as due at the end of that day");
            var quiz = items.FirstOrDefault(i => i.Uid == "event-assignment-104");
            Check(quiz != null && quiz.Url == null && quiz.Course == "" && quiz.Due == new DateTime(2026, 11, 19, 12, 0, 0), "a link to another site is dropped; no [code]: no course");
            Check(items.Any(i => i.Uid == "event-sub_assignment-105"), "checkpoint (sub-assignment) due dates included");
            Check(CanvasLogic.ParseIcs(SampleFeed.Replace("\r\n", "\n"), D).Count == 4, "plain line endings (no \\r) work the same");
            Check(CanvasLogic.ParseIcs("", D).Count == 0 && CanvasLogic.ParseIcs(null, D).Count == 0 && CanvasLogic.ParseIcs("<html>login</html>", D).Count == 0
                  && CanvasLogic.ParseIcs("BEGIN:VEVENT\nUID:event-assignment-1\nDTSTART:garbage\nEND:VEVENT", D).Count == 0
                  && CanvasLogic.ParseIcs("BEGIN:VEVENT\nUID:event-assignment-1\nDTSTART:20261120T000000Z", D).Count == 0, "empty, HTML, bad dates, unfinished event: nothing, no crash");
            Check(CanvasLogic.ParseIcsTime("20260229", true) == null && CanvasLogic.ParseIcsTime(null, false) == null && CanvasLogic.ParseIcsTime("20261120T246000Z", false) == null,
                  "impossible dates are rejected");

            Group("Canvas calendar feed: marking work done");
            var cv = new CanvasDue { Now = () => new DateTime(2026, 11, 17, 12, 0, 0) };
            var hc = NewHost(cv);
            var src = CanvasSource.For(hc);
            var st = new CanvasState { FeedMode = true, Items = CanvasLogic.ParseIcs(SampleFeed, D) };
            src.SetTestState(st, D);
            hc.Config.Set("settings", "canvas", "mode", "feed");
            hc.Config.Set("settings", "canvas", "feed", "x");
            Check(src.Configured && src.FeedMode, "connected in calendar-feed mode");
            var before = CanvasDue.Summarize(src, st, cv.Now());
            src.Hide("event-assignment-104");
            var after = CanvasDue.Summarize(src, st, cv.Now());
            Check(after.Count == before.Count - 1 && st.Items.First(i => i.Uid == "event-assignment-104").MarkedDone && st.Hidden == 1, "✓ hides it and the count drops (" + before.Count + " -> " + after.Count + ")");
            var saved = hc.Config.Get("settings", "canvas", "done") as System.Collections.IList;
            Check(saved != null && saved.Cast<object>().Contains("event-assignment-104") && src.IsHidden("event-assignment-104"), "remembered (survives restarts)");
            src.Hide("event-assignment-104");
            Check(src.HiddenCount == 1, "hiding twice doesn't double up");
            for (int i = 0; i < 520; i++) src.Hide("x" + i);
            Check(src.HiddenCount == 500 && src.IsHidden("x519") && !src.IsHidden("x0"), "the remembered list stays small (oldest forgotten after 500)");
            src.UnhideAll();
            Check(src.HiddenCount == 0 && !st.Items.Any(i => i.MarkedDone) && CanvasDue.Summarize(src, st, cv.Now()).Count == before.Count, "Show hidden brings them all back");
            hc.TogglePanel(cv);
            var ticks = FindAll<Border>(hc.LastPanelRoot).Where(b => (b.Tag as string ?? "").StartsWith("done:")).ToList();
            Check(ticks.Count == st.Items.Count(i => !i.IsDone), "every assignment in the pop-up has a ✓ button (" + ticks.Count + ")");
            ticks[0].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Check(src.HiddenCount == 1 && FindAll<TextBlock>(hc.LastPanelRoot).Any(t => (t.Tag as string) == "unhide"), "clicking ✓ hides it; 'Show 1 hidden' appears");
            Check(cv.MenuItems().Any(m => m.Label == "Show hidden assignments (1)"), "…also in the right-click menu");
            Check(FindAll<TextBlock>(hc.LastPanelRoot).Any(t => t.Text.StartsWith("From your calendar feed")), "the pop-up says what the feed can't tell (submissions, grades)");
            var refused = CanvasDue.Summarize(src, new CanvasState { FeedMode = true, AuthFailed = true }, cv.Now());
            Check(refused.Line1 == "Reconnect Canvas" && refused.Line2 == "CALENDAR LINK REFUSED", "a link Canvas no longer accepts: asks to reconnect");
            var unreachable = CanvasDue.Summarize(src, new CanvasState { FeedMode = true, Error = "Canvas: UnknownError" }, cv.Now());
            Check(unreachable.Line1 == "Canvas" && unreachable.Line2 == "CAN'T REACH CANVAS" && unreachable.Count == 0, "no data yet and no network: says it can't reach Canvas, not 'All caught up'");
            var staleEmpty = CanvasDue.Summarize(src, new CanvasState { FeedMode = true, Error = "Couldn't reach Canvas just now; showing data from 3:00 PM.", Stale = true }, cv.Now());
            Check(staleEmpty.Line2 != "CAN'T REACH CANVAS", "an account that really has nothing due isn't called unreachable after one network blip");
            {
                var missed = new CanvasState { FeedMode = true, Items = new List<CanvasItem> { new CanvasItem { Uid = "m1", Title = "Missed", Course = "X", Due = cv.Now().AddMinutes(-3) }, new CanvasItem { Uid = "m2", Title = "Coming", Course = "X", Due = cv.Now().AddHours(5) } } };
                var sm = CanvasDue.Summarize(src, missed, cv.Now());
                Check(sm.Overdue == 0 && sm.Count == 1 && sm.Line1 == "Coming", "calendar feed: a deadline that just passed is gone, not a red 'late' until the next fetch");
                var tk = new CanvasState { Items = missed.Items };
                Check(CanvasDue.Summarize(src, tk, cv.Now()).Overdue == 1, "…while with an access token (which knows what's handed in) it still counts as late");
            }
            Check(!CanvasLogic.FeedGoneForGood(0) && !CanvasLogic.FeedGoneForGood(1) && CanvasLogic.FeedGoneForGood(2) && CanvasLogic.FeedGoneForGood(5),
                  "one refusal (often an outage page) is retried; only two in a row ask you to set Canvas up again");
            hc.ClosePanel(false);
            hc.Shutdown();

            Group("Canvas calendar feed: the stand-in school server (made-up link)");
            string school;
            var standIn = CanvasStandIn(out school);
            string fake = "http://" + school + "/feeds/calendars/user_SelfTestNotARealFeedLink0000000000000000.ics";
            Exception err = null;
            try { CanvasSource.CheckFeed(fake); } catch (Exception e) { err = e; }
            Check(err is CanvasSource.FeedRefusedException, "a made-up link is reported as 'not valid', not as a crash or a network problem (" + (err == null ? "accepted?!" : err.GetType().Name) + ")");
            CanvasSource.ApiScheme = "https://";
            try { standIn.Stop(); standIn.Close(); } catch { }
            Check(CanvasSetupDialog.Explain("canvas.example.edu", err).Contains("Calendar Feed"), "…with how to get the right one: \"" + CanvasSetupDialog.Explain("canvas.example.edu", err) + "\"");
            Exception off = null;
            try { CanvasSource.CheckFeed("https://no-such-host.invalid/feeds/calendars/user_SelfTestNotARealFeedLink0000.ics"); } catch (Exception e) { off = e; }
            Check(off is WebException && !(off.Message ?? "").Contains("SelfTestNotARealFeedLink"), "unreachable: reported without the link (it holds a secret)");
            string slog = Path.Combine(dir_, "selftest.log"), wlog = Path.Combine(dir_, "widget.log");
            Check((!File.Exists(slog) || !File.ReadAllText(slog).Contains("SelfTestNotARealFeedLink")) && (!File.Exists(wlog) || !File.ReadAllText(wlog).Contains("feeds/calendars/user_")),
                  "the link is never written to a log");
        }

        class WideFake : Fake
        {
            public double Want;
            public WideFake(double want) : base("wide", "wide", 1, 40) { Want = want; }
            public override double PanelWidth { get { return Want; } }
        }

        /// <summary>Hourly forecast JSON: <paramref name="hours"/> hours from 8 am, "now" at 10:15.</summary>
        public static object HourlyWeather(int hours, bool holes)
        {
            var sb = new StringBuilder("{'current': {'time': '2026-11-14T10:15', 'temperature_2m': 60}, 'hourly': {'time': [");
            var start = new DateTime(2026, 11, 14, 8, 0, 0);
            for (int i = 0; i < hours; i++) sb.Append(i > 0 ? "," : "").Append("'" + start.AddHours(i).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) + "'");
            sb.Append("], 'temperature_2m': [");
            for (int i = 0; i < hours; i++) sb.Append(i > 0 ? "," : "").Append(holes && i % 7 == 3 ? "null" : Http.Num(60 + 12 * Math.Sin((i - 9) * Math.PI / 12), "0.0"));
            sb.Append("], 'precipitation_probability': [");
            for (int i = 0; i < hours; i++) sb.Append(i > 0 ? "," : "").Append(holes && i % 5 == 1 ? "null" : ((i * 13) % 101).ToString(CultureInfo.InvariantCulture));
            sb.Append("], 'precipitation': [");
            for (int i = 0; i < hours - (holes ? 10 : 0); i++) sb.Append(i > 0 ? "," : "").Append(i % 9 == 0 ? "0.12" : i % 4 == 0 ? "-1" : "0");
            sb.Append("], 'wind_speed_10m': [");
            for (int i = 0; i < hours; i++) sb.Append(i > 0 ? "," : "").Append(holes && i % 6 == 2 ? "null" : Http.Num(9 + 6 * Math.Sin(i * Math.PI / 18), "0.0"));
            sb.Append("], 'wind_gusts_10m': [");
            for (int i = 0; i < hours - (holes ? 10 : 0); i++) sb.Append(i > 0 ? "," : "").Append(Http.Num(16 + 9 * Math.Sin(i * Math.PI / 18), "0.0"));
            sb.Append("]}}");
            return J.Parse(sb.ToString());
        }

        static byte[] TinyPng()
        {
            var bmp = new WriteableBitmap(256, 256, 96, 96, PixelFormats.Bgra32, null);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }

        static void TestWeatherCharts()
        {
            Group("weather pop-up: 3-column details, panel width");
            var pb = new PanelBuilder(500);
            var g = pb.TableN(3, "a", "1", "b", "2", "c", "3", "d", "4", "e", "5", "f", "6", "g", "7", "h", "8", "i", "9", "j", "10");
            Check(g.ColumnDefinitions.Count == 6 && g.RowDefinitions.Count == 4, "10 details in 3 columns: 6 grid columns, 4 rows (" + g.ColumnDefinitions.Count + "/" + g.RowDefinitions.Count + ")");
            var j = g.Children.OfType<TextBlock>().First(t => t.Text == "j");
            Check(Grid.GetRow(j) == 3 && Grid.GetColumn(j) == 0, "the 10th starts the last row on the left");
            var c3 = g.Children.OfType<TextBlock>().First(t => t.Text == "3");
            Check(Grid.GetRow(c3) == 0 && Grid.GetColumn(c3) == 5, "the 3rd pair's value sits in the last column of the first row");
            NoThrow("odd count, zero columns, no pairs, null", delegate { pb.TableN(0, "x", "1", "y"); pb.TableN(3); pb.TableN(3, null); pb.TableN(-2, "a", "b"); });
            var pb2 = new PanelBuilder(400); pb2.Table("a", "1", "b", "2", "c", "3");
            Check(((Grid)pb2.Root.Children[0]).ColumnDefinitions.Count == 4, "the old two-column Table still works for the other pop-ups");
            Check(Host.WidthFor(new WeatherNow()) == WeatherPanel.Width && WeatherPanel.Width > Host.PanelWidth, "the weather pop-up is wider (" + WeatherPanel.Width + ")");
            Check(Host.WidthFor(new Fake("f", "f", 1, 10)) == Host.PanelWidth && Host.WidthFor(null) == Host.PanelWidth
                  && Host.WidthFor(new WideFake(double.NaN)) == Host.PanelWidth && Host.WidthFor(new WideFake(50)) == Host.PanelWidth
                  && Host.WidthFor(new WideFake(99999)) == Host.PanelWidth && Host.WidthFor(new WideFake(600)) == 600, "other widgets keep the default; silly widths are ignored");

            var tall = new StackPanel { Width = 500, Height = 2000 };
            var sv = FindAll<ScrollViewer>(Chrome.Panel(tall, 800, null)).First();
            Check(Chrome.ScrollBarStyle != null && sv.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] == Chrome.ScrollBarStyle, "pop-ups use the slim themed scroll bar");
            Check(sv.Width >= 500 + Chrome.ScrollBarWidth && sv.Width <= 500 + Chrome.ScrollBarWidth + Chrome.ScrollBarGap + 1, "a pop-up too tall for the screen leaves room for its scroll bar, and no more (" + sv.Width + ")");
            var tallPanel = Chrome.Panel(new StackPanel { Width = 500, Height = 2000 }, 800, null);
            tallPanel.Measure(new Size(2000, 800)); tallPanel.Arrange(new Rect(0, 0, tallPanel.DesiredSize.Width, 800)); tallPanel.UpdateLayout();
            var sbars = FindVisual<System.Windows.Controls.Primitives.ScrollBar>(tallPanel).Where(b => b.Visibility == Visibility.Visible).ToList();
            Check(sbars.Count == 1 && Math.Abs(sbars[0].ActualWidth - Chrome.ScrollBarWidth) < 0.5
                  && FindVisual<System.Windows.Controls.Primitives.Thumb>(sbars[0]).Count == 1, "…drawn " + (sbars.Count == 1 ? sbars[0].ActualWidth.ToString("0.#") : "?") + " px wide, with a thumb");
            Check(sbars.Count == 1 && sbars[0].Margin.Top >= 20, "…starting below the ✕ so they don't overlap");
            var shortOne = FindAll<ScrollViewer>(Chrome.Panel(new StackPanel { Width = 500, Height = 100 }, 800, null)).First();
            Check(double.IsNaN(shortOne.Width), "…one that fits has no empty gutter");
            NoThrow("pop-up chrome with content of no set width", delegate { Chrome.Panel(new StackPanel { Height = 3000 }, 800, null); });

            Group("radar: map maths");
            var z0 = RadarMath.Pixel(0, 0, 0);
            Check(Math.Abs(z0.X - 128) < 1e-6 && Math.Abs(z0.Y - 128) < 1e-6, "0°,0° is the middle of the world map");
            var cs = RadarMath.Pixel(39.799, -89.644, 7);
            Check((int)(cs.X / 256) == 32 && (int)(cs.Y / 256) == 48, "Springfield, IL is in tile 32/48 at zoom 7 (" + (int)(cs.X / 256) + "/" + (int)(cs.Y / 256) + ")");
            Check(!double.IsNaN(RadarMath.Pixel(90, 0, 7).Y) && !double.IsInfinity(RadarMath.Pixel(-90, 0, 7).Y), "the poles don't make infinities");
            var tiles = RadarMath.Tiles(39.799, -89.644, 7, 500, 270);
            bool covered = true;
            foreach (var pt in new[] { new Point(0, 0), new Point(499, 0), new Point(0, 269), new Point(499, 269), new Point(250, 135) })
                if (!tiles.Any(t => pt.X >= t[2] && pt.X < t[2] + 256 && pt.Y >= t[3] && pt.Y < t[3] + 256)) covered = false;
            Check(covered && tiles.Count <= 9, "the tiles cover the whole window, corners included (" + tiles.Count + " tiles)");
            Check(tiles.Select(t => t[0] + "/" + t[1]).Distinct().Count() == tiles.Count, "no tile fetched twice");
            var wrap = RadarMath.Tiles(20, 179.99, 7, 500, 270);
            Check(wrap.Any(t => t[0] == 0) && wrap.Any(t => t[0] == 127) && wrap.All(t => t[0] >= 0 && t[0] < 128), "across the date line it wraps to the other side of the map");
            var pole = RadarMath.Tiles(85, 0, 7, 500, 270);
            Check(pole.All(t => t[1] >= 0 && t[1] < 128), "near the pole: no rows off the top of the map");
            Check(RadarMath.Tiles(30, -96, 7, 0, 0).Count >= 0, "a zero-size window doesn't crash");

            Group("radar: RainViewer's frame list");
            string good = "{'host': 'https://tilecache.rainviewer.com', 'radar': {'past': ["
                + "{'time': 1794700800, 'path': '/v2/radar/abc123'}, {'time': 1794700200, 'path': '/v2/radar/older1'},"
                + "{'time': 1794701400, 'path': '/v2/radar/../../evil'}, {'time': 1794701400, 'path': 'https://evil.example.com/x'},"
                + "{'time': null, 'path': '/v2/radar/x'}, {'path': '/v2/radar/y'}, 7, null, {'time': 1794701000, 'path': '/v2/radar/new9'}]}}";
            var fr = RadarMath.Frames(J.Parse(good));
            Check(fr.Count == 3 && fr[0].Path == "/v2/radar/older1" && fr[2].Path == "/v2/radar/new9", "good frames kept, oldest first; odd and unsafe paths dropped (" + fr.Count + ")");
            Check(fr[0].Time.Kind == DateTimeKind.Local && fr[0].Time == new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(1794700200).ToLocalTime(), "frame times shown in your time");
            Check(RadarMath.Frames(J.Parse(good.Replace("tilecache.rainviewer.com", "evil.example.com"))).Count == 0, "a different tile server is refused");
            Check(RadarMath.Frames(null).Count == 0 && RadarMath.Frames(J.Parse("[]")).Count == 0 && RadarMath.Frames(J.Parse("{'host': 'https://tilecache.rainviewer.com'}")).Count == 0,
                  "missing / empty / wrong-shaped reply: no frames, no crash");
            Check(RadarMath.RadarTile(fr[0], 7, 29, 52) == "https://tilecache.rainviewer.com/v2/radar/older1/256/7/29/52/2/1_1.png"
                  && RadarMath.BaseTile(7, 29, 52).EndsWith("/World_Dark_Gray_Base/MapServer/tile/7/52/29"), "tile addresses (radar is z/x/y, the map is z/y/x)");

            Group("weather graphs: hourly data");
            var hw = HourlyWeather(80, false);
            var pts = Hourly.From(hw, 72);
            Check(pts.Count == 72 && pts[0].Time == new DateTime(2026, 11, 14, 10, 0, 0), "starts at the current hour, 72 hours long (" + pts.Count + ", from " + (pts.Count > 0 ? pts[0].Time.ToString("HH:mm") : "-") + ")");
            var holey = Hourly.From(HourlyWeather(80, true), 72);
            Check(holey.Count == 72 && holey.Any(x => x.Temp == null) && holey.Any(x => x.RainChance == null) && holey.Skip(68).All(x => x.RainAmount == null) && holey[67].RainAmount != null, "missing values and short lists stay empty instead of shifting");
            Check(Hourly.From(null, 72).Count == 0 && Hourly.From(J.Parse("{'hourly': {'time': ['garbage', 5, null]}}"), 72).Count == 0 && Hourly.From(hw, -3).Count == 0,
                  "no data / unreadable times / negative length: empty");
            Check(Hourly.From(J.Parse("{'hourly': {'time': ['2026-11-14T03:00','2026-11-14T01:00'], 'temperature_2m': [3, 1]}}"), 72).Select(x => x.Temp).SequenceEqual(new double?[] { 1, 3 }),
                  "no 'now': everything kept, in time order");
            var ex = Hourly.DailyExtremes(pts);
            Check(ex.Count == 4 && ex.All(e => e.Key.Temp >= e.Value.Temp), "a high and a low for each calendar day touched (" + ex.Count + ")");
            {
                var cut = Enumerable.Range(0, 30).Select(i => new HourPoint { Time = new DateTime(2026, 11, 14, 10, 0, 0).AddHours(i), Temp = 50 + i }).ToList();
                var first = cut[0]; var last = cut[29]; var mid = cut[13];   // 10 AM today (still warming), 3 PM tomorrow (edge), 11 PM today
                Check(Hourly.AtCutEdge(cut, first) && Hourly.AtCutEdge(cut, last) && !Hourly.AtCutEdge(cut, mid), "72-hour graph: no 'low' at 10 AM just because the graph starts there");
            }
            Check(Hourly.DailyExtremes(new List<HourPoint>()).Count == 0 && Hourly.DailyExtremes(holey).All(e => e.Key.Temp != null), "nothing / holes: fine");

            Group("weather graphs: drawing");
            var rain = WeatherGraphs.Rain(pts, 500, 86, true) as Canvas;
            Check(rain != null && FindAll<System.Windows.Shapes.Polyline>(rain).Count == 1 && FindAll<System.Windows.Shapes.Rectangle>(rain).Count > 0, "rain: chance line plus amount bars");
            Check(FindAll<System.Windows.Shapes.Rectangle>(rain).All(r => r.Height >= 1 && Canvas.GetTop(r) >= 0 && Canvas.GetTop(r) + r.Height <= 86 - WeatherGraphs.AxisBottom + 0.01), "bars stay inside the graph; negative amounts drawn as nothing");
            var dayNames = FindAll<TextBlock>(rain).Where(t => (t.Tag as string) == "day").Select(t => t.Text).ToList();
            Check(dayNames.Where(t => t != "Now").SequenceEqual(new[] { "Sun", "Mon", "Tue" }) && dayNames.Contains("Now"), "day names at each midnight, 'Now' at the start");
            var ry = FindAll<TextBlock>(rain).Where(t => (t.Tag as string) == "y").Select(t => t.Text).ToList();
            Check(ry.SequenceEqual(new[] { "0%", "50%", "100%" }), "rain y axis: 0%, 50%, 100% (" + string.Join(" ", ry) + ")");
            int threeHourly = pts.Count(q => q.Time.Hour % 3 == 0);
            Check(FindAll<System.Windows.Shapes.Line>(rain).Count(l => (l.Tag as string) == "xtick") == threeHourly, "x axis: a tick every 3 hours (" + threeHourly + ")");
            var rx = FindAll<TextBlock>(rain).Where(t => (t.Tag as string) == "x").Select(t => t.Text).ToList();
            Check(rx.Count >= 8 && rx.All(t => t == "6a" || t == "12p" || t == "6p") && rx.Contains("12p"), "…labelled every 6 hours, midnights left to the day names (" + string.Join(" ", rx.Take(5)) + "…)");
            Check(FindAll<System.Windows.Shapes.Line>(rain).Count(l => (l.Tag as string) == "ytick") == 3, "y axis tick marks");
            Check(FindAll<TextBlock>(rain).All(t => { t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return Canvas.GetLeft(t) >= 0 && Canvas.GetLeft(t) + Math.Min(t.DesiredSize.Width, double.IsNaN(t.Width) ? 1e9 : t.Width) <= 500.5 && Canvas.GetTop(t) >= -1 && Canvas.GetTop(t) <= 86; }),
                  "no axis label hangs off the graph");
            Check(WeatherGraphs.HourLabel(0) == "12a" && WeatherGraphs.HourLabel(6) == "6a" && WeatherGraphs.HourLabel(12) == "12p" && WeatherGraphs.HourLabel(18) == "6p" && WeatherGraphs.HourLabel(-6) == "6p" && WeatherGraphs.HourLabel(30) == "6a",
                  "hour labels (12a, 6a, 12p, 6p; odd input wraps)");
            Check(WeatherGraphs.NiceTicks(48, 67, 4).SequenceEqual(new[] { 50.0, 55, 60, 65 }) && WeatherGraphs.NiceTicks(-3, 3, 4).SequenceEqual(new[] { -2.0, 0, 2 })
                  && WeatherGraphs.NiceTicks(10, 90, 4).SequenceEqual(new[] { 20.0, 40, 60, 80 }) && WeatherGraphs.NiceTicks(5, 5, 4).Count == 0
                  && WeatherGraphs.NiceTicks(double.NaN, 3, 4).Count == 0 && WeatherGraphs.NiceTicks(0, 1e9, 4).Count == 2 && WeatherGraphs.NiceTicks(1, 9, 0).Count == 0,
                  "round tick values (48–67 → 50, 55, 60, 65; -3–3 → -2, 0, 2; flat / NaN / huge / none asked: safe)");
            var temp = WeatherGraphs.Temperature(pts, 500, 110) as Canvas;
            var labels = FindAll<TextBlock>(temp).Where(t => (t.Tag as string) == "high" || (t.Tag as string) == "low").ToList();
            var ty = FindAll<TextBlock>(temp).Where(t => (t.Tag as string) == "y").Select(t => t.Text).ToList();
            Check(ty.Count >= 2 && ty.All(t => t.EndsWith("°")), "temperature y axis in round degrees (" + string.Join(" ", ty) + ")");
            Check(FindAll<System.Windows.Shapes.Line>(temp).Count(l => (l.Tag as string) == "xtick") == threeHourly, "temperature x axis ticks too");
            int realHi = ex.Count(e => !Hourly.AtCutEdge(pts, e.Key)), realLo = ex.Count(e => !ReferenceEquals(e.Key, e.Value) && !Hourly.AtCutEdge(pts, e.Value));
            Check(temp != null && realHi + realLo >= 6 && labels.Count(t => (string)t.Tag == "high") == realHi && labels.Count(t => (string)t.Tag == "low") == realLo,
                  "temperature: each day's high and low labelled, but not one that is only where the graph is cut (" + labels.Count + " of 8)");
            Check(labels.All(t => Canvas.GetLeft(t) >= WeatherGraphs.AxisLeft - 0.01 && Canvas.GetLeft(t) <= 500 && Canvas.GetTop(t) >= 0 && Canvas.GetTop(t) <= 110 - WeatherGraphs.AxisBottom), "high / low labels stay clear of both axes");
            var line = FindAll<System.Windows.Shapes.Polyline>(temp).First();
            Check(line.Points.All(q => q.Y >= 0 && q.Y <= 110 - WeatherGraphs.AxisBottom && q.X >= WeatherGraphs.AxisLeft - 0.01 && !double.IsNaN(q.Y)), "the line stays inside the axes");
            var flat = pts.Select(x => new HourPoint { Time = x.Time, Temp = 50, RainChance = 0, RainAmount = 0 }).ToList();
            var fl = FindAll<System.Windows.Shapes.Polyline>(WeatherGraphs.Temperature(flat, 500, 90)).First();
            Check(fl.Points.All(q => !double.IsNaN(q.Y) && Math.Abs(q.Y - fl.Points[0].Y) < 0.01), "a perfectly flat forecast: a flat line, no divide-by-zero");
            Check(FindAll<System.Windows.Shapes.Rectangle>(WeatherGraphs.Rain(flat, 500, 70, false)).Count == 0, "no rain: no bars");
            foreach (var bad in new[] { null, new List<HourPoint>(), pts.Take(1).ToList(), holey.Select(x => new HourPoint { Time = x.Time }).ToList() })
            {
                var b = bad;
                NoThrow("graphs with " + (b == null ? "nothing" : b.Count + " points, " + b.Count(x => x.Temp != null) + " temps"), delegate
                {
                    var r1 = WeatherGraphs.Rain(b, 500, 70, true); var r2 = WeatherGraphs.Temperature(b, 500, 90); var r3 = WeatherGraphs.Wind(b, 500, 100);
                    if (!FindAll<TextBlock>(r1).Any(t => t.Text.StartsWith("Not available")) || !FindAll<TextBlock>(r2).Any(t => t.Text.StartsWith("Not available"))
                        || !FindAll<TextBlock>(r3).Any(t => t.Text.StartsWith("Not available"))) throw new Exception("expected a 'not available' note");
                });
            }
            NoThrow("graphs with holes and a tiny size", delegate { WeatherGraphs.Rain(holey, 3, 3, true); WeatherGraphs.Temperature(holey, 3, 3); WeatherGraphs.Wind(holey, 3, 3); });

            Group("weather graphs: wind");
            Check(pts.All(q => q.Wind != null && q.Gust != null) && Math.Abs(pts[0].Wind.Value - (9 + 6 * Math.Sin(2 * Math.PI / 18))) < 0.06, "hourly wind and gusts are read (" + pts[0].Wind + ", " + pts[0].Gust + ")");
            Check(holey.Any(q => q.Wind == null) && holey.Skip(68).All(q => q.Gust == null) && holey[67].Gust != null && holey.Where(q => q.Wind != null).All(q => q.Wind > 2),
                "missing wind and a short gust list stay empty instead of shifting");
            var wgc = WeatherGraphs.Wind(pts, 500, 100) as Canvas;
            var wl = wgc == null ? null : FindAll<System.Windows.Shapes.Polyline>(wgc).FirstOrDefault(l => (l.Tag as string) == "wind");
            var gl = wgc == null ? null : FindAll<System.Windows.Shapes.Polyline>(wgc).FirstOrDefault(l => (l.Tag as string) == "gusts");
            Check(wl != null && gl != null && wl.Points.Count == 72 && gl.Points.Count == 72 && gl.StrokeDashArray.Count > 0, "a solid wind line and a dashed gust line, one point an hour");
            Check(wl != null && wl.Points.Concat(gl.Points).All(q => q.Y >= 0 && q.Y <= 100 - WeatherGraphs.AxisBottom && q.X >= WeatherGraphs.AxisLeft - 0.01 && q.X <= 500 && !double.IsNaN(q.Y)), "both lines stay inside the axes");
            Check(wl != null && Enumerable.Range(0, 72).All(k => gl.Points[k].Y <= wl.Points[k].Y + 0.01), "gusts are drawn above the wind");
            var wy = wgc == null ? new List<string>() : FindAll<TextBlock>(wgc).Where(t => (t.Tag as string) == "y").Select(t => t.Text).ToList();
            Check(wy.Count >= 2 && wy[0] == "0" && wy.All(t => !t.Contains("mph")), "the scale starts at 0, numbers only (" + string.Join(",", wy) + ")");
            Check(wy.Contains("25") || wy.Contains("20") || wy.Contains("30"), "the scale reaches the strongest gust (" + string.Join(",", wy) + ")");
            var calmPts = pts.Select(q => new HourPoint { Time = q.Time, Wind = 1 + (q.Time.Hour % 2), Gust = 3 }).ToList();
            var calm = WeatherGraphs.Wind(calmPts, 500, 100) as Canvas;
            var cl = calm == null ? null : FindAll<System.Windows.Shapes.Polyline>(calm).First(l => (l.Tag as string) == "wind");
            var cy = calm == null ? new List<string>() : FindAll<TextBlock>(calm).Where(t => (t.Tag as string) == "y").Select(t => t.Text).ToList();
            Check(cl != null && cl.Points.All(q => q.Y > 100 - WeatherGraphs.AxisBottom - 0.25 * (100 - WeatherGraphs.AxisBottom - 14)) && cy.Contains("10"),
                "a calm day stays a low line on a 0-10 scale (" + string.Join(",", cy) + ")");
            var noGust = pts.Select(q => new HourPoint { Time = q.Time, Wind = q.Wind }).ToList();
            Check(FindAll<System.Windows.Shapes.Polyline>(WeatherGraphs.Wind(noGust, 500, 100)).Count(l => (l.Tag as string) == "gusts") == 0, "no gust data: no gust line");
            Check(WeatherGraphs.Wind(Hourly.From(J.Parse("{'hourly': {'time': ['2026-11-14T03:00','2026-11-14T04:00'], 'temperature_2m': [3, 1]}}"), 72), 500, 100) is Border,
                "a forecast kept from before (no hourly wind): 'not available'");
            Check(WeatherPanel.WindNote(pts, true) == "up to " + Wx.R(pts.Max(q => q.Wind)) + " mph  ·  gusts (dashed) to " + Wx.R(pts.Max(q => q.Gust))
                && WeatherPanel.WindNote(pts, false).Contains(" km/h  ·  gusts (dashed) to ") && WeatherPanel.WindNote(noGust, true) == "up to " + Wx.R(pts.Max(q => q.Wind)) + " mph"
                && WeatherPanel.WindNote(null, true) == "" && WeatherPanel.WindNote(new List<HourPoint>(), false) == "", "wind heading note (" + WeatherPanel.WindNote(pts, true) + ")");

            Group("weather pop-up: radar and graphs in place");
            var orig = RadarCache.FetchHook;
            try
            {
                RadarCache.Clear();
                RadarCache.FetchHook = delegate(string url) { return null; };   // offline
                var st = CannedWeather(false);
                st.Wx = HourlyWeather(80, false);
                ((Dictionary<string, object>)J.Get(st.Wx, "current"))["weather_code"] = 2;
                st.Lat = 39.799; st.Lon = -89.644;
                var pp = new PanelBuilder(WeatherPanel.Width);
                WeatherPanel.Build(pp, st);
                var texts = FindAll<TextBlock>(pp.Root).Select(t => t.Text).ToList();
                Func<string, int> at = delegate(string head)
                {
                    for (int k = 0; k < pp.Root.Children.Count; k++)
                        if (FindAll<TextBlock>(pp.Root.Children[k]).Any(t => t.Text == head)) return k;
                    return -1;
                };
                int iRadar = at("RADAR"), iRain = at("RAIN · NEXT 3 DAYS"), iTemp = at("TEMPERATURE · NEXT 3 DAYS"), iOcean = at("OCEAN");
                int iWind = at("WIND · NEXT 3 DAYS");
                Check(iTemp < iWind && iWind < iOcean && FindAll<Canvas>(pp.Root).Any(cv => (cv.Tag as string) == "windgraph"), "the wind graph comes after temperature (" + iTemp + "," + iWind + ")");
                Check(iRadar > 0 && iRadar < iRain && iRain < iTemp && iTemp < iOcean, "order: details, radar, rain, temperature, then ocean… (" + iRadar + "," + iRain + "," + iTemp + "," + iOcean + ")");
                Check(!texts.Contains("FORECAST"), "the old forecast cards are gone (their highs/lows are on the temperature graph)");
                Check(texts.Any(t => t.StartsWith("up to ") && t.Contains("% chance")) && texts.Any(t => t.Contains("° to ")), "graph headings summarise the next 3 days");
                var rv = FindAll<RadarView>(pp.Root).FirstOrDefault();
                Check(rv != null && rv.Width == WeatherPanel.Width, "radar window spans the pop-up");
                for (int t = 0; t < 100 && rv != null && !rv.Ready; t++) Pump(50);
                Check(rv != null && rv.Ready && rv.StatusText.Contains("isn't available") && rv.FrameCount == 0, "offline: says radar isn't available, no crash (" + (rv == null ? "-" : rv.StatusText) + ")");
                NoThrow("advancing a radar with no frames", delegate { rv.Advance(); rv.Pause(true); rv.Advance(); rv.Stop(); });

                st.Lat = null;
                var pn = new PanelBuilder(WeatherPanel.Width);
                WeatherPanel.Build(pn, st);
                Check(FindAll<RadarView>(pn.Root).Count == 0 && FindAll<TextBlock>(pn.Root).Any(t => t.Text == "Radar needs your location."), "no location: a note instead of the radar");
                Check(!FindAll<TextBlock>(pn.Root).Any(t => t.Text.Contains("click to pause")), "…and no 'click to pause' for a radar that isn't there");
                {
                    var keep = st.Marine;
                    st.Marine = J.Parse("{'current': {'sea_surface_temperature': 73.7}}");   // a sea reading with no wave data
                    var pm = new PanelBuilder(WeatherPanel.Width);
                    WeatherPanel.Build(pm, st);
                    var mt = FindAll<TextBlock>(pm.Root).Select(t => t.Text).ToList();
                    Check(mt.Contains("73.7°F") && !mt.Any(t => t.Contains("0.0 ft") || t.Contains("@ 0s")), "no wave data: a dash, not '0.0 ft @ 0s'");
                    st.Marine = keep;
                }
                Group("weather pop-up: 10-day forecast");
                var tw = J.Parse("{'current': {'temperature_2m': 60}, 'daily': {'time': ['2026-11-16','2026-11-17','2026-11-18','bad','2026-11-20','2026-11-21','2026-11-22','2026-11-23','2026-11-24','2026-11-25','2026-11-26','2026-11-27'],"
                    + "'weather_code': [0, 61, 95, 3, null, 71, 2, 1, 45, 80, 0, 0],"
                    + "'temperature_2m_max': [70, 65, 58, 66, null, 40, 72, 75, 68, 62, 80, 81],"
                    + "'temperature_2m_min': [50, 52, 45, 49, null, 30, 51, 55, 50, 48, 60, 61],"
                    + "'precipitation_probability_max': [0, 80, 55, 5, null, 40, 10, 9, null, 35, 0, 0]}}");
                var days = WeatherPanel.Days(tw, 10);
                Check(days.Count == 10 && days[0].Hi == 70 && days[4].Lo == 30 && days[9].Hi == 80, "10 days, skipping one with no temperatures (" + days.Count + ")");
                Check(WeatherPanel.DayLabel(days[0], 0) == "Today" && WeatherPanel.DayLabel(days[1], 1) == "Tue 17" && WeatherPanel.DayLabel(days[3], 3) == "–", "day labels: Today, Tue 17, – for a bad date");
                Check(WeatherPanel.Days(null, 10).Count == 0 && WeatherPanel.Days(J.Parse("{'daily': {'time': 5}}"), 10).Count == 0, "no daily data: no rows");
                Check(WeatherPanel.TempShade(0) != WeatherPanel.TempShade(1) && WeatherPanel.TempShade(double.NaN) == WeatherPanel.TempShade(0.5)
                    && WeatherPanel.TempShade(-3) == WeatherPanel.TempShade(0) && WeatherPanel.TempShade(9) == WeatherPanel.TempShade(1), "cold→hot colours, clamped");
                var ts = CannedWeather(false); ts.Wx = tw;
                var tp = new PanelBuilder(WeatherPanel.Width);
                WeatherPanel.Build(tp, ts);
                var tg = FindAll<Grid>(tp.Root).FirstOrDefault(gg => (gg.Tag as string) == "tenday");
                var ttexts = FindAll<TextBlock>(tp.Root).Select(t => t.Text).ToList();
                Check(tg != null && tg.RowDefinitions.Count == 10 && ttexts.Contains("10-DAY FORECAST") && ttexts.Contains("30° to 80°"), "pop-up shows 10 rows with the overall range");
                var tt = FindAll<TextBlock>(tg).Select(t => t.Text).ToList();
                Check(tt.Contains("Today") && tt.Contains("80%") && tt.Contains("10%") && !tt.Contains("9%") && !tt.Contains("0%"), "rain chance only when 10% or more");
                Check(FindAll<System.Windows.Shapes.Ellipse>(tg).Count(e => (e.Tag as string) == "now") == 1, "a single 'now' dot, on today's bar");
                int i10 = -1, iT = -1, iO = -1;
                for (int k = 0; k < tp.Root.Children.Count; k++)
                {
                    var kt = FindAll<TextBlock>(tp.Root.Children[k]).Select(t => t.Text).ToList();
                    if (kt.Contains("10-DAY FORECAST")) i10 = k;
                    if (kt.Contains("TEMPERATURE · NEXT 3 DAYS")) iT = k;
                    if (kt.Contains("OCEAN")) iO = k;
                }
                Check(iT >= 0 && iT < i10 && i10 < iO, "forecast sits after the graphs, before ocean");
                NoThrow("10-day with only highs, only lows, one day", delegate
                {
                    var odd = CannedWeather(false);
                    odd.Wx = J.Parse("{'daily': {'time': ['2026-11-16','2026-11-17'], 'temperature_2m_max': [5, null], 'temperature_2m_min': [null, 3]}}");
                    WeatherPanel.Build(new PanelBuilder(WeatherPanel.Width), odd);
                    odd.Wx = J.Parse("{'daily': {'time': ['2026-11-16'], 'temperature_2m_max': [5], 'temperature_2m_min': [5]}}");
                    WeatherPanel.Build(new PanelBuilder(WeatherPanel.Width), odd);
                });

                Group("weather pop-up: wind in the 10-day forecast");
                var ww = J.Parse("{'current': {'temperature_2m': 60}, 'daily': {'time': ['2026-11-16','2026-11-17','2026-11-18','2026-11-19'],"
                    + "'temperature_2m_max': [70, 65, 58, 66], 'temperature_2m_min': [50, 52, 45, 49],"
                    + "'wind_speed_10m_max': [9.4, 18.2, null, 0], 'wind_gusts_10m_max': [15, 31.6, 12, null], 'wind_direction_10m_dominant': [45, null, 200, 90]}}");
                var wd = WeatherPanel.Days(ww, 10);
                Check(wd.Count == 4 && wd[0].Wind == 9.4 && wd[0].Gust == 15 && wd[0].WindFrom == 45 && wd[1].WindFrom == null && wd[2].Wind == null, "daily wind, gusts and direction are read");
                Check(WeatherPanel.Days(tw, 10).All(d => d.Wind == null && d.Gust == null && d.WindFrom == null), "a forecast kept from before (no wind fields): no wind, no crash");
                Check(WeatherPanel.WindTip(wd[0], true) == "Wind up to 9 mph from the NE, gusts to 15 mph" && WeatherPanel.WindTip(wd[1], false) == "Wind up to 18 km/h, gusts to 32 km/h"
                    && WeatherPanel.WindTip(wd[3], true) == "Wind up to 0 mph from the E" && WeatherPanel.WindTip(wd[2], true) == null && WeatherPanel.WindTip(null, true) == null,
                    "wind tooltip wording (" + WeatherPanel.WindTip(wd[0], true) + ")");
                Check(WeatherPanel.Gusty(25, true) && !WeatherPanel.Gusty(24.4, true) && WeatherPanel.Gusty(40, false) && !WeatherPanel.Gusty(39, false) && !WeatherPanel.Gusty(null, true),
                    "gusty at 25 mph / 40 km/h");
                var c0 = WeatherPanel.WindCell(wd[0], true) as Panel;
                var a0 = c0 == null ? null : FindAll<Viewbox>(c0).FirstOrDefault(v => (v.Tag as string) == "windarrow");
                var r0 = a0 == null ? null : a0.RenderTransform as RotateTransform;
                Check(c0 != null && r0 != null && Math.Abs(r0.Angle - 225) < 0.01 && FindAll<TextBlock>(c0).Any(t => t.Text == "9"),
                    "wind from the NE: arrow points SW (225°), top speed shown");
                var c1 = WeatherPanel.WindCell(wd[1], true) as Panel;
                Check(c1 != null && FindAll<Viewbox>(c1).Count == 0 && FindAll<TextBlock>(c1).Any(t => t.Text == "18" && t.Foreground == Lumen.Of(Theme.Warn) && Lumen.Of(Theme.Warn) != Lumen.Muted),
                    "no direction: no arrow; gusts of 32 mph: speed in the warning colour");
                Check(FindAll<TextBlock>(WeatherPanel.WindCell(wd[0], true)).All(t => t.Foreground == Lumen.Muted), "gusts of 15 mph: not highlighted");
                Check(WeatherPanel.WindCell(wd[2], true) == null && WeatherPanel.WindCell(null, true) == null && FindAll<Viewbox>(WeatherPanel.WindCell(wd[3], true)).Count == 0,
                    "no speed: no wind cell; calm: no arrow");
                var ws = CannedWeather(false); ws.Wx = ww;
                var wp = new PanelBuilder(WeatherPanel.Width);
                WeatherPanel.Build(wp, ws);
                var wg = FindAll<Grid>(wp.Root).FirstOrDefault(gg => (gg.Tag as string) == "tenday");
                Check(wg != null && FindAll<TextBlock>(wp.Root).Any(t => t.Text == "45° to 70°  ·  wind in mph"), "the forecast's heading says the wind unit");
                var cells = wg == null ? new List<StackPanel>() : FindAll<StackPanel>(wg).Where(x => (x.Tag as string) == "daywind").ToList();
                Check(cells.Count == 3 && cells.Select(x => Grid.GetRow(x)).SequenceEqual(new[] { 0, 1, 3 }) && cells.All(x => Grid.GetColumn(x) == 3), "a wind cell on each day that has a speed, in its own column");
                wp.Root.Measure(new Size(WeatherPanel.Width, double.PositiveInfinity)); wp.Root.Arrange(new Rect(0, 0, WeatherPanel.Width, wp.Root.DesiredSize.Height)); wp.Root.UpdateLayout();
                var bars = wg == null ? new List<Grid>() : FindAll<Grid>(wg).Where(x => (x.Tag as string) == "range").ToList();
                Check(bars.Count == 4 && bars.All(b => b.ActualWidth >= 120), "the temperature bars keep room beside the wind (" + string.Join(",", bars.Select(b => Math.Round(b.ActualWidth))) + " px)");
                var mw = CannedWeather(false); mw.Wx = ww; mw.Imperial = false;
                var mp = new PanelBuilder(WeatherPanel.Width);
                WeatherPanel.Build(mp, mw);
                Check(FindAll<TextBlock>(mp.Root).Any(t => t.Text == "45° to 70°  ·  wind in km/h"), "metric: wind in km/h");
                Check(FindAll<TextBlock>(tp.Root).Any(t => t.Text == "30° to 80°"), "no wind in the forecast: the heading doesn't mention it");

                var empty = new PanelBuilder(WeatherPanel.Width);
                NoThrow("pop-up with no hourly data at all", delegate { WeatherPanel.Build(empty, CannedWeather(true)); WeatherPanel.Build(new PanelBuilder(500), new WxState()); });

                // a working radar (fake server): 13 frames
                RadarCache.Clear();
                byte[] png = TinyPng();
                var sbf = new StringBuilder("{'host': 'https://tilecache.rainviewer.com', 'radar': {'past': [");
                for (int k = 0; k < 13; k++) sbf.Append(k > 0 ? "," : "").Append("{'time': " + (1794700000 + k * 600) + ", 'path': '/v2/radar/f" + k + "'}");
                sbf.Append("]}}");
                string framesJson = sbf.ToString().Replace("'", "\"");
                int fetches = 0;
                RadarCache.FetchHook = delegate(string url)
                {
                    System.Threading.Interlocked.Increment(ref fetches);
                    if (url.Contains("weather-maps.json")) return Encoding.UTF8.GetBytes(framesJson);
                    if (url.Contains("/v2/radar/f5/")) return Encoding.UTF8.GetBytes("<html>not an image</html>");   // one broken frame
                    return png;
                };
                RadarView.ForgetLive();   // an earlier test's paused radar isn't on screen any more
                var live = new RadarView(39.799, -89.644, 500, 270);
                for (int t = 0; t < 200 && !live.Ready; t++) Pump(50);
                Check(live.Ready && live.FrameCount == 13 && live.CurrentFrame == 12, "13 frames loaded, starting on the newest (" + live.FrameCount + ", at " + live.CurrentFrame + ")");
                Check(RadarCache.CachedCount > 0 && RadarCache.CachedCount <= 2 * 6 + 13 * 6, "tiles cached (" + RadarCache.CachedCount + ")");
                live.Stop();
                for (int k = 0; k < RadarView.HoldFrames; k++) live.Advance();
                Check(live.CurrentFrame == 12, "lingers on 'Live' for a moment");
                live.Advance();
                Check(live.CurrentFrame == 0, "…then loops back to the oldest");
                for (int k = 0; k < 12; k++) live.Advance();
                Check(live.CurrentFrame == 12, "plays through every frame, the broken one included");
                live.Pause(true);
                for (int k = 0; k < 10; k++) live.Advance();
                Check(live.CurrentFrame == 12, "paused: stays put");
                live.Pause(false);
                for (int k = 0; k <= RadarView.HoldFrames; k++) live.Advance();
                Check(live.CurrentFrame == 0, "unpaused: plays again");
                int before = fetches;
                var again = new RadarView(39.799, -89.644, 500, 270);
                for (int t = 0; t < 200 && !again.Ready; t++) Pump(50);
                again.Stop();
                Check(again.FrameCount == 13 && fetches - before <= 13, "re-opening the pop-up reuses what's downloaded (" + (fetches - before) + " new fetches, only the broken tiles)");
                again.Pause(true);
                var rebuilt = new RadarView(39.799, -89.644, 500, 270);
                var elsewhere = new RadarView(10, 10, 500, 270);
                Check(rebuilt.Paused && !elsewhere.Paused, "the pop-up rebuilt with new data keeps a paused radar paused (a different place doesn't inherit it)");
                rebuilt.Stop(); elsewhere.Stop();
                {
                    // hours of radar refreshes: the oldest tiles go, a team logo still on screen stays
                    RadarCache.Clear();
                    var tinyTile = TinyPng();
                    RadarCache.FetchHook = delegate(string url) { return tinyTile; };
                    RadarCache.Image("https://example.invalid/logo.png");
                    for (int i = 0; i < 400; i++)
                    {
                        RadarCache.Image("https://example.invalid/tile/" + i + ".png");
                        if (i % 50 == 0) RadarCache.Peek("https://example.invalid/logo.png");   // the scoreboard drawing it
                    }
                    Check(RadarCache.CachedCount == RadarCache.MaxImages && RadarCache.Peek("https://example.invalid/logo.png") != null
                          && RadarCache.Peek("https://example.invalid/tile/0.png") == null && RadarCache.Peek("https://example.invalid/tile/399.png") != null,
                          "image cache: at most " + RadarCache.MaxImages + " kept (about " + RadarCache.MaxImages / 4 + " MB of tiles), oldest dropped first, a logo in use kept");
                }
            }
            finally { RadarCache.FetchHook = orig; RadarCache.Clear(); }

            if (!LiveTests) { Lines.Add("  (radar: the real servers skipped: " + LiveNote + ")"); return; }
            Group("radar: the real servers (one tile each)");
            var real = RadarCache.Frames();
            Check(real.Count >= 5, "RainViewer lists recent frames (" + real.Count + (real.Count > 0 ? ", newest " + real[real.Count - 1].Time.ToString("h:mm tt", CultureInfo.InvariantCulture) : "") + ")");
            if (real.Count > 0) Check(RadarCache.Image(RadarMath.RadarTile(real[real.Count - 1], 7, 29, 52)) != null, "a radar tile downloads and decodes");
            Check(RadarCache.Image(RadarMath.BaseTile(7, 29, 52)) != null && RadarCache.Image(RadarMath.LabelTile(7, 29, 52)) != null, "the base map and its labels download and decode");
            RadarCache.Clear();
        }

        /// <summary>One made-up ESPN scoreboard event (single-quoted JSON).</summary>
        /// <summary>How many periods the made-up games have scored in (2 unless a test wants a long game).</summary>
        public static int SportsPeriods = 2;
        public static string SportsEvent(string id, string state, string detail, string away, string awayScore, string home, string homeScore, DateTime startUtc, string situation = null, string extraTeam = "")
        {
            string start = startUtc.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) + "Z";
            Func<string, string, string, string, string> team = (abbr, score, ha, tid) =>
                "{'homeAway': '" + ha + "', 'score': '" + score + "', 'curatedRank': {'current': " + (abbr == "TEX" ? "6" : "99") + "}, 'records': [{'summary': '7-2'}],"
                + "'linescores': [" + string.Join(", ", Enumerable.Range(0, SportsPeriods).Select(i => i == 0 ? "{'value': 7}" : "{'value': 3}").ToArray()) + "],"
                + "'team': {'id': '" + tid + "', 'abbreviation': '" + abbr + "', 'displayName': '" + abbr + " Team', 'shortDisplayName': '" + abbr + "', 'color': '0a2240',"
                + "'logo': 'https://a.espncdn.com/i/teamlogos/ncaa/500/" + tid + ".png'" + extraTeam + "}}";
            int hid = 100 + Math.Abs(home.GetHashCode() % 800), aid = 100 + Math.Abs(away.GetHashCode() % 800) + 1000;
            return "{'id': '" + id + "', 'name': '" + away + " at " + home + "', 'date': '" + start + "',"
                + "'status': {'period': 2, 'type': {'state': '" + state + "', 'shortDetail': '" + detail + "', 'detail': '" + detail + " long'}},"
                + "'links': [{'rel': ['live', 'desktop', 'event'], 'href': 'https://www.espn.com/college-football/game?gameId=" + id + "'}],"
                + "'competitions': [{'broadcasts': [{'names': ['ABC']}], 'venue': {'fullName': 'Memorial Stadium'}, 'situation': " + (situation ?? "null") + ","
                + "'competitors': [" + team(home, homeScore, "home", hid.ToString(CultureInfo.InvariantCulture)) + ", " + team(away, awayScore, "away", aid.ToString(CultureInfo.InvariantCulture)) + "]}]}";
        }

        public static object SportsBoard(params string[] events) { return J.Parse("{'events': [" + string.Join(",", events) + "]}"); }

        /// <summary>Tests never contact other people's servers unless asked: set TASKBARWIDGETS_LIVE=1 for the few "real server" checks.</summary>
        static bool LiveTests { get { return Environment.GetEnvironmentVariable("TASKBARWIDGETS_LIVE") == "1"; } }
        const string LiveNote = "set TASKBARWIDGETS_LIVE=1 to run the checks against the real servers";

        [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetOEMCP")] static extern uint GetOEMCPForTest();

        static void TestSports()
        {
            var origImg = RadarCache.FetchHook;
            RadarCache.FetchHook = delegate(string url) { return null; };   // no logo downloads in tests
            try { TestSportsInner(); }
            finally { RadarCache.FetchHook = origImg; RadarCache.Clear(); }
        }

        static void TestSportsInner()
        {
            DateTime nowUtc = new DateTime(2026, 11, 15, 1, 0, 0, DateTimeKind.Utc);
            DateTime nowLocal = nowUtc.ToLocalTime();
            string footballSit = "{'downDistanceText': '3rd & 4 at UK 8', 'possession': '__POS__', 'isRedZone': true,"
                + "'lastPlay': {'text': 'Pass complete\\u0007 to the 8', 'probability': {'homeWinPercentage': 0.66}}}";

            Group("sports: reading ESPN scoreboards");
            var board = SportsBoard(
                SportsEvent("401", "in", "3:20 - 2nd", "TEX", "10", "LSU", "14", nowUtc.AddHours(-1), footballSit),
                SportsEvent("402", "pre", "7:30 PM", "UK", "0", "FLA", "0", nowUtc.AddHours(2)),
                SportsEvent("403", "post", "Final/OT", "BAMA", "21", "VAN", "24", nowUtc.AddHours(-4)),
                SportsEvent("403", "post", "Duplicate", "X", "1", "Y", "2", nowUtc),
                "null", "7", "{'id': 'abc'}", "{'id': '999', 'competitions': [{'competitors': [{}]}]}",
                "{'id': '998', 'competitions': [{'competitors': [{}, {}, {}]}]}");
            var games = SportsLogic.Parse(board, "ncaaf");
            Check(games.Count == 3, "good games read; duplicates, bad ids and odd team counts skipped (" + games.Count + ")");
            Check(games.Select(g => g.Id).SequenceEqual(new[] { "401", "402", "403" }), "live first, then upcoming, then finished");
            var tex = games[0];
            Check(tex.Live && tex.Away.Abbr == "TEX" && tex.Home.Abbr == "LSU" && tex.Away.Score == "10" && tex.Home.Score == "14" && tex.Home.Home && !tex.Away.Home, "teams, scores, home and away");
            Check(tex.Away.Rank == 6 && tex.Home.Rank == null && tex.Away.Record == "7-2" && tex.Away.Lines.SequenceEqual(new[] { "7", "3" }), "rank (99 = unranked), record, line score");
            Check(tex.Away.Logo != null && tex.Away.Logo.StartsWith("https://a.espncdn.com/combiner/i?img=/i/teamlogos/ncaa/500/") && tex.Away.Logo.EndsWith("&w=64&h=64"), "logos fetched small, from ESPN's resizer");
            Check(tex.Url == "https://www.espn.com/college-football/game?gameId=401" && tex.Broadcast == "ABC" && tex.Venue == "Memorial Stadium", "game link, TV, venue");
            Check(tex.Situation == "3rd & 4 at UK 8" && tex.RedZone && tex.HomeWin == 0.66 && tex.LastPlay == "Pass complete to the 8", "down & distance, red zone, win chance; control characters stripped from the last play");
            Check(tex.Start == nowUtc.AddHours(-1).ToLocalTime() && tex.Start.Kind == DateTimeKind.Local, "start time in your time zone");
            Check(games[1].Situation == null && games[1].HomeWin == null, "no situation for games that aren't live");

            var odd = SportsLogic.Parse(SportsBoard(SportsEvent("501", "weird", "", "A\\u0000B", "abc", "C", "-1", nowUtc,
                "{'balls': 9, 'strikes': -1, 'outs': 2}").Replace("2026-", "garbage-").Replace("https://a.espncdn.com/i/teamlogos/ncaa/500/", "https://evil.example.com/")
                .Replace("https://www.espn.com/", "javascript:alert(1)//").Replace("0a2240", "zzz")), "ncaaf");
            Check(odd.Count == 1 && odd[0].Pre && odd[0].Start == DateTime.MinValue && odd[0].Away.Score == "" && odd[0].Home.Score == ""
                  && odd[0].Away.Logo == null && odd[0].Url == null && odd[0].Away.Color == null && odd[0].Away.Abbr == "A B",
                  "unknown state, bad date / scores / colour, off-site logo and link: all made safe, nothing crashes");
            Check(SportsLogic.Parse(null, "ncaaf").Count == 0 && SportsLogic.Parse(J.Parse("{'events': 5}"), "ncaaf").Count == 0 && SportsLogic.Parse(board, "nope").Count == 0,
                  "no reply / wrong shape / unknown league: nothing");
            {
                var bowl = SportsLogic.Parse(SportsBoard(SportsEvent("701", "pre", "Dec 31", "AWAY", "", "HOME", "", nowUtc.AddDays(2)).Replace("'competitions': [{", "'competitions': [{'neutralSite': true, ")), "ncaaf");
                var ppd = SportsLogic.Parse(SportsBoard(SportsEvent("702", "post", "Postponed", "AA", "0", "HH", "0", nowUtc).Replace("'state': 'post'", "'state': 'post', 'completed': false")), "ncaaf");
                var fin = SportsLogic.Parse(SportsBoard(SportsEvent("703", "post", "Final", "AA", "0", "HH", "0", nowUtc).Replace("'state': 'post'", "'state': 'post', 'completed': true")), "ncaaf");
                Check(bowl.Count == 1 && bowl[0].Neutral && !games[0].Neutral, "bowl game at a neutral site is marked (shown as 'vs', not '@')");
                var susp = SportsLogic.Parse(SportsBoard(SportsEvent("704", "post", "Suspended", "AA", "3", "HH", "2", nowUtc).Replace("'state': 'post'", "'state': 'post', 'completed': false")), "ncaaf");
                Check(ppd.Count == 1 && ppd[0].Called && fin.Count == 1 && !fin[0].Called && !games[2].Called && susp.Count == 1 && !susp[0].Called, "postponed / cancelled: no '0 – 0' score; a real 0–0 final keeps its score");
            }
            {
                var many = Enumerable.Range(0, 120).Select(i => new SportsGame { Id = "L" + i, League = "ncaaf", State = "in" }).ToList();
                many[90].Away.Rank = 3; many[100].Home.Rank = 12;
                var pick = SportsLogic.PickLive(many, new Dictionary<string, DateTime> { { many[110].Key, DateTime.Now } }, 40);
                Check(pick.Count == 40 && pick[0] == many[110] && pick[1] == many[90] && pick[2] == many[100] && SportsLogic.PickLive(many.Take(5).ToList(), null, 40).Count == 5,
                      "120 live games: the pop-up lists 40 (tracked first, then ranked), not 240 logos");
            }
            Check(SportsLogic.IsNewScore("14", "17") && SportsLogic.IsNewScore("0", "2") && !SportsLogic.IsNewScore("", "21") && !SportsLogic.IsNewScore("17", "14")
                  && !SportsLogic.IsNewScore("17", "17") && !SportsLogic.IsNewScore("3", ""), "score flash: only when a score goes up (not after a blank reading or a correction)");
            {
                // home team (LSU) has the ball at its own 30: whichever way the yardLine number is meant, the words decide
                var fb = new SportsGame { League = "ncaaf", State = "in", YardLine = 30, Down = 1, Distance = 10, Situation = "1st & 10 at LSU 30" };
                fb.Home.Abbr = "LSU"; fb.Home.Id = "99"; fb.Away.Abbr = "TEX"; fb.Away.Id = "251"; fb.Possession = "99";
                var fi = SportsLogic.Field(fb);
                fb.YardLine = 70;   // the other reading of the number
                var fi2 = SportsLogic.Field(fb);
                fb.Situation = "2nd & 3 at 50";
                Check(fi != null && Math.Abs(fi.Ball - 0.70) < 1e-9 && Math.Abs(fi2.Ball - 0.70) < 1e-9 && Math.Abs(fi.FirstDown.Value - 0.60) < 1e-9 && SportsLogic.SpotFromText(fb) == 50,
                      "football: the ball is drawn where ESPN's words say ('at LSU 30' = LSU's own 30), not mirrored");
            }
            var noSides = SportsLogic.Parse(SportsBoard(SportsEvent("601", "in", "1st", "AA", "1", "HH", "2", nowUtc).Replace("'homeAway': 'home', ", "").Replace("'homeAway': 'away', ", "")), "ncaaf");
            Check(noSides.Count == 1 && noSides[0].Home.Abbr == "HH" && noSides[0].Away.Abbr == "AA", "no home/away marked: ESPN's order (home first) is used");
            Check(SportsLogic.Logo("https://a.espncdn.com/i/teamlogos/ncaa/500/../../x.png") == null && SportsLogic.Logo("https://a.espncdn.com/i/teamlogos/nba/500/scoreboard/no.png") != null
                  && SportsLogic.Logo("http://a.espncdn.com/i/teamlogos/a.png") == null && SportsLogic.Logo("https://a.espncdn.com/i/teamlogos/a.png?x=1") == null, "logo addresses checked (no path tricks, https only)");
            Check(SportsLogic.SafeUrl("https://www.espn.com/nba/game?gameId=1") != null && SportsLogic.SafeUrl("https://www.espn.com.evil.com/") == null && SportsLogic.SafeUrl("http://www.espn.com/") == null
                  && SportsLogic.SafeUrl("https://user@www.espn.com/") == null && SportsLogic.SafeUrl("file:///c:/x") == null && SportsLogic.SafeUrl("https://www.espn.com:8080/") == null && SportsLogic.SafeUrl(null) == null,
                  "only plain https ESPN links are ever opened");
            string longName = new string('x', 500);
            Check(SportsLogic.Clean(longName, 60).Length == 60 && SportsLogic.Clean("  a \n\t b  ", 60) == "a b" && SportsLogic.Clean("", 5) == null && SportsLogic.Clean(null, 5) == null, "text tidied and length-limited");

            Group("sports: wording");
            Func<string, string, SportsGame> mk = (stt, det) => new SportsGame { Id = "1", League = "nfl", State = stt, Detail = det, Start = nowLocal.AddHours(1) };
            Check(SportsLogic.Status(mk("in", "3:20 - 2nd"), nowLocal) == "2ND 3:20" && SportsLogic.Status(mk("in", "Halftime"), nowLocal) == "HALF"
                  && SportsLogic.Status(mk("in", "Top 5th"), nowLocal) == "TOP 5TH" && SportsLogic.Status(mk("in", "67'"), nowLocal) == "67'" && SportsLogic.Status(mk("in", ""), nowLocal) == "LIVE",
                  "live: period then clock (2ND 3:20), HALF, TOP 5TH, 67'");
            Check(SportsLogic.Status(mk("post", "Final/OT"), nowLocal) == "FINAL/OT" && SportsLogic.Status(mk("post", ""), nowLocal) == "FINAL", "finished: FINAL/OT");
            Func<SportsGame, string> parts = g => { string t1, t2; SportsLogic.StatusParts(g, nowLocal, out t1, out t2); return t1 + "|" + t2; };
            Check(parts(mk("in", "6:16 - 4th")) == "6:16|4TH" && parts(mk("in", "Halftime")) == "HALF|LIVE" && parts(mk("in", "Top 5th")) == "TOP 5TH|LIVE" && parts(mk("in", "")) == "LIVE|",
                  "bar status as clock over period (6:16 / 4TH), HALF / LIVE");
            Check(parts(mk("post", "Final/OT")) == "FINAL|OT" && parts(mk("post", "FT")) == "FT|" && parts(mk("post", "")) == "FINAL|", "…FINAL over OT");
            var p830 = mk("pre", ""); p830.Start = nowLocal.Date.AddDays(1).AddHours(8).AddMinutes(30);
            var p7 = mk("pre", ""); p7.Start = nowLocal.Date.AddHours(19);
            var pFar = mk("pre", ""); pFar.Start = nowLocal.Date.AddDays(20).AddHours(12);
            var pTbd = mk("pre", "TBD"); pTbd.Start = DateTime.MinValue;
            Check(parts(p830) == "8:30a|TMRW" && parts(p7) == "7p|TODAY" && parts(pFar).StartsWith("12p|") && parts(pFar).Contains("/") && parts(pTbd) == "TBD|",
                  "…start time over the day: 8:30a / TMRW, 7p / TODAY, a date, TBD (" + parts(p830) + ", " + parts(p7) + ")");
            var later = mk("pre", ""); later.Start = nowLocal.Date.AddHours(19).AddMinutes(30);
            var tmrw = mk("pre", ""); tmrw.Start = nowLocal.Date.AddDays(1).AddHours(13);
            var week = mk("pre", ""); week.Start = nowLocal.Date.AddDays(3).AddHours(13);
            var far = mk("pre", ""); far.Start = nowLocal.Date.AddDays(30).AddHours(13);
            var tbd = mk("pre", "TBD"); tbd.Start = DateTime.MinValue;
            Check(SportsLogic.StartText(later, nowLocal) == "7:30 PM" && SportsLogic.StartText(tmrw, nowLocal) == "Tmrw 1:00 PM" && SportsLogic.StartText(week, nowLocal).EndsWith(" 1:00 PM")
                  && SportsLogic.StartText(week, nowLocal).Length == 11 && SportsLogic.StartText(far, nowLocal).Contains("/") && SportsLogic.StartText(tbd, nowLocal) == "TBD",
                  "start times: today, Tmrw, weekday, date, TBD (" + SportsLogic.StartText(week, nowLocal) + ")");
            var nfl = SportsLeague.Find("nfl"); var ncaam = SportsLeague.Find("ncaam"); var nhl = SportsLeague.Find("nhl"); var mlb = SportsLeague.Find("mlb");
            Check(string.Join(" ", Enumerable.Range(0, 6).Select(i => SportsLogic.PeriodLabel(nfl, i))) == "1 2 3 4 OT 2OT" && SportsLogic.PeriodLabel(ncaam, 2) == "OT"
                  && SportsLogic.PeriodLabel(nhl, 3) == "OT" && SportsLogic.PeriodLabel(nhl, 4) == "SO" && SportsLogic.PeriodLabel(nhl, 4, false) == "2OT" && SportsLogic.PeriodLabel(nhl, 5, false) == "3OT" && SportsLogic.PeriodLabel(mlb, 9) == "10" && SportsLogic.PeriodLabel(null, 4) == "OT",
                  "line-score headings: quarters / halves / periods, OT, shootout, extra innings");
            var bb = mk("in", "Top 5th"); bb.Balls = 2; bb.Strikes = 1; bb.Outs = 1; bb.OnFirst = true; bb.OnThird = true;
            var bb2 = mk("in", "Top 5th"); bb2.Outs = 2; bb2.OnFirst = bb2.OnSecond = bb2.OnThird = true;
            Check(SportsLogic.Count(bb) == "2-1  ·  1 out  ·  on 1st & 3rd" && SportsLogic.Count(bb2) == "0-0  ·  2 outs  ·  bases loaded" && SportsLogic.Count(mk("in", "")) == null, "baseball count, outs and runners");
            var navy = SportsLogic.Visible(Color.FromRgb(0x0a, 0x22, 0x40), Colors.Gray);
            Check(navy.R > 0x40 && navy.B > 0x60 && SportsLogic.Visible(Color.FromRgb(0xff, 0xb5, 0x47), Colors.Gray) == Color.FromRgb(0xff, 0xb5, 0x47) && SportsLogic.Visible(null, Colors.Gray) == Colors.Gray,
                  "very dark team colours are lightened for the dark pop-up");

            Group("sports: what goes on the taskbar");
            var st = new SportsState();
            st.Games["ncaaf"] = games;
            var finalSeen = new Dictionary<string, DateTime>();
            var shown = SportsTracking.Shown(st, new[] { "ncaaf:401", "ncaaf:402" }, new string[0], finalSeen, nowUtc);
            Check(shown.Select(g => g.Id).SequenceEqual(new[] { "401", "402" }), "the games you track, live first");
            Check(SportsTracking.Shown(st, new string[0], new string[0], finalSeen, nowUtc).Count == 0 && SportsTracking.Shown(null, null, null, null, nowUtc).Count == 0, "nothing tracked: nothing (no crash with no data)");
            finalSeen["ncaaf:403"] = nowUtc.AddMinutes(-30);
            Check(SportsTracking.Shown(st, new[] { "ncaaf:403" }, null, finalSeen, nowUtc).Count == 1, "a tracked game that just finished stays a while");
            finalSeen["ncaaf:403"] = nowUtc.AddMinutes(-95);
            Check(SportsTracking.Shown(st, new[] { "ncaaf:403" }, null, finalSeen, nowUtc).Count == 0, "…and drops off 90 minutes after the end");
            string texKey = "ncaaf:" + games[0].Away.Id, ukKey = "ncaaf:" + games[1].Away.Id;
            Check(SportsTracking.Shown(st, null, new[] { texKey }, finalSeen, nowUtc).Select(g => g.Id).SequenceEqual(new[] { "401" }), "a followed team's live game appears by itself");
            Check(SportsTracking.Shown(st, null, new[] { ukKey }, finalSeen, nowUtc).Count == 0 && SportsTracking.Shown(st, null, new[] { ukKey }, finalSeen, nowUtc.AddMinutes(75)).Count == 1,
                  "a followed team's next game appears an hour before kick-off, not earlier");
            var tracked = new Dictionary<string, DateTime> { { "ncaaf:403", nowUtc.AddHours(-5) }, { "ncaaf:401", nowUtc.AddHours(-1) }, { "ncaaf:777", nowUtc.AddHours(-40) }, { "ncaaf:778", nowUtc.AddHours(-1) }, { "zzz:1", nowUtc } };
            var exp = SportsTracking.Expired(st, tracked, finalSeen, nowUtc);
            Check(exp.Contains("ncaaf:403") && exp.Contains("ncaaf:777") && exp.Contains("zzz:1") && !exp.Contains("ncaaf:401") && !exp.Contains("ncaaf:778"),
                  "tracking forgotten for games long over, long gone, or in unknown leagues (" + string.Join(",", exp) + ")");
            st.Errors["ncaaf"] = "couldn't reach ESPN";
            Check(!SportsTracking.Expired(st, tracked, finalSeen, nowUtc).Contains("ncaaf:777"), "…but not while that league can't be read");

            Group("sports: fetching and settings");
            var cfg = new Config(null);
            var src = new SportsSource(cfg);
            DateTime clock = nowUtc;
            src.UtcNow = () => clock;
            var fetched = new List<string>();
            var boards = new Dictionary<string, object>();
            boards["ncaaf"] = board;
            src.FetchHook = league =>
            {
                lock (fetched) fetched.Add(league);
                object b;
                if (league == "nhl") throw new System.Net.WebException("offline");
                if (league == "mlb") return J.Parse("{'oops': true}");
                return boards.TryGetValue(league, out b) ? b : J.Parse("{'events': []}");
            };
            Check(src.Leagues.SequenceEqual(SportsLeague.All.Where(l => l.OnByDefault).Select(l => l.Key)), "default leagues: " + string.Join(", ", src.Leagues));
            src.SetLeague("wnba", true); src.SetLeague("nope", true); src.SetLeague("mls", false);
            Check(src.Leagues.Contains("wnba") && !src.Leagues.Contains("mls") && !src.Leagues.Contains("nope"), "leagues switched on / off (unknown ones ignored)");
            src.SetLeague("wnba", false); src.SetLeague("mls", true);
            Check(src.EnsureFresh() && fetched.Count == src.Leagues.Count, "first read: every league switched on (" + fetched.Count + ")");
            Check(src.State.Games["ncaaf"].Count == 3 && src.State.Errors.ContainsKey("nhl") && src.State.Errors.ContainsKey("mlb") && !src.State.Games.ContainsKey("nhl"),
                  "an unreachable league and a malformed reply are noted, the rest still show");
            fetched.Clear();
            Check(!src.EnsureFresh() && fetched.Count == 0, "straight away again: nothing re-read");
            src.Track("ncaaf:401", true);
            src.Track("bad key", true); src.Track("ncaaf:12a", true);
            Check(src.IsTracked("ncaaf:401") && src.Tracked.Count == 1, "tracking a game (bad keys refused)");
            fetched.Clear();
            src.EnsureFresh();
            Check(fetched.SequenceEqual(new[] { "ncaaf" }), "tracking a game re-reads its league at once");
            clock = clock.AddSeconds(SportsSource.HotSeconds + 1); fetched.Clear();
            src.EnsureFresh();
            Check(fetched.SequenceEqual(new[] { "ncaaf" }), "a tracked live game's league is re-read every " + SportsSource.HotSeconds + " s; quiet leagues aren't (" + string.Join(",", fetched) + ")");
            clock = clock.AddSeconds(31); fetched.Clear();
            src.EnsureFresh();
            Check(fetched.Contains("nhl") && fetched.Contains("mlb") && !fetched.Contains("nba"), "failed leagues retried after 30 s");
            clock = clock.AddSeconds(31); fetched.Clear();
            src.EnsureFresh();
            Check(!fetched.Contains("nhl"), "…then less often while they keep failing");
            clock = clock.AddSeconds(SportsSource.IdleSeconds); fetched.Clear();
            src.EnsureFresh();
            Check(fetched.Contains("nba") && fetched.Contains("nhl"), "quiet leagues re-read every " + SportsSource.IdleSeconds / 60 + " minutes");

            // a score changes
            boards["ncaaf"] = SportsBoard(SportsEvent("401", "in", "1:02 - 2nd", "TEX", "17", "LSU", "14", nowUtc.AddHours(-1), footballSit),
                                          SportsEvent("402", "pre", "7:30 PM", "UK", "0", "FLA", "0", nowUtc.AddHours(2)),
                                          SportsEvent("403", "post", "Final/OT", "BAMA", "21", "VAN", "24", nowUtc.AddHours(-4)));
            clock = clock.AddSeconds(SportsSource.HotSeconds + 1);
            Check(src.EnsureFresh(), "new score: reported as a change");
            var g401 = src.State.Find("ncaaf:401");
            Check(src.JustScored(g401, g401.Away, 30) && !src.JustScored(g401, g401.Home, 30), "the team that scored is flagged (for the taskbar flash)");
            clock = clock.AddSeconds(31);
            Check(!src.JustScored(g401, g401.Away, 30), "…for 30 seconds");
            // it finishes
            boards["ncaaf"] = SportsBoard(SportsEvent("401", "post", "Final", "TEX", "17", "LSU", "14", nowUtc.AddHours(-1)),
                                          SportsEvent("403", "post", "Final/OT", "BAMA", "21", "VAN", "24", nowUtc.AddHours(-4)));
            DateTime ended = clock;
            src.EnsureFresh();
            Check(src.Shown().Any(g => g.Id == "401"), "finished: still on the taskbar for now");
            clock = ended.AddMinutes(89); src.Invalidate(); src.EnsureFresh();
            Check(src.Shown().Any(g => g.Id == "401") && src.IsTracked("ncaaf:401"), "…89 minutes later: still there");
            clock = ended.AddMinutes(91); src.Invalidate(); src.EnsureFresh();
            Check(!src.Shown().Any(g => g.Id == "401") && !src.IsTracked("ncaaf:401"), "…91 minutes later: gone and no longer tracked");
            for (int i = 0; i < 20; i++) { clock = clock.AddSeconds(1); src.Track("ncaaf:" + (9000 + i), true); }
            Check(src.Tracked.Count == SportsTracking.MaxTracked && src.IsTracked("ncaaf:9019") && !src.IsTracked("ncaaf:9000"), "at most " + SportsTracking.MaxTracked + " tracked; the oldest go first");
            src.UntrackAll();
            Check(src.Tracked.Count == 0, "stop tracking all");
            Check(src.Teams.Count == 0 && SportsSource.DefaultTeams.Length == 0, "no teams followed until you pick some");
            var lsu = src.State.Find("ncaaf:401").Home;
            cfg.Set("settings", "sports", "teams", new List<object> { "ncaaf:" + lsu.Id });
            Check(src.TeamName("ncaaf:" + lsu.Id) == "ncaaf:" + lsu.Id && src.IsFavorite("ncaaf", lsu) && !src.IsFavorite("nba", lsu), "a team followed by id only, in that league only…");
            clock = clock.AddHours(1); src.EnsureFresh();
            Check(src.TeamName("ncaaf:" + lsu.Id) == "LSU Team", "…gets its name from the next scoreboard (" + src.TeamName("ncaaf:" + lsu.Id) + ")");
            src.RemoveFavorite("ncaaf:" + lsu.Id);
            Check(src.Teams.Count == 0, "unfollowing it sticks");
            src.SetFavorite("ncaaf", lsu, true); src.SetFavorite("nope", lsu, true); src.SetFavorite("ncaaf", new SportsTeam(), true);
            Check(src.Teams.SequenceEqual(new[] { "ncaaf:" + lsu.Id }) && src.TeamName("ncaaf:" + lsu.Id) == "LSU Team" && src.IsFavorite("ncaaf", lsu), "following a team (with its name for the menu)");
            src.RemoveFavorite("ncaaf:" + lsu.Id);
            Check(src.Teams.Count == 0 && !src.IsFavorite("ncaaf", lsu), "…and stopping");
            src.Track("nhl:55", true);
            src.SetLeague("nhl", false);
            clock = clock.AddHours(1); fetched.Clear(); src.EnsureFresh();
            Check(fetched.Contains("nhl"), "a tracked game's league is still read when that league is switched off");
            src.UntrackAll(); src.SetLeague("nba", false);
            clock = clock.AddHours(1); src.EnsureFresh();
            Check(!src.State.Games.ContainsKey("nba"), "a league switched off drops out of the list");
            cfg.Set("settings", "sports", "tracked", "garbage"); cfg.Set("settings", "sports", "teams", 5); cfg.Set("settings", "sports", "leagues", new List<object> { 1, null, "nfl", "nfl" });
            Check(src.Tracked.Count == 0 && src.Teams.Count == 0 && src.Leagues.SequenceEqual(new[] { "nfl" }), "a mangled config is read safely");

            Group("sports: the taskbar item");
            var sw = new SportsGames();
            var hs = NewHost(sw);
            var ss = SportsSource.For(hs);
            ss.UtcNow = () => nowUtc;
            // a followed team plays in made-up games below only when a test wants it to
            var favGame = SportsLogic.Parse(SportsBoard(SportsEvent("901", "in", "2:00 - 1st", "OPP", "3", "FAV", "7", nowUtc)), "ncaaf")[0];
            favGame.Home.Id = "9245";
            hs.Config.Set("settings", "sports", "teams", new List<object> { "ncaaf:9245" });
            var favState = new SportsState(); favState.Games["ncaaf"] = new List<SportsGame> { favGame };
            ss.SetTestState(favState); hs.UpdateNow(sw);
            Check(FindAll<StackPanel>(sw.View).Any(p => (p.Tag as string) == "bar:ncaaf:901"), "a live game of a followed team is on the bar without tracking anything");
            hs.Config.Set("settings", "sports", "teams", new List<object>());
            var state = new SportsState();
            state.Games["ncaaf"] = SportsLogic.Parse(board, "ncaaf");
            ss.SetTestState(state);
            hs.UpdateNow(sw);
            Func<List<string>> barTexts = () => FindAll<TextBlock>(sw.View).Select(t => t.Text).ToList();
            Check(barTexts().Contains("1") && barTexts().Contains("LIVE GAME"), "nothing tracked: how many games are live (" + string.Join(" ", barTexts()) + ")");
            var quiet = new SportsState(); quiet.Games["ncaaf"] = state.Games["ncaaf"].Where(g => !g.Live).ToList();
            ss.SetTestState(quiet); hs.UpdateNow(sw);
            Check(barTexts().Contains("NEXT GAME"), "no live games: when the next one starts (" + string.Join(" ", barTexts()) + ")");
            var none = new SportsState(); ss.SetTestState(none); hs.UpdateNow(sw);
            Check(barTexts().Contains("NO GAMES"), "no games at all: says so");
            ss.SetTestState(state);
            ss.Track("ncaaf:401", true); ss.Track("ncaaf:402", true);
            hs.UpdateNow(sw);
            var items = FindAll<StackPanel>(sw.View).Where(p => (p.Tag as string ?? "").StartsWith("bar:")).ToList();
            Check(items.Count == 2 && (string)items[0].Tag == "bar:ncaaf:401", "tracked games on the bar, live first");
            string t402, d402; SportsLogic.StatusParts(state.Find("ncaaf:402"), nowLocal, out t402, out d402);
            var tb = FindAll<TextBlock>(items[0]).Select(t => t.Text).ToList();
            Check(tb.SequenceEqual(new[] { "● 2ND 3:20", "–", "10", "TEX", "14", "LSU" }), "scores over team names, with '● 2ND 3:20' under the whole game (" + string.Join(" ", tb) + ")");
            var away = FindAll<StackPanel>(items[0]).First(p => (p.Tag as string) == "away");
            Check(((TextBlock)away.Children[0]).Text == "10" && ((TextBlock)away.Children[1]).Text == "TEX" && ((TextBlock)away.Children[0]).FontSize > ((TextBlock)away.Children[1]).FontSize,
                  "…the score is the big line, the name the small one under it");
            var liveStatus = FindAll<TextBlock>(items[0]).First(t => (t.Tag as string) == "status");
            Check(liveStatus.Foreground == Theme.Danger && items[0].Children.IndexOf(liveStatus) == items[0].Children.Count - 1 && items[0].Orientation == Orientation.Vertical,
                  "…the status is the bottom line, in red while live");
            var pre = FindAll<TextBlock>(items[1]).Select(t => t.Text).ToList();
            string s402 = SportsLogic.Status(state.Find("ncaaf:402"), nowLocal);
            Check(pre.SequenceEqual(new[] { s402, "@", "UK", "7-2", "FLA", "7-2" }) && FindAll<TextBlock>(items[1]).First(t => (t.Tag as string) == "status").Foreground == Theme.Dim,
                  "before kick-off: names over records, start time underneath in grey (" + string.Join(" ", pre) + ")");
            Check(FindAll<TextBlock>(items[0]).First(t => t.Text == "TEX").Foreground == Theme.Dim && FindAll<TextBlock>(items[0]).First(t => t.Text == "LSU").Foreground == Theme.Fg, "the team that's behind is dimmed");
            for (int i = 0; i < 4; i++) { var extra = SportsLogic.Parse(SportsBoard(SportsEvent((700 + i).ToString(), "in", "1st", "A" + i, "0", "B" + i, "0", nowUtc)), "nba"); state.Games["nba"] = (state.Games.ContainsKey("nba") ? state.Games["nba"] : new List<SportsGame>()).Concat(extra).ToList(); ss.Track("nba:" + (700 + i), true); }
            ss.SetTestState(state); hs.UpdateNow(sw);
            Check(FindAll<StackPanel>(sw.View).Count(p => (p.Tag as string ?? "").StartsWith("bar:")) == SportsTracking.MaxOnBar && barTexts().Contains("+3"), "more than " + SportsTracking.MaxOnBar + ": the rest as '+3'");
            foreach (var k in ss.Tracked.Keys.ToList()) ss.Track(k, false);
            ss.Track("ncaaf:401", true);
            var scoredState = new SportsState(); scoredState.Games["ncaaf"] = SportsLogic.Parse(SportsBoard(SportsEvent("401", "in", "1:02 - 2nd", "TEX", "17", "LSU", "14", nowUtc.AddHours(-1), footballSit)), "ncaaf");
            ss.SetTestState(scoredState); hs.UpdateNow(sw);
            Check(FindAll<TextBlock>(sw.View).Any(t => (t.Tag as string) == "flash" && t.Text == "17"), "a new score is highlighted on the bar");

            Group("sports: the pop-up");
            hs.TogglePanel(sw);
            var root = hs.LastPanelRoot;
            var card = FindAll<Border>(root).FirstOrDefault(b => (b.Tag as string) == "card:ncaaf:401");
            Check(card != null, "the tracked game gets a card");
            var cardTexts = FindAll<TextBlock>(card).Select(t => t.Text).ToList();
            Check(cardTexts.Any(t => t.StartsWith("3rd & 4 at UK 8") && t.Contains("red zone")) && cardTexts.Contains("Pass complete to the 8"), "card: down & distance, red zone, last play");
            Check(FindAll<StackPanel>(card).Any(p => (p.Tag as string) == "winbar") && cardTexts.Any(t => t.StartsWith("LSU 66%")), "card: chance to win");
            Check(cardTexts.Contains("OT") == false && cardTexts.Contains("1") && cardTexts.Contains("2") && cardTexts.Contains("T"), "card: line score by quarter");
            Check(FindAll<Border>(root).Any(b => (b.Tag as string) == "open:ncaaf:401"), "card: open on ESPN");
            var rows = FindAll<Border>(root).Where(b => (b.Tag as string ?? "").StartsWith("game:")).ToList();
            Check(rows.Count == 1, "every game listed below (" + rows.Count + ")");
            Action<FrameworkElement> click = el => el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            click(FindAll<Border>(root).First(b => (b.Tag as string) == "untrack:ncaaf:401"));
            Check(!ss.IsTracked("ncaaf:401") && FindAll<Border>(hs.LastPanelRoot).All(b => (b.Tag as string) != "card:ncaaf:401"), "✕ stops tracking; the pop-up updates");
            click(FindAll<Border>(hs.LastPanelRoot).First(b => (b.Tag as string) == "game:ncaaf:401"));
            Check(ss.IsTracked("ncaaf:401") && FindAll<Border>(hs.LastPanelRoot).Any(b => (b.Tag as string) == "card:ncaaf:401"), "clicking a game in the list tracks it");
            var stars = FindAll<Border>(hs.LastPanelRoot).Where(b => (b.Tag as string ?? "").StartsWith("fav:")).ToList();
            Check(stars.Count == 2, "☆ on both teams");
            click(stars[1]);
            click(FindAll<Border>(hs.LastPanelRoot).First(b => (b.Tag as string) == "untrack:ncaaf:401"));
            Check(ss.Teams.Count == 1 && FindAll<Border>(hs.LastPanelRoot).Any(b => (b.Tag as string) == "card:ncaaf:401"), "following a team: its live game stays on even when not tracked");
            Check(sw.MenuItems().Any(m => m.Checked == true && m.Label == "LSU Team") && sw.MenuItems().Count(m => m.Checked != null) == SportsLeague.All.Length + 1, "right-click: leagues to switch on / off, and your teams");
            ss.RemoveFavorite(ss.Teams[0]);
            hs.ClosePanel(false);
            ss.SetTestState(null); hs.UpdateNow(sw);
            hs.TogglePanel(sw);
            Check(FindAll<TextBlock>(hs.LastPanelRoot).Any(t => t.Text == "Loading scores…") && barTexts().Contains("SPORTS"), "before the first scores: 'Loading', no crash");
            hs.ClosePanel(false);
            var broken = new SportsState(); broken.Errors["nfl"] = "x"; broken.Errors["nba"] = "y";
            ss.SetTestState(broken); hs.UpdateNow(sw); hs.TogglePanel(sw);
            Check(FindAll<TextBlock>(hs.LastPanelRoot).Any(t => t.Text.StartsWith("Couldn't update NFL, NBA")), "leagues that couldn't be read are named");
            hs.ClosePanel(false);
            var bbState = new SportsState();
            bbState.Games["mlb"] = SportsLogic.Parse(SportsBoard(SportsEvent("801", "in", "Top 5th", "MIL", "4", "TB", "1", nowUtc,
                "{'balls': 2, 'strikes': 1, 'outs': 1, 'onFirst': true, 'onThird': true, 'lastPlay': {'text': 'Single to left'}}")), "mlb");
            ss.SetTestState(bbState); ss.Track("mlb:801", true); hs.UpdateNow(sw); hs.TogglePanel(sw);
            Check(FindAll<TextBlock>(hs.LastPanelRoot).Any(t => t.Text == "2-1  ·  1 out  ·  on 1st & 3rd"), "baseball card: count, outs, runners");
            {
                var b1 = SportsLogic.Parse(SportsBoard(SportsEvent("801", "in", "Top 5th", "MIL", "4", "TB", "1", nowUtc, "{'balls': 2, 'strikes': 1, 'outs': 1, 'onFirst': true}")), "mlb")[0];
                var b2 = SportsLogic.Parse(SportsBoard(SportsEvent("801", "in", "Top 5th", "MIL", "4", "TB", "1", nowUtc, "{'balls': 3, 'strikes': 1, 'outs': 1, 'onFirst': true}")), "mlb")[0];
                var b3 = SportsLogic.Parse(SportsBoard(SportsEvent("801", "in", "Top 5th", "MIL", "4", "TB", "1", nowUtc, "{'balls': 2, 'strikes': 1, 'outs': 1, 'onFirst': true, 'onSecond': true}")), "mlb")[0];
                Check(b1.Signature != b2.Signature && b1.Signature != b3.Signature, "a new ball, or a runner moving, counts as a change (the open pop-up redraws)");
            }
            hs.ClosePanel(false);
            var calledState = new SportsState();
            calledState.Games["ncaaf"] = SportsLogic.Parse(SportsBoard(SportsEvent("702", "post", "Postponed", "AA", "0", "HH", "0", nowUtc).Replace("'state': 'post'", "'state': 'post', 'completed': false")), "ncaaf");
            ss.SetTestState(calledState); ss.Track("ncaaf:702", true); hs.UpdateNow(sw); hs.TogglePanel(sw);
            var calledCard = FindAll<Border>(hs.LastPanelRoot).FirstOrDefault(b => (b.Tag as string) == "card:ncaaf:702");
            Check(calledCard != null && !FindAll<TextBlock>(calledCard).Any(t => t.Text == "0"), "a postponed game tracked in the pop-up shows no '0' scores");
            Check(Chrome.ScrollOf(hs.LastPanelRoot as FrameworkElement) != null && Chrome.ScrollOf(new Border()) == null && Chrome.ScrollOf(null) == null, "an open pop-up's scroll position can be kept when it refreshes");
            hs.ClosePanel(false);
            hs.Shutdown();

            if (!LiveTests) { Lines.Add("  (sports: ESPN skipped: " + LiveNote + ")"); return; }
            Group("sports: ESPN for real (one league)");
            object real = null;
            try { real = Http.GetJson(SportsLeague.Find("nba").Url, 20000); } catch (Exception e) { Lines.Add("  (network: " + e.Message + ")"); }
            var realGames = SportsLogic.Parse(real, "nba");
            Check(real != null && J.Get(real, "events") is System.Collections.IList, "ESPN's NBA scoreboard reads (" + realGames.Count + " games, " + realGames.Count(g => g.Live) + " live)");
            Check(realGames.All(g => g.Home.Abbr.Length > 0 && g.Away.Abbr.Length > 0 && (g.Url == null || g.Url.StartsWith("https://www.espn.com/"))), "…every game has both teams and a safe link");
            var withLogo = realGames.FirstOrDefault(g => g.Home.Logo != null);
            if (withLogo != null)
            {
                RadarCache.FetchHook = null;
                Check(RadarCache.Image(withLogo.Home.Logo) != null, "a team logo downloads and decodes");
                RadarCache.FetchHook = delegate(string url) { return null; };
            }
        }

        static string dir_;

        static void TestUpdateRequests()
        {
            Group("updating a widget on request");
            var slow = new Fake("s.one", "s", 1, 40) { SlowMs = 200 };
            var off = new Fake("o.one", "o", 2, 40);
            var h = NewHost(slow, off);
            int before = slow.Updates;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            h.RequestUpdate(slow);
            for (int i = 0; i < 100 && slow.Updates == before; i++) Pump(5);
            Check(slow.Updates == before + 1 && sw.ElapsedMilliseconds < 300, "a request starts an update right away, not at the next interval (" + sw.ElapsedMilliseconds + " ms)");
            Pump(50);   // the slow update is still running...
            h.RequestUpdate(slow); h.RequestUpdate(slow); h.RequestUpdate(slow);
            Pump(800);
            Check(slow.Updates == before + 2, "three requests during a running update: exactly one more update afterwards, none lost (" + (slow.Updates - before) + " total)");
            int fromThread = slow.Updates;
            var th = new System.Threading.Thread(delegate() { h.RequestUpdate(slow); });
            th.Start(); th.Join();
            Pump(500);
            Check(slow.Updates == fromThread + 1, "a request from a background thread (how Windows' notifications arrive) works");
            h.SetEnabled(off, false);
            int offBefore = off.Updates;
            h.RequestUpdate(off); Pump(200);
            Check(off.Updates == offBefore, "a hidden item ignores requests");
            NoThrow("requests for unknown widgets / null are ignored", delegate { h.RequestUpdate(null); h.RequestUpdate(new Fake("x.x", "x", 1, 1)); Pump(50); });
            h.Shutdown();
        }

        static void TestInstantPlayPause()
        {
            Group("instant play / pause from the pop-up");
            var sp = new SpotifyNowPlaying();
            var h = NewHost(sp);
            var sent = new List<int>();
            sp.CommandHook = w => sent.Add(w);
            Func<string, bool, SpotifyState> st = (t, p) => new SpotifyState { Present = true, Playing = p, Title = t, Artist = "A" };
            Action<FrameworkElement> click = el => el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Func<FrameworkElement> playButton = () => FindAll<Grid>(h.LastPanelRoot).First(g => (g.Tag as int?) == 1);
            sp.SetTestState(st("Song", true)); h.UpdateNow(sp);
            h.TogglePanel(sp);
            click(playButton());
            Check(!sp.State.Playing && sent.SequenceEqual(new[] { 1 }), "clicking pause: shown paused immediately, command sent");
            var pauseNow = Geometry.Parse(SpotifyNowPlaying.PlayIcon).ToString();
            Check(FindAll<System.Windows.Shapes.Path>(h.LastPanelRoot).Any(x => x.Data.ToString() == pauseNow), "…the pop-up's button already shows play");
            sp.SetTestState(st("Song", true)); h.UpdateNow(sp);
            Check(!sp.State.Playing, "Spotify still says 'playing' a moment later (hasn't caught up): stays paused, no flicker back");
            sp.SetTestState(st("Song", false)); h.UpdateNow(sp);
            Check(!sp.State.Playing, "Spotify confirms paused");
            sp.SetTestState(st("Song", true)); h.UpdateNow(sp);
            Check(sp.State.Playing, "…after confirming, pressing play in Spotify itself shows at once (the click no longer overrides)");

            SpotifyNowPlaying.OptimisticSeconds = 0.3;
            click(playButton());
            Check(!sp.State.Playing, "clicked pause again");
            Pump(400);
            sp.SetTestState(st("Song", true)); h.UpdateNow(sp);
            Check(sp.State.Playing, "Spotify ignored the click: after the grace period the real state shows");
            SpotifyNowPlaying.OptimisticSeconds = 2.5;

            click(playButton());
            sp.SetTestState(st("Next Song", true)); h.UpdateNow(sp);
            Check(sp.State.Playing && sp.State.Title == "Next Song", "song changed right after the click: the new song shows with its real state");

            sp.SetTestState(st("Song", false)); h.UpdateNow(sp);
            sent.Clear();
            for (int i = 0; i < 3; i++) { h.ClosePanel(false); h.TogglePanel(sp); click(playButton()); }
            Check(sent.Count == 3 && sp.State.Playing, "three quick clicks (play, pause, play): three commands, ends showing playing");
            sp.SetTestState(st("Song", true)); h.UpdateNow(sp);
            Check(sp.State.Playing, "…and Spotify agrees");
            var menu = sp.MenuItems().First(m => m.Label == "Play / pause");
            menu.Action();
            Check(!sp.State.Playing, "the right-click menu's Play / pause flips instantly too");
            sp.SetTestState(new SpotifyState()); h.UpdateNow(sp);
            Check(!sp.State.Present, "Spotify closes during the grace period: gone, not stuck showing a song");
            NoThrow("clicking play / pause with nothing loaded does nothing", delegate { sent.Clear(); menu.Action(); });
            h.Shutdown();

            Group("Spotify pop-up: playhead");
            var t0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
            var song = new SpotifyState { Present = true, Playing = true, Title = "Song", Artist = "A", DurationSec = 206.5, PositionSec = 95.5, PositionAtUtc = t0, CanSeek = true };
            Check(Math.Abs(song.PositionAt(t0.AddSeconds(4)) - 99.5) < 1e-9 && song.PositionAt(t0.AddSeconds(-30)) == 95.5 && song.PositionAt(t0.AddMinutes(10)) == 206.5,
                "playing: moves on with the clock, never backwards, stops at the end");
            var paused = SpotifyNowPlaying.WithPlaying(song, false, t0.AddSeconds(10));
            Check(!paused.Playing && paused.PositionAt(t0.AddSeconds(60)) == 105.5 && paused.Title == "Song" && paused.DurationSec == 206.5 && paused.CanSeek,
                "pausing keeps the song's length and freezes the playhead where it was");
            var resumed = SpotifyNowPlaying.WithPlaying(paused, true, t0.AddSeconds(60));
            Check(Math.Abs(resumed.PositionAt(t0.AddSeconds(62)) - 107.5) < 1e-9, "playing again: moves on from the frozen spot");
            Check(new SpotifyState { Present = true, Playing = true, PositionSec = 50, PositionAtUtc = t0 }.PositionAt(t0.AddSeconds(5)) == 0
                && new SpotifyState { DurationSec = 100, PositionSec = double.NaN }.PositionAt(t0) == 0 && new SpotifyState { DurationSec = 100, PositionSec = -5 }.PositionAt(t0) == 0,
                "no length known, or a broken position: 0");
            var stale = new SpotifyState { Present = true, Playing = true, DurationSec = 206.5, PositionSec = 95, PositionAtUtc = SpotifyNowPlaying.ReadingTime(t0.AddMinutes(-30), t0, true) };
            Check(Math.Abs(stale.PositionAt(t0) - 95) < 1e-9 && SpotifyNowPlaying.ReadingTime(t0.AddSeconds(-4.5), t0, true) == t0.AddSeconds(-4.5)
                && SpotifyNowPlaying.ReadingTime(t0.AddMinutes(-30), t0, false) == t0.AddMinutes(-30) && SpotifyNowPlaying.ReadingTime(new DateTime(1601, 1, 1), t0, false) == t0
                && SpotifyNowPlaying.ReadingTime(t0.AddMinutes(1), t0, true) == t0,
                "a playing reading stamped 30 minutes ago (left from a pause) counts from now, not from the end of the song; a 4.5 s old one is kept");
            Check(SpotifyState.Clock(0) == "0:00" && SpotifyState.Clock(83.9) == "1:23" && SpotifyState.Clock(600) == "10:00" && SpotifyState.Clock(3723) == "1:02:03"
                && SpotifyState.Clock(-4) == "0:00" && SpotifyState.Clock(double.NaN) == "0:00" && SpotifyState.Clock(double.PositiveInfinity) == "0:00", "times read 1:23, 10:00, 1:02:03");

            var ph = new SpotifyNowPlaying();
            var hp = NewHost(ph);
            var seeks = new List<double>();
            ph.SeekHook = v => seeks.Add(v);
            ph.CommandHook = w => { };
            Func<SpotifyState> live1 = () => { var c = song.Clone(); c.PositionAtUtc = DateTime.UtcNow; return c; };
            ph.SetTestState(live1()); hp.UpdateNow(ph);
            hp.TogglePanel(ph);
            Func<FrameworkElement> row = () => FindAll<DockPanel>(hp.LastPanelRoot).FirstOrDefault(d => (d.Tag as string) == "playhead");
            Func<string, string> txt = tag => FindAll<TextBlock>(hp.LastPanelRoot).Where(t => (t.Tag as string) == tag).Select(t => t.Text).FirstOrDefault();
            var root1 = hp.LastPanelRoot;
            Check(row() != null && row().Visibility == Visibility.Visible && txt("elapsed") == "1:35" && txt("length") == "3:26" && Math.Abs(ph.SeekSlider.Value - 95.5 / 206.5) < 0.01,
                "the pop-up shows the playhead at 1:35 of 3:26 (" + txt("elapsed") + " of " + txt("length") + ")");
            Check(ph.PlayheadTicking && ph.SeekSlider.FillColor == Lumen.SpotifyGreen && !ph.SeekSlider.WheelSteps, "it moves on by itself while the pop-up is open; Spotify green; no wheel jumps");
            int controlsAt = -1, playheadAt = -1;
            var phParent = row() == null ? null : row().Parent as Panel;
            if (phParent != null)
                for (int k = 0; k < phParent.Children.Count; k++)
                {
                    var kid = phParent.Children[k];
                    if (FindAll<Grid>(kid).Any(g => (g.Tag as int?) == 1)) controlsAt = k;
                    if (ReferenceEquals(kid, row())) playheadAt = k;
                }
            Check(playheadAt >= 0 && playheadAt < controlsAt, "the playhead sits above the play controls (" + playheadAt + ", " + controlsAt + ")");
            for (int k = 0; k < 8; k++) Pump(100);
            Check(txt("elapsed") == "1:36" || txt("elapsed") == "1:37", "about a second later it reads 1:36 (" + txt("elapsed") + ")");
            var later = live1(); later.PositionSec = 140; ph.SetTestState(later); hp.UpdateNow(ph);
            Check(ReferenceEquals(root1, hp.LastPanelRoot), "Spotify reporting a new position doesn't rebuild the pop-up (no flicker, a volume drag carries on)");
            Pump(400);
            Check(txt("elapsed") == "2:20", "…the playhead follows it (" + txt("elapsed") + ")");

            ph.SeekSlider.Width = 300; ph.SeekSlider.Measure(new Size(300, 24)); ph.SeekSlider.Arrange(new Rect(0, 0, 300, 24));
            ph.SeekSlider.TestPress(9 + 0.25 * (300 - 18));
            Check(Math.Abs(ph.SeekSlider.Value - 0.25) < 0.01 && txt("elapsed") == SpotifyState.Clock(0.25 * 206.5) && seeks.Count == 0, "pressing a quarter of the way: the time follows, nothing sent yet");
            ph.SeekSlider.TestPress(9 + 0.5 * (300 - 18));
            Pump(400);
            Check(Math.Abs(ph.SeekSlider.Value - 0.5) < 0.01, "while you drag, the moving song doesn't pull the playhead back");
            ph.SeekSlider.TestRelease();
            Check(seeks.Count == 1 && Math.Abs(seeks[0] - 0.5 * 206.5) < 0.5 && Math.Abs(ph.State.PositionAt(DateTime.UtcNow) - 103.25) < 1, "letting go: one jump, to the middle (" + string.Join(",", seeks.Select(v => v.ToString("0.0"))) + ")");
            ph.SetTestState(live1()); hp.UpdateNow(ph);
            Check(Math.Abs(ph.State.PositionAt(DateTime.UtcNow) - 103.25) < 1, "a reading from just before the jump doesn't throw the playhead back");
            for (int k = 0; k < 20; k++) Pump(100);   // two seconds of the song playing after the jump
            double atPause = ph.State.PositionAt(DateTime.UtcNow);
            var playPause = FindAll<Grid>(hp.LastPanelRoot).FirstOrDefault(g => (g.Tag as int?) == 1);
            if (playPause != null) playPause.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            var pausedReading = live1(); pausedReading.Playing = false; pausedReading.PositionSec = 95.5; ph.SetTestState(pausedReading); hp.UpdateNow(ph);
            Check(playPause != null && !ph.State.Playing && Math.Abs(ph.State.PositionAt(DateTime.UtcNow) - atPause) < 1.0,
                  "pausing soon after a jump: the playhead stays where the song stopped, not back at the jump (" + atPause.ToString("0.0") + " vs " + ph.State.PositionAt(DateTime.UtcNow).ToString("0.0") + ")");
            ph.SetTestState(live1()); hp.UpdateNow(ph);
            var noSeek = live1(); noSeek.CanSeek = false; ph.SetTestState(noSeek); hp.UpdateNow(ph);
            hp.ClosePanel(false); hp.TogglePanel(ph);
            Check(!ph.SeekSlider.IsHitTestVisible && row().Visibility == Visibility.Visible, "Spotify won't take jumps: the playhead shows but can't be dragged");
            seeks.Clear(); ph.SeekTo(10);
            Check(seeks.Count == 0, "…and no jump is sent");
            var canNow = live1(); canNow.CanSeek = true; ph.SetTestState(canNow); hp.UpdateNow(ph); Pump(400);
            Check(ph.SeekSlider.IsHitTestVisible, "Spotify allows jumps again (the ad is over): the open pop-up's playhead works without a rebuild");
            ph.SetTestState(noSeek); hp.UpdateNow(ph); Pump(400);
            Check(!ph.SeekSlider.IsHitTestVisible, "…and stops being draggable when Spotify stops allowing it");
            var unknown = live1(); unknown.DurationSec = 0; ph.SetTestState(unknown); hp.UpdateNow(ph);
            Pump(400);
            Check(row() != null && row().Visibility == Visibility.Collapsed, "length not known: no playhead");
            hp.ClosePanel(false);
            Pump(400);
            Check(!ph.PlayheadTicking, "closing the pop-up stops its clock");
            var other = live1(); other.Title = "Other"; other.PositionSec = 3; ph.SetTestState(other); hp.UpdateNow(ph);
            hp.TogglePanel(ph);
            Check(txt("elapsed") == "0:03", "a new song starts its playhead from its own spot (" + txt("elapsed") + ")");
            hp.Shutdown();

            Group("Spotify pop-up: shuffle and repeat");
            Check(SpotifyState.NextRepeat(SpotifyState.RepeatOff) == SpotifyState.RepeatAll && SpotifyState.NextRepeat(SpotifyState.RepeatAll) == SpotifyState.RepeatOne
                && SpotifyState.NextRepeat(SpotifyState.RepeatOne) == SpotifyState.RepeatOff && SpotifyState.NextRepeat(null) == SpotifyState.RepeatAll, "repeat goes off → all → this song → off, as in Spotify");
            var sm = new SpotifyNowPlaying();
            var hm = NewHost(sm);
            var cmds = new List<int>();
            sm.CommandHook = w => cmds.Add(w);
            Func<bool?, int?, SpotifyState> modes = (sh, rp) => new SpotifyState { Present = true, Playing = true, Title = "Song", Artist = "A", Shuffle = sh, Repeat = rp, CanShuffle = sh != null, CanRepeat = rp != null };
            Func<int, Grid> btn = which => FindAll<Grid>(hm.LastPanelRoot).FirstOrDefault(g => (g.Tag as int?) == which);
            Func<int, bool> lit = which => btn(which) != null && FindAll<System.Windows.Shapes.Ellipse>(btn(which)).Any(e => (e.Tag as string) == "on");
            Func<int, string> tip = which => btn(which) == null ? null : btn(which).ToolTip as string;
            sm.SetTestState(modes(false, SpotifyState.RepeatOff)); hm.UpdateNow(sm);
            hm.TogglePanel(sm);
            var order = btn(1) == null ? new List<int>() : ((Panel)btn(1).Parent).Children.OfType<Grid>().Where(g => g.Tag is int).Select(g => (int)g.Tag).ToList();
            Check(order.SequenceEqual(new[] { 3, 0, 1, 2, 4 }), "shuffle, previous, play, next, repeat (" + string.Join(",", order) + ")");
            Check(!lit(3) && !lit(4) && tip(3) == "Turn on shuffle" && tip(4) == "Repeat all", "both off: grey, no dot; tooltips say what a click does");
            click(btn(3));
            Check(cmds.SequenceEqual(new[] { 3 }) && sm.State.Shuffle == true && lit(3) && tip(3) == "Turn off shuffle", "clicking shuffle: sent, and shown on at once (green with a dot)");
            sm.SetTestState(modes(false, SpotifyState.RepeatOff)); hm.UpdateNow(sm);
            Check(sm.State.Shuffle == true && lit(3), "Spotify hasn't caught up yet: stays on, no flicker");
            sm.SetTestState(modes(true, SpotifyState.RepeatOff)); hm.UpdateNow(sm);
            Check(sm.State.Shuffle == true, "Spotify agrees");
            sm.SetTestState(modes(false, SpotifyState.RepeatOff)); hm.UpdateNow(sm);
            Check(sm.State.Shuffle == false && !lit(3), "shuffle turned off in Spotify itself: the pop-up follows");
            cmds.Clear();
            click(btn(4));
            Check(cmds.SequenceEqual(new[] { 4 }) && sm.State.Repeat == SpotifyState.RepeatAll && lit(4) && tip(4) == "Repeat this song", "repeat, first click: repeat all");
            sm.SetTestState(modes(false, SpotifyState.RepeatAll)); hm.UpdateNow(sm);
            click(btn(4));
            var oneIcon = Geometry.Parse(SpotifyNowPlaying.RepeatOneIcon).ToString();
            Check(sm.State.Repeat == SpotifyState.RepeatOne && lit(4) && tip(4) == "Turn off repeat" && FindAll<System.Windows.Shapes.Path>(btn(4)).Any(x => x.Data.ToString() == oneIcon),
                "second click: repeat this song, drawn with a 1");
            sm.SetTestState(modes(false, SpotifyState.RepeatOne)); hm.UpdateNow(sm);
            click(btn(4));
            Check(sm.State.Repeat == SpotifyState.RepeatOff && !lit(4) && cmds.Count == 3, "third click: off again");
            SpotifyNowPlaying.OptimisticSeconds = 0.3;
            sm.SetTestState(modes(false, SpotifyState.RepeatOff)); hm.UpdateNow(sm);
            click(btn(3));
            Pump(400);
            sm.SetTestState(modes(false, SpotifyState.RepeatOff)); hm.UpdateNow(sm);
            Check(sm.State.Shuffle == false && !lit(3), "Spotify ignored the click: after a moment the real state shows");
            SpotifyNowPlaying.OptimisticSeconds = 2.5;
            Check(SpotifyNowPlaying.WithPlaying(modes(true, SpotifyState.RepeatOne), false, DateTime.UtcNow).Shuffle == true
                && SpotifyNowPlaying.WithPlaying(modes(true, SpotifyState.RepeatOne), false, DateTime.UtcNow).Repeat == SpotifyState.RepeatOne, "play / pause keeps shuffle and repeat");
            sm.SetTestState(modes(null, null)); hm.UpdateNow(sm);
            Check(btn(3) == null && btn(4) == null && btn(1) != null, "Spotify doesn't say (or won't let them change): no shuffle or repeat buttons");
            cmds.Clear();
            NoThrow("shuffle / repeat with Spotify closed does nothing", delegate { sm.SetTestState(new SpotifyState()); hm.UpdateNow(sm); });
            hm.Shutdown();

            Group("Windows' change notifications (your Spotify, read only)");
            var live = new SpotifyNowPlaying();
            var hl = NewHost(live);
            NoThrow("reading Spotify and attaching to its notifications", delegate { live.Update(); });
            Check(live.NotificationsActive, "notifications attached" + (live.State.Present ? " (Spotify: " + (live.State.Playing ? "playing" : "paused") + ")" : " (Spotify not running: listening for it to start)"));
            Check(live.IntervalSeconds == 5 || live.IntervalSeconds == 1, "regular check: every " + live.IntervalSeconds + " s (5 = notifications in charge; 1 = album art still arriving)");
            NoThrow("reading again keeps the same handlers (no re-attaching)", delegate { live.Update(); live.Update(); });
            Check(live.NotificationsActive, "…still attached");
            hl.Shutdown();
        }

        static void TestNwsAlerts()
        {
            Group("NWS alert colours");
            Check(NwsColors.Table.Count == 111, "the official table is complete (" + NwsColors.Table.Count + " alert types)");
            Check(NwsColors.Priority("Tornado Warning") == 2 && NwsColors.Official("Tornado Warning") == Color.FromRgb(0xFF, 0, 0)
                  && NwsColors.Official("Severe Thunderstorm Warning") == Color.FromRgb(0xFF, 0xA5, 0) && NwsColors.Priority("Tsunami Warning") == 1,
                  "official priorities and colours (Tornado Warning = 2, red; Severe Thunderstorm Warning = orange)");
            Check(NwsColors.Priority("  tornado WARNING ") == 2, "names match regardless of case and spaces");
            Check(NwsColors.Priority("Alien Invasion Warning") == NwsColors.UnknownPriority && NwsColors.Priority(null) == NwsColors.UnknownPriority
                  && NwsColors.Official(null) == Color.FromRgb(0xF6, 0xC3, 0x44), "an alert type not in the table: last, in the usual warning yellow");
            var bg = Color.FromRgb(0x1C, 0x1C, 0x1C);
            Check(((SolidColorBrush)NwsColors.TextBrush("Tornado Warning")).Color == Color.FromRgb(0xFF, 0, 0)
                  && ((SolidColorBrush)NwsColors.TextBrush("Severe Thunderstorm Warning")).Color == Color.FromRgb(0xFF, 0xA5, 0),
                  "bright official colours are used exactly");
            var ff = ((SolidColorBrush)NwsColors.TextBrush("Flash Flood Warning")).Color;
            Check(NwsColors.Contrast(NwsColors.Official("Flash Flood Warning"), bg) < 3 && NwsColors.Contrast(ff, bg) >= 3 && ff.R > ff.G && ff.R > ff.B,
                  "too-dark official colours (Flash Flood Warning, dark red) are lightened just enough to read, still red (#" + ff.R.ToString("X2") + ff.G.ToString("X2") + ff.B.ToString("X2") + ")");
            Check(NwsColors.Table.Keys.All(k => NwsColors.Contrast(((SolidColorBrush)NwsColors.TextBrush(k)).Color, bg) >= 3), "every one of the 111 is readable on the taskbar");

            Group("alerts for your location");
            Func<string, WxState> state = json => new WxState { LocalAlerts = J.Parse(json) };
            Check(WeatherAlerts.LocalAlerts(null).Count == 0 && WeatherAlerts.LocalAlerts(new WxState()).Count == 0
                  && WeatherAlerts.LocalAlerts(state("{'features': []}")).Count == 0 && WeatherAlerts.LocalAlerts(state("{'features': 'x'}")).Count == 0, "none / missing / malformed");
            var list = WeatherAlerts.LocalAlerts(state("{'features': ["
                + "{'properties': {'event': 'Wind Advisory', 'status': 'Actual', 'headline': 'Wind Advisory until 6 PM'}},"
                + "{'properties': {'event': 'wind advisory', 'headline': 'Wind Advisory until 6 PM'}},"
                + "{'properties': {'event': 'Wind Advisory', 'headline': 'Wind Advisory extended to 9 PM'}},"
                + "{'properties': {'event': 'Tornado Warning', 'status': 'Test'}},"
                + "{'properties': {'event': 'Flash Flood Warning'}},"
                + "{'properties': {'event': '   '}}, {'properties': null}, 5, null,"
                + "{'properties': {'event': 'Space Weather Advisory'}}]}"));
            Check(list.Count == 3 && list[0].Event == "Flash Flood Warning" && list[1].Event == "Wind Advisory" && list[2].Event == "Space Weather Advisory",
                  "sorted most serious first; unknown types last (" + string.Join(", ", list.Select(x => x.Event)) + ")");
            Check(list[1].Count == 3 && list[1].Headlines.Count == 2, "the same alert type is listed once, with each different headline once");
            Check(!list.Any(x => x.Event == "Tornado Warning"), "test messages (status: Test) are not shown as real alerts");
            {
                // the alert feed failing all afternoon keeps the last list: alerts that have ended must still go away
                var now = new DateTime(2026, 5, 6, 20, 30, 0, DateTimeKind.Utc);
                var kept = state("{'features': ["
                    + "{'properties': {'event': 'Tornado Warning', 'status': 'Actual', 'expires': '2026-05-06T15:30:00-05:00', 'ends': '2026-05-06T15:15:00-05:00'}},"
                    + "{'properties': {'event': 'Flood Warning', 'expires': '2026-05-06T15:00:00-05:00', 'ends': '2026-05-07T09:00:00-05:00'}},"
                    + "{'properties': {'event': 'Heat Advisory', 'expires': '2026-05-06T14:00:00-05:00'}},"
                    + "{'properties': {'event': 'Wind Advisory', 'expires': 'soon'}}]}");
                var left = WeatherAlerts.LocalAlerts(kept, now).Select(x => x.Event).ToList();
                Check(left.SequenceEqual(new[] { "Flood Warning", "Wind Advisory" }), "alerts that have ended are dropped (by 'ends', else 'expires'); unreadable times are kept (" + string.Join(", ", left) + ")");
            }
            {
                // what the place search sends back for "Paris" (shortened)
                var paris = J.List(J.Parse("{'results': [{'name': 'Paris', 'admin1': 'Île-de-France Region', 'country': 'France', 'country_code': 'FR'},"
                    + "{'name': 'Paris', 'admin1': 'Texas', 'country': 'United States', 'country_code': 'US'},"
                    + "{'name': 'Paris', 'admin1': 'Tennessee', 'country': 'United States', 'country_code': 'US'}]}"), "results");
                Func<string, string> pick = hint => J.Str(WeatherSource.PickPlace(paris, hint), "admin1");
                Check(pick("TX") == "Texas" && pick("tn") == "Tennessee" && pick("Texas") == "Texas" && pick("France") == "Île-de-France Region"
                      && pick("US") == "Texas" && pick(null).StartsWith("Île") && pick("Narnia").StartsWith("Île") && WeatherSource.PickPlace(null, "TX") == null,
                      "place search: 'Paris, TX' is Paris, Texas (state codes understood), not Paris, France (" + pick("TX") + ")");
            }
            Check(Wx.Visibility(400, "m", false) == "0.4 km" && Wx.Visibility(483, "m", true) == "0.3 mi" && Wx.Visibility(9000, "m", false) == "9 km" && Wx.Visibility(16093, "m", true) == "10 mi",
                  "visibility: fog shows a decimal, not '0' (" + Wx.Visibility(400, "m", false) + ", " + Wx.Visibility(483, "m", true) + ")");
            Check(Wx.Visibility(30600, "m", false) == "31 km" && Wx.Visibility(30600, "m", true) == "19 mi" && Wx.Visibility(100393.704, "ft", true) == "19 mi"
                  && Wx.Visibility(100393.704, "ft", false) == "31 km" && Wx.Visibility(null, "ft", true) == "–" && Wx.Visibility(16093, null, true) == "10 mi",
                  "visibility: Open-Meteo sends feet in °F / mph mode, metres otherwise (" + Wx.Visibility(100393.704, "ft", true) + ")");
            var segs = new WeatherAlerts().Segs(state("{'features': [{'properties': {'event': 'Heat Advisory'}}]}"));
            var heatRow = new StackPanel { Orientation = Orientation.Horizontal };
            Seg.Fill(heatRow, segs);
            var heat = FindAll<Border>(heatRow).First(b => "alertbadge".Equals(b.Tag));
            Check(((TextBlock)heat.Child).Text == "⚠ Heat Advisory" && ((SolidColorBrush)((TextBlock)heat.Child).Foreground).Color == NwsColors.Official("Heat Advisory")
                  && ((SolidColorBrush)heat.BorderBrush).Color == NwsColors.Official("Heat Advisory"), "one alert: '⚠ Heat Advisory', text and outline in its NWS colour");
            NoThrow("pop-up with alerts, no alerts, unknown types and test messages", delegate
            {
                foreach (var js in new[] { "{'features': []}", "{'features': [{'properties': {'event': 'Alien Invasion Warning', 'headline': null}}]}",
                                           "{'features': [{'properties': {'event': 'Tornado Warning', 'status': 'Test'}}]}" })
                {
                    var pb = new PanelBuilder(Host.PanelWidth);
                    var st = CannedWeather(false);
                    st.LocalAlerts = J.Parse(js);
                    WeatherPanel.Build(pb, st);
                }
            });
        }

        static void TestHookLogic()
        {
            Group("mouse hook decisions");
            const int MOVE = HookLogic.WM_MOUSEMOVE, LD = HookLogic.WM_LBUTTONDOWN, LU = HookLogic.WM_LBUTTONUP,
                      RD = HookLogic.WM_RBUTTONDOWN, RU = HookLogic.WM_RBUTTONUP;
            var rects = new[]
            {
                new HitRect { Left = 12, Right = 100, Top = 1032, Bottom = 1080, Section = 0 },
                new HitRect { Left = 130, Right = 400, Top = 1032, Bottom = 1080, Section = 1 }
            };
            var L = new HookLogic();
            HookAction act; int sec;
            Check(!L.Decide(MOVE, 50, 1050, false, rects, true, out act, out sec) && act == HookAction.None, "moving over a section: passed on, nothing happens");
            Check(L.Decide(LD, 50, 1050, false, rects, true, out act, out sec) && act == HookAction.LeftDown && sec == 0, "press on a section: swallowed");
            Check(!L.Decide(MOVE, 900, 500, false, rects, true, out act, out sec) && act == HookAction.Move && sec == 0, "moving while pressed: reported, never swallowed (cursor keeps moving)");
            Check(L.Decide(LU, 900, 500, false, rects, false, out act, out sec) && act == HookAction.LeftUp && sec == 0, "release anywhere after our press: swallowed and reported");
            Check(!L.Decide(MOVE, 50, 1050, false, rects, true, out act, out sec) && act == HookAction.None, "after release, moves are ignored again");
            Check(!L.Decide(LD, 110, 1050, false, rects, true, out act, out sec) && act == HookAction.None, "press in the gap between sections: passed to the taskbar");
            Check(!L.Decide(LU, 110, 1050, false, rects, true, out act, out sec), "…and its release too");
            Check(!L.Decide(LD, 50, 900, false, rects, true, out act, out sec), "press above the taskbar: passed on");
            Check(!L.Decide(LD, 50, 1050, false, rects, false, out act, out sec), "press on a section that something covers (Start menu, full-screen app): passed on");
            Check(!L.Decide(LU, 50, 1050, false, rects, true, out act, out sec), "…its release passed on as well");
            Check(!L.Decide(LD, 50, 1050, false, new HitRect[0], true, out act, out sec) && !L.Decide(LD, 50, 1050, false, null, true, out act, out sec), "bar hidden (no sections): nothing swallowed");
            Check(!L.Decide(LU, 50, 1050, false, rects, true, out act, out sec), "release without a press: passed on");
            L.Decide(LD, 50, 1050, false, rects, true, out act, out sec);
            Check(!L.Decide(LD, 600, 500, false, rects, true, out act, out sec) && !L.LeftPressed, "missed release, next press elsewhere: passed on and the stale press is dropped");
            Check(L.Decide(RD, 200, 1050, false, rects, true, out act, out sec) && act == HookAction.None, "right press on a section: swallowed (so the taskbar's own menu doesn't open)");
            Check(L.Decide(RU, 210, 1050, false, rects, true, out act, out sec) && act == HookAction.RightClick && sec == 1, "right release on the same section: our menu");
            L.Decide(RD, 200, 1050, false, rects, true, out act, out sec);
            Check(L.Decide(RU, 700, 300, false, rects, true, out act, out sec) && act == HookAction.None, "right press on a section, released elsewhere: swallowed, no menu");
            Check(!L.Decide(RD, 700, 300, false, rects, true, out act, out sec) && !L.Decide(RU, 50, 1050, false, rects, true, out act, out sec), "right press elsewhere, released on a section: both passed on");
            Check(L.Decide(RD, 50, 1050, true, rects, true, out act, out sec) && act == HookAction.LeftDown, "buttons swapped (left-handed): the physical right button is the primary");
            Check(L.Decide(RU, 50, 1050, true, rects, true, out act, out sec) && act == HookAction.LeftUp, "…and its release");
            Check(L.Decide(LD, 50, 1050, true, rects, true, out act, out sec) && L.Decide(LU, 50, 1050, true, rects, true, out act, out sec) && act == HookAction.RightClick,
                  "…and the physical left button opens the menu");
            Check(!L.Decide(0x20A /* wheel */, 50, 1050, false, rects, true, out act, out sec), "mouse wheel: passed on");
            var edge = new HookLogic();
            Check(edge.Decide(LD, 12, 1032, false, rects, true, out act, out sec) && !new HookLogic().Decide(LD, 100, 1032, false, rects, true, out act, out sec)
                  && !new HookLogic().Decide(LD, 50, 1080, false, rects, true, out act, out sec), "edges: left/top inside, right/bottom outside");
        }

        static void TestHookClicks()
        {
            Group("clicks arriving from the hook");
            var a1 = new Fake("a.one", "a", 1, 50); var a2 = new Fake("a.two", "a", 2, 30); var b1 = new Fake("b.one", "b", 3, 80);
            var h = NewHost(a1, a2, b1);
            int ia = h.Sections.IndexOf(Sec(h, "a")); var sa = Sec(h, "a");
            // a.one occupies 12+1 .. 12+1+9+50+9, a.two follows
            int onA1 = (int)(sa.Left + 1 + 9 + 25), onA2 = (int)(sa.Left + 1 + 18 + 50 + 9 + 15), padEnd = (int)(sa.Left + sa.Width - 1);
            Check(sa.WidgetAtX(onA1 - sa.Left) == a1 && sa.WidgetAtX(onA2 - sa.Left) == a2, "the item under the cursor is found");
            Check(sa.WidgetAtX(-50) == a1 && sa.WidgetAtX(sa.Width + 50) == a2 && sa.WidgetAtX(padEnd - sa.Left) == a2, "outside / in the padding: the nearest item");
            h.HandleMouse(HookAction.LeftDown, ia, onA2, 1050);
            h.HandleMouse(HookAction.LeftUp, ia, onA2, 1050);
            Check(a2.Clicks == 1 && a1.Clicks == 0 && h.PanelWidget == a2, "click on the second item opens its pop-up");
            h.HandleMouse(HookAction.LeftDown, ia, onA2, 1050);
            h.HandleMouse(HookAction.LeftUp, ia, onA2, 1050);
            Check(!h.PanelOpen, "clicking it again closes it");
            h.HandleMouse(HookAction.LeftDown, ia, onA1, 1050);
            h.HandleMouse(HookAction.Move, ia, onA1 + 2, 1050);
            h.HandleMouse(HookAction.LeftUp, ia, onA1 + 2, 1050);
            Check(a1.Clicks == 1 && sa.Left == 12, "2px of movement is still a click");
            {
                h.HandleMouse(HookAction.LeftDown, ia, onA1, 1050);   // its release never comes (let go on the Ctrl+Alt+Del screen)
                h.CheckStrayPress(Host.Mono() + 2 * TimeSpan.TicksPerSecond);   // holding still for 2 s (a slow drag, a long press): kept
                bool stillHeld = sa.Pressed;
                h.CheckStrayPress(Host.Mono() + 6 * TimeSpan.TicksPerSecond);
                Check(stillHeld && !sa.Pressed && a1.Clicks == 1, "a press whose release never came is let go after 5 s without mouse events (no click); a 2 s hold is kept");
            }
            h.ClosePanel(false);
            h.HandleMouse(HookAction.LeftDown, ia, onA1, 1050);
            h.HandleMouse(HookAction.Move, ia, onA1 + 600, 1050);
            h.HandleMouse(HookAction.LeftUp, ia, onA1 + 600, 1050);
            Check(a1.Clicks == 1 && Math.Abs(sa.Left - 612) < 0.01 && sa.X == sa.Left && NoOverlap(h), "dragging moves the section and saves it (now at " + sa.Left + ")");
            h.HandleMouse(HookAction.RightClick, ia, (int)(sa.Left + 1 + 18 + 50 + 9 + 15), 1050);
            Check(h.MenuOpen && h.LastMenu[0].Label == "ITEM A.TWO", "right-click: the menu of the item under the cursor");
            h.CloseMenu(false);
            NoThrow("events for sections that don't exist are ignored", delegate
            {
                h.HandleMouse(HookAction.LeftDown, -1, 0, 0); h.HandleMouse(HookAction.LeftUp, 99, 0, 0); h.HandleMouse(HookAction.Move, 99, 0, 0);
            });
            NoThrow("a release with no press, and a move with no press", delegate
            {
                h.HandleMouse(HookAction.LeftUp, ia, 50, 1050); h.HandleMouse(HookAction.Move, ia, 900, 1050);
            });
            Check(Math.Abs(sa.Left - 612) < 0.01, "…and move nothing");
            h.Shutdown();
        }

        static void TestWeatherSection()
        {
            Group("weather section on the bar");
            var now = new WeatherNow(); var wind = new WeatherWind(); var ocean = new WeatherOcean(); var alerts = new WeatherAlerts();
            var other = new Fake("z.one", "z", 900, 60);
            var cfg = new Config(null);
            foreach (var id in new[] { "weather.wind", "weather.ocean", "weather.alerts" }) cfg.Set("layout", id, "enabled", false);
            var h = new Host(cfg, true, new Widget[] { now, wind, ocean, alerts, other }) { AutoSchedule = false };
            h.Start();
            var sw = Sec(h, "weather"); var sz = Sec(h, "z");
            Check(!Shown(sw) && Shown(sz) && sz.Left == 12, "before the first fetch the weather section isn't placed");
            WeatherSource.For(h).SetTestState(CannedWeather(false));
            foreach (var w in new Widget[] { now, wind, ocean, alerts }) h.UpdateNow(w);
            h.SetEnabled(wind, true);
            WeatherSource.For(h).SetTestState(null);
            foreach (var w in new Widget[] { now, wind, ocean, alerts }) h.UpdateNow(w);   // all show "loading"
            bool loadingBefore = !FindAll<TextBlock>(wind.View).Any(t => t.Text.EndsWith(" ENE"));
            WeatherSource.For(h).SetTestState(CannedWeather(false));
            h.NotifyUpdated(now, true);   // only one of them brought the new data in...
            Check(loadingBefore && FindAll<TextBlock>(wind.View).Any(t => t.Text.EndsWith(" ENE")),
                  "when one weather item brings in new data, the others show it at once, not at their next check (was loading: " + loadingBefore + ")");
            h.NotifyUpdated(now, false);
            h.SetEnabled(wind, false);
            double narrow = sw.Width;
            Check(Shown(sw) && NoOverlap(h) && narrow > 60 && narrow < 140, "data arrives: placed beside the others (" + narrow + "px wide)");
            h.SetEnabled(wind, true);
            double withWind = sw.Width;
            Check(withWind > narrow + 80 && NoOverlap(h), "switching wind on shows its text at once, not a placeholder (" + withWind + "px)");
            h.SetEnabled(ocean, true); h.SetEnabled(alerts, true);
            h.UpdateNow(alerts);
            Check(!alerts.Visible && sw.VisibleWidgets().Count == 3 && sw.Width > withWind + 50 && NoOverlap(h),
                  "all four items switched on, but no alerts: the alerts item stays off the bar (" + sw.Width + "px)");
            h.ResetLayout();
            Check(NoOverlap(h) && sw.Left == 12 && sz.Left == 12 + sw.Width + Host.SectionGap, "reset layout with everything on");
            WeatherSource.For(h).SetTestState(CannedWeather(true));
            foreach (var w in new Widget[] { now, wind, ocean, alerts }) h.UpdateNow(w);
            Check(alerts.Visible && sw.VisibleWidgets().Count == 4 && NoOverlap(h) && sz.Left >= sw.Left + sw.Width + Host.SectionGap,
                  "an alert arrives: the alerts item appears, the section grows, the neighbour moves over");
            WeatherSource.For(h).SetTestState(new WxState());
            foreach (var w in new Widget[] { now, wind, ocean, alerts }) h.UpdateNow(w);
            Check(NoOverlap(h) && Shown(sw) && !alerts.Visible, "data disappears (all feeds down): shrinks to placeholders, no alerts item");
            NoThrow("units / location changes without a network", delegate
            {
                WeatherSource.For(h).ToggleUnits(); WeatherSource.For(h).ToggleUnits(); WeatherSource.For(h).UseAutoLocation();
            });
            Check(cfg.GetStr("settings", "weather", "units") == "imperial", "toggling units twice ends where it started");
            h.Shutdown();
        }

        static void TestAudioLevels()
        {
            Group("audio visualizer: maths");
            Check(LevelMath.Height(1) == 1 && LevelMath.Height(0) == 0 && LevelMath.Height(-1) == 0 && LevelMath.Height(double.NaN) == 0 && LevelMath.Height(2) == 1, "full scale, silence, odd values");
            Check(Math.Abs(LevelMath.Height(Math.Pow(10, -30 / 20.0)) - 1 / 3.0) < 1e-9 && LevelMath.Height(Math.Pow(10, -50 / 20.0)) == 0, "decibel scale: −30 dB is a third, −45 dB and below is empty");
            Check(LevelMath.DbText(0) == "silent" && LevelMath.DbText(0.5) == "-6 dB" && LevelMath.DbText(1) == "0 dB", "dB text");
            Check(LevelMath.IsReal("Headphones (9- Arctis Nova Pro)") && LevelMath.IsReal("Microphone (2- USB Audio CODEC )")
                  && !LevelMath.IsReal("SteelSeries Sonar - Media (SteelSeries Sonar Virtual Audio Device)") && !LevelMath.IsReal("Headset Microphone (Oculus Virtual Audio Device)")
                  && !LevelMath.IsReal("CABLE Output (VB-Audio Virtual Cable)") && !LevelMath.IsReal(""), "real devices only (Sonar's channels and VR / virtual cables skipped)");
            var hist = new float[4];
            LevelMath.Push(hist, 0.5f); LevelMath.Push(hist, float.NaN); LevelMath.Push(hist, 3f);
            Check(hist.SequenceEqual(new[] { 0f, 0.5f, 0f, 1f }), "history: newest on the right, bad values cleaned up");
            Check(LevelMath.Clipping(1f) && LevelMath.Clipping(0.985f) && !LevelMath.Clipping(0.9f) && !LevelMath.Clipping(float.NaN), "clipping: within about 0.2 dB of full scale");
            var clipBars = new LevelBars(4, 2, 1, 20, AudioLevelsWidget.MicColor) { ShowClipping = true };
            var outLike = new LevelBars(4, 2, 1, 20, AudioLevelsWidget.OutColor);
            Check(clipBars.BrushFor(1f) == Theme.Danger && clipBars.BrushFor(0.5f) == AudioLevelsWidget.MicColor && clipBars.BrushFor(0f) == clipBars.Quiet
                  && outLike.BrushFor(1f) == AudioLevelsWidget.OutColor, "mic bars turn red where the sound clips (the output's don't)");
            clipBars.UseMeterGradient(AudioLevelsWidget.MicColor);
            var grad = clipBars.BrushFor(0.5f) as LinearGradientBrush;
            Check(grad != null && grad.MappingMode == BrushMappingMode.Absolute && grad.EndPoint.Y == 20 && grad.GradientStops.First().Color == LevelBars.MeterRed
                  && grad.GradientStops.Any(g => g.Color == LevelBars.MeterOrange) && grad.GradientStops.Any(g => g.Color == LevelBars.MeterGreen && g.Offset == 0.5 || g.Color == LevelBars.MeterGreen),
                  "meter look: green in the middle, orange then red toward the tips, over the bars' full height");
            Check(clipBars.BrushFor(1f) == Theme.Danger && clipBars.BrushFor(0f) == clipBars.Quiet, "…clipping still solid red, silence still a grey dot");
            clipBars.Fill = Theme.Danger;
            Check(clipBars.BrushFor(0.5f) == Theme.Danger, "…a muted mic stays plain red");

            Group("audio visualizer: on the bar");
            var aw = new AudioLevelsWidget();
            var h = NewHost(aw, new Fake("z.one", "z", 900, 40));
            var src = LevelSource.For(h);
            src.SetTest(0, 0, "Headphones (Test)", "Microphone (Test)");
            h.UpdateNow(aw);
            var sec = Sec(h, "audio");
            Check(Shown(sec) && NoOverlap(h), "placed on the bar");
            var outBars = FindAll<LevelBars>(aw.View).First(b => "outbars".Equals(b.Tag));
            var micBars = FindAll<LevelBars>(aw.View).First(b => "micbars".Equals(b.Tag));
            double w1 = sec.Width;
            for (int i = 0; i < 20; i++) src.SetTest(i % 2 == 0 ? 0.8f : 0.1f, 0.3f, "Headphones (Test)", "Microphone (Test)");
            aw.Draw();
            Check(outBars.Values[outBars.Count - 1] == 0.1f && outBars.Values[outBars.Count - 2] == 0.8f && micBars.Values.All(v => v == 0.3f), "the newest readings scroll in from the right");
            h.Relayout();
            Check(sec.Width == w1, "…without changing the width");
            var sonar = SonarSource.For(h);
            sonar.SetTestState(new SonarState { Running = true, Channels = new Dictionary<string, SonarChannel> { { "chatCapture", new SonarChannel { Volume = 1, Muted = true } } } });
            aw.Draw();
            var micIcon = FindAll<TextBlock>(aw.View).Last();
            Check(micIcon.Text == SonarWidget.MicOff && micIcon.Foreground == Theme.Danger && micBars.Fill == Theme.Danger, "mic muted in Sonar: crossed-out red mic, red bars");
            sonar.SetTestState(null);
            aw.Draw();
            Check(micIcon.Text == SonarWidget.MicOn && micBars.Fill == AudioLevelsWidget.MicColor, "…and back to normal");

            Group("audio visualizer: pop-up");
            NoThrow("opens", delegate { h.TogglePanel(aw); });
            Check(h.PanelOpen && aw.PanelView != null, "…the audio pop-up");
            aw.Draw();
            Func<string, TextBlock> ptag = tag => FindAll<TextBlock>(h.LastPanelRoot).FirstOrDefault(t => tag.Equals(t.Tag as string));
            Check(ptag("outname").Text == "Headphones (Test)" && ptag("micname").Text == "Microphone (Test)", "which devices are shown");
            Check(ptag("outdb").Text == "-20 dB" && ptag("micdb").Text == "-10 dB", "the current level in dB (" + ptag("outdb").Text + ", " + ptag("micdb").Text + ")");
            var big = FindAll<LevelBars>(h.LastPanelRoot).First(b => "outbars".Equals(b.Tag));
            Check(big.Count == 64 && big.Values[63] == 0.1f, "bigger, longer bars");
            src.SetTest(0.1f, 1f, "Headphones (Test)", "Microphone (Test)");
            aw.Draw();
            Check(ptag("micdb").Text == "clipping" && ptag("micdb").Foreground == Lumen.Danger && micBars.ShowClipping, "mic clipping: the pop-up says 'clipping' in red");
            h.ClosePanel(false);
            NoThrow("taskbar hidden and shown again", delegate { aw.OnBarShownChanged(false); aw.Draw(); aw.OnBarShownChanged(true); aw.Draw(); });
            h.SetEnabled(aw, false);
            Check(src.Paused && !aw.Drawing, "turned off: the level reader stops and the drawing timer slows right down");
            h.SetEnabled(aw, true);
            Check(!src.Paused && aw.Drawing, "turned back on: both run again");
            h.Shutdown();

            Group("audio visualizer: this PC (read only)");
            var live = new LevelSource();
            NoThrow("starts reading the meters", delegate { live.Start(); });
            System.Threading.Thread.Sleep(1500);
            var lo = new float[50]; var lm = new float[50];
            live.Copy(lo, lm);
            live.Pause(true);
            Check(live.OutName.Length > 0 && LevelMath.IsReal(live.OutName), "output found: " + live.OutName + " (now " + LevelMath.DbText(lo[49]) + ")");
            Check(live.MicName.Length > 0 && LevelMath.IsReal(live.MicName), "microphone found: " + live.MicName + " (now " + LevelMath.DbText(lm[49]) + ")");
        }

        static void TestDiscord()
        {
            Group("discord: reading the window title");
            var v = DiscordLogic.ParseTitle("voice chattington | The Group Chat - Discord");
            Check(v != null && v.Channel == "#voice chattington" && v.Server == "The Group Chat" && !v.Dm && v.Mentions == 0, "'voice chattington | The Group Chat - Discord' -> #voice chattington in The Group Chat");
            v = DiscordLogic.ParseTitle("#general | A | B Server - Discord");
            Check(v.Channel == "#general | A" && v.Server == "B Server", "a '|' in a channel name: the server is after the last one; no double '#'");
            v = DiscordLogic.ParseTitle("@friend - Discord");
            Check(v.Dm && v.Channel == "@friend" && v.Server == "", "direct message: '@friend'");
            v = DiscordLogic.ParseTitle("Friends - Discord");
            Check(!v.Dm && v.Channel == "Friends" && v.Server == "", "pages like Friends keep their name (no '#')");
            v = DiscordLogic.ParseTitle("(3) general | Server - Discord");
            Check(v.Mentions == 3 && v.Channel == "#general", "'(3)' in front: 3 unread mentions");
            v = DiscordLogic.ParseTitle("• general | Server - Discord");
            Check(v.Unread && v.Channel == "#general", "'•' in front: unread");
            v = DiscordLogic.ParseTitle("Discord");
            Check(v != null && v.Channel == "" && v.Server == "", "just 'Discord': open, nothing in particular");
            Check(DiscordLogic.ParseTitle("") == null && DiscordLogic.ParseTitle(null) == null && DiscordLogic.ParseTitle("Discord Updater") == null
                  && DiscordLogic.ParseTitle("Some other window") == null, "not Discord's main window: nothing");

            Group("discord: in a call?");
            Func<bool, SonarState> sonar = active => new SonarState
            {
                Running = true, Channels = new Dictionary<string, SonarChannel> { { "chatRender", new SonarChannel { Volume = 0.7 } }, { "chatCapture", new SonarChannel { Volume = 1 } } },
                Apps = new Dictionary<string, List<SonarApp>> { { "chatCapture", new List<SonarApp> { new SonarApp { Name = "Discord", Active = active } } }, { "game", new List<SonarApp> { new SonarApp { Name = "Discord", Active = true } } } }
            };
            Check(DiscordLogic.InCall(sonar(true)) == true && DiscordLogic.InCall(sonar(false)) == false, "in a call when Discord is using the mic (Discord playing sound elsewhere doesn't count)");
            Check(DiscordLogic.InCall(null) == null && DiscordLogic.InCall(new SonarState { Error = "off" }) == null, "Sonar not running: can't tell");
            Check(DiscordLogic.InCall(new SonarState { Running = true, Apps = new Dictionary<string, List<SonarApp>>() }) == false, "nothing on the mic: not in a call");

            Group("discord: mute / deafen logic");
            bool mu = false, de = false;
            DiscordLogic.ToggleMute(ref mu, ref de);
            Check(mu && !de, "mute: muted");
            DiscordLogic.ToggleDeafen(ref mu, ref de);
            Check(mu && de, "deafen while muted: deafened (still muted underneath)");
            DiscordLogic.ToggleDeafen(ref mu, ref de);
            Check(mu && !de, "undeafen: back to just muted, like Discord");
            mu = false; DiscordLogic.ToggleDeafen(ref mu, ref de);
            DiscordLogic.ToggleMute(ref mu, ref de);
            Check(!mu && !de, "pressing mute while deafened undeafens and unmutes, like Discord");
            Check(DiscordLogic.KeysText("ctrl + shift + f9") == "Ctrl+Shift+F9" && DiscordLogic.KeysText("Shift+Ctrl+F9") == "Ctrl+Shift+F9"
                  && DiscordLogic.KeysText("alt+m") == "Alt+M" && DiscordLogic.KeysText("F24") == "F24" && DiscordLogic.KeysText("Ctrl+7") == "Ctrl+7", "key combos read and written the usual way");
            Check(DiscordLogic.ParseKeys("Ctrl+Shift+F9").SequenceEqual(new byte[] { 0x11, 0x10, 0x78 }), "…as Ctrl, Shift, F9 key codes");
            Check(DiscordLogic.ParseKeys("") == null && DiscordLogic.ParseKeys("Ctrl+") == null && DiscordLogic.ParseKeys("Ctrl+Shift") == null && DiscordLogic.ParseKeys("F25") == null
                  && DiscordLogic.ParseKeys("Ctrl+A+B") == null && DiscordLogic.ParseKeys("Ctrl+Ctrl+A") == null && DiscordLogic.ParseKeys("Ctrl+Enter") == null && DiscordLogic.ParseKeys(null) == null,
                  "…anything else is refused (no key, two keys, unknown keys)");

            Group("discord: on the bar");
            var dw = new DiscordWidget();
            var h = NewHost(dw, new Fake("z.one", "z", 900, 40));
            var src = DiscordSource.For(h);
            var ss = SonarSource.For(h);
            var sent = new List<string>();
            var pressed = new List<string>();
            ss.WriteHook = sent.Add;
            src.KeyHook = pressed.Add;
            var sec = Sec(h, "discord");
            Check(!Shown(sec), "not placed before the first reading");
            var looking = DiscordLogic.ParseTitle("voice chattington | The Group Chat - Discord");
            ss.SetTestState(sonar(true));
            src.SetTestState(new DiscordState { Running = true, View = looking, InCall = true });
            h.UpdateNow(dw);
            Func<string, TextBlock> part = tag => FindAll<TextBlock>(dw.View).FirstOrDefault(t => tag.Equals(t.Tag as string));
            Func<string, FrameworkElement> el = tag => FindAll<FrameworkElement>(dw.View).FirstOrDefault(e => tag.Equals(e.Tag as string));
            Func<string, TextBlock> glyphIn = tag => FindAll<TextBlock>(el(tag)).First();
            Check(Shown(sec) && dw.Visible && NoOverlap(h), "shown while Discord runs");
            Check(part("top").Text == "The Group Chat" && RunText(part("under")) == "● in call · #voice chattington" && part("icon").Foreground == DiscordLogic.CallGreen,
                  "server over '● in call · #channel', icon green in a call (" + part("top").Text + " / " + RunText(part("under")) + ")");
            Check(el("mentions") == null, "no mention badge (Discord doesn't share unread counts)");
            Check(el("dmute") != null && el("ddeafen") != null && glyphIn("dmute").Text == SonarWidget.MicOn && el("slash").Visibility == Visibility.Collapsed,
                  "a mic and a headphone icon after the names");
            Check(glyphIn("dmute").Foreground == Theme.Dim, "…grey until the Discord keybinds are set up");
            dw.ToggleMute();
            Check(pressed.Count == 0 && h.PanelOpen && dw.PanelView != null, "not set up yet: clicking the mic presses nothing and opens the set-up steps");
            h.ClosePanel(false);
            dw.KeysReady = true;
            dw.Refresh();
            dw.ToggleMute();
            Check(pressed.SequenceEqual(new[] { DiscordLogic.DefaultMuteKey }) && dw.Muted && glyphIn("dmute").Text == SonarWidget.MicOff && glyphIn("dmute").Foreground == Theme.Danger,
                  "set up: clicking the mic presses Discord's mute key (" + string.Join(", ", pressed) + ") and shows a red crossed-out mic");
            pressed.Clear();
            dw.ToggleDeafen();
            Check(pressed.SequenceEqual(new[] { DiscordLogic.DefaultDeafenKey }) && dw.Deafened && el("slash").Visibility == Visibility.Visible && glyphIn("ddeafen").Foreground == Theme.Danger,
                  "clicking the headphones presses the deafen key: red headphones with a slash");
            pressed.Clear();
            dw.ToggleMute();
            Check(!dw.Muted && !dw.Deafened && glyphIn("dmute").Text == SonarWidget.MicOn && el("slash").Visibility == Visibility.Collapsed, "mute while deafened: both back on, like Discord");
            dw.ToggleDeafen();
            pressed.Clear();
            dw.ResetStatus();
            Check(!dw.Muted && !dw.Deafened && pressed.Count == 0, "reset: icons back to on without pressing anything");
            pressed.Clear();
            Check(sent.Count == 0, "none of this touches Sonar");
            src.SetTestState(new DiscordState { Running = true, View = looking, InCall = false });
            h.UpdateNow(dw);
            Check(RunText(part("under")) == "#voice chattington" && part("icon").Foreground == DiscordLogic.Blurple, "not in a call: just the channel, icon in Discord blue");
            src.SetTestState(new DiscordState { Running = true, View = DiscordLogic.ParseTitle("@friend - Discord"), InCall = false });
            h.UpdateNow(dw);
            Check(part("top").Text == "Direct messages" && RunText(part("under")) == "@friend", "direct message: 'Direct messages' over '@friend'");
            src.SetTestState(new DiscordState { Running = true, View = null, InCall = false });
            h.UpdateNow(dw);
            Check(part("top").Text == "Discord" && RunText(part("under")) == "in the tray", "window closed to the tray: 'Discord' / 'in the tray'");
            dw.ShowNames = false;
            src.SetTestState(new DiscordState { Running = true, View = looking, InCall = true });
            h.UpdateNow(dw);
            Check(part("top").Text == "Discord" && RunText(part("under")) == "● in call", "names hidden (for screen sharing): 'Discord' / '● in call' only");
            dw.ShowNames = true;
            src.SetTestState(new DiscordState { Running = false });
            h.UpdateNow(dw);
            Check(!dw.Visible && NoOverlap(h), "Discord closed: the item goes away");

            Group("discord: pop-up");
            src.SetTestState(new DiscordState { Running = true, View = looking, InCall = true });
            dw.KeysReady = false;
            h.UpdateNow(dw);
            NoThrow("opens", delegate { h.TogglePanel(dw); });
            Check(h.PanelOpen && dw.PanelView != null, "…the Discord pop-up");
            Func<string, FrameworkElement> ptag = tag => FindAll<FrameworkElement>(h.LastPanelRoot).FirstOrDefault(e => tag.Equals(e.Tag as string));
            Action<FrameworkElement> click = e => e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Check(((TextBlock)ptag("status")).Text == "● In a call" && ((TextBlock)ptag("where")).Text == "Looking at #voice chattington in The Group Chat", "call status and where you are");
            Check(ptag("setup").Visibility == Visibility.Visible && ((TextBlock)ptag("steps")).Text.Contains("Toggle Mute  →  Ctrl+Shift+F9") && ((TextBlock)ptag("steps")).Text.Contains("Toggle Deafen  →  Ctrl+Shift+F10"),
                  "not set up: the steps, with the two key combos to give Discord");
            click(ptag("keysdone"));
            Check(dw.KeysReady && ptag("setup").Visibility == Visibility.Collapsed && ((TextBlock)ptag("keysline")).Text.Contains("Ctrl+Shift+F9"), "'Done, they're set': the steps go away");
            click(ptag("btn:mute"));
            Check(pressed.SequenceEqual(new[] { "Ctrl+Shift+F9" }) && FindAll<TextBlock>(ptag("btn:mute")).Any(t => t.Text == "Muted") && ((Border)ptag("btn:mute")).BorderBrush == Lumen.Danger,
                  "Mute button: presses the key, turns red and says 'Muted'");
            Check(glyphIn("dmute").Text == SonarWidget.MicOff, "…and the bar's mic shows it too");
            pressed.Clear();
            click(ptag("btn:deafen"));
            Check(pressed.SequenceEqual(new[] { "Ctrl+Shift+F10" }) && FindAll<TextBlock>(ptag("btn:deafen")).Any(t => t.Text == "Deafened"), "Deafen button: 'Deafened'");
            dw.ResetStatus();
            Check(ptag("slider:chat").IsEnabled && ((VolumeSlider)ptag("slider:chat")).Value == 0.7 && ptag("nosonar").Visibility == Visibility.Collapsed, "chat volume from Sonar (70%)");
            ((VolumeSlider)ptag("slider:chat")).SetUser(0.4);
            Check(sent.Contains("/volumeSettings/classic/chatRender/Volume/0.4"), "moving it sets Sonar's Chat channel (" + string.Join(", ", sent) + ")");
            ss.SetTestState(new SonarState { Error = "off" });
            dw.PanelView.Update();
            Check(ptag("nosonar").Visibility == Visibility.Visible && ptag("btn:mute") != null, "without Sonar: says where the volume comes from; Mute / Deafen still work");
            NoThrow("no reading at all", delegate { src.SetTestState(null); ss.SetTestState(null); dw.PanelView.Update(); dw.Refresh(); });
            h.ClosePanel(false);
            h.Shutdown();

            Group("discord: this PC (read only)");
            var live = new DiscordSource(h);
            NoThrow("reads Discord's window", delegate { live.Read(); });
            var ls = live.State;
            Check(ls != null, ls == null ? "no reading" : ls.Running ? "Discord running" + (ls.View == null ? " (in the tray)" : ", looking at a channel" + (ls.View.Server.Length > 0 ? " in a server" : ""))
                                                       + ", in a call: " + (ls.InCall == null ? "can't tell" : ls.InCall.Value ? "yes" : "no") : "Discord isn't running");
        }

        static void TestClipper()
        {
            Group("clipper: reading its status");
            var s = ClipperLogic.Parse("1\tBuffering\tMinecraft · last 30 s\t");
            Check(s.Running && s.Kind == ClipperKind.Recording && !s.Warning && s.Name == "Minecraft" && ClipperLogic.Status(s) == "recording", "'Buffering' with a game: recording it");
            s = ClipperLogic.Parse("1\tBuffering\tA · B · last 30 s\t");
            Check(s.Name == "A · B", "a game with a dot in its name keeps it");
            s = ClipperLogic.Parse("2\tBuffering\tMinecraft · last 30 s\tNo microphone was found.");
            Check(s.Kind == ClipperKind.Recording && s.Warning && s.Problem == "No microphone was found.", "recording with a warning");
            s = ClipperLogic.Parse("0\tIdle\tWaiting for a game\t");
            Check(s.Running && s.Kind == ClipperKind.Waiting && s.Name == "" && s.Detail == "Waiting for a game" && ClipperLogic.Status(s) == "not recording", "idle: running, not recording");
            s = ClipperLogic.Parse("2\tIdle\tWaiting for a game\tAlt+S is used by another app.");
            Check(s.Kind == ClipperKind.Waiting && s.Warning && s.Name == "", "idle with a warning (hotkey taken) isn't recording");
            s = ClipperLogic.Parse("3\tNot recording\tMinecraft\tRecording keeps failing.");
            Check(s.Kind == ClipperKind.Problem && s.Name == "Minecraft" && ClipperLogic.Status(s) == "not recording", "failing: a problem");
            s = ClipperLogic.Parse("3\tPicture blocked\tMinecraft · last 30 s\tx");
            Check(s.Kind == ClipperKind.Problem && s.Name == "Minecraft", "black picture: a problem, not 'recording'");
            s = ClipperLogic.Parse("0\tGame closed\tMinecraft · you can still save the ending\t");
            Check(s.Kind == ClipperKind.Waiting && s.Name == "Minecraft", "game closed: no longer recording");
            foreach (string odd in new[] { null, "", "Clipper", "x\ty\tz", "1\tBuffering" })
                Check(ClipperLogic.Parse(odd).Running && ClipperLogic.Parse(odd).Kind == ClipperKind.Waiting, "odd title '" + (odd ?? "null").Replace("\t", "|") + "': never claims to be recording");
            ClipperLogic.ReadSettings(s, new[] { "# comment=1", "clip_seconds=45", "clips_folder=D:\\Clips=x", "hotkey=Alt+S", "nonsense", "" });
            Check(s.Seconds == "45" && s.ClipsFolder == "D:\\Clips=x" && s.Hotkey == "Alt+S", "hotkey, length and folder from settings.ini");
            var sp = new ClipperState();
            ClipperLogic.ReadSettings(sp, new[] { "[general]", "; note=1", "hotkey = F9\r", "  clip_seconds =60", "clips_folder= D:\\Vidéos" });
            Check(sp.Hotkey == "F9" && sp.Seconds == "60" && sp.ClipsFolder == "D:\\Vidéos", "settings.ini written with spaces around '=', sections and ; comments still reads");

            Group("clipper: on the bar");
            var w = new ClipperWidget();
            var h = NewHost(w, new Fake("z.one", "z", 900, 40));
            var src = ClipperSource.For(h);
            var sec = Sec(h, "clipper");
            Check(!Shown(sec), "not placed before the first reading");
            Action<string> say = title => { src.SetTestState(title == null ? new ClipperState() : ClipperLogic.Parse(title)); h.UpdateNow(w); };
            Func<string, TextBlock> part = tag => FindAll<TextBlock>(w.View).First(t => tag.Equals(t.Tag as string));
            Func<System.Windows.Shapes.Ellipse> dot = () => FindAll<System.Windows.Shapes.Ellipse>(w.View).First(t => "dot".Equals(t.Tag as string));
            say("1\tBuffering\tMinecraft · last 30 s\t");
            Check(Shown(sec) && NoOverlap(h) && part("top").Text == "Minecraft" && part("under").Text == "recording" && dot().Fill == ClipperWidget.RecordingColor && dot().Visibility == Visibility.Visible, "recording: the game, 'recording' and a green dot");
            var ringShape = FindAll<System.Windows.Shapes.Path>(w.View).FirstOrDefault(t => "ring".Equals(t.Tag as string));
            Check(ringShape != null && ringShape.Stroke == ClipperWidget.RingColor && ringShape.Data.Bounds.Width > 13 && ringShape.Data.Bounds.Top > 1.5,
                  "the icon: a light grey ring, open at the top (" + (ringShape == null ? "none" : ringShape.Data.Bounds.ToString()) + ")");
            say("2\tBuffering\tMinecraft · last 30 s\tNo microphone was found.");
            Check(part("under").Text == "recording" && dot().Fill == Theme.Warn, "with a warning: amber");
            say("3\tNot recording\tMinecraft\tRecording keeps failing.");
            Check(part("under").Text == "not recording" && dot().Fill == Theme.Danger, "failing: red");
            say("0\tIdle\tWaiting for a game\t");
            Check(Shown(sec) && part("top").Text == "Clipper" && part("under").Text == "not recording" && dot().Visibility == Visibility.Visible && dot().Fill == Theme.Dim && ringShape.Stroke == ClipperWidget.RingColor, "idle: 'Clipper', the same ring with a grey dot");
            NoThrow("pop-up opens", delegate { h.TogglePanel(w); });
            Func<string> status = () => FindAll<TextBlock>(h.LastPanelRoot).First(t => "status".Equals(t.Tag as string)).Text;
            Func<string, Border> el = tag => FindAll<Border>(h.LastPanelRoot).FirstOrDefault(b => tag.Equals(b.Tag as string));
            Func<string, bool> has = text => FindAll<TextBlock>(h.LastPanelRoot).Any(t => t.Text == text);
            Check(h.PanelOpen && status() == "Idle" && has("Waiting for a game"), "…with Clipper's own words, as in its tray pop-up");
            Check(el("save") != null && el("save").Cursor == null && el("segment-on") != null && FindAll<TextBlock>(el("segment-on")).Any(t => t.Text == "Games") && has("Starts by itself when a game opens."),
                  "idle: Save can't be pressed, Games is lit and says it starts by itself");
            Check(FindAll<TextBlock>(el("save")).Any() && FindAll<TextBlock>(el("save")).All(t => t.Foreground == Lumen.Muted),
                  "…and its greyed-out words are Lumen's muted grey (subtle is too faint on that button's grey)");
            var sent = new List<int>();
            var opened = new List<string>();
            ClipperSource.SendHook = m => sent.Add(m);
            ClipperSource.OpenHook = (path, args) => opened.Add(path + "|" + args);
            Action<FrameworkElement> click = e => e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            try
            {
                click(el("save"));
                Check(sent.Count == 0 && h.PanelOpen, "…and clicking it sends nothing");
                var rs = ClipperLogic.Parse("1\tBuffering\tMinecraft · last 30 s\t");
                rs.Hotkey = "Alt+S"; rs.Seconds = "30"; rs.LibraryExe = @"C:\Clipper\library.exe"; rs.ClipsFolder = @"D:\Clips"; rs.ClipsFolderFound = true;
                src.SetTestState(rs); h.UpdateNow(w);
                Check(status() == "Buffering" && has("Minecraft · last 30 s") && has("Save last 30 s") && has("Alt+S"), "an open pop-up follows along: recording Minecraft, 'Save last 30 s' with its hotkey");
                click(el("save"));
                Check(sent.SequenceEqual(new[] { ClipperSource.SaveClip }) && !h.PanelOpen, "Save sends Clipper its save hotkey and closes the pop-up");
                h.TogglePanel(w);
                click(el("segment"));
                Check(sent.Count == 1 && h.PanelOpen, "Monitor / Window only show what is recorded: clicking them sends nothing and the pop-up stays open");
                h.ClosePanel(false);
                h.TogglePanel(w); click(el("tool:Library"));
                h.TogglePanel(w); click(el("tool:Folder"));
                h.TogglePanel(w); click(el("tool:Settings"));
                Check(opened.SequenceEqual(new[] { @"C:\Clipper\library.exe|", @"D:\Clips|", @"C:\Clipper\library.exe|--settings" }), "Library, Folder and Settings open Clipper's library, the clips folder and its settings");
                h.TogglePanel(w); click(el("tool:Quit"));
                Check(sent.Last() == ClipperSource.Close, "Quit asks Clipper to close, as its own Quit does");
                say("1\tBuffering\tDesktop · last 30 s\t");
                h.TogglePanel(w);
                Check(FindAll<TextBlock>(el("segment-on")).Any(t => t.Text == "Monitor") && !has("Starts by itself when a game opens."), "recording the desktop: Monitor is lit");
                say("0\tIdle\tAutomatic recording is off\t");
                Check(has("Pick Games to record games again."), "automatic recording off: says how to turn it back on");
                say("1\tBuffering\tMinecraft · last 30 s\t");
                opened.Clear(); click(el("tool:Library"));
                Check(opened.Count == 0 && h.PanelOpen, "no library found: its button does nothing");
            }
            finally { ClipperSource.SendHook = null; ClipperSource.OpenHook = null; }
            h.ClosePanel(false);
            say(null);
            Check(!w.Visible && NoOverlap(h), "Clipper closed: the item goes away");
            h.Shutdown();

            TestStartMenu();

            Group("clipper: this PC (read only)");
            var live = new ClipperSource();
            NoThrow("reads Clipper's window", delegate { live.Read(); });
            var ls = live.State;
            Check(ls != null && !live.Read(), !ls.Running ? "Clipper isn't running" : "Clipper running: " + ls.Kind + ", hotkey " + (ls.Hotkey.Length > 0 ? "read" : "not found") + ", library " + (live.Library != null ? "found" : "not found"));
        }

        static void TestStartMenu()
        {
            Group("start menu shortcut (so search finds the app)");
            string tmp = Path.Combine(Path.GetTempPath(), "tbw-selftest-" + Guid.NewGuid().ToString("N"));
            try
            {
                string exe = Path.Combine(tmp, "app", "TaskbarWidgets.exe"), lnk = Path.Combine(tmp, "menu", StartMenu.Name + ".lnk");
                Check(StartMenu.Ensure(Path.Combine(tmp, "menu"), exe) && File.Exists(lnk) && string.Equals(StartMenu.Target(lnk), exe, StringComparison.OrdinalIgnoreCase),
                      "makes a 'Taskbar Widgets' shortcut that opens the running exe");
                Check(!StartMenu.Ensure(Path.Combine(tmp, "menu"), exe), "…and leaves a correct one alone");
                string moved = Path.Combine(tmp, "moved", "TaskbarWidgets.exe");
                Check(StartMenu.Ensure(Path.Combine(tmp, "menu"), moved) && string.Equals(StartMenu.Target(lnk), moved, StringComparison.OrdinalIgnoreCase), "the app moved: the shortcut follows");
                Check(!StartMenu.Ensure(Path.Combine(tmp, "menu"), Path.Combine(tmp, "TaskbarWidgets.new.exe")) && string.Equals(StartMenu.Target(lnk), moved, StringComparison.OrdinalIgnoreCase),
                      "a test build never takes the shortcut over");
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        static void TestSonar()
        {
            Group("steelseries: reading Sonar");
            Check(SonarLogic.GgAddress("{\"encryptedAddress\":\"127.0.0.1:51228\",\"ggEncryptedAddress\":\"127.0.0.1:6327\"}") == "127.0.0.1:6327", "GG's address from coreProps.json");
            Check(SonarLogic.GgAddress("{\"ggEncryptedAddress\":\"10.0.0.5:6327\"}") == null && SonarLogic.GgAddress("{\"ggEncryptedAddress\":\"127.0.0.1:6327/../x\"}") == null
                  && SonarLogic.GgAddress("not json") == null && SonarLogic.GgAddress("{}") == null, "…only ever this PC (127.0.0.1); anything else is ignored");
            Func<bool, bool, string, object> sub = (enabled, ready, addr) => J.Parse("{\"subApps\":{\"sonar\":{\"isEnabled\":" + (enabled ? "true" : "false") + ",\"isReady\":" + (ready ? "true" : "false")
                                                                              + ",\"metadata\":{\"webServerAddress\":\"" + addr + "\"}}}}");
            string why;
            Check(SonarLogic.SonarAddress(sub(true, true, "http://127.0.0.1:51376/"), out why) == "http://127.0.0.1:51376", "Sonar's own address");
            Check(SonarLogic.SonarAddress(sub(false, true, "http://127.0.0.1:1"), out why) == null && why.Contains("turned off")
                  && SonarLogic.SonarAddress(sub(true, false, "http://127.0.0.1:1"), out why) == null && why.Contains("starting")
                  && SonarLogic.SonarAddress(sub(true, true, "http://evil.example.com:80"), out why) == null
                  && SonarLogic.SonarAddress(J.Parse("{\"subApps\":{}}"), out why) == null && why.Contains("isn't installed"), "…turned off / starting / not this PC / not installed");
            string classic = "{\"masters\":{\"stream\":{},\"classic\":{\"volume\":0.8,\"muted\":false}},\"devices\":{"
                           + "\"game\":{\"stream\":{},\"classic\":{\"volume\":0.5,\"muted\":true}},\"chatRender\":{\"stream\":{},\"classic\":{\"volume\":1.0,\"muted\":false}},"
                           + "\"chatCapture\":{\"stream\":{},\"classic\":{\"volume\":0.9,\"muted\":false}},\"media\":{\"stream\":{},\"classic\":{\"volume\":1.4,\"muted\":false}},"
                           + "\"aux\":{\"stream\":{},\"classic\":{}}}}";
            var vols = SonarLogic.ParseVolumes(J.Parse(classic), false);
            Check(vols.Count == 5 && vols["master"].Volume == 0.8 && vols["game"].Muted && vols["game"].Volume == 0.5 && vols["chatCapture"].Volume == 0.9 && !vols.ContainsKey("aux"),
                  "classic volumes; a channel without a reading is left out");
            Check(vols["media"].Volume == 1, "…out-of-range volume clamped");
            string streamer = "{\"masters\":{\"stream\":{\"streaming\":{\"volume\":1.0,\"muted\":false},\"monitoring\":{\"volume\":0.6,\"muted\":true}},\"classic\":{\"volume\":0.0,\"muted\":false}},"
                            + "\"devices\":{\"game\":{\"stream\":{\"streaming\":{\"volume\":1.0,\"muted\":false},\"monitoring\":{\"volume\":0.25,\"muted\":false}},\"classic\":{\"volume\":0.0}}}}";
            var sv = SonarLogic.ParseVolumes(J.Parse(streamer), true);
            Check(sv["master"].Volume == 0.6 && sv["master"].Muted && sv["game"].Volume == 0.25, "streamer mode: the monitoring mix (what you hear)");
            Check(SonarLogic.ParseVolumes(null, false).Count == 0 && SonarLogic.ParseVolumes(J.Parse("[]"), true).Count == 0, "…nothing usable: no channels");
            string routing = "[{\"role\":\"chatRender\",\"dataFlow\":\"render\",\"audioSessions\":["
                           + "{\"processName\":\"Idle\",\"isSystemSound\":true,\"state\":\"inactive\",\"displayName\":\"Idle\"},"
                           + "{\"processName\":\"Discord\",\"isSystemSound\":false,\"state\":\"inactive\",\"displayName\":\"Discord\"},"
                           + "{\"processName\":\"Discord\",\"isSystemSound\":false,\"state\":\"active\",\"displayName\":\"Discord\"}]},"
                           + "{\"role\":\"game\",\"audioSessions\":[{\"processName\":\"zz.exe\",\"isSystemSound\":false,\"state\":\"inactive\",\"displayName\":\"\"},"
                           + "{\"processName\":\"Valorant\",\"isSystemSound\":false,\"state\":\"active\",\"displayName\":\"VALORANT\"},{\"bad\":1}]},{\"no\":\"role\"}]";
            var apps = SonarLogic.ParseRouting(J.Parse(routing));
            Check(apps["chatRender"].Count == 1 && apps["chatRender"][0].Name == "Discord" && apps["chatRender"][0].Active, "apps per channel: system sounds and 'Idle' skipped, the same app once (active if any of it is)");
            Check(apps["game"].Select(a => a.Name).SequenceEqual(new[] { "VALORANT", "zz" }), "…playing ones first, '.exe' dropped (" + string.Join(",", apps["game"].Select(a => a.Name)) + ")");
            Check(SonarLogic.ParseRouting(null).Count == 0 && SonarLogic.ParseRouting(J.Parse("{}")).Count == 0, "…odd routing data: nothing");
            Check(SonarLogic.WritePath(false, "game", 0.5, null) == "/volumeSettings/classic/game/Volume/0.5" && SonarLogic.WritePath(false, "chatCapture", null, true) == "/volumeSettings/classic/chatCapture/Mute/true"
                  && SonarLogic.WritePath(false, "master", 1.7, null) == "/volumeSettings/classic/master/Volume/1" && SonarLogic.WritePath(false, "master", 0.3333333, null) == "/volumeSettings/classic/master/Volume/0.333",
                  "classic changes: Volume (0-1) and Mute");
            Check(SonarLogic.WritePath(true, "media", 0.25, null) == "/volumeSettings/streamer/monitoring/media/volume/0.25" && SonarLogic.WritePath(true, "media", null, false) == "/volumeSettings/streamer/monitoring/media/isMuted/false",
                  "streamer changes go to the monitoring mix");
            Check(SonarLogic.WritePath(false, "../x", 0.5, null) == null && SonarLogic.WritePath(false, "game", null, null) == null, "…only known channels");
            Check(SonarLogic.Pct(0.505) == "51%" && SonarLogic.Pct(2) == "100%" && SonarLogic.Pct(-1) == "0%", "percent");
            var five = new[] { "A", "B", "C", "D", "E", "F" }.Select(n => new SonarApp { Name = n }).ToList();
            Check(SonarLogic.AppsText(five, 4) == "A  ·  B  ·  C  ·  D  ·  +2" && SonarLogic.AppsText(null, 4) == "", "app list text: '+2' for the rest");
            var st0 = new SonarState { Running = true, Channels = vols };
            var st1 = st0.With("game", 0.1, false);
            Check(st0.Get("game").Volume == 0.5 && st0.Get("game").Muted && st1.Get("game").Volume == 0.1 && !st1.Get("game").Muted && st1.Get("master").Volume == 0.8, "a local change makes a copy (the old reading is untouched)");

            Group("steelseries: on the bar");
            var bar = new SonarBar();
            var h = NewHost(bar, new Fake("z.one", "z", 900, 40));
            var src = SonarSource.For(h);
            var sent = new List<string>();
            src.WriteHook = sent.Add;
            var sec = Sec(h, "steelseries");
            Check(!Shown(sec), "not placed before the first reading");
            Func<SonarState> fresh = () => new SonarState { Running = true, Channels = SonarLogic.ParseVolumes(J.Parse(classic), false), Apps = apps };
            src.SetTestState(fresh());
            src.SetTestMoments(null);
            h.UpdateNow(bar);
            Func<string, FrameworkElement> part = tag => FindAll<FrameworkElement>(bar.View).First(e => (e.Tag as string) == tag);
            Func<string, List<string>> texts = tag => FindAll<TextBlock>(part(tag)).Select(t => t.Text).ToList();
            var badge = (Border)part("moments");
            var momentsLine = (TextBlock)badge.Child;
            Func<string> micGlyph = () => FindAll<TextBlock>(part("mic")).First().Text;
            Func<double> meter = () => FindAll<Border>(part("meter")).Last().Width;
            Check(Shown(sec) && NoOverlap(h) && part("mic").Visibility == Visibility.Visible, "placed once Sonar answers");
            Check(micGlyph() == SonarWidget.MicOn && texts("volume").SequenceEqual(new[] { "VALORANT +1", "80%" }),
                  "mic, then what's playing and the volume 80% (" + string.Join(" ", texts("volume")) + ")");
            Check(Math.Abs(meter() - 0.8 * SonarBar.MeterWidth) < 1e-9, "…over a meter filled to 80%");
            var row = (StackPanel)bar.View;
            Check(row.Children.IndexOf(badge) == row.Children.Count - 1 && badge.Visibility == Visibility.Collapsed, "the REC badge sits on the right, hidden while Moments isn't capturing");
            var quiet = fresh(); quiet.Apps = new Dictionary<string, List<SonarApp>> { { "game", new List<SonarApp> { new SonarApp { Name = "Steam" } } } };
            src.SetTestState(quiet); h.UpdateNow(bar);
            Check(texts("volume").SequenceEqual(new[] { "VOLUME", "80%" }), "…nothing playing: VOLUME");
            Check(SonarLogic.NowPlaying(null) == null && SonarLogic.NowPlaying(new SonarState()) == null
                  && SonarLogic.NowPlaying(new SonarState { Apps = new Dictionary<string, List<SonarApp>> { { "chatCapture", new List<SonarApp> { new SonarApp { Name = "Discord", Active = true } } } } }) == null,
                  "…the mic channel doesn't count as playing");
            src.SetTestState(fresh());
            src.SetTestMoments(new MomentsInfo { Running = true, Game = "Roblox" });
            h.UpdateNow(bar);
            Check(badge.Visibility == Visibility.Visible && momentsLine.Text == "● REC ROBLOX" && momentsLine.Foreground == Theme.Danger && badge.BorderBrush == Theme.Danger, "Moments capturing a game: red '● REC ROBLOX' badge");
            src.SetTestMoments(new MomentsInfo { Running = true, Game = "", Desktop = true }); h.UpdateNow(bar);
            Check(momentsLine.Text == "● REC DESKTOP", "…desktop recording: '● REC DESKTOP'");
            src.SetTestMoments(new MomentsInfo { Running = false, Game = "Roblox" }); h.UpdateNow(bar);
            Check(badge.Visibility == Visibility.Collapsed, "…Moments turned off: no badge");
            src.SetTestMoments(null); h.UpdateNow(bar);
            double w1 = sec.Width;
            bar.ToggleMic();
            Check(sent.SequenceEqual(new[] { "/volumeSettings/classic/chatCapture/Mute/true" }), "clicking the mic mutes it (" + string.Join(", ", sent) + ")");
            var micIcon = FindAll<TextBlock>(part("mic")).First();
            Check(micIcon.Text == SonarWidget.MicOff && micIcon.Foreground == Theme.Danger, "…at once: crossed-out mic in red");
            Check(sec.Width == w1, "…without changing the width");
            sent.Clear();
            bar.ToggleMic();
            Check(sent.SequenceEqual(new[] { "/volumeSettings/classic/chatCapture/Mute/false" }) && micGlyph() == SonarWidget.MicOn, "clicking again unmutes it");
            sent.Clear();
            src.SetTestState(fresh().With("chatCapture", 0, false));
            h.UpdateNow(bar);
            Check(micGlyph() == SonarWidget.MicOff, "a mic turned all the way down counts as muted");
            bar.ToggleMic();
            Check(sent.Contains("/volumeSettings/classic/chatCapture/Volume/1") && sent.Contains("/volumeSettings/classic/chatCapture/Mute/false"), "…and clicking brings it back up (" + string.Join(", ", sent) + ")");
            src.SetTestState(fresh().With("master", null, true));
            h.UpdateNow(bar);
            Check(texts("volume").SequenceEqual(new[] { "MUTED", "80%" }) && FindAll<TextBlock>(part("volume")).First().Foreground == Theme.Danger
                  && FindAll<Border>(part("meter")).Last().Background == Theme.Danger, "master muted: MUTED and a red meter");
            src.SetTestState(new SonarState { Error = "SteelSeries GG isn't running." });
            h.UpdateNow(bar);
            Check(part("mic").Visibility == Visibility.Collapsed && texts("volume").Contains("OFF") && meter() == 0 && Shown(sec) && NoOverlap(h), "Sonar not running: the mic drops out, volume says OFF");
            var menu = bar.MenuItems();
            Check(!menu.Any(m => m.Label == "Mute microphone"), "…and the menu has no mic entry then");
            Check(SonarLogic.MomentsAddress(J.Parse("{\"subApps\":{\"moments\":{\"isEnabled\":true,\"isRunning\":true,\"metadata\":{\"encryptedWebServerAddress\":\"127.0.0.1:51237\"}}}}")) == "127.0.0.1:51237"
                  && SonarLogic.MomentsAddress(J.Parse("{\"subApps\":{\"moments\":{\"isEnabled\":true,\"isRunning\":false,\"metadata\":{\"encryptedWebServerAddress\":\"127.0.0.1:51237\"}}}}")) == null
                  && SonarLogic.MomentsAddress(J.Parse("{\"subApps\":{\"moments\":{\"isEnabled\":true,\"isRunning\":true,\"metadata\":{\"encryptedWebServerAddress\":\"8.8.8.8:443\"}}}}")) == null
                  && SonarLogic.MomentsAddress(J.Parse("{}")) == null, "Moments' address: only this PC, only while it runs");
            string idle = "{\"MomentsStatus\": {\"status\":\"enabled\",\"recording_mode\":0,\"game\":{\"id\":0,\"name\":\"\",\"capture_enabled\":false},\"window_handle\":0,\"desktop_mode_running\":false}}";
            string playing = "{\"MomentsStatus\": {\"status\":\"enabled\",\"game\":{\"id\":7,\"name\":\"Roblox\",\"capture_enabled\":true},\"desktop_mode_running\":false}}";
            string notCaptured = "{\"MomentsStatus\": {\"status\":\"enabled\",\"game\":{\"id\":7,\"name\":\"Roblox\",\"capture_enabled\":false},\"desktop_mode_running\":false}}";
            var mi = SonarLogic.ParseMoments(J.Parse(idle));
            Check(mi != null && mi.Running && mi.Game == "" && !mi.Desktop && SonarLogic.MomentsText(mi) == null, "Moments status: on, no game -> nothing to show");
            Check(SonarLogic.MomentsText(SonarLogic.ParseMoments(J.Parse(playing))) == "ROBLOX" && SonarLogic.MomentsText(SonarLogic.ParseMoments(J.Parse(notCaptured))) == null,
                  "…a game it captures -> ROBLOX; a game with capture turned off -> nothing");
            Check(!SonarLogic.ParseMoments(J.Parse("{\"MomentsStatus\":{\"status\":\"disabled\"}}")).Running && SonarLogic.ParseMoments(J.Parse("{}")) == null && SonarLogic.ParseMoments(null) == null,
                  "…turned off / odd replies");

            Group("steelseries: pop-up");
            sent.Clear();
            src.SetTestState(fresh());
            src.SetTestMoments(new MomentsInfo { Running = true, Game = "Roblox" });
            h.UpdateNow(bar);
            NoThrow("opens", delegate { h.TogglePanel(bar); });
            Check(h.PanelOpen && src.Panel != null, "…the Sonar mixer");
            var root = h.LastPanelRoot;
            Func<string, FrameworkElement> tagged = tag => FindAll<FrameworkElement>(h.LastPanelRoot).FirstOrDefault(e => (e.Tag as string) == tag);
            Check(SonarLogic.Keys.All(k => tagged("row:" + k) != null), "a row for each channel: Master, Game, Chat, Media, Aux, Mic");
            Check(((TextBlock)tagged("mode")).Text == "Classic mode", "mode shown");
            Check(((TextBlock)tagged("momentsline")).Text == "● Moments is capturing Roblox", "Moments line: what it's capturing");
            Check(((TextBlock)tagged("apps:chatRender")).Text == "Discord" && ((TextBlock)tagged("apps:game")).Text == "VALORANT  ·  zz", "apps listed under their channel");
            Check(tagged("row:aux").Opacity < 1 && !((VolumeSlider)tagged("slider:aux")).IsEnabled, "a channel without a reading is greyed out");
            var gameRow = FindAll<TextBlock>(tagged("row:game")).Select(t => t.Text).ToList();
            Check(gameRow.Contains("muted") && ((TextBlock)tagged("mute:game")).Foreground == Lumen.Danger, "a muted channel says so in red");
            ((VolumeSlider)tagged("slider:media")).SetUser(0.3);
            Check(sent.Contains("/volumeSettings/classic/media/Volume/0.3") && Math.Abs(src.State.Get("media").Volume - 0.3) < 1e-9, "dragging a slider sets that channel (" + string.Join(", ", sent) + ")");
            Check(FindAll<TextBlock>(tagged("row:media")).Any(t => t.Text == "30%"), "…and shows it at once");
            sent.Clear();
            ((VolumeSlider)tagged("slider:game")).SetUser(0.7);
            Check(sent.Contains("/volumeSettings/classic/game/Volume/0.7") && sent.Contains("/volumeSettings/classic/game/Mute/false"), "moving a muted channel's slider unmutes it, like Windows");
            sent.Clear();
            Action<FrameworkElement> click = el => el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            click(tagged("mute:chatCapture"));
            Check(sent.SequenceEqual(new[] { "/volumeSettings/classic/chatCapture/Mute/true" }) && micGlyph() == SonarWidget.MicOff, "the mic's mute button in the pop-up also updates the bar");
            sent.Clear();
            src.SetTestState(fresh().With("master", 0.42, null));
            h.UpdateNow(bar);
            Check(ReferenceEquals(root, h.LastPanelRoot), "updates in place (no flicker)");
            var st = fresh(); st.Stream = true;
            src.SetTestState(st);
            h.UpdateNow(bar);
            ((VolumeSlider)tagged("slider:chatRender")).SetUser(0.5);
            Check(((TextBlock)tagged("mode")).Text.StartsWith("Streamer mode") && sent.Contains("/volumeSettings/streamer/monitoring/chatRender/volume/0.5"), "streamer mode: says so, and changes the monitoring mix");
            src.SetTestState(new SonarState { Error = "Sonar is turned off in SteelSeries GG." });
            h.UpdateNow(bar);
            Check(((TextBlock)tagged("note")).Text == "Sonar is turned off in SteelSeries GG." && tagged("row:master").Opacity < 1, "Sonar off: says why, rows greyed out");
            NoThrow("no reading at all", delegate { src.SetTestState(null); src.Panel.Update(); });
            h.ClosePanel(false);
            h.Shutdown();

            Group("steelseries: this PC (read only)");
            var live = new SonarSource(h);
            NoThrow("reads Sonar", delegate { live.Poll(); });
            var ls = live.State;
            Check(ls != null && (ls.Running ? ls.Get("master") != null : ls.Error != null),
                  ls == null ? "no reading" : ls.Running ? "Sonar " + (ls.Stream ? "streamer" : "classic") + " mode, " + ls.Channels.Count + " channels, master " + SonarLogic.Pct(ls.Get("master").Volume)
                      + ", mic " + (ls.Get("chatCapture") == null ? "?" : ls.Get("chatCapture").Muted ? "muted" : "on") : "not running: " + ls.Error);
        }

        static void TestNetwork()
        {
            Group("network: maths");
            var st = NetMath.Stats(new double?[] { 10, null, 20, 30 }, 30);
            Check(st.Count == 4 && st.LossPct == 25 && st.Avg == 20 && st.Jitter == 10 && st.Last == 30 && !st.Down, "ping stats: average, loss, jitter, last");
            Check(NetMath.Stats(new double?[] { 1, null, null, null }, 30).Down && !NetMath.Stats(new double?[] { null, null }, 30).Down
                  && NetMath.Stats(null, 30).Count == 0 && NetMath.Stats(new double?[] { 5, double.NaN }, 30).Last == null, "three unanswered in a row = down; NaN counts as lost");
            Check(NetMath.Stats(new double?[] { 900, 900, 10, 20 }, 2).Avg == 15, "…over the newest readings only");
            Func<double?, double, NetPingStats> ps = (avg, loss) => new NetPingStats { Count = 30, Avg = avg, Last = avg, LossPct = loss };
            Check(NetMath.Quality(false, ps(10, 0), ps(10, 0)) == 3 && NetMath.Quality(true, new NetPingStats(), null) == -1
                  && NetMath.Quality(true, ps(20, 0), ps(20, 0)) == 0 && NetMath.Quality(true, ps(100, 0), ps(100, 0)) == 1 && NetMath.Quality(true, ps(200, 0), ps(200, 0)) == 2
                  && NetMath.Quality(true, ps(20, 0), ps(20, 3.4)) == 1 && NetMath.Quality(true, ps(20, 0), ps(20, 10)) == 2
                  && NetMath.Quality(true, new NetPingStats { Count = 5, Down = true }, ps(20, 0)) == 3, "quality: offline / checking / good / fair (80 ms, 3% loss) / poor (150 ms, 10% loss)");
            Check(NetMath.PingText(null) == "–" && NetMath.PingText(0.4) == "<1 ms" && NetMath.PingText(23.6) == "24 ms" && NetMath.PingText(1200) == "1.2 s" && NetMath.PingText(double.NaN) == "–", "ping text");
            Check(NetMath.MbpsText(850e3) == "850 kbps" && NetMath.MbpsText(45.34e6) == "45.3 Mbps" && NetMath.MbpsText(99.96e6) == "100 Mbps" && NetMath.MbpsText(245.4e6) == "245 Mbps"
                  && NetMath.MbpsText(1.234e9) == "1.23 Gbps" && NetMath.MbpsText(null) == "–", "speed text in Mbps");
            Check(NetMath.BusyText(57).EndsWith("about 57 minutes.") && NetMath.BusyText(0).EndsWith("a minute.") && NetMath.BusyText(180).EndsWith("about 3 hours."), "server busy: how long to wait");
            Check(NetMath.BytesText(1000) == "under 1 MB" && NetMath.BytesText(312L << 20) == "312 MB" && NetMath.BytesText(1536L << 20) == "1.5 GB", "data used text");
            string netsh = "\r\nThere are 2 interfaces on the system: \r\n\r\n    Name                   : Wi-Fi 2\r\n    State                  : disconnected\r\n\r\n"
                         + "    Name                   : Wi-Fi\r\n    Description            : Intel(R) Wireless-AC 9260\r\n    Physical address       : 68:7a:64:6e:b4:b9\r\n    State                  : connected\r\n"
                         + "    SSID                   : Campus_WiFi\r\n    BSSID                  : aa:bb:cc:dd:ee:ff\r\n    Radio type             : 802.11ac\r\n    Band                   : 5 GHz\r\n"
                         + "    Receive rate (Mbps)    : 433.3\r\n    Signal                 : 85% \r\n";
            var nd = NetMath.ParseNetsh(netsh);
            var wi = new NetInfo();
            NetMath.ApplyWifi(wi, nd);
            Check(nd != null && nd["Name"] == "Wi-Fi" && nd["Physical address"] == "68:7a:64:6e:b4:b9", "netsh: the connected interface is picked (and a MAC address isn't split at its colons)");
            Check(wi.Ssid == "Campus_WiFi" && wi.Signal == 85 && wi.Band == "5 GHz" && wi.Radio == "802.11ac" && wi.RxMbps == 433.3, "…Wi-Fi name, signal, band (not confused by BSSID)");
            Check(NetMath.ParseNetsh("    Name : Wi-Fi\r\n    State : disconnected\r\n") == null && NetMath.ParseNetsh(null) == null
                  && NetMath.ParseNetsh("Network shell commands need location permission to access WLAN information.") == null, "netsh: nothing connected / no permission -> nothing");
            NoThrow("Wi-Fi fields: missing or odd values", delegate { var x = new NetInfo(); NetMath.ApplyWifi(x, new Dictionary<string, string> { { "Signal", "lots" } }); NetMath.ApplyWifi(x, null); NetMath.ApplyWifi(null, nd); });
            var samples = new List<KeyValuePair<double, long>> { new KeyValuePair<double, long>(0.2, 100), new KeyValuePair<double, long>(1.0, 1000), new KeyValuePair<double, long>(2.0, 3000), new KeyValuePair<double, long>(3.0, 5000) };
            Check(NetMath.SteadyRate(samples) == 2000 && NetMath.SteadyRate(new List<KeyValuePair<double, long>> { new KeyValuePair<double, long>(0.5, 500) }) == 1000
                  && NetMath.SteadyRate(null) == 0, "speed test: the first second (TCP ramp-up) is left out");
            var wifi = new NetInfo { Connected = true, Wireless = true, Kind = "Wi-Fi", Gateway = "192.168.1.1" };
            var wired = new NetInfo { Connected = true, Kind = "Ethernet", Gateway = "192.168.1.1" };
            Check(NetMath.Diagnose(new NetInfo(), null, null).StartsWith("Not connected") && NetMath.Diagnose(wifi, ps(2, 0), new NetPingStats()).StartsWith("Checking"), "diagnosis: not connected / checking");
            Check(NetMath.Diagnose(wifi, ps(45, 0), ps(60, 0)).Contains("Wi-Fi") && NetMath.Diagnose(wired, ps(45, 0), ps(60, 0)).Contains("cable or router"), "…router slow: your Wi-Fi (or cable)");
            Check(NetMath.Diagnose(wifi, ps(3, 0), new NetPingStats { Count = 30, Down = true, LossPct = 100 }).Contains("past your router"), "…router fine, internet down: past your router");
            Check(NetMath.Diagnose(wifi, ps(3, 0), ps(200, 0)).Contains("provider") && NetMath.Diagnose(wifi, ps(3, 0), ps(20, 0)).StartsWith("Everything looks good"), "…router fine, internet slow: provider; all fine");
            Check(NetMath.Diagnose(wifi, new NetPingStats { Count = 30, LossPct = 100, Down = true }, ps(200, 0)).Contains("hard to tell"), "…router ignores pings: says it can't tell");
            var weakWifi = wifi.Copy(); weakWifi.Signal = 25;
            Check(NetMath.Diagnose(weakWifi, ps(3, 0), ps(20, 0)).Contains("signal is weak (25%)"), "…a weak Wi-Fi signal is mentioned");
            var pushed = new double?[0];
            for (int i = 0; i < 100; i++) pushed = NetMath.Push(pushed, i % 7 == 0 ? (double?)null : i, NetSource.HistoryLength);
            Check(pushed.Length == NetSource.HistoryLength && pushed[pushed.Length - 1] == 99 && pushed.Contains(null), "ping history keeps the newest " + NetSource.HistoryLength);

            Group("network: on the bar");
            var nw = new NetworkWidget();
            var h = NewHost(nw, new Fake("z.one", "z", 900, 40));
            var sys = SystemSource.For(h);
            var src = NetSource.For(h);
            var sec = Sec(h, "network");
            Func<double?, SysFast> fast = d => new SysFast { Cpu = 1, MemTotal = 1, Down = d, Up = d == null ? (double?)null : d / 4, DownHist = new double[] { 1, 2, 3 }, UpHist = new double[] { 1, 1, 1 } };
            Func<NetInfo, double?, NetState> net = (info, ms) => new NetState
            {
                Info = info, Router = Enumerable.Repeat((double?)2, 20).ToArray(), Internet = Enumerable.Repeat(ms, 20).ToArray()
            };
            Check(!Shown(sec), "not placed before the first reading");
            var home = new NetInfo { Connected = true, Wireless = true, Kind = "Wi-Fi", Adapter = "Intel(R) Wireless-AC 9260", LocalIp = "192.168.1.23", Gateway = "192.168.1.1",
                                     Dns = "192.168.1.1", LinkBps = 866700000, Ssid = "Home", Signal = 85, Band = "5 GHz", Radio = "802.11ac" };
            sys.SetTestState(fast(3.2 * 1048576), new SysGpu());
            src.SetTestState(net(home, 20), new SpeedTestResult());
            h.UpdateNow(nw);
            Func<List<string>> barTexts = () => FindAll<TextBlock>(nw.View).Where(t => t.Visibility == Visibility.Visible && t.Text.Length > 0).Select(t => t.Text).ToList();
            Func<string, TextBlock> barText = txt => FindAll<TextBlock>(nw.View).First(t => t.Text == txt);
            Check(Shown(sec) && NoOverlap(h), "placed once there is a reading");
            var netRow = (Panel)nw.View;
            Check(barTexts().OrderBy(x => x).SequenceEqual(new[] { "20", "ms", "↓ 3.2 MB/s", "↑ 819 KB/s" }.OrderBy(x => x))
                  && "signal".Equals(((FrameworkElement)netRow.Children[0]).Tag) && "ping".Equals(((FrameworkElement)netRow.Children[1]).Tag) && "rates".Equals(((FrameworkElement)netRow.Children[2]).Tag),
                  "signal bars and ping first, then download over upload (" + string.Join(" | ", barTexts()) + ")");
            Check(barText("20").Foreground == Theme.Fg, "…a good ping is plain");
            Check(nw.SignalBars == 4 && nw.SignalColor == Theme.Good, "…with all 4 signal bars lit green");
            double w1 = sec.Width;
            src.SetTestState(net(home, 200), null); sys.SetTestState(fast(999.4 * 1024), new SysGpu()); h.UpdateNow(nw);
            Check(barText("200").Foreground == Theme.Danger && nw.SignalBars == 2 && nw.SignalColor == Theme.Danger, "a slow ping turns red, 2 bars");
            double w2 = sec.Width;
            src.SetTestState(net(home, 100), null); sys.SetTestState(fast(0), new SysGpu()); h.UpdateNow(nw);
            Check(barText("100").Foreground == Theme.Warn && nw.SignalBars == 3, "…a so-so one yellow, 3 bars");
            double w3 = sec.Width;
            Check(w1 == w2 && w2 == w3, "width stays the same as the numbers change: " + w1 + "/" + w2 + "/" + w3);
            var lossy = net(home, 20); lossy.Internet = lossy.Internet.Select((v, i) => i % 4 == 0 ? null : v).ToArray();
            src.SetTestState(lossy, null); h.UpdateNow(nw);
            Check(barTexts().Contains("LOSS 25%") && barText("LOSS 25%").Foreground == Theme.Danger, "lost pings: 'LOSS 25%' in red (" + string.Join(" | ", barTexts()) + ")");
            src.SetTestState(net(home, null), null); h.UpdateNow(nw);
            Check(barTexts().Contains("NO INTERNET") && barTexts().Contains("–") && nw.SignalBars == 0, "no answers at all: NO INTERNET, no bars lit (" + string.Join(" | ", barTexts()) + ")");
            src.SetTestState(new NetState { Info = new NetInfo() }, null); h.UpdateNow(nw);
            Check(barTexts().Contains("OFFLINE") && barText("OFFLINE").Foreground == Theme.Danger && Shown(sec), "no network: OFFLINE in red");
            Check(!src.StartSpeedTest(), "no speed test runs in test mode");

            Group("network: pop-up");
            src.SetTestState(net(home, 22), new SpeedTestResult());
            h.UpdateNow(nw);
            NoThrow("opens", delegate { h.TogglePanel(nw); });
            Check(h.PanelOpen && src.Panel != null, "…and is the network pop-up");
            var root = h.LastPanelRoot;
            Func<string, TextBlock> tagged = tag => FindAll<TextBlock>(h.LastPanelRoot).FirstOrDefault(t => (t.Tag as string) == tag);
            Func<List<string>> panelTexts = () => FindAll<TextBlock>(h.LastPanelRoot).Select(t => t.Text).ToList();
            Check(tagged("quality").Text == "● Good" && tagged("quality").Foreground == Lumen.Success, "quality at the top: ● Good");
            Check(tagged("diagnosis").Text.StartsWith("Everything looks good"), "diagnosis: " + tagged("diagnosis").Text);
            var pt = panelTexts();
            Check(pt.Contains("Wi-Fi") && pt.Contains("Home") && pt.Contains("85%") && pt.Contains("5 GHz · 802.11ac") && pt.Contains("192.168.1.23") && pt.Contains("867 Mbps"),
                  "connection details: type, Wi-Fi name, signal, band, IP, link speed");
            Check(pt.Contains("Run speed test") && tagged("testnote").Text.Contains("speed.cloudflare.com"), "speed test button, saying where it goes");
            src.SetTestState(net(home, 160), new SpeedTestResult { Phase = "download", PingMs = 18, LiveBps = 245e6 });
            h.UpdateNow(nw);
            Check(ReferenceEquals(root, h.LastPanelRoot), "updates in place (no flicker)");
            pt = panelTexts();
            Check(tagged("quality").Text == "● Poor" && pt.Contains("245 Mbps") && pt.Contains("18 ms") && pt.Contains("Testing…") && tagged("testnote").Text == "Testing download…",
                  "while testing: live download speed, latency, 'Testing…'");
            Check(src.Panel.FastRefreshing, "…refreshed several times a second while the test runs");
            Func<string, SpeedMeter> meter = tag => FindAll<SpeedMeter>(h.LastPanelRoot).First(m => (m.Tag as string) == tag);
            Check(Math.Abs(meter("meter:down").Fraction - 0.245) < 1e-9 && meter("meter:up").Fraction == 0 && Math.Abs(meter("meter:ping").Fraction - 18 / 150.0) < 1e-9,
                  "meters: download fills with the live speed (even scale), upload still empty, latency 18 ms");
            src.SetTestState(net(home, 22), new SpeedTestResult { Phase = "done", PingMs = 18, DownBps = 312.4e6, UpBps = 41.27e6, BytesUsed = 412L << 20, At = new DateTime(2026, 11, 15, 15, 42, 0) });
            h.UpdateNow(nw);
            pt = panelTexts();
            Check(!src.Panel.FastRefreshing, "…and back to once a second when it's done");
            Check(Math.Abs(meter("meter:down").Fraction - 0.3124) < 1e-9 && Math.Abs(meter("meter:up").Fraction - 0.04127) < 1e-9, "…meters show the results");
            Check(SpeedMeter.SpeedScale(0) == 0 && SpeedMeter.SpeedScale(1e9) == 1 && SpeedMeter.SpeedScale(5e9) == 1 && Math.Abs(SpeedMeter.SpeedScale(250e6) - 0.25) < 1e-9
                  && SpeedMeter.SpeedScale(double.NaN) == 0 && SpeedMeter.SpeedScale(-5) == 0 && SpeedMeter.LatencyScale(300) == 1 && SpeedMeter.LatencyScale(75) == 0.5, "meter scales: 0-1 Gbps and 0-150 ms, both even");
            Check(pt.Contains("312 Mbps") && pt.Contains("41.3 Mbps") && pt.Contains("Run again") && tagged("testnote").Text == "Tested at 3:42 PM  ·  used 412 MB", "done: results, time and data used");
            src.SetTestState(net(home, 22), new SpeedTestResult { Phase = "failed", Error = "Couldn't reach the speed test server." });
            h.UpdateNow(nw);
            Check(tagged("testnote").Text == "Couldn't reach the speed test server." && tagged("testnote").Foreground == Lumen.Danger, "failed: says why, in red");
            src.SetTestState(new NetState { Info = new NetInfo() }, new SpeedTestResult());
            h.UpdateNow(nw);
            Check(panelTexts().Contains("Not connected") && tagged("quality").Text == "● Offline", "offline: Not connected");
            NoThrow("odd readings (NaN pings, empty history, no system reading)", delegate
            {
                src.SetTestState(new NetState { Info = home, Internet = new double?[] { double.NaN, null }, Router = null }, null);
                sys.SetTestState(null, null);
                src.Panel.Update();
                sys.SetTestState(new SysFast { Down = double.PositiveInfinity, DownHist = null, UpHist = null }, null);
                src.Panel.Update();
            });
            h.ClosePanel(false);
            h.Shutdown();

            Group("network: reading this PC");
            NetInfo live = null;
            NoThrow("reads the adapters", delegate { live = NetSource.ReadInfo(); });
            Check(live != null && (!live.Connected || (live.Adapter.Length > 0 && live.Kind.Length > 0)),
                  "connection: " + (live == null ? "-" : live.Connected ? live.Kind + ", " + live.Adapter + ", link " + NetMath.MbpsText(live.LinkBps) + ", router " + (live.Gateway.Length > 0 ? "yes" : "no") : "not connected"));
        }

        static void TestEnso()
        {
            Group("El Niño / La Niña (NOAA)");
            string weekly = " Weekly SST data starts week centered on 2Sept1981\n\n                Nino1+2      Nino3        Nino34        Nino4\n"
                          + " Week          SST SSTA     SST SSTA     SST SSTA     SST SSTA\n"
                          + " 02SEP1981     20.6-0.1     24.8-0.1     26.5-0.2     28.3-0.3\r\n"
                          + " 09SEP1981     20.1-0.6     24.7-0.2     26.5-0.2     28.4-0.2\n"
                          + " 28OCT2026     26.7 5.4     29.5 4.4     30.2 3.4     30.1 1.4\n"
                          + " 04NOV2026     27.0 5.6     29.5 4.4     30.1 3.3     30.1 1.5\n"
                          + " 11NOV2026     garbage\n 99XYZ2026     1.0 1.0 1.0 1.0 1.0 1.0 1.0 1.0\n";
            var weeks = EnsoLogic.ParseWeekly(weekly, 0);
            Check(weeks.Count == 4 && weeks[0].Anom == -0.2 && weeks[0].Sst == 26.5 && weeks[3].Anom == 3.3 && weeks[3].Week == new DateTime(2026, 11, 4),
                  "weekly file: Niño 3.4 column read, including '26.5-0.2' with no space before a minus; bad lines skipped (" + weeks.Count + ")");
            Check(EnsoLogic.ParseWeekly(weekly, 2).Select(w => w.Anom).SequenceEqual(new[] { 3.4, 3.3 }), "…keeps the newest weeks");
            Check(EnsoLogic.ParseWeekly(null, 5).Count == 0 && EnsoLogic.ParseWeekly("<html>not found</html>", 5).Count == 0, "…nothing usable: no weeks");
            string season; double oni;
            Check(EnsoLogic.ParseOni(" SEAS  YR   TOTAL   ANOM\n   DJF 1950  24.72  -1.53\n  JAS 2026  29.12   2.16\n  ASO 2026  29.23   2.46\n", out season, out oni) && season == "ASO 2026" && oni == 2.46,
                  "ONI: the newest 3-month value (ASO 2026, +2.46)");
            Check(!EnsoLogic.ParseOni("", out season, out oni), "…empty file: none");
            string status, synopsis;
            EnsoLogic.ParseStatus("<p><b>ENSO Alert System Status: </b></p>\n<p>\n<b>El Ni&ntilde;o Advisory</b></p><p><b>Synopsis:&nbsp;</b>El Ni&ntilde;o continues to strengthen, with a strong El Ni&ntilde;o likely (a 79&#37; chance). More text here.</p>", out status, out synopsis);
            Check(status == "El Niño Advisory", "NOAA status read from its page, HTML codes decoded ('" + status + "')");
            Check(synopsis == "El Niño continues to strengthen, with a strong El Niño likely (a 79% chance).", "…and the synopsis's first sentence ('" + synopsis + "')");
            EnsoLogic.ParseStatus("", out status, out synopsis);
            Check(status == null && synopsis == null, "…page missing: nothing");
            Check(EnsoLogic.Describe(3.3) == "very strong El Niño" && EnsoLogic.Describe(1.6) == "strong El Niño" && EnsoLogic.Describe(1.0) == "moderate El Niño"
                  && EnsoLogic.Describe(0.5) == "weak El Niño" && EnsoLogic.Describe(0.4) == "neutral" && EnsoLogic.Describe(-0.6) == "weak La Niña" && EnsoLogic.Describe(-2.1) == "very strong La Niña",
                  "strength by the usual ±0.5 / 1.0 / 1.5 / 2.0 °C steps");
            Check(EnsoLogic.Phase(0.7) == "El Niño" && EnsoLogic.Phase(-0.7) == "La Niña" && EnsoLogic.Phase(0.2) == "Neutral"
                  && EnsoLogic.Color(1) == EnsoLogic.Warm && EnsoLogic.Color(-1) == EnsoLogic.Cool && EnsoLogic.Color(0) == Theme.Dim, "phase and colour: warm orange, cool blue, grey");
            Check(EnsoLogic.AnomText(3.3, true) == "+3.3 °C (+5.9 °F)" && EnsoLogic.AnomText(-0.6, false) == "−0.6 °C", "anomaly text, with °F for Fahrenheit users");
            Check(EnsoLogic.AnomText(-0.04, false) == "+0.0 °C" && EnsoLogic.AnomText(-0.04, true) == "+0.0 °C (+0.0 °F)" && EnsoLogic.AnomText(-0.06, false) == "−0.1 °C", "a tiny negative anomaly reads +0.0, never '−0.0'");
            Check(EnsoLogic.SeasonText("ASO 2026") == "Aug–Oct 2026" && EnsoLogic.SeasonText("DJF 2027") == "Dec–Feb 2027" && EnsoLogic.SeasonText("XYZ") == "XYZ", "ONI season in words");

            var info = new EnsoInfo { Weeks = weeks, OniSeason = "ASO 2026", Oni = 2.46, Status = "El Niño Advisory", Synopsis = "El Niño continues to strengthen." };
            var pb = new PanelBuilder(500);
            NoThrow("pop-up part", delegate { EnsoLogic.AddToPanel(pb, info, true); });
            Func<string, TextBlock> tag = t => FindAll<TextBlock>(pb.Root).FirstOrDefault(x => t.Equals(x.Tag as string));
            Check(tag("ensoanom").Text == "+3.3 °C (+5.9 °F)" && tag("ensoanom").Foreground == EnsoLogic.Warm && tag("ensodesc").Text == "Very strong El Niño conditions",
                  "pop-up: '+3.3 °C', 'Very strong El Niño conditions' in warm orange");
            var texts = FindAll<TextBlock>(pb.Root).Select(t => t.Text).ToList();
            Check(texts.Contains("El Niño Advisory") && texts.Contains("+2.5 °C, Aug–Oct 2026") && tag("ensosynopsis") != null, "…NOAA's status, the ONI and the synopsis");
            var chart = FindAll<FrameworkElement>(pb.Root).First(x => "ensochart".Equals(x.Tag as string));
            Check(FindAll<System.Windows.Shapes.Rectangle>(chart).Count(r => "ensobar".Equals(r.Tag)) == 4, "…a bar for each week");
            var empty = new PanelBuilder(500);
            NoThrow("no data yet", delegate { EnsoLogic.AddToPanel(empty, null, false); EnsoLogic.AddToPanel(empty, new EnsoInfo(), false); });
            Check(FindAll<TextBlock>(empty.Root).Any(t => t.Text.Contains("isn't available")), "…says it isn't available");

            var st = CannedWeather(false);
            st.Enso = info;
            var ocean = new WeatherOcean().Segs(st);
            Check(ocean.Any(x => x.Text == "El Niño +5.9°F" && x.Color == EnsoLogic.Warm), "ocean on the bar: 'El Niño +5.9°F' (3.3 °C, in °F like the rest of the bar) after the waves (" + string.Join(" | ", ocean.Select(x => x.Text)) + ")");
            st.Enso = null;
            Check(!new WeatherOcean().Segs(st).Any(x => (x.Text ?? "").Contains("Niño")), "…not there without data");
            NoThrow("the whole weather pop-up with El Niño data", delegate { var full = CannedWeather(true); full.Enso = info; WeatherPanel.Build(new PanelBuilder(500), full); });

            if (!LiveTests) { Lines.Add("  (El Niño: NOAA skipped: " + LiveNote + ")"); return; }
            Group("El Niño: NOAA right now (live)");
            EnsoInfo live = null;
            NoThrow("download", delegate { live = EnsoLogic.Fetch(); });
            Check(live != null && live.Weeks.Count == 26 && live.Latest.Week > DateTime.Today.AddDays(-30),
                  live == null || live.Latest == null ? "no data" : "Niño 3.4 week of " + live.Latest.Week.ToString("MMM d") + ": " + EnsoLogic.AnomText(live.Latest.Anom, false) + " (" + EnsoLogic.Describe(live.Latest.Anom)
                      + "), ONI " + (live.Oni == null ? "?" : live.Oni.Value.ToString("0.00")) + ", status: " + (live.Status ?? "?"));
        }

        static void TestKeepJoined()
        {
            Group("joined sections stay joined");
            var a = new Fake("a.one", "a", 1, 100); var b = new Fake("b.one", "b", 2, 120); var c = new Fake("c.one", "c", 3, 80);
            var h = NewHost(a, b, c);
            foreach (var w in new Widget[] { a, b, c }) h.UpdateNow(w);
            var sa = Sec(h, "a"); var sb = Sec(h, "b"); var sc = Sec(h, "c");
            Action<Fake, double> resize = (f, w) => { ((Border)f.View).Width = w; h.Relayout(); };
            sa.X = 100; sb.X = 226; sc.X = 1000;
            foreach (var x in new[] { sa, sb, sc }) x.Auto = false;
            h.Relayout();
            double aw = sa.Width, gap = sb.Left - (sa.Left + aw);
            Check(gap >= Host.SectionGap - 0.01 && gap <= Host.DividerMaxGap, "a and b joined by a divider (gap " + gap + ")");
            resize(a, 150);
            double grow = sa.Width - aw;
            Check(sa.Left == 100 && Math.Abs(sb.Left - (sa.Left + sa.Width + gap)) < 0.51 && grow > 40, "a grows: b moves along, same gap (" + sb.Left + ")");
            Check(sb.X.HasValue && Math.Abs(sb.X.Value - sb.Left) < 0.51, "…and its new spot is remembered");
            Check(sc.Left == 1000, "a section further away (no divider) stays put");
            resize(a, 60);
            Check(sa.Left == 100 && Math.Abs(sb.Left - (sa.Left + sa.Width + gap)) < 0.51, "a shrinks: b follows it back, still joined (" + sb.Left + ")");
            sc.X = sb.Left + sb.Width + 30; h.Relayout();
            double cGap = sc.Left - (sb.Left + sb.Width);
            resize(a, 140);
            Check(Math.Abs(sb.Left - (sa.Left + sa.Width + gap)) < 0.51 && Math.Abs(sc.Left - (sb.Left + sb.Width + cGap)) < 0.51, "three in a row: both after it move together");
            double aLeft = sa.Left, bLeft = sb.Left;
            resize(c, 200);
            Check(sa.Left == aLeft && sb.Left == bLeft, "the last one grows: the ones before it stay put");
            resize(b, 40);
            Check(sa.Left == aLeft && sb.Left == bLeft && Math.Abs(sc.Left - (sb.Left + sb.Width + cGap)) < 0.51, "the middle one shrinks: only the one after it moves");
            sc.X = sb.Left + sb.Width + 200; h.Relayout();
            double cLeft = sc.Left;
            resize(b, 100);
            Check(sc.Left == cLeft && NoOverlap(h), "far apart (no divider): not pulled along (" + sc.Left + ")");
            h.Shutdown();
        }

        static void TestSideTaskbar()
        {
            Group("side taskbar: layout");
            var a = new Fake("a.one", "a", 1, 100); var b = new Fake("b.one", "b", 2, 120); var c = new Fake("c.one", "c", 3, 80);
            var h = NewHost(a, b, c);
            foreach (var w in new Widget[] { a, b, c }) h.UpdateNow(w);
            var sa = Sec(h, "a"); var sb = Sec(h, "b"); var sc = Sec(h, "c");
            sb.X = 900; sb.Auto = false; h.Relayout();
            double bottomX = sb.X.Value;
            h.SetTestEdge(h.Bars[0], Edge.Left, 52, 1000);
            Check(h.Bars[0].Vertical && sa.Vertical && sb.Vertical && a.Vertical, "taskbar on the left: sections and items turn sideways");
            foreach (var s in h.Sections) { s.X = null; }
            h.Relayout();
            var shown = h.Sections.Where(Shown).OrderBy(x => x.Left).ToList();
            Check(shown.Count == 3 && shown.Select(x => x.Plugin).SequenceEqual(new[] { "a", "b", "c" }) && NoOverlap(h), "…stacked top to bottom in their usual order (" + string.Join(", ", shown.Select(x => x.Plugin + "@" + x.Left)) + ")");
            Check(Canvas.GetLeft(sa.Root) == 0 && Canvas.GetTop(sa.Root) == sa.Left && sa.Width == 20 + 2 * Math.Min(SectionView.ItemPad, 6) + 2, "…each placed down the taskbar, as tall as its items (" + sa.Width + ")");
            Check(sb.Left - (sa.Left + sa.Width) >= h.Bars[0].Gap - 0.01 && h.Bars[0].Gap < Host.SectionGap, "…with a smaller gap than on a bottom taskbar");
            int clicks = b.Clicks;
            h.HandleMouse(HookAction.LeftDown, h.Sections.IndexOf(sb), 20, (int)(sb.Left + 5));
            h.HandleMouse(HookAction.LeftUp, h.Sections.IndexOf(sb), 20, (int)(sb.Left + 5));
            Check(b.Clicks == clicks + 1, "clicks are found by height on a side taskbar");
            h.ClosePanel(false);
            sc.Press(sc.Left, c); sc.MoveTo(sc.Left + 5000);
            Check(sc.Left + sc.Width <= 1000 + 0.01, "dragging goes down the taskbar and stops at its end (" + sc.Left + ")");
            sc.Release(false);
            Check(sc.X.HasValue && h.Config.GetNum("layout", "section:c", "y") != null, "…remembered as a spot down the taskbar");
            h.Bars[0].AppStart = 300; h.Bars[0].AppEnd = 600;
            sc.X = null; h.Relayout();
            Check(sc.Left >= 600 || sc.Left + sc.Width <= 300, "a newly placed section goes around the app icons (" + sc.Left + ")");
            h.SetTestEdge(h.Bars[0], Edge.Bottom, 48, 2560);
            Check(!sa.Vertical && !a.Vertical && sb.X == bottomX && NoOverlap(h), "back at the bottom: side by side again, where they were before");
            h.Shutdown();

            Group("side taskbar: every widget fits");
            var ws = new List<Widget> { new WeatherNow(), new WeatherWind(), new WeatherSun(), new WeatherOcean(), new WeatherAlerts(), new SysCpu(), new SysRam(), new SysGpuItem(),
                                        new NetworkWidget(), new SonarBar(), new DiscordWidget(), new ClipperWidget(), new AudioLevelsWidget(), new SportsGames(), new SpotifyNowPlaying() };
            var hv = NewHost(ws.ToArray());
            var wst = CannedWeather(true);
            wst.Enso = new EnsoInfo { Weeks = new List<EnsoWeek> { new EnsoWeek { Week = DateTime.Today, Sst = 30, Anom = 3.3 } } };
            WeatherSource.For(hv).SetTestState(wst);
            SystemSource.For(hv).SetTestState(new SysFast { Cpu = 100, MemPercent = 100, MemTotal = 1, Down = 999.4 * 1048576, Up = 1, DownHist = new double[] { 1 }, UpHist = new double[] { 1 } }, new SysGpu { Usage = 100 });
            NetSource.For(hv).SetTestState(new NetState { Info = new NetInfo { Connected = true }, Internet = new double?[] { 900, 900, 900 } }, null);
            SonarSource.For(hv).SetTestState(new SonarState { Running = true, Channels = new Dictionary<string, SonarChannel> { { "master", new SonarChannel { Volume = 1 } }, { "chatCapture", new SonarChannel { Volume = 1 } } },
                                                              Apps = new Dictionary<string, List<SonarApp>> { { "game", new List<SonarApp> { new SonarApp { Name = "A Very Long Game Name", Active = true } } } } });
            SonarSource.For(hv).SetTestMoments(new MomentsInfo { Running = true, Game = "A Very Long Game Name" });
            DiscordSource.For(hv).SetTestState(new DiscordState { Running = true, View = DiscordLogic.ParseTitle("a very long channel name | A Very Long Server Name - Discord"), InCall = true });
            ClipperSource.For(hv).SetTestState(ClipperLogic.Parse("1\tBuffering\tA Very Long Game Name · last 30 s\t"));
            LevelSource.For(hv).SetTest(0.5f, 0.5f, "Headphones (Test)", "Microphone (Test)");
            hv.SetTestEdge(hv.Bars[0], Edge.Right, 52, 3000);
            foreach (var w in ws) hv.UpdateNow(w);
            hv.Relayout();
            foreach (var w in ws.Where(x => x.Visible && hv.SectionOf(x).Root.Visibility == Visibility.Visible))
            {
                // the item's own content, not the 52 px box it sits in
                w.View.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double width = w.View.DesiredSize.Width;
                Check(width <= 50 + 0.5, w.Id + ": fits the side taskbar's width (" + Math.Round(width, 1) + " px of 50)");
            }
            Check(NoOverlap(hv), "…and none overlap");
            var discordTip = FindAll<TextBlock>(ws.OfType<DiscordWidget>().First().View).First(t => "icon".Equals(t.Tag as string)).ToolTip as string;
            Check(discordTip != null && discordTip.Contains("A Very Long Server Name") && discordTip.Contains("In a call"), "names that don't fit are in the tooltip (Discord)");
            hv.Shutdown();
        }

        static void TestTurnedOff()
        {
            Group("turned-off widgets do no work");
            var a = new Fake("a.one", "a", 1, 100); var b = new Fake("b.one", "b", 2, 100);
            var h = NewHost(a, b);
            h.SetEnabled(a, false);
            Check(a.ShownCalls.SequenceEqual(new[] { false }), "turning an item off tells it it's off screen (animations stop)");
            int updates = a.Updates;
            h.RefreshNow(null);
            Check(a.Updates == updates, "…and it isn't updated any more");
            h.SetEnabled(a, true);
            Check(a.ShownCalls.SequenceEqual(new[] { false, true }), "turning it back on tells it it's on screen again");
            h.Shutdown();
        }

        static void TestMonitors()
        {
            Group("other monitors' taskbars");
            var a = new Fake("a.one", "a", 1, 100); var b = new Fake("b.one", "b", 2, 120); var c = new Fake("c.one", "c", 3, 80);
            var h = NewHost(a, b, c);
            var sa = Sec(h, "a"); var sb = Sec(h, "b"); var sc = Sec(h, "c");
            Func<Widget, List<string>> menuOf = w => { h.ShowMenu(w); return h.LastMenu.Select(m => m.Label ?? "").ToList(); };
            foreach (var w in new Widget[] { a, b, c }) h.UpdateNow(w);
            Check(h.Bars.Count == 1 && h.Sections.All(x => h.BarOf(x) == h.Bars[0]), "one monitor: everything on the main taskbar");
            Check(!menuOf(a).Any(l => l.StartsWith("Move to")), "…and no 'Move to' in the menu");
            var left = h.AddTestBar("\\\\.\\DISPLAY2", 1920, -1920);
            Check(h.Bars.Count == 2 && h.BarName(left) == "monitor on the left" && h.BarName(h.Bars[0]) == "main monitor", "a second taskbar, named by where it is ('monitor on the left')");
            Check(h.Sections.All(x => h.BarOf(x) == h.Bars[0]), "…nothing moves there by itself");
            Check(menuOf(a).Contains("Move to monitor on the left"), "right-click: 'Move to monitor on the left'");
            h.PickMenuByLabel("Move to monitor on the left");
            Check(h.BarOf(sa) == left && sa.Root.Parent == left.Root && sa.Monitor == "\\\\.\\DISPLAY2" && Shown(sa), "…moves the section onto that taskbar (and remembers the monitor)");
            Check(sa.Left == 12 && NoOverlap(h), "…at the first free spot there (" + sa.Left + ")");
            Check(sb.Root.Parent == h.Root && sc.Root.Parent == h.Root && NoOverlap(h), "the others stay on the main taskbar");
            h.MoveToBar(sb, left, null);
            Check(h.BarOf(sb) == left && sb.Left >= sa.Left + sa.Width + Host.SectionGap - 0.01 && NoOverlap(h), "a second one goes beside the first, not on top of it");
            h.MoveToBar(sc, left, 3000);
            Check(sc.Left + sc.Width <= left.W + 0.01 && NoOverlap(h), "a spot past its right edge is kept on that taskbar");
            Check(menuOf(c).Contains("Move to main monitor"), "from there: 'Move to main monitor'");
            h.PickMenuByLabel("Move to main monitor");
            Check(h.BarOf(sc) == h.Bars[0] && sc.Monitor == null && sc.Root.Parent == h.Root && NoOverlap(h), "…back on the main taskbar");
            sa.Press(-1900, a);
            sa.MoveTo(-1900 + 5000);
            Check(sa.Left + sa.Width <= left.W + 0.01, "dragging stops at that taskbar's own right edge (" + sa.Left + ")");
            sa.Release(false);
            Check(h.BarOf(sa) == left && NoOverlap(h), "…and stays on it");
            sa.Monitor = "\\\\.\\DISPLAY9";
            h.Relayout();
            Check(h.BarOf(sa) == h.Bars[0] && sa.Root.Parent == h.Root && Shown(sa) && NoOverlap(h), "its monitor unplugged: shown on the main taskbar for now");
            Check(sa.Monitor == "\\\\.\\DISPLAY9", "…but it goes back when that monitor returns (the choice is kept)");
            sa.Monitor = "\\\\.\\DISPLAY2";
            h.Relayout();
            Check(h.BarOf(sa) == left && sa.Root.Parent == left.Root, "…like this");
            {
                // the other monitor asleep for a while: its sections sit on the main taskbar, in the way of the ones there,
                // but nobody's saved spot changes, so all are back in place when it wakes
                double? scWas = sc.X, saWas = sa.X, sbWas = sb.X;
                sc.X = saWas; sc.Auto = true; h.Relayout();
                scWas = sc.X;
                sa.Monitor = "\\\\.\\DISPLAY9"; sb.Monitor = "\\\\.\\DISPLAY9";
                h.Relayout();
                Check(Shown(sa) && Shown(sc) && NoOverlap(h), "monitor asleep: its sections are shown on the main taskbar, nothing on top of anything");
                sa.Monitor = "\\\\.\\DISPLAY2"; sb.Monitor = "\\\\.\\DISPLAY2";
                h.Relayout();
                Check(sc.X == scWas && sa.X == saWas && sb.X == sbWas && h.BarOf(sa) == left,
                      "…and when it wakes, every section is back at its own spot (main: " + sc.X + " was " + scWas + "; visitor: " + sa.X + " was " + saWas + ")");
            }
            int clicksBefore = a.Clicks;
            h.HandleMouse(HookAction.LeftDown, h.Sections.IndexOf(sa), (int)(sa.Left + 10), 1050);
            h.HandleMouse(HookAction.LeftUp, h.Sections.IndexOf(sa), (int)(sa.Left + 10), 1050);
            Check(a.Clicks == clicksBefore + 1, "clicks on the other taskbar reach its items");
            h.ResetLayout();
            Check(h.Sections.All(x => x.Monitor == null && h.BarOf(x) == h.Bars[0]) && NoOverlap(h), "Reset layout: everything back on the main taskbar");

            Group("dragging across monitors");
            var main = h.Bars[0];
            main.HaveRect = true;
            main.Rect = new RECT { Left = 0, Top = 1032, Right = 2560, Bottom = 1080 };
            main.Mon = new RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1080 };
            int ib = h.Sections.IndexOf(sb);
            int grabAt = (int)sb.Left + 10;
            h.HandleMouse(HookAction.LeftDown, ib, grabAt, 1050);
            h.HandleMouse(HookAction.Move, ib, grabAt + 30, 1050);
            Check(sb.Dragging && h.BarOf(sb) == main, "a drag starts on the main taskbar");
            h.HandleMouse(HookAction.Move, ib, -1000, 1050);
            Check(h.BarOf(sb) == left && sb.Root.Parent == left.Root && sb.Dragging && Shown(sb), "cursor onto the other monitor: the section is on its taskbar right away, mid-drag");
            Check(Math.Abs(sb.Left - (920 - 10)) < 1.01, "…under the cursor, held at the same spot (" + sb.Left + ")");
            h.HandleMouse(HookAction.Move, ib, -800, 1050);
            Check(Math.Abs(sb.Left - (1120 - 10)) < 1.01, "…and keeps following the cursor there (" + sb.Left + ")");
            h.HandleMouse(HookAction.Move, ib, 500, 1050);
            Check(h.BarOf(sb) == main && sb.Root.Parent == h.Root && Math.Abs(sb.Left - 490) < 1.01 && sb.Dragging, "back onto the main monitor: back on its taskbar (" + sb.Left + ")");
            h.HandleMouse(HookAction.Move, ib, -500, 1050);
            h.HandleMouse(HookAction.LeftUp, ib, -500, 1050);
            Check(!sb.Dragging && h.BarOf(sb) == left && sb.Monitor == "\\\\.\\DISPLAY2" && Math.Abs(sb.X.Value - 1410) < 1.01 && Shown(sb) && NoOverlap(h),
                  "let go there: it stays where it was dropped (" + sb.X + ")");
            Check(a.Clicks == clicksBefore + 1 && b.Clicks == 0, "…a drag is never a click");
            left.Hidden = true;
            h.HandleMouse(HookAction.LeftDown, ib, (int)(left.Rect.Left + sb.Left + 10), 1050);
            h.HandleMouse(HookAction.Move, ib, (int)(left.Rect.Left + sb.Left + 40), 1050);
            h.HandleMouse(HookAction.Move, ib, 1200, 1050);
            Check(h.BarOf(sb) == main, "onto a monitor whose taskbar is showing: moves (" + h.BarName(h.BarOf(sb)) + ")");
            h.HandleMouse(HookAction.Move, ib, -300, 1050);
            Check(h.BarOf(sb) == main, "…but not onto a hidden taskbar");
            h.HandleMouse(HookAction.LeftUp, ib, -300, 1050);
            left.Hidden = false;
            main.HaveRect = false;
            h.ResetLayout();

            Group("keeping out of the tray icons");
            h.Bars[0].TrayLeft = 2346;
            sa.X = 2400; sa.Auto = false;
            h.Relayout();
            Check(sa.Left + sa.Width <= 2346 - 8 + 0.01 && NoOverlap(h), "a section placed over the tray icons is moved left of them (" + sa.Left + ")");
            sb.X = 2300; sb.Auto = false;
            h.Relayout();
            Check(sa.Left + sa.Width <= 2338.01 && sb.Left + sb.Width <= 2338.01 && NoOverlap(h), "…two of them: side by side, both left of the tray");
            sa.Press(sa.Left, a); sa.MoveTo(sa.Left + 3000);
            Check(sa.Left + sa.Width <= 2338.01, "dragging stops at the tray too");
            sa.Release(false);
            h.Bars[0].TrayLeft = 0;
            h.Relayout();
            Check(h.Bars[0].Usable == h.TbW, "no tray found: the whole taskbar");
            h.Shutdown();
        }

        static void TestSystem()
        {
            Group("system: maths");
            Check(SysMath.CpuPercent(100, 300, 100, 150, 500, 200) == 83.33333333333334 - 0 || Math.Abs(SysMath.CpuPercent(100, 300, 100, 150, 500, 200).Value - 83.333) < 0.01,
                  "CPU percent from two readings (idle 50 of 300 -> 83%)");
            Check(SysMath.CpuPercent(1, 1, 1, 1, 1, 1) == null, "no time passed: no reading (not NaN)");
            Check(SysMath.CpuPercent(500, 500, 500, 100, 600, 600) == null, "a counter went backwards: no reading");
            Check(SysMath.CpuPercent(0, 0, 0, 100, 100, 0) == 0 && SysMath.CpuPercent(0, 0, 0, 0, 50, 50) == 100, "fully idle = 0%, fully busy = 100%");
            Check(SysMath.CpuPercent(0, 0, 0, 200, 100, 0) == 0, "idle larger than total (bad reading) is clamped to 0");
            Check(SysMath.Rate(1000, 3000, 2) == 1000 && SysMath.Rate(3000, 1000, 1) == 0 && SysMath.Rate(0, 500, 0) == 0, "network rate; counter reset -> 0; zero time -> 0");
            string ad, en;
            Check(SysMath.ParseGpuInstance("pid_1948_luid_0x00000000_0x0000edbf_phys_0_eng_0_engtype_3D", out ad, out en) && ad == "0x00000000_0x0000edbf" && en == "3d", "GPU counter names are understood");
            Check(!SysMath.ParseGpuInstance("", out ad, out en) && !SysMath.ParseGpuInstance(null, out ad, out en)
                  && !SysMath.ParseGpuInstance("pid_1_phys_0_luid_x", out ad, out en) && !SysMath.ParseGpuInstance("luid__phys_0_engtype_", out ad, out en), "odd counter names are skipped");
            var inst = new List<KeyValuePair<string, double>>
            {
                new KeyValuePair<string, double>("pid_1_luid_A_phys_0_eng_0_engtype_3D", 30),
                new KeyValuePair<string, double>("pid_2_luid_A_phys_0_eng_0_engtype_3D", 25),
                new KeyValuePair<string, double>("pid_3_luid_A_phys_0_eng_5_engtype_VideoDecode", 40),
                new KeyValuePair<string, double>("pid_4_luid_B_phys_0_eng_0_engtype_3D", 10),
                new KeyValuePair<string, double>("garbage", 99),
                new KeyValuePair<string, double>("pid_5_luid_A_phys_0_eng_0_engtype_3D", double.NaN),
                new KeyValuePair<string, double>("pid_6_luid_A_phys_0_eng_0_engtype_3D", -50)
            };
            Check(SysMath.GpuPercent(inst) == 55, "GPU use: same engine summed over processes, busiest engine wins (55%)");
            Check(SysMath.GpuPercent(new[] { new KeyValuePair<string, double>("pid_1_luid_A_phys_0_eng_0_engtype_3D", 80), new KeyValuePair<string, double>("pid_2_luid_A_phys_0_eng_0_engtype_3D", 70) }) == 100,
                  "GPU use over 100% (rounding between processes) is capped");
            Check(SysMath.GpuPercent(new KeyValuePair<string, double>[0]) == 0, "no GPU activity: 0%");
            Check(SysMath.RateText(null) == "–" && SysMath.RateText(double.NaN) == "–" && SysMath.RateText(double.PositiveInfinity) == "–", "missing / NaN rate");
            Check(SysMath.RateText(0) == "0 KB/s" && SysMath.RateText(-5) == "0 KB/s" && SysMath.RateText(500) == "0 KB/s", "tiny / negative rate");
            Check(SysMath.RateText(999.4 * 1024) == "999 KB/s" && SysMath.RateText(999.6 * 1024) == "1.0 MB/s", "KB to MB boundary (never \"1000 KB/s\")");
            Check(SysMath.RateText(9.96 * 1048576) == "10 MB/s" && SysMath.RateText(999.6 * 1048576) == "1.0 GB/s", "MB boundaries");
            Check(SysMath.Percent(null) == "–" && SysMath.Percent(double.NaN) == "–" && SysMath.Percent(-3) == "0%" && SysMath.Percent(140) == "100%" && SysMath.Percent(49.5) == "50%", "percent text");
            Check(SysMath.LoadColor(null) == Theme.Dim && SysMath.LoadColor(50) == Theme.Fg && SysMath.LoadColor(75) == Theme.Warn && SysMath.LoadColor(95) == Theme.Danger, "load colours");
            Check(SysMath.Uptime(TimeSpan.FromSeconds(20)) == "under a minute" && SysMath.Uptime(TimeSpan.FromMinutes(42)) == "42 min"
                  && SysMath.Uptime(TimeSpan.FromMinutes(185)) == "3 h 5 min" && SysMath.Uptime(TimeSpan.FromHours(25)) == "1 day 1 h" && SysMath.Uptime(TimeSpan.FromHours(50)) == "2 days 2 h", "uptime text");
            var hist = new double[0];
            for (int i = 0; i < 100; i++) hist = SysMath.Push(hist, i, 60);
            Check(hist.Length == 60 && hist[0] == 40 && hist[59] == 99 && SysMath.Push(null, double.NaN, 5)[0] == 0, "history keeps the newest 60, NaN stored as 0");

            Group("system: on the bar");
            var cpu = new SysCpu(); var ram = new SysRam(); var gpu = new SysGpuItem();
            var other = new Fake("z.one", "z", 900, 40);
            var h = NewHost(cpu, ram, gpu, other);
            var src = SystemSource.For(h);
            var sec = Sec(h, "system");
            Check(!Shown(sec), "not placed before the first reading");
            Func<double?, double, double?, double?, double?, SysFast> mk = (c, m, d, u, unused) => new SysFast
            {
                Cpu = c, MemPercent = m, MemUsed = 8UL << 30, MemTotal = 32UL << 30, Down = d, Up = u, Adapter = "Test adapter",
                CpuHist = new double[] { 1, 50, 99 }, MemHist = new double[] { 40 }, DownHist = new double[0], UpHist = new double[] { 5 }
            };
            src.SetTestState(mk(5, 20, 0, 0, null), new SysGpu { Usage = 3, Hist = new double[] { 3, 4 } });
            foreach (var w in new Widget[] { cpu, ram, gpu }) h.UpdateNow(w);
            Check(Shown(sec) && NoOverlap(h), "placed once there is a reading");
            double w1 = sec.Width;
            src.SetTestState(mk(100, 100, 999.4 * 1024, 999.4 * 1024, null), new SysGpu { Usage = 100 });
            foreach (var w in new Widget[] { cpu, ram, gpu }) h.UpdateNow(w);
            double w2 = sec.Width;
            src.SetTestState(mk(null, 0, null, null, null), new SysGpu { Usage = null });
            foreach (var w in new Widget[] { cpu, ram, gpu }) h.UpdateNow(w);
            double w3 = sec.Width;
            src.SetTestState(mk(37, 61, 12.5 * 1048576, 3.2 * 1048576, null), new SysGpu { Usage = 64 });
            foreach (var w in new Widget[] { cpu, ram, gpu }) h.UpdateNow(w);
            Check(w1 == w2 && w2 == w3 && sec.Width == w1, "width stays the same from 0% to 100% (no wobbling neighbours): " + w1 + "/" + w2 + "/" + w3 + "/" + sec.Width);
            src.SetTestState(mk(37, 61, 1, 1, null), new SysGpu { Available = false });
            h.UpdateNow(gpu);
            Check(!gpu.Visible && Shown(sec) && sec.VisibleWidgets().Count == 2 && NoOverlap(h), "no GPU counters on this PC: the GPU item drops out, the rest stays");
            src.SetTestState(mk(37, 61, 1, 1, null), new SysGpu { Usage = 64, Hist = new double[] { 10, 95, 64 } });
            foreach (var w in new Widget[] { cpu, ram, gpu }) h.UpdateNow(w);
            Func<Widget, Border> fillOf = w => FindAll<Border>(w.View).First(x => "fill".Equals(x.Tag));
            Func<Widget, List<string>> textsOf = w => FindAll<TextBlock>(w.View).Select(t => t.Text).ToList();
            Check(textsOf(cpu).SequenceEqual(new[] { "CPU", "37%" }) && textsOf(ram).SequenceEqual(new[] { "RAM", "61%" }) && textsOf(gpu).SequenceEqual(new[] { "GPU", "64%" }),
                  "label and percentage on one line (" + string.Join(" ", textsOf(cpu)) + ")");
            Check(Math.Abs(fillOf(cpu).Width - 0.37 * SysWidget.MeterWidth) < 1e-9 && fillOf(cpu).Background == SysColors.Cpu && fillOf(ram).Background == SysColors.Ram && fillOf(gpu).Background == SysColors.Gpu
                  && Math.Abs(fillOf(gpu).Width - 0.64 * SysWidget.MeterWidth) < 1e-9, "a meter under each, filled to the reading, in its graph's colour");
            Check(cpu.View.Width == SysWidget.MeterWidth && SysWidget.MeterWidth < 70, "…narrower than the preview (" + SysWidget.MeterWidth + ")");
            var oddBars = new UsageBars(4);
            oddBars.Set(new[] { double.NaN, -5, 250, 30 }, null);
            Check(oddBars.Values.SequenceEqual(new double[] { 0, 0, 100, 30 }), "odd readings are kept in 0-100");
            double wBars = sec.Width;
            src.SetTestState(mk(100, 100, 1, 1, null), new SysGpu { Usage = 80, Hist = new double[] { 100, 100 } });
            foreach (var w in new Widget[] { cpu, ram, gpu }) h.UpdateNow(w);
            Check(sec.Width == wBars, "…the width doesn't change as the meters fill");
            Check(fillOf(cpu).Background == Theme.Danger && fillOf(gpu).Background == Theme.Warn && fillOf(cpu).Width == SysWidget.MeterWidth, "busy: red from 90%, yellow from 75%");
            src.SetTestState(mk(null, 0, null, null, null), new SysGpu { Usage = null });
            foreach (var w in new Widget[] { cpu, ram, gpu }) h.UpdateNow(w);
            Check(fillOf(cpu).Width == 0 && textsOf(cpu)[1] == "–", "no reading: an empty meter and a dash");

            Group("system: pop-up");
            src.SetTestState(mk(37, 61, 12.5 * 1048576, 3.2 * 1048576, null), new SysGpu { Usage = 64, VramUsed = 3UL << 30, VramTotal = 8UL << 30, TempC = 58, Hist = new double[] { 10, 64 } });
            h.UpdateNow(gpu);
            NoThrow("opens", delegate { h.TogglePanel(cpu); });
            Check(h.PanelOpen && src.Panel != null, "…and is the shared system pop-up");
            int builds = 0;
            NoThrow("updates in place every second without rebuilding", delegate
            {
                var root = h.LastPanelRoot;
                h.UpdateNow(cpu); h.UpdateNow(ram);
                if (!ReferenceEquals(root, h.LastPanelRoot)) builds++;
            });
            Check(builds == 0, "…the same pop-up stays open (no flicker)");
            {
                Func<string> gpuLine = () => FindAll<TextBlock>(h.LastPanelRoot).Select(t => t.Text).FirstOrDefault(t => t.Contains("VRAM")) ?? "";
                Check(gpuLine().Contains("3.0 GB of 8.0 GB VRAM") || gpuLine().Contains("of 8"), "GPU memory line: used of total (" + gpuLine() + ")");
                src.SetTestState(mk(37, 61, 12.5 * 1048576, 3.2 * 1048576, null), new SysGpu { Usage = 64, VramUsed = 7UL << 30, VramTotal = 4UL << 30, Hist = new double[] { 10, 64 } });
                src.Panel.Update();
                Check(gpuLine().Contains("VRAM used") && !gpuLine().Contains("of 4"), "a total smaller than what's used is ignored, not shown as '7 GB of 4 GB' (" + gpuLine() + ")");
                var shown = FindAll<TextBlock>(h.LastPanelRoot).First(t => t.Text.EndsWith("%")).Text;
                src.SetTestState(mk(37, 61, 12.5 * 1048576, 3.2 * 1048576, null), new SysGpu { Usage = 64, VramUsed = 3UL << 30, VramTotal = 8UL << 30, TempC = 58, Hist = new double[] { 10, 64 } });
                src.Panel.Update(); src.Panel.Update();
                Check(gpuLine().Contains("of 8"), "a new reading shows (and asking twice for the same reading is harmless)");
            }
            {
                // drive sizes are read off the UI thread: "reading…" at first, then the real numbers (never a frozen bar)
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var pbD = new PanelBuilder(Host.PanelWidth);
                new SystemPanel(src, pbD);
                long built = sw.ElapsedMilliseconds;
                var rootD = pbD.Root;
                for (int i = 0; i < 100 && TextsOf(rootD).Contains("reading…"); i++) Pump(30);
                string txt = TextsOf(rootD);
                Check(!txt.Contains("reading…") && txt.Contains("free of") && built < 1500,
                      "pop-up drives: filled in from the background (" + built + " ms to build, then " + sw.ElapsedMilliseconds + " ms for the sizes)");
            }
            var odd = new SysFast { Cpu = double.NaN, MemTotal = 0, Down = double.PositiveInfinity, CpuHist = new[] { double.NaN, double.NegativeInfinity }, MemHist = null, DownHist = new double[0], UpHist = null };
            NoThrow("odd readings (NaN, infinity, missing history)", delegate
            {
                src.SetTestState(odd, new SysGpu { Usage = double.NaN, VramUsed = 1, VramTotal = 0, Hist = null });
                src.Panel.Update();
            });
            NoThrow("no readings at all", delegate { src.SetTestState(null, null); src.Panel.Update(); var pb = new PanelBuilder(Host.PanelWidth); new SystemPanel(src, pb); });
            h.ClosePanel(false);
            h.Shutdown();

            Group("system: reading this PC");
            var live = new SystemSource(h);
            bool firstOk = false, secondOk = false;
            NoThrow("first sample", delegate { firstOk = live.SampleFast(); });
            System.Threading.Thread.Sleep(1100);
            NoThrow("second sample", delegate { secondOk = live.SampleFast(); });
            var lf = live.Fast;
            Check(firstOk && secondOk && lf != null && lf.Cpu != null && lf.Cpu >= 0 && lf.Cpu <= 100, "CPU usage is read (" + (lf == null ? "-" : SysMath.Percent(lf.Cpu)) + ")");
            Check(lf != null && lf.MemTotal > (1UL << 30) && lf.MemPercent > 0 && lf.MemPercent <= 100, "memory is read (" + (lf == null ? "-" : SysMath.Gb(lf.MemUsed) + " of " + SysMath.Gb(lf.MemTotal)) + ")");
            Check(lf != null && lf.Down != null && lf.Down >= 0 && lf.Up >= 0, "network speed is read (" + (lf == null ? "-" : SysMath.RateText(lf.Down) + " down, " + SysMath.RateText(lf.Up) + " up, " + lf.Adapter) + ")");
            Check(!live.SampleFast(), "sampling again within a second does nothing");
            NoThrow("GPU, first read (slow)", delegate { live.SampleGpu(false); });
            System.Threading.Thread.Sleep(2000);
            NoThrow("GPU, second read", delegate { live.SampleGpu(false); });
            var lg = live.Gpu;
            Check(lg != null && (!lg.Available || (lg.Usage != null && lg.Usage >= 0 && lg.Usage <= 100)),
                  "GPU usage is read or cleanly reported unavailable (" + (lg == null ? "-" : lg.Available ? SysMath.Percent(lg.Usage) + ", VRAM " + (lg.VramUsed == null ? "?" : SysMath.Gb(lg.VramUsed.Value)) : "unavailable") + ")");
            Check(!string.IsNullOrEmpty(live.CpuName) && !string.IsNullOrEmpty(live.GpuName), "hardware names: " + live.CpuName + " / " + live.GpuName + " (" + (live.GpuVramFromRegistry == null ? "?" : SysMath.Gb(live.GpuVramFromRegistry.Value)) + ")");
        }

        static void TestSpotifyView()
        {
            Group("Spotify section");
            var sp = new SpotifyNowPlaying();
            var h = NewHost(sp, new Fake("x.one", "x", 1, 40));
            var sec = Sec(h, "spotify");
            Check(!Shown(sec), "hidden until Spotify has a song");
            sp.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "La2", Artist = "Mishaal Tamer", Album = "La2" });
            h.UpdateNow(sp);
            Check(Shown(sec) && sec.Width > 100, "playing: shown (" + sec.Root.Visibility + ", width " + sec.Width + ", visible flag " + sp.Visible + ")");
            double normal = sec.Width;
            sp.SetTestState(new SpotifyState { Present = true, Playing = false, Title = new string('W', 400), Artist = new string('M', 400) });
            NoThrow("very long title and artist", delegate { h.UpdateNow(sp); });
            Pump(500);   // a song change fades: the new title goes on screen ~0.15 s later
            Check(sec.Width < 340 && sec.Width > normal, "…are cut off with an ellipsis instead of pushing everything off the bar (" + sec.Width + "px)");
            sp.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "Only a title" });
            NoThrow("no artist, no album, no art", delegate { h.UpdateNow(sp); h.TogglePanel(sp); h.ClosePanel(false); });
            sp.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "‮Right-to-left ♫ 日本語 🎵", Artist = "\t\n" });
            NoThrow("unusual characters", delegate { h.UpdateNow(sp); });
            sp.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "Song" });
            h.UpdateNow(sp);
            h.TogglePanel(sp);
            Check(h.PanelOpen, "pop-up open while playing");
            sp.SetTestState(null);
            h.UpdateNow(sp);
            Check(!Shown(sec) && !h.PanelOpen, "Spotify closed with its pop-up open: section gone and the pop-up closes with it");
            NoThrow("pop-up while nothing is playing", delegate { var pb = new PanelBuilder(Host.PanelWidth); sp.BuildPanel(pb); });
            NoThrow("menu commands with Spotify closed", delegate { foreach (var m in sp.MenuItems()) m.Action(); Pump(50); });
            NoThrow("bar hidden / shown notifications", delegate { sp.OnBarShownChanged(false); sp.OnBarShownChanged(true); });
            h.Shutdown();

            Group("art and title: play <-> pause animation");
            var spa = new SpotifyNowPlaying();
            var ha = NewHost(spa);
            Color white = ((SolidColorBrush)Theme.Fg).Color, grey = ((SolidColorBrush)Theme.Dim).Color;
            Func<Color, Color, bool> near = (x, y) => Math.Abs(x.R - y.R) <= 2 && Math.Abs(x.G - y.G) <= 2 && Math.Abs(x.B - y.B) <= 2;
            spa.SetTestState(new SpotifyState { Present = true, Playing = false, Title = "Song", Artist = "Artist" });
            ha.UpdateNow(spa);
            Check(Math.Abs(spa.ArtOpacity - SpotifyNowPlaying.PausedOpacity) < 0.01 && Math.Abs(spa.ArtScale - SpotifyNowPlaying.PausedScale) < 0.01 && near(spa.TitleColor, grey),
                  "first appearance while paused: shown paused at once, no animation");
            spa.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "Song", Artist = "Artist" });
            ha.UpdateNow(spa);
            double o0 = spa.ArtOpacity;
            Check(o0 < 0.6, "press play: doesn't snap (art opacity still " + o0.ToString("0.00") + " right after)");
            Pump(150);
            double o1 = spa.ArtOpacity, s1 = spa.ArtScale; Color t1 = spa.TitleColor;
            Check(o1 > o0 + 0.1 && o1 < 1 && !near(t1, grey) && !near(t1, white), "…part way: brightening, title between grey and white (opacity " + o1.ToString("0.00") + ", scale " + s1.ToString("0.000") + ")");
            spa.Refresh(); spa.Refresh();
            Pump(400);
            Check(Math.Abs(spa.ArtOpacity - 1) < 0.01 && Math.Abs(spa.ArtScale - 1) < 0.01 && near(spa.TitleColor, white) && near(spa.NoteColor, ((SolidColorBrush)Theme.Green).Color),
                  "…ends playing: full brightness and size, white title, green note (the once-a-second refresh doesn't restart it)");
            spa.SetTestState(new SpotifyState { Present = true, Playing = false, Title = "Song", Artist = "Artist" });
            ha.UpdateNow(spa);
            Pump(120);
            double o2 = spa.ArtOpacity, s2 = spa.ArtScale;
            Check(o2 < 1 && o2 > SpotifyNowPlaying.PausedOpacity + 0.01 && s2 < 1 && s2 > SpotifyNowPlaying.PausedScale, "press pause: part way to dimmed and smaller (opacity " + o2.ToString("0.00") + ", scale " + s2.ToString("0.000") + ")");
            spa.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "Song", Artist = "Artist" });
            ha.UpdateNow(spa);
            double o3 = spa.ArtOpacity;
            Check(Math.Abs(o3 - o2) < 0.08, "play again mid-way: carries on from where it was, no jump (" + o2.ToString("0.00") + " -> " + o3.ToString("0.00") + ")");
            Pump(500);
            Check(Math.Abs(spa.ArtOpacity - 1) < 0.01 && Math.Abs(spa.ArtScale - 1) < 0.01, "…and settles playing");
            spa.SetTestState(new SpotifyState()); ha.UpdateNow(spa);
            spa.SetTestState(new SpotifyState { Present = true, Playing = false, Title = "Other", Artist = "X" }); ha.UpdateNow(spa);
            Check(Math.Abs(spa.ArtOpacity - SpotifyNowPlaying.PausedOpacity) < 0.01 && near(spa.TitleColor, grey), "Spotify closed and reopened paused: right look at once");
            ha.Shutdown();

            Group("Spotify pop-up buttons");
            var spb = new SpotifyNowPlaying();
            var hb = NewHost(spb);
            var pressed = new List<int>(); int opened = 0;
            spb.CommandHook = w => pressed.Add(w);
            spb.OpenSpotifyHook = () => opened++;
            Action<FrameworkElement> click = el => el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            foreach (bool playing in new[] { true, false })
            {
                spb.SetTestState(new SpotifyState { Present = true, Playing = playing, Title = "Song", Artist = "A" });
                hb.UpdateNow(spb);
                hb.ClosePanel(false); hb.TogglePanel(spb);
                var texts = FindAll<TextBlock>(hb.LastPanelRoot).Select(t => t.Text).ToList();
                Check(!texts.Any(t => t.Contains("⏮") || t.Contains("⏯") || t.Contains("⏭") || t.Contains("Open Spotify")),
                      (playing ? "playing" : "paused") + ": no emoji buttons and no 'Open Spotify' text");
                var paths = FindAll<System.Windows.Shapes.Path>(hb.LastPanelRoot).Select(x => x.Data.ToString()).ToList();
                var want = Geometry.Parse(playing ? SpotifyNowPlaying.PauseIcon : SpotifyNowPlaying.PlayIcon).ToString();
                Check(paths.Contains(want), (playing ? "playing: the main button shows pause" : "paused: the main button shows play"));
            }
            var buttons = FindAll<Grid>(hb.LastPanelRoot).Where(g => g.Tag is int).OrderBy(g => (int)g.Tag).ToList();
            Check(buttons.Count == 3, "three control buttons");
            foreach (var b in buttons) click(b);
            Check(pressed.SequenceEqual(new[] { 0, 1, 2 }), "previous / play-pause / next send the right commands (" + string.Join(",", pressed) + ")");
            var logo = FindAll<FrameworkElement>(hb.LastPanelRoot).FirstOrDefault(f => "open".Equals(f.Tag));
            Check(logo != null && FindAll<System.Windows.Shapes.Ellipse>(logo).Any(e => e.Fill == Theme.Green) && FindAll<System.Windows.Shapes.Path>(logo).Count == 3, "the Spotify logo: green circle, three arcs");
            click(logo);
            Check(opened == 1, "clicking the logo opens Spotify");
            hb.Shutdown();

            Group("song change: fade");
            var spf = new SpotifyNowPlaying();
            var other = new Fake("z.one", "z", 900, 40);
            var hf = NewHost(spf, other);
            var secf = Sec(hf, "spotify");
            Func<string, SpotifyState> song = t => new SpotifyState { Present = true, Playing = true, Title = t, Artist = "Artist" };
            spf.SetTestState(song("First Song")); hf.UpdateNow(spf);
            Check(spf.ShownTitle == "First Song" && spf.TrackOpacity == 1, "first song: shown at once, no fade");
            spf.Refresh(); spf.Refresh();
            Check(spf.TrackOpacity == 1, "the once-a-second refresh of the same song: no fade");
            spf.SetTestState(song("A Much Much Longer Second Song Title")); hf.UpdateNow(spf);
            Check(spf.ShownTitle == "First Song" && spf.TrackOpacity <= 1, "song changes: the old one stays while it fades out");
            Pump(90);
            double outMid = spf.TrackOpacity;
            Check(outMid < 0.95 && spf.ShownTitle == "First Song", "…fading out (" + outMid.ToString("0.00") + ")");
            Pump(160);
            Check(spf.ShownTitle == "A Much Much Longer Second Song Title" && spf.TrackOpacity < 0.9, "…swapped while faint (" + spf.TrackOpacity.ToString("0.00") + "), then fading in");
            Check(NoOverlap(hf), "…and the bar was laid out again at the swap (the section got wider)");
            Pump(400);
            Check(spf.TrackOpacity == 1, "…fully back");
            spf.SetTestState(song("Third")); hf.UpdateNow(spf);
            Pump(50);
            spf.SetTestState(song("Fourth")); hf.UpdateNow(spf);
            Pump(30);
            spf.SetTestState(song("Fifth")); hf.UpdateNow(spf);
            Pump(600);
            Check(spf.ShownTitle == "Fifth" && spf.TrackOpacity == 1, "skipping three songs quickly: ends on the last one, fully shown (" + spf.ShownTitle + ")");
            var art1 = Theme.B("#ff0000");
            var pic = new System.Windows.Media.Imaging.WriteableBitmap(4, 4, 96, 96, PixelFormats.Bgra32, null); pic.Freeze();
            spf.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "Fifth", Artist = "Artist", Art = pic }); hf.UpdateNow(spf);
            Pump(40);   // an animation's first value shows on the next frame
            Check(spf.TrackOpacity == 1 && spf.ArtImageOpacity < 1, "album art arriving after the title: only the picture fades in (" + spf.ArtImageOpacity.ToString("0.00") + ")");
            Pump(400);
            Check(spf.ArtImageOpacity == 1, "…and ends fully visible");
            spf.SetTestState(song("Sixth")); hf.UpdateNow(spf);
            Pump(60);
            spf.OnBarShownChanged(false);
            Check(spf.ShownTitle == "Sixth" && spf.TrackOpacity == 1, "taskbar hides mid-fade: finishes at once, unseen");
            spf.SetTestState(song("Seventh")); hf.UpdateNow(spf);
            Check(spf.ShownTitle == "Seventh" && spf.TrackOpacity == 1, "song changes while the taskbar is hidden: switched at once");
            spf.OnBarShownChanged(true);
            spf.SetTestState(song("Eighth")); hf.UpdateNow(spf);
            Pump(60);
            spf.SetTestState(null); hf.UpdateNow(spf);
            Check(!Shown(secf) && spf.TrackOpacity == 1, "Spotify closes mid-fade: section gone, nothing left half-faded");
            Pump(300);
            spf.SetTestState(song("Back Again")); hf.UpdateNow(spf);
            Check(Shown(secf) && spf.ShownTitle == "Back Again" && spf.TrackOpacity == 1, "reopened: the song shows at once");
            hf.Shutdown();

            Group("visualizer: playing -> paused animation");
            Visualizer.AlwaysAnimate = true;
            var viz = new Visualizer();
            Func<double> maxH = () => Enumerable.Range(0, 5).Max(i => viz.BarHeight(i));
            Func<double> minH = () => Enumerable.Range(0, 5).Min(i => viz.BarHeight(i));
            Func<int, double> greenness = i => viz.BarColor(i).G - viz.BarColor(i).R;   // green bars: big; grey: ~0
            Check(maxH() == 4 && greenness(0) < 10, "starts at rest: grey dots");
            viz.SetPlaying(true);
            Pump(700);
            double playingMax = maxH();
            Check(playingMax > 8 && greenness(0) > 100, "playing: green bars bouncing (tallest " + playingMax.ToString("0.0") + "px)");
            int tall = Enumerable.Range(0, 5).OrderByDescending(i => viz.BarHeight(i)).First();
            viz.SetPlaying(false);
            double right = viz.BarHeight(tall);
            Check(right > 6, "pausing doesn't snap: right after, the tallest bar is still up (bar " + tall + ", " + right.ToString("0.0") + "px)");
            Pump(130 + tall * 40);   // its glide starts after a small stagger
            double mid = viz.BarHeight(tall);
            Check(mid < right - 1 && mid > 4.05,
                  "…a moment later it's part way down, not yet a dot (" + right.ToString("0.0") + " -> " + mid.ToString("0.0") + "px)");
            Pump(900);
            Check(Math.Abs(maxH() - 4) < 0.05 && Math.Abs(minH() - 4) < 0.05 && Enumerable.Range(0, 5).All(i => greenness(i) < 10),
                  "…and end as grey dots (" + maxH().ToString("0.00") + "px, green-red " + greenness(0) + ")");
            viz.SetPlaying(true); Pump(500);
            viz.SetPlaying(false); Pump(80);
            viz.SetPlaying(true); Pump(700);
            Check(maxH() > 8 && greenness(0) > 100, "paused and resumed mid-way: bouncing green again");
            viz.SetPlaying(true); Pump(300);
            viz.SetBarShown(false);
            Check(Math.Abs(maxH() - 4) < 0.05 && greenness(0) < 10, "taskbar hides while playing: straight to rest, no animation to waste time on");
            viz.SetBarShown(true); Pump(500);
            Check(maxH() > 8, "taskbar shows again while playing: bouncing again");
            Visualizer.AlwaysAnimate = false;

            Group("Spotify volume");
            Check(VolumeSlider.ValueAt(6, 200) == 0 && VolumeSlider.ValueAt(194, 200) == 1 && Math.Abs(VolumeSlider.ValueAt(100, 200) - 0.5) < 1e-9, "slider position -> volume (ends and middle)");
            Check(VolumeSlider.ValueAt(-50, 200) == 0 && VolumeSlider.ValueAt(999, 200) == 1 && VolumeSlider.ValueAt(5, 0) == 0 && VolumeSlider.ValueAt(5, double.NaN) == 0, "outside the slider / zero width: clamped, never NaN");
            Check(SpotifyNowPlaying.VolumeText(0) == "0%" && SpotifyNowPlaying.VolumeText(0.655f) == "66%" && SpotifyNowPlaying.VolumeText(1.4f) == "100%" && SpotifyNowPlaying.VolumeText(-1) == "0%", "volume text");
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            Check(!SpotifyNowPlaying.ShouldSyncSlider(true, DateTime.MinValue, t0), "never overwritten while you drag");
            Check(!SpotifyNowPlaying.ShouldSyncSlider(false, t0, t0.AddSeconds(1)), "not overwritten right after you changed it");
            Check(SpotifyNowPlaying.ShouldSyncSlider(false, t0, t0.AddSeconds(2)) && SpotifyNowPlaying.ShouldSyncSlider(false, DateTime.MinValue, t0), "otherwise follows changes made in the Windows mixer");

            var applied = new List<string>();
            var gate = new System.Threading.ManualResetEvent(false);
            var cmd = new VolumeCommander(delegate(float? l, bool? m) { gate.WaitOne(2000); lock (applied) applied.Add((l.HasValue ? l.Value.ToString("0.00", CultureInfo.InvariantCulture) : "-") + "/" + (m.HasValue ? m.Value.ToString() : "-")); });
            for (int i = 1; i <= 50; i++) cmd.Request(i / 50f, null);   // a fast drag: 50 changes while the first is still in flight
            cmd.Request(null, true);
            gate.Set();
            for (int i = 0; i < 100 && !cmd.Idle; i++) System.Threading.Thread.Sleep(20);
            Check(cmd.Idle && applied.Count >= 1 && applied.Count <= 2 && applied[applied.Count - 1] == "1.00/True",
                  "51 rapid changes become at most 2 calls, ending on the final value plus the mute (" + string.Join(", ", applied) + ")");

            var sp2 = new SpotifyNowPlaying();
            var h2 = NewHost(sp2);
            var vol = new AppVolumeReading { Found = true, Level = 0.5f, Muted = false };
            var sets = new List<string>();
            sp2.ReadVolumeFn = delegate(string n) { return vol; };
            sp2.SetVolumeFn = delegate(string n, float? l, bool? m) { lock (sets) sets.Add((l.HasValue ? l.Value.ToString("0.00", CultureInfo.InvariantCulture) : "-") + "/" + (m.HasValue ? m.Value.ToString() : "-")); return true; };
            sp2.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "Song" });
            h2.UpdateNow(sp2);
            sp2.ReadVolume();
            h2.TogglePanel(sp2);
            var slider = FindAll<VolumeSlider>(h2.LastPanelRoot).FirstOrDefault(v => (v.Tag as string) != "seek");
            Check(slider != null && Math.Abs(slider.Value - 0.5) < 1e-6 && slider.IsEnabled, "the pop-up has a slider showing Spotify's volume (50%)");
            slider.SetUser(0.8);
            for (int i = 0; i < 100 && sets.Count == 0; i++) System.Threading.Thread.Sleep(10);
            Check(sets.Count == 1 && sets[0] == "0.80/-", "moving it sets Spotify's volume (" + string.Join(", ", sets) + ")");
            vol = new AppVolumeReading { Found = true, Level = 0.3f };
            sp2.ReadVolume(); sp2.Refresh();
            Check(Math.Abs(slider.Value - 0.8) < 1e-6, "a reading arriving right after your change doesn't yank the slider back");
            vol = new AppVolumeReading { Found = true, Level = 0.2f, Muted = true };
            sp2.ReadVolume();
            var mute = FindAll<TextBlock>(h2.LastPanelRoot).First(x => x.Text == SonarWidget.Speaker || x.Text == SonarWidget.SpeakerOff);
            h2.ClosePanel(false); h2.TogglePanel(sp2);   // reopen: shows the current reading at once
            slider = FindAll<VolumeSlider>(h2.LastPanelRoot).First(v => (v.Tag as string) != "seek");
            mute = FindAll<TextBlock>(h2.LastPanelRoot).First(x => x.Text == SonarWidget.Speaker || x.Text == SonarWidget.SpeakerOff);
            Check(Math.Abs(slider.Value - 0.2) < 1e-6 && mute.Text == SonarWidget.SpeakerOff, "reopened: shows the volume and mute set in the Windows mixer");
            sets.Clear();
            slider.SetUser(0.6);
            for (int i = 0; i < 100 && sets.Count == 0; i++) System.Threading.Thread.Sleep(10);
            Check(sets.Count == 1 && sets[0] == "0.60/False" && mute.Text == SonarWidget.Speaker, "moving the slider up while muted also unmutes (" + string.Join(", ", sets) + ")");
            vol = new AppVolumeReading { Found = false };
            sp2.ReadVolume();
            h2.ClosePanel(false); h2.TogglePanel(sp2);
            slider = FindAll<VolumeSlider>(h2.LastPanelRoot).First(v => (v.Tag as string) != "seek");
            Check(!slider.IsEnabled && FindAll<TextBlock>(h2.LastPanelRoot).Any(x => x.Text.StartsWith("Spotify's volume can be set") && x.Visibility == Visibility.Visible),
                  "Spotify hasn't played yet: slider greyed out with a short note");
            sets.Clear();
            slider.SetUser(0.9);
            System.Threading.Thread.Sleep(100);
            Check(sets.Count == 0, "…and nothing is sent");
            sp2.ReadVolumeFn = delegate(string n) { throw new InvalidOperationException("audio service restarting"); };
            NoThrow("Windows audio failing mid-read is contained", delegate { sp2.ReadVolume(); sp2.Refresh(); });
            h2.Shutdown();

            Group("Spotify volume: this PC (read only, nothing is changed)");
            AppVolumeReading real = null;
            Exception err = null;
            var th = new System.Threading.Thread(delegate() { try { real = AppVolume.Read("Spotify"); } catch (Exception e) { err = e; } });
            th.SetApartmentState(System.Threading.ApartmentState.MTA);
            th.Start(); th.Join(5000);
            Check(err == null && real != null, "reading the mixer works" + (err != null ? " -> " + err.Message : ""));
            if (real != null) Lines.Add("        Spotify in the mixer: " + (real.Found ? VolumeText(real) : "no audio session yet"));
            AppVolumeReading none = null;
            var th2 = new System.Threading.Thread(delegate() { try { none = AppVolume.Read("NoSuchAppAtAll"); } catch (Exception e) { err = e; } });
            th2.SetApartmentState(System.Threading.ApartmentState.MTA);
            th2.Start(); th2.Join(5000);
            Check(none != null && !none.Found, "an app that isn't running: 'not found', no error");
            int seen = 0, readable = 0;
            var th3 = new System.Threading.Thread(delegate() { try { AppVolume.Probe(out seen, out readable); } catch (Exception e) { err = e; } });
            th3.SetApartmentState(System.Threading.ApartmentState.MTA);
            th3.Start(); th3.Join(5000);
            Check(seen == 0 || readable == seen, "every app audio session on this PC answers a volume read (" + readable + " of " + seen + ")");
        }

        static string VolumeText(AppVolumeReading r) { return SpotifyNowPlaying.VolumeText(r.Level) + (r.Muted ? " (muted)" : ""); }

        static List<T> FindVisual<T>(DependencyObject root) where T : DependencyObject
        {
            var found = new List<T>();
            if (root == null) return found;
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var d = queue.Dequeue();
                if (d is T) found.Add((T)d);
                if (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) queue.Enqueue(VisualTreeHelper.GetChild(d, i));
            }
            return found;
        }

        static T ByTag<T>(DependencyObject root, string tag) where T : FrameworkElement
        {
            return FindAll<T>(root).FirstOrDefault(e => (e.Tag as string) == tag);
        }

        static string TextsOf(DependencyObject root) { return string.Join("|", FindAll<TextBlock>(root).Select(t => t.Text)); }

        /// <summary>Lumen, the look of everything that opens on screen.</summary>
        static void TestLumen()
        {
            Check(Lumen.PrimaryButton != null && Lumen.SecondaryButton != null && Lumen.TextInput != null && Lumen.PasswordInput != null && Lumen.Tip != null, "Lumen: button, input and tooltip styles load");
            var faces = Lumen.Font.GetTypefaces();
            GlyphTypeface gt;
            Check(faces.Any(f => f.Weight == FontWeights.SemiBold && f.TryGetGlyphTypeface(out gt) && gt.FontUri.ToString().ToLowerInvariant().Contains("montserrat-semibold"))
                && faces.Any(f => f.Weight == FontWeights.Medium && f.TryGetGlyphTypeface(out gt) && gt.FontUri.ToString().ToLowerInvariant().Contains("montserrat-medium")), "Montserrat is loaded from the app's fonts folder");
            Check(Lumen.Of(Theme.Danger) == Lumen.Danger && Lumen.Of(Theme.Dim) == Lumen.Muted && Lumen.Of(Brushes.Red) == Brushes.Red && Lumen.Of(null) == null, "taskbar colours turn into Lumen's; others stay");
            Check(Lumen.Size(30) == 32 && Lumen.Size(13) == 17 && Lumen.Size(10) == 13 && Lumen.Size(6.5) == 11, "text sizes stay on Lumen's scale (11 px at the smallest)");
            var root = (Border)Chrome.Panel(new StackPanel { Width = 300 }, 600, null);
            Check(root.Background == Lumen.Surface1 && root.CornerRadius == Lumen.RadiusLg, "pop-ups sit on Lumen's panel colour");
            // These styles are written as XAML text, so their colours are typed a second time: they must still match the tokens.
            Func<Brush, Color> col = b => ((SolidColorBrush)b).Color;
            var sb = new Button { Style = Lumen.SecondaryButton }; sb.ApplyTemplate();
            var tb = new TextBox { Style = Lumen.TextInput }; tb.ApplyTemplate();
            var tip = new ToolTip { Style = Lumen.Tip }; tip.ApplyTemplate();
            var sbar = new System.Windows.Controls.Primitives.ScrollBar { Style = Chrome.ScrollBarStyle }; sbar.ApplyTemplate();
            var hover = sb.Template.Triggers.OfType<Trigger>().First(t => t.Property == UIElement.IsMouseOverProperty).Setters.OfType<Setter>().First();
            Check(col(((Border)sb.Template.FindName("b", sb)).Background) == col(Lumen.Surface2) && col((Brush)hover.Value) == col(Lumen.Surface3)
                && col(((Border)tb.Template.FindName("b", tb)).Background) == col(Lumen.Surface2)
                && col(FindVisual<Border>(tip).First().Background) == col(Lumen.Surface2)
                && col(FindVisual<Border>(sbar).First().Background) == col(Lumen.Surface3), "Lumen: buttons, inputs, tooltips and scroll bars use the same colours as the tokens");
        }

        static void TestFootballField()
        {
            Group("sports: the football field");
            DateTime nowUtc = new DateTime(2026, 11, 28, 20, 0, 0, DateTimeKind.Utc);
            // ESPN's own shape: OU (away, id 2) has the ball at its own 36, which it reports as 64 from the home goal line
            string sitAway = "{'down': 2, 'yardLine': 64, 'distance': 14, 'downDistanceText': '2nd & 14 at OU 36', 'possession': '2', 'isRedZone': false}";
            var g = SportsLogic.Parse(SportsBoard(SportsEvent("701", "in", "9:10 - 2nd", "OU", "7", "MIZ", "3", nowUtc, sitAway)), "ncaaf")[0];
            string homeId = g.Home.Id, awayId = g.Away.Id;
            g.Possession = awayId;
            Check(g.YardLine == 64 && g.Down == 2 && g.Distance == 14, "yard line, down and distance are read");
            var f = SportsLogic.Field(g);
            Check(f != null && Math.Abs(f.Ball - 0.36) < 1e-9 && f.Dir == 1 && f.Offense == g.Away && Math.Abs(f.FirstDown.Value - 0.50) < 1e-9 && !f.GoalToGo,
                "away team at its own 36: ball 36 yards from the left end, heading right, line to gain at midfield");
            g.Situation = null; g.Possession = homeId; g.YardLine = 45; g.Down = 3; g.Distance = 8;
            f = SportsLogic.Field(g);
            Check(Math.Abs(f.Ball - 0.55) < 1e-9 && f.Dir == -1 && f.Offense == g.Home && Math.Abs(f.FirstDown.Value - 0.47) < 1e-9, "home team at its own 45: ball right of midfield, heading left");
            g.Possession = awayId; g.YardLine = 4; g.Distance = 4; g.Down = 1;
            f = SportsLogic.Field(g);
            Check(Math.Abs(f.Ball - 0.96) < 1e-9 && f.GoalToGo && f.FirstDown == null && f.Dir == 1, "first and goal: no line to gain");
            g.Possession = null; g.YardLine = 65; g.Down = null; g.Distance = null;
            f = SportsLogic.Field(g);
            Check(f != null && f.Dir == 0 && f.FirstDown == null && f.Offense == null && Math.Abs(f.Ball - 0.35) < 1e-9, "between plays (kick-off): just the spot, no direction");
            g.Possession = "99999";
            Check(SportsLogic.Field(g).Dir == 0, "possession by a team that isn't playing: no direction");
            g.YardLine = null;
            Check(SportsLogic.Field(g) == null && SportsLogic.Field(null) == null, "no ball spot: no field");
            g.YardLine = 50; g.State = "post";
            Check(SportsLogic.Field(g) == null, "finished game: no field");
            g.State = "in"; g.League = "nba";
            Check(SportsLogic.Field(g) == null, "other sports: no field");
            g.League = "nfl";
            Check(SportsLogic.Field(g) != null, "NFL games get one too");
            var bad = SportsLogic.Parse(SportsBoard(SportsEvent("702", "in", "1st", "AA", "0", "HH", "0", nowUtc, "{'down': -1, 'yardLine': 140, 'distance': -1}")), "ncaaf")[0];
            var odd = SportsLogic.Parse(SportsBoard(SportsEvent("703", "in", "1st", "AA", "0", "HH", "0", nowUtc, "{'down': 9, 'yardLine': 'x', 'distance': 500}")), "ncaaf")[0];
            Check(bad.YardLine == null && bad.Down == null && bad.Distance == null && odd.YardLine == null && odd.Down == null && odd.Distance == null && SportsLogic.Field(bad) == null,
                "impossible numbers from the feed are ignored");

            g.League = "ncaaf"; g.Possession = awayId; g.YardLine = 64; g.Down = 2; g.Distance = 14;
            var view = SportsGames.FieldView(g, SportsLogic.Field(g));
            Func<DependencyObject, string, int> count = delegate(DependencyObject root, string tag) { return FindAll<FrameworkElement>(root).Count(e => (e.Tag as string) == tag); };
            Check((view.Tag as string) == "field" && count(view, "ball") == 1 && count(view, "scrimmage") == 1 && count(view, "firstdown") == 1 && count(view, "dir:right") == 1 && count(view, "dir:left") == 0,
                "drawn: the ball, the line of scrimmage, the line to gain, an arrow to the right");
            var fieldTexts = FindAll<TextBlock>(view).Select(x => x.Text).ToList();
            Check(fieldTexts.Contains("OU") && fieldTexts.Contains("MIZ") && fieldTexts.Count(x => x == "50") == 1 && fieldTexts.Count(x => x == "10") == 2 && fieldTexts.Count(x => x == "40") == 2,
                "both end zones named, yard numbers 10 to 50 and back");
            var ez = FindAll<Border>(view).Where(b => (b.Tag as string ?? "").StartsWith("endzone:")).ToList();
            Check(ez.Count == 2 && (ez.First(b => (b.Tag as string) == "endzone:away").Child as TextBlock).Text == "OU" && Grid.GetColumn(ez.First(b => (b.Tag as string) == "endzone:home")) == 2,
                "away end zone on the left, home on the right");
            var ballGrid = (Grid)FindAll<System.Windows.Shapes.Ellipse>(view).First(e => (e.Tag as string) == "ball").Parent;
            Check(Math.Abs(ballGrid.ColumnDefinitions[0].Width.Value - 0.36) < 1e-9 && Math.Abs(ballGrid.ColumnDefinitions[1].Width.Value - 0.64) < 1e-9, "the ball sits 36% of the way across");
            g.Situation = null; g.Possession = homeId; g.YardLine = 97; g.Distance = 3; g.Down = 1;
            view = SportsGames.FieldView(g, SportsLogic.Field(g));
            Check(count(view, "firstdown") == 0 && count(view, "dir:left") == 1, "goal to go heading left: arrow left, no yellow line");
            NoThrow("field at the very ends and with nothing known", delegate
            {
                foreach (int y in new[] { 0, 100, 50 })
                {
                    g.YardLine = y; g.Possession = null; g.Home.Color = null; g.Away.Abbr = "";
                    var v = SportsGames.FieldView(g, SportsLogic.Field(g));
                    v.Measure(new Size(400, 100)); v.Arrange(new Rect(0, 0, 400, 44)); v.UpdateLayout();
                }
            });

            // on the game's card in the pop-up
            var origImg = RadarCache.FetchHook;
            RadarCache.FetchHook = delegate(string url) { return null; };
            try
            {
                var sw = new SportsGames();
                var hs = NewHost(sw);
                var ss = SportsSource.For(hs);
                var st = new SportsState();
                st.Games["ncaaf"] = SportsLogic.Parse(SportsBoard(
                    SportsEvent("701", "in", "9:10 - 2nd", "OU", "7", "MIZ", "3", nowUtc, sitAway.Replace("'2'", "'" + awayId + "'")),
                    SportsEvent("704", "post", "Final", "AA", "7", "HH", "3", nowUtc.AddHours(-5))), "ncaaf");
                ss.SetTestState(st);
                ss.Track("ncaaf:701", true); ss.Track("ncaaf:704", true);
                hs.UpdateNow(sw);
                hs.TogglePanel(sw);
                var live = FindAll<Border>(hs.LastPanelRoot).FirstOrDefault(b => (b.Tag as string) == "card:ncaaf:701");
                var done = FindAll<Border>(hs.LastPanelRoot).FirstOrDefault(b => (b.Tag as string) == "card:ncaaf:704");
                Check(live != null && count(live, "field") == 1 && count(live, "ball") == 1 && count(live, "dir:right") == 1, "the live game's card shows the field");
                Check(done == null || count(done, "field") == 0, "a finished game never shows one");
                hs.ClosePanel(false);
            }
            finally { RadarCache.FetchHook = origImg; RadarCache.Clear(); }
        }

        static void TestProfiles()
        {
            Group("profiles: one per PC");
            var m = new Config(null, "DESK");
            Check(m.Machine == "DESK" && m.Profile == "DESK" && m.Profiles.SequenceEqual(new[] { "DESK" }) && m.PcsUsing("DESK").SequenceEqual(new[] { "DESK" }) && !m.Migrated,
                "a fresh start: one profile, named after the PC");
            Check(new Config(null).Machine.Length > 0 && new Config(null, "  ").Machine.Length > 0, "the PC's own name when none is given");
            m.Set("layout", "section:a", "x", 50);
            m.Set("layout", "a.one", "enabled", false);
            string lap = m.NewProfile("  Laptop ");
            Check(lap == "Laptop" && m.Profile == "DESK" && m.Profiles.SequenceEqual(new[] { "DESK", "Laptop" }), "new profile: made, name tidied, this PC stays on its own");
            Check(m.SwitchProfile("Laptop") && m.Profile == "Laptop" && m.GetNum("layout", "section:a", "x") == 50 && !m.GetBool("layout", "a.one", "enabled", true), "it starts as a copy");
            m.Set("layout", "section:a", "x", 900);
            m.Set("layout", "a.one", "enabled", true);
            Check(m.SwitchProfile("DESK") && m.GetNum("layout", "section:a", "x") == 50 && !m.GetBool("layout", "a.one", "enabled", true), "changes in one profile don't touch the other");
            Check(m.SwitchProfile("Laptop") && m.GetNum("layout", "section:a", "x") == 900 && m.PcsUsing("Laptop").SequenceEqual(new[] { "DESK" }) && m.PcsUsing("DESK").Count == 0, "…and are still there when you come back");
            Check(!m.SwitchProfile("nope") && !m.SwitchProfile(null) && m.Profile == "Laptop", "no such profile: stays put");
            Check(m.NewProfile("laptop") == "laptop 2" && m.NewProfile("   ") == null && m.NewProfile(null) == null, "a taken name gets a number; an empty one is refused");
            Check(m.RenameProfile("laptop 2", "Spare") && !m.RenameProfile("Spare", "desk") && !m.RenameProfile("Spare", " ") && !m.RenameProfile("nope", "x") && m.RenameProfile("Spare", "Spare")
                && m.Profiles.SequenceEqual(new[] { "DESK", "Laptop", "Spare" }), "rename: not to a taken or empty name; the list keeps its order");
            Check(m.RenameProfile("Laptop", "Travel") && m.Profile == "Travel" && m.GetNum("layout", "section:a", "x") == 900 && m.PcsUsing("Travel").Count == 1, "renaming the one in use keeps using it");
            Check(!m.DeleteProfile("Travel") && m.DeleteProfile("Spare") && !m.DeleteProfile("Spare") && !m.DeleteProfile(null) && m.Profiles.SequenceEqual(new[] { "DESK", "Travel" }), "delete: never the one in use");
            Check(Config.CleanName(new string('x', 80)).Length == Config.MaxProfileName && Config.CleanName(" a\tb\n") == "ab" && Config.CleanName("") == null, "names are trimmed and kept short");
            m.Set("settings", "weather", "place", "Shared");
            m.SwitchProfile("DESK");
            Check(m.GetStr("settings", "weather", "place") == "Shared", "widget options are the same in every profile");

            Group("profiles: two PCs sharing one folder");
            string tmp = Path.Combine(Path.GetTempPath(), "tbw-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string f = Path.Combine(tmp, "config.json");
                File.WriteAllText(f, "{\"layout\": {\"section:a\": {\"x\": 50}, \"a.one\": {\"enabled\": false}}, "
                    + "\"settings\": {\"weather\": {\"place\": \"X\"}, \"canvas\": {\"feed\": \"desk-secret\"}}, \"start_with_windows\": true}");
                string before = File.ReadAllText(f);
                var ro = new Config(f, "DESK") { ReadOnly = true };
                ro.Save();
                Check(ro.Migrated && File.ReadAllText(f) == before, "an old file is understood without being rewritten in read-only mode");

                var d = new Config(f, "DESK");
                Check(d.Migrated && d.Profile == "DESK" && d.GetNum("layout", "section:a", "x") == 50 && !d.GetBool("layout", "a.one", "enabled", true)
                    && d.GetStr("settings", "canvas", "feed") == "desk-secret" && d.GetStr("settings", "weather", "place") == "X", "old file: its layout becomes this PC's profile, nothing lost");
                d.Save();
                object saved = J.Parse(File.ReadAllText(f));
                Check(J.Get(saved, "layout") == null && J.Num(saved, "profiles", "DESK", "layout", "section:a", "x") == 50 && J.Str(saved, "machines", "DESK", "profile") == "DESK"
                    && J.Str(saved, "machines", "DESK", "settings", "canvas", "feed") == "desk-secret" && J.Get(saved, "settings", "canvas") == null
                    && J.Bool(saved, "start_with_windows") == true && !d.Migrated, "saved in the new shape; the Canvas link is filed under the PC that can read it");

                var l = new Config(f, "LAP");
                Check(l.Migrated && l.Profile == "LAP" && l.Profiles.SequenceEqual(new[] { "DESK", "LAP" }) && !l.GetBool("layout", "a.one", "enabled", true),
                    "a second PC gets its own profile, starting as a copy of the first (the same widgets on and off)");
                Check(l.GetNum("layout", "section:a", "x") == null && d.GetNum("layout", "section:a", "x") == 50,
                    "…but not the first PC's spots on its screen: the new PC places each section afresh, around its own app icons");
                Check(l.GetStr("settings", "canvas", "feed") == null && l.GetStr("settings", "weather", "place") == "X", "it shares the widget options but not the other PC's Canvas link");
                l.Set("layout", "section:a", "x", 900);
                l.Set("settings", "canvas", "feed", "lap-secret");
                l.Save();

                // the desktop is still running with what it read earlier
                d.Set("layout", "section:a", "x", 60);
                d.Save();
                var d2 = new Config(f, "DESK"); var l2 = new Config(f, "LAP");
                Check(d2.GetNum("layout", "section:a", "x") == 60 && l2.GetNum("layout", "section:a", "x") == 900 && !d2.Migrated && !l2.Migrated,
                    "both running: saving on one doesn't undo the other's layout");
                Check(d2.GetStr("settings", "canvas", "feed") == "desk-secret" && l2.GetStr("settings", "canvas", "feed") == "lap-secret" && d2.PcsUsing("LAP").SequenceEqual(new[] { "LAP" }),
                    "each keeps its own Canvas link; each knows who uses what");

                l2.Set("settings", "weather", "place", "Y");
                l2.Save();
                d2.Set("layout", "section:a", "x", 61);
                d2.Save();
                Check(d2.GetStr("settings", "weather", "place") == "Y" && new Config(f, "LAP").GetStr("settings", "weather", "place") == "Y",
                    "an option changed on one PC survives the other saving, and the other picks it up");
                d2.Set("settings", "weather", "place", "Z");
                d2.Save();
                l2.Set("settings", "sports", "teams", "t");
                l2.Save();
                var chk = new Config(f, "X-READ") { ReadOnly = true };
                Check(chk.GetStr("settings", "weather", "place") == "Z" && chk.GetStr("settings", "sports", "teams") == "t" && l2.GetStr("settings", "weather", "place") == "Z",
                    "different options changed on each PC: both changes are kept");

                d2.Set("settings", "discord", "keysReady", true);
                d2.Set("settings", "discord", "muted", true);
                d2.Save();
                var lapD = new Config(f, "LAP");
                Check(lapD.GetBool("settings", "discord", "keysReady", false) && lapD.Get("settings", "discord", "muted") == null,
                    "a PC with no Discord set-up of its own starts from the other PC's keybinds, but not its mute state");
                lapD.Set("settings", "discord", "keysReady", false);
                lapD.Save();
                Check(new Config(f, "DESK").GetBool("settings", "discord", "keysReady", false) && new Config(f, "DESK").GetBool("settings", "discord", "muted", false)
                      && !new Config(f, "LAP").GetBool("settings", "discord", "keysReady", true),
                    "from then on, Discord's set-up and mute state stay with each PC");
                Check(d2.RenameProfile("DESK", "Desktop"), "rename this PC's profile");
                d2.Save();
                l2.Set("layout", "section:a", "x", 901);
                l2.Save();
                var after = new Config(f, "DESK");
                Check(after.Profile == "Desktop" && after.Profiles.OrderBy(x => x).SequenceEqual(new[] { "Desktop", "LAP" }) && after.GetNum("layout", "section:a", "x") == 61
                    && new Config(f, "LAP").GetNum("layout", "section:a", "x") == 901, "the other PC saving doesn't bring the old name back");

                Check(after.NewProfile("Temp") == "Temp", "make a spare profile");
                after.Save();
                var l3 = new Config(f, "LAP");
                Check(l3.Profiles.Contains("Temp") && !after.DeleteProfile("LAP") && after.DeleteProfile("Temp"), "the other PC sees it; a profile another PC uses can't be deleted");
                after.Save();
                l3.Set("layout", "section:a", "x", 902);
                l3.Save();
                Check(!new Config(f, "DESK").Profiles.Contains("Temp") && !l3.Profiles.Contains("Temp"), "a deleted profile stays deleted when the other PC saves");
                {
                    // the laptop switches to a spare profile while the desktop (which hasn't seen that yet) deletes it
                    Check(after.NewProfile("Spare") == "Spare", "make another spare profile");
                    after.Save();
                    var lapNow = new Config(f, "LAP");
                    string lapWas = lapNow.Profile;
                    Check(lapNow.SwitchProfile("Spare"), "the other PC switches to it");
                    lapNow.Set("layout", "section:a", "x", 555);
                    lapNow.Save();
                    Check(after.DeleteProfile("Spare"), "this PC, not knowing yet, deletes it");
                    after.Save();
                    var lapLater = new Config(f, "LAP");
                    Check(lapLater.Profile == "Spare" && lapLater.GetNum("layout", "section:a", "x") == 555 && lapLater.Profiles.Contains("Spare"),
                          "…the profile is kept, so the other PC doesn't lose its layout (" + lapLater.Profile + ")");
                    lapLater.SwitchProfile(lapWas);
                    lapLater.Save();
                    l3 = new Config(f, "LAP");
                }
                Check(l3.RenameProfile("Desktop", "Big PC"), "one PC renames the other's profile");
                l3.Save();
                var d4 = new Config(f, "DESK");
                Check(d4.Profile == "Big PC" && d4.GetNum("layout", "section:a", "x") == 61 && !d4.Migrated, "…and the other follows it");
                {
                    // both PCs set to use the same profile: a move on one must survive the other saving something unrelated
                    var dShared = new Config(f, "DESK");
                    var lShared = new Config(f, "LAP");
                    Check(lShared.SwitchProfile(dShared.Profile), "the other PC switches to this PC's profile");
                    lShared.Save();
                    dShared = new Config(f, "DESK");
                    lShared.Set("layout", "section:a", "x", 700);
                    lShared.Save();
                    dShared.Set("settings", "weather", "units", "metric");
                    dShared.Save();
                    Check(new Config(f, "LAP").GetNum("layout", "section:a", "x") == 700,
                          "two PCs on one profile: a section moved on one stays moved when the other saves (" + new Config(f, "LAP").GetNum("layout", "section:a", "x") + ")");
                    var lBack = new Config(f, "LAP");
                    lBack.SwitchProfile("LAP");
                    lBack.Save();
                    d4 = new Config(f, "DESK");
                }
                {
                    // renamed on the laptop while the desktop is running: the desktop's next save follows the new name
                    Check(l3.RenameProfile("Big PC", "Tower"), "rename it again on the other PC, while this one runs");
                    l3.Save();
                    d4.Set("layout", "section:a", "x", 64);
                    d4.Save();
                    var d5 = new Config(f, "DESK");
                    Check(d5.Profile == "Tower" && d4.Profile == "Tower" && d5.GetNum("layout", "section:a", "x") == 64 && !d5.Profiles.Contains("Big PC"),
                          "…the running PC follows the new name with its own layout, no stale copy left (" + string.Join(", ", d5.Profiles) + ")");
                }
                Check(Directory.GetFiles(tmp, "*.tmp").Length == 0 && !File.Exists(f + ".bad"), "no stray files");

                File.WriteAllText(f, "{\"profiles\": {\"A\": 5, \"B\": {\"layout\": \"x\"}, \" \": {}}, \"machines\": {\"DESK\": {\"profile\": \"gone\"}, \"Q\": 7}, \"settings\": {}}");
                Config odd = null;
                NoThrow("a damaged profiles section", delegate { odd = new Config(f, "DESK"); odd.Set("layout", "a", "x", 1); odd.Save(); });
                Check(odd.Profile == "DESK" && odd.Profiles.Contains("B") && !odd.Profiles.Contains("A") && odd.GetNum("layout", "a", "x") == 1, "…falls back to a profile of its own");
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }

            Group("profiles: switching on a running bar");
            var cfg = new Config(null, "DESK");
            var a1 = new Fake("a.one", "a", 1, 50); var a2 = new Fake("a.two", "a", 2, 30); var b1 = new Fake("b.one", "b", 3, 40);
            var h = new Host(cfg, true, new Widget[] { a1, a2, b1 }) { AutoSchedule = false };
            h.Start();
            var sa = Sec(h, "a");
            Func<string> order = delegate { return string.Join(",", sa.Widgets.Select(w => w.Id.Substring(2))); };
            sa.X = 300; sa.Auto = false;
            h.SetEnabled(b1, false);
            h.MoveItem(a1, 1);
            h.Relayout();
            Check(sa.Left == 300 && order() == "two,one" && !Shown(Sec(h, "b")), "desktop layout set up");
            string made = cfg.NewProfile("Laptop");
            Check(h.SwitchProfile(made) && cfg.Profile == "Laptop" && sa.Left == 300 && order() == "two,one" && !Shown(Sec(h, "b")), "a new profile looks the same at first");
            h.SetEnabled(b1, true);
            h.MoveItem(a1, -1);
            sa.X = 100; h.Relayout();
            Check(sa.Left == 100 && order() == "one,two" && Shown(Sec(h, "b")), "laptop layout changed");
            h.TogglePanel(a1);
            Check(h.SwitchProfile("DESK") && sa.Left == 300 && order() == "two,one" && !Shown(Sec(h, "b")) && !h.IsItemEnabled(b1) && !h.PanelOpen && NoOverlap(h),
                "back to the desktop profile: places, order and on / off all return (" + sa.Left + ", " + order() + ")");
            Check(h.SwitchProfile("Laptop") && sa.Left == 100 && order() == "one,two" && Shown(Sec(h, "b")) && h.IsItemEnabled(b1), "and the laptop one again");
            Check(!h.SwitchProfile("nope") && h.SwitchProfile("Laptop") && cfg.Profile == "Laptop", "an unknown profile changes nothing");
            cfg.NewProfile("Empty");
            cfg.SwitchProfile("Empty");
            foreach (string k in new[] { "a.one", "a.two" }) cfg.Set("layout", k, "pos", null);
            cfg.SwitchProfile("Laptop");
            h.MoveItem(a1, 1);
            Check(order() == "two,one" && h.SwitchProfile("Empty") && order() == "one,two", "a profile with no saved order uses the usual one");

            Group("profiles: in the Settings window");
            var oldAsk = SettingsView.AskText; var oldIsOn = SettingsView.StartupIsOn;
            try
            {
                SettingsView.StartupIsOn = delegate { return false; };
                string answer = null;
                SettingsView.AskText = delegate(string t, string p, string init) { return answer; };
                h.SwitchProfile("DESK");
                var v = new SettingsView(h);
                Check(TextsOf(v.Root).Contains("Profiles") && ByTag<TextBlock>(v.Root, "usedby:DESK").Text == "Used by this PC (DESK)" && ByTag<TextBlock>(v.Root, "usedby:Laptop").Text == "Not in use",
                    "General page lists the profiles and who uses them");
                Check(ByTag<UiButton>(v.Root, "use:DESK") == null && ByTag<UiButton>(v.Root, "use:Laptop") != null && ByTag<UiButton>(v.Root, "delprofile:DESK") == null
                    && ByTag<UiButton>(v.Root, "delprofile:Laptop") != null, "the one in use has no Use or Delete button");
                ByTag<UiButton>(v.Root, "use:Laptop").Click();
                Check(cfg.Profile == "Laptop" && sa.Left == 100 && v.StatusText.Contains("Laptop") && ByTag<UiButton>(v.Root, "use:DESK") != null, "“Use on this PC” switches straight away");
                answer = "Work";
                ByTag<UiButton>(v.Root, "newprofile").Click();
                Check(cfg.Profile == "Work" && cfg.Profiles.Contains("Work") && sa.Left == 100 && ByTag<TextBlock>(v.Root, "usedby:Work").Text.StartsWith("Used by this PC"), "New profile: a copy, and this PC moves to it");
                answer = null;
                ByTag<UiButton>(v.Root, "newprofile").Click();
                ByTag<UiButton>(v.Root, "rename:Work").Click();
                Check(cfg.Profile == "Work" && cfg.Profiles.Count(x => x == "Work") == 1, "cancelling the name box does nothing");
                answer = "Office";
                ByTag<UiButton>(v.Root, "rename:Work").Click();
                Check(cfg.Profile == "Office" && !cfg.Profiles.Contains("Work") && ByTag<UiButton>(v.Root, "rename:Office") != null, "Rename");
                answer = "desk";
                ByTag<UiButton>(v.Root, "rename:Office").Click();
                Check(cfg.Profile == "Office" && v.StatusText.Contains("taken"), "a taken name is refused, with a reason");
                ByTag<UiButton>(v.Root, "delprofile:Empty").Click();
                Check(cfg.Profiles.Contains("Empty") && ByTag<UiButton>(v.Root, "delprofile:Empty").Label == "Really delete?", "Delete asks first");
                ByTag<UiButton>(v.Root, "delprofile:Empty").Click();
                Check(!cfg.Profiles.Contains("Empty") && ByTag<UiButton>(v.Root, "rename:Empty") == null, "…then deletes");
                Check(!v.UseProfile("nope") && !v.DeleteProfile("Office") && v.NewProfile(" ") == null && cfg.Profile == "Office", "odd requests are refused");
            }
            finally { SettingsView.AskText = oldAsk; SettingsView.StartupIsOn = oldIsOn; }

            TestConfigBackups();
        }

        /// <summary>Replays a real mix-up: an old build on one PC wrote the old format over the shared file, wiping the
        /// other PC's profile. The other PC's own backup must still hold its layout afterwards.</summary>
        /// <summary>A parsed config with one profile (and its machine entries) taken out, for building the file an out-of-date sync would hand back.</summary>
        static object RemoveProfile(object parsed, string profile)
        {
            var root = parsed as Dictionary<string, object>;
            var profs = root != null && root.ContainsKey("profiles") ? root["profiles"] as Dictionary<string, object> : null;
            if (profs != null) profs.Remove(profile);
            var machs = root != null && root.ContainsKey("machines") ? root["machines"] as Dictionary<string, object> : null;
            if (machs != null) machs.Remove(profile);
            return root;
        }

        static void TestConfigBackups()
        {
            Group("config backups");
            string tmp = Path.Combine(Path.GetTempPath(), "tbw-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string f = Path.Combine(tmp, "config.json");
                Func<string[]> files = () => Directory.GetFiles(tmp).Select(Path.GetFileName).Where(n => !n.EndsWith(".tmp")).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Func<string, int> count = pat => Directory.GetFiles(tmp, pat).Length;

                var first = new Config(f, "DESK");
                first.Set("layout", "section:a", "x", 50);
                first.Save();
                Check(!File.Exists(first.BackupPath), "the very first run (no profile of its own in the file yet) makes no backup of its own");
                var d = new Config(f, "DESK");
                d.Set("settings", "canvas", "feed", "desk-secret");
                d.Set("layout", "section:b", "x", 700);
                d.Save();
                object bak = File.Exists(d.BackupPath) ? J.Parse(File.ReadAllText(d.BackupPath)) : null;
                Check(bak != null && J.Num(bak, "profiles", "DESK", "layout", "section:a", "x") == 50 && J.Num(bak, "profiles", "DESK", "layout", "section:b", "x") == 700
                    && J.Str(bak, "machines", "DESK", "settings", "canvas", "feed") == "desk-secret", "a normal save keeps this PC's last good copy, layout and Canvas link included");
                Check(File.Exists(d.DailyBackupPath(DateTime.Now)) && Path.GetFileName(d.BackupPath) == "config.json.DESK.bak", "…and a copy for today");
                Check(files().All(n => n == "config.json" || n.StartsWith("config.json.")), "every backup is named config.json.* (never sent to GitHub) (" + string.Join(", ", files()) + ")");

                // the other PC's old build writes its own, old-format file over the shared one
                File.WriteAllText(f, "{\"layout\": {\"section:a\": {\"x\": 5}, \"a.one\": {\"enabled\": false}}, \"settings\": {\"weather\": {\"place\": \"Old\"}}}");
                var l = new Config(f, "LAP");
                l.Save();
                Check(count("config.json.before-*.bak") == 1 && J.Num(J.Parse(File.ReadAllText(Directory.GetFiles(tmp, "config.json.before-*.bak")[0])), "layout", "section:a", "x") == 5,
                    "saving over an old-format file keeps a copy of it first");
                Check(!File.Exists(l.BackupPath), "…and that PC, which found no profile of its own, doesn't take its own backup");

                var d2 = new Config(f, "DESK");
                Check(d2.Migrated && d2.GetNum("layout", "section:b", "x") == null, "the desktop starts, finds its profile gone and makes a fresh one (the mix-up)");
                d2.Set("layout", "section:a", "x", 1);
                d2.Save(); d2.Save();
                bak = J.Parse(File.ReadAllText(d2.BackupPath));
                Check(J.Num(bak, "profiles", "DESK", "layout", "section:b", "x") == 700 && J.Str(bak, "machines", "DESK", "settings", "canvas", "feed") == "desk-secret",
                    "…but its backup still holds the old layout and Canvas link: saves in that run never replace it");

                // a profile deleted on the other PC: the save that drops it keeps a copy first
                var d3 = new Config(f, "DESK");
                var l3 = new Config(f, "LAP");
                string spare = l3.NewProfile("Spare");
                l3.Save();
                d3.Set("layout", "section:a", "x", 2); d3.Save();
                l3.DeleteProfile(spare); l3.Save();
                int beforeCount = count("config.json.before-*.bak");
                System.Threading.Thread.Sleep(1100);   // a different second, so a new name
                d3.Set("layout", "section:a", "x", 3); d3.Save();
                Check(count("config.json.before-*.bak") == beforeCount + 1 && !new Config(f, "X") { ReadOnly = true }.Profiles.Contains("Spare"),
                    "a save that removes another PC's profile keeps a copy first (the delete still happens)");

                for (int k = 1; k <= 6; k++)
                {
                    File.WriteAllText(d3.DailyBackupPath(new DateTime(2020, 1, k)), "{}");
                    File.WriteAllText(Path.Combine(tmp, "config.json.before-2020-01-0" + k + "-000000.bak"), "{}");
                }
                d3.Set("layout", "section:a", "x", 4); d3.Save();
                Check(count("config.json.DESK.????-??-??.bak") == Config.DailyBackupsKept && File.Exists(d3.DailyBackupPath(DateTime.Now)),
                    "only the last " + Config.DailyBackupsKept + " days' copies are kept, today's among them (" + count("config.json.DESK.????-??-??.bak") + ")");
                File.WriteAllText(f, "{\"layout\": {}}");
                new Config(f, "DESK").Save();
                Check(count("config.json.before-*.bak") == Config.BeforeBackupsKept && Directory.GetFiles(tmp, "config.json.before-*.bak").Any(n => !n.Contains("2020")),
                    "only the last " + Config.BeforeBackupsKept + " before-copies are kept, the newest among them");

                // two PCs on one profile: a rename on one, and entries that only exist because something looked at them
                {
                    string rd = Path.Combine(tmp, "renamemerge"); Directory.CreateDirectory(rd);
                    string rf = Path.Combine(rd, "config.json");
                    var ra = new Config(rf, "ONE");
                    ra.Set("layout", "section:a", "x", 1); ra.Save();
                    var rb = new Config(rf, "TWO");
                    rb.SwitchProfile("ONE"); rb.Save();
                    rb.Set("layout", "section:a", "x", 7); rb.Save();               // TWO moves it...
                    string newName = "Renamed";
                    Check(ra.RenameProfile("ONE", newName), "ONE renames the shared profile");
                    ra.Save();                                                      // ...and ONE, not having seen that, saves under the new name
                    var rafter = J.Parse(File.ReadAllText(rf));
                    Check(J.Num(rafter, "profiles", newName, "layout", "section:a", "x") == 7, "a rename here doesn't throw away what the other PC moved meanwhile (" + J.Num(rafter, "profiles", newName, "layout", "section:a", "x") + ")");
                    var rc = new Config(rf, "ONE"); rc.Get("layout", "w:looked-at", "pos");   // just looking creates an empty entry
                    var rd2 = new Config(rf, "TWO");
                    rd2.Set("layout", "w:looked-at", "enabled", false); rd2.Save();
                    rc.Save();
                    Check(J.Parse(File.ReadAllText(rf)) != null && Convert.ToString(J.Get(J.Parse(File.ReadAllText(rf)), "profiles", rc.Profile, "layout", "w:looked-at", "enabled")) == "False",
                          "an entry that exists here only because it was looked at doesn't undo the other PC's change");
                }

                // a file that is cut off half-way (a sync in progress) is looked at again before it is written over, and kept if it stays that way
                {
                    string tdir = Path.Combine(tmp, "truncated"); Directory.CreateDirectory(tdir);
                    string tf = Path.Combine(tdir, "config.json");
                    var ta = new Config(tf, "ONE"); ta.Set("layout", "section:a", "x", 1); ta.Save();
                    ta = new Config(tf, "ONE");
                    string whole = File.ReadAllText(tf);
                    File.WriteAllText(tf, whole.Substring(0, whole.Length / 2));
                    ta.Set("layout", "section:a", "x", 2); ta.Save();
                    Check(!ta.LastSaveOk || Directory.GetFiles(tdir, "config.json.before-*.bak").Length == 0, "a half-written file isn't written over at once (the save waits and tries again)");
                    File.WriteAllText(tf, whole);   // the sync finishes
                    System.Threading.Thread.Sleep(1200);
                    Check(Math.Abs((J.Num(J.Parse(File.ReadAllText(tf)), "profiles", "ONE", "layout", "section:a", "x") ?? 0) - 2) < 0.001, "…and once the whole file is there, the change is saved on top of it");
                }

                // the save at quit finds the file still cut off: it is written (nothing runs later), and a copy of the broken one is kept
                {
                    string qdir = Path.Combine(tmp, "quitcut"); Directory.CreateDirectory(qdir);
                    string qf = Path.Combine(qdir, "config.json");
                    var qa = new Config(qf, "ONE"); qa.Set("layout", "section:a", "x", 1); qa.Save();
                    qa = new Config(qf, "ONE");
                    string qwhole = File.ReadAllText(qf);
                    File.WriteAllText(qf, qwhole.Substring(0, qwhole.Length / 2));
                    qa.Set("layout", "section:a", "x", 2); qa.SaveFinal();
                    Check(Math.Abs((J.Num(J.Parse(File.ReadAllText(qf)), "profiles", "ONE", "layout", "section:a", "x") ?? 0) - 2) < 0.001 && Directory.GetFiles(qdir, "config.json.before-*.bak").Length == 1,
                          "the save at quit over a file that is still cut off writes, and keeps a copy of what was there");
                }

                // OneDrive hands this PC an older file that lacks the other PC's profile: the save that drops it keeps what was known
                {
                    string dd = Path.Combine(tmp, "dropped"); Directory.CreateDirectory(dd);
                    string df = Path.Combine(dd, "config.json");
                    var da = new Config(df, "ONE"); da.Set("layout", "section:a", "x", 1); da.Save();
                    var dbb = new Config(df, "TWO"); dbb.Set("layout", "section:a", "x", 2); dbb.Save();
                    da = new Config(df, "ONE");                                             // ONE starts again: it finds its profile and knows TWO's
                    da.Set("layout", "section:a", "x", 3); da.Save();
                    string stripped = J.Write(RemoveProfile(J.Parse(File.ReadAllText(df)), "TWO"));
                    File.WriteAllText(df, stripped);                                         // the file ONE gets back is missing TWO
                    da.Set("layout", "section:a", "x", 4); da.Save();
                    var befores = Directory.GetFiles(dd, "config.json.before-*.bak");
                    Check(befores.Length == 1 && J.Num(J.Parse(File.ReadAllText(befores[0])), "profiles", "TWO", "layout", "section:a", "x") == 2,
                          "a save that drops the other PC's profile first keeps a copy that still has it (" + befores.Length + " copies)");
                    Check(J.Num(J.Parse(File.ReadAllText(da.BackupPath)), "profiles", "TWO", "layout", "section:a", "x") == 2, "…and doesn't replace this PC's last good copy with the version without it");
                }

                // a profile with nothing in it (just made, or emptied elsewhere) never becomes the "last good" copy
                {
                    string ed = Path.Combine(tmp, "emptylayout"); Directory.CreateDirectory(ed);
                    string ef2 = Path.Combine(ed, "config.json");
                    File.WriteAllText(ef2, "{\"profiles\": {\"EMP\": {\"layout\": {}}}, \"machines\": {\"EMP\": {\"profile\": \"EMP\"}}}");
                    var em = new Config(ef2, "EMP");
                    File.WriteAllText(em.BackupPath, "{\"good\": true}");
                    em.Set("settings", "weather", "place", "Somewhere");   // something changed, so a save has a reason to back up
                    em.Save();
                    Check(File.ReadAllText(em.BackupPath) == "{\"good\": true}", "an empty layout doesn't replace the last good backup");
                }

                // switching this PC to a profile another PC has been editing takes that PC's latest, not an older copy
                {
                    string sw = Path.Combine(tmp, "switch");
                    Directory.CreateDirectory(sw);
                    string sf2 = Path.Combine(sw, "config.json");
                    var p1 = new Config(sf2, "ONE");
                    p1.Set("layout", "section:a", "x", 1); p1.Save();
                    var p2 = new Config(sf2, "TWO");
                    p2.Save();
                    p1.Set("layout", "section:a", "x", 5); p1.Save();   // ONE moves things after TWO has read the file
                    Check(p2.SwitchProfile("ONE"), "TWO switches to ONE's profile");
                    p2.Save();
                    var after = J.Parse(File.ReadAllText(sf2));
                    Check(J.Num(after, "profiles", "ONE", "layout", "section:a", "x") == 5 && p2.GetNum("layout", "section:a", "x") == 5,
                          "…and gets ONE's latest layout; the older copy TWO had doesn't go back over it (" + J.Num(after, "profiles", "ONE", "layout", "section:a", "x") + ")");
                    p2.Set("layout", "section:a", "x", 9); p2.Save();
                    p1.Save();
                    Check(J.Num(J.Parse(File.ReadAllText(sf2)), "profiles", "ONE", "layout", "section:a", "x") == 9, "two PCs on one profile still merge as before (the other's move is kept)");
                }

                // the file is held (OneDrive, antivirus) while another PC's changes are in it: no blind write over it
                {
                    var bz = new Config(f, "DESK");
                    bz.Set("layout", "section:a", "x", 321);
                    string before = File.ReadAllText(f);
                    using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        bz.Save();
                        Check(!bz.LastSaveOk, "a held file: the save says it didn't happen");
                    }
                    Check(File.ReadAllText(f) == before, "…and nothing was written over what the other PC saved");
                    System.Threading.Thread.Sleep(1200);   // the retry that was queued
                    Check(File.ReadAllText(f) != before && Math.Abs((J.Num(J.Parse(File.ReadAllText(f)), "profiles", "DESK", "layout", "section:a", "x") ?? 0) - 321) < 0.001, "…and once it's free, the retry saves it");
                }

                // quitting while the file is empty: nothing runs afterwards to try again, so the final save writes
                {
                    string ef = Path.Combine(tmp, "empty"); Directory.CreateDirectory(ef);
                    string efile = Path.Combine(ef, "config.json");
                    var ec = new Config(efile, "DESK");
                    ec.Set("layout", "section:a", "x", 77); ec.Save();
                    File.WriteAllText(efile, "");
                    ec.Set("layout", "section:a", "x", 78);
                    ec.SaveFinal();
                    Check(Math.Abs((J.Num(J.Parse(File.ReadAllText(efile)), "profiles", "DESK", "layout", "section:a", "x") ?? 0) - 78) < 0.001, "the save at quit is written even when the file is empty");
                }

                string tmp2 = Path.Combine(tmp, "ro");
                Directory.CreateDirectory(tmp2);
                string f2 = Path.Combine(tmp2, "config.json");
                File.WriteAllText(f2, File.ReadAllText(f));
                var ro = new Config(f2, "DESK") { ReadOnly = true };
                ro.Save();
                Check(Directory.GetFiles(tmp2).Length == 1, "read-only: no backups written");
                NoThrow("no file at all: no backups, no crash", delegate { var n = new Config(null, "DESK"); n.Set("layout", "a", "x", 1); n.Save(); });
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        static void TestMoveItems()
        {
            Group("moving items inside a widget");
            var cfg = new Config(null);
            var a1 = new Fake("a.one", "a", 1, 50); var a2 = new Fake("a.two", "a", 2, 30); var a3 = new Fake("a.three", "a", 3, 20); var b1 = new Fake("b.one", "b", 4, 40);
            var h = new Host(cfg, true, new Widget[] { a1, a2, a3, b1 }) { AutoSchedule = false };
            h.Start();
            var sa = Sec(h, "a");
            Func<string> order = delegate { return string.Join(",", sa.Widgets.Select(w => w.Id.Substring(2))); };
            Func<string> onBar = delegate { return string.Join(",", sa.VisibleWidgets().OrderBy(w => sa.OffsetOf(w)).Select(w => w.Id.Substring(2))); };
            double width = sa.Width, left = sa.Left, bLeft = Sec(h, "b").Left;
            Check(order() == "one,two,three" && !h.CanMoveItem(a1, -1) && h.CanMoveItem(a1, 1) && !h.CanMoveItem(a3, 1) && !h.CanMoveItem(b1, 1) && !h.CanMoveItem(b1, -1) && !h.CanMoveItem(null, 1),
                "ends can't move further; a lone item can't move at all");
            Check(h.MoveItem(a1, 1) && order() == "two,one,three" && onBar() == "two,one,three", "move right: swaps with its neighbour (" + onBar() + ")");
            Check(sa.Width == width && sa.Left == left && Sec(h, "b").Left == bLeft && NoOverlap(h), "the widget itself stays put, same width");
            Check(h.MoveItem(a3, -1) && h.MoveItem(a3, -1) && order() == "three,two,one" && !h.MoveItem(a3, -1) && order() == "three,two,one", "move left, twice, then no further");
            Check(cfg.GetNum("layout", "a.three", "pos") == 0 && cfg.GetNum("layout", "a.two", "pos") == 1 && cfg.GetNum("layout", "a.one", "pos") == 2, "the order is saved");

            h.SetEnabled(a2, false);
            Check(onBar() == "three,one" && h.MoveItem(a3, 1) && order() == "two,one,three" && onBar() == "one,three", "jumps over an item that's switched off, so the move shows (" + order() + ")");
            h.ShowMenu(a1);
            Check(!h.LastMenu.Any(m => m.Label == "Move left") && h.LastMenu.Any(m => m.Label == "Move right"), "menu offers only the moves that are possible");
            Check(h.PickMenuByLabel("Move right") && onBar() == "three,one", "picking “Move right” moves it");
            h.ShowMenu(b1);
            Check(!h.LastMenu.Any(m => m.Label == "Move left" || m.Label == "Move right"), "nothing to move in a one-item widget");
            h.CloseMenu(false);
            h.SetEnabled(a2, true);
            Check(order() == "two,three,one" && onBar() == "two,three,one", "switched back on: it's where the order says");

            var again = new Host(cfg, true, new Widget[] { new Fake("a.one", "a", 1, 50), new Fake("a.two", "a", 2, 30), new Fake("a.three", "a", 3, 20), new Fake("a.new", "a", 0, 10) }) { AutoSchedule = false };
            again.Start();
            string after = string.Join(",", Sec(again, "a").Widgets.Select(w => w.Id.Substring(2)));
            Check(after.Replace("new,", "").Replace(",new", "") == "two,three,one" && after.Contains("new"), "after a restart the order is the same; a brand-new item still appears (" + after + ")");

            h.SetTestEdge(h.Bars[0], Edge.Left, 52, 900);
            h.Relayout();
            h.ShowMenu(a3);
            Check(h.LastMenu.Any(m => m.Label == "Move up") && h.LastMenu.Any(m => m.Label == "Move down") && !h.LastMenu.Any(m => m.Label == "Move left"), "side taskbar: up / down instead");
            h.CloseMenu(false);

            var v = new SettingsView(h);
            v.Show(SettingsView.WidgetsPage);
            var up = ByTag<UiButton>(v.Root, "up:a.two"); var down = ByTag<UiButton>(v.Root, "down:a.two");
            Check(up != null && down != null && !up.IsHitTestVisible && down.IsHitTestVisible && ByTag<UiButton>(v.Root, "up:b.one") == null, "Settings: arrows on each item of a widget with several; the first can't go up");
            down.Click();
            Check(order() == "three,two,one" && ByTag<UiButton>(v.Root, "up:a.two").IsHitTestVisible, "Settings arrow moves it and the list follows");
            var texts = FindAll<UiToggle>(v.Root).Select(t => t.Tag as string).Where(t => t != null && t.StartsWith("show:a.")).ToList();
            Check(string.Join(",", texts) == "show:a.three,show:a.two,show:a.one", "the list is in taskbar order");
            NoThrow("moving odd things", delegate { h.MoveItem(null, 1); h.MoveItem(a1, 0); h.MoveItem(h.Widgets.First(w => w is HandleWidget), 1); h.MoveItem(new Fake("z.z", "z", 1, 5), 1); });
        }

        static void TestHumidity()
        {
            Group("weather: humidity item");
            var st = CannedWeather(false);
            Check(WeatherHumidity.HumidityText(st) == "41%" && WeatherHumidity.DewText(st) == "DEW 43°", "humidity and dew point text");
            Check(WeatherHumidity.HumidityText(null) == "–" && WeatherHumidity.DewText(null) == null && WeatherHumidity.HumidityText(new WxState()) == "–", "no data: a dash, no dew line");
            var over = CannedWeather(false);
            ((Dictionary<string, object>)J.Get(over.Wx, "current"))["relative_humidity_2m"] = 140;
            ((Dictionary<string, object>)J.Get(over.Wx, "current")).Remove("dew_point_2m");
            Check(WeatherHumidity.HumidityText(over) == "100%" && WeatherHumidity.DewText(over) == null, "an impossible reading is capped");
            var w = new WeatherHumidity();
            var h = NewHost(new WeatherNow(), w);
            foreach (var s in new[] { st, over, null, new WxState() })
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var state = s;
                NoThrow("humidity item builds", delegate { Seg.Fill(row, w.Segs(state)); });
            }
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            Seg.Fill(bar, w.Segs(st));
            Check(ByTag<Viewbox>(bar, "drop") != null && TextsOf(bar) == "41%|DEW 43°", "on the bar: a drop, the percentage, the dew point under it (" + TextsOf(bar) + ")");
            Seg.Fill(bar, w.Segs(over));
            Check(TextsOf(bar) == "100%", "no dew point: just the percentage");
            Check(w.Plugin == "weather" && h.SectionOf(w) == h.SectionOf(h.Widgets[0]) && w.Order > new WeatherWind().Order && w.Order < new WeatherSun().Order, "sits in the weather section, after wind");
        }

        static void TestCustomWidgets()
        {
            Group("custom widgets: values and text");
            {
                // a command that leaves a child holding the output pipe open must not hang the widget's update
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string first = null;
                NoThrow("command with a lingering child returns", delegate { first = CustomLogic.RunCommand("echo ponder-ok& start /b ping -n 15 127.0.0.1"); });
                Check(first == "ponder-ok" && sw.ElapsedMilliseconds < 8000, "command with a lingering child returns its first line within seconds (took " + sw.ElapsedMilliseconds + " ms)");
            }
            {
                // the last line of output arrives after the process has exited: it must not be missed
                int missed = 0;
                for (int i = 0; i < 25; i++) { try { if (CustomLogic.RunCommand("echo quick" + i) != "quick" + i) missed++; } catch { missed++; } }
                Check(missed == 0, "a fast command's output is never missed (" + missed + " of 25 runs said nothing)");
            }
            {
                // a site that keeps answering with an error (a 503 from a busy server): every request must still get its
                // answer, not wait for a connection an earlier error reply is still holding
                var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var serving = new System.Threading.Thread(delegate()
                {
                    try
                    {
                        while (true)
                        {
                            var client = listener.AcceptTcpClient();
                            new System.Threading.Thread(delegate()
                            {
                                try
                                {
                                    using (client)
                                    {
                                        var ns = client.GetStream();
                                        var buf = new byte[4096];
                                        var got = new StringBuilder();
                                        while (true)
                                        {
                                            int n = ns.Read(buf, 0, buf.Length);
                                            if (n <= 0) return;
                                            got.Append(Encoding.ASCII.GetString(buf, 0, n));
                                            while (got.ToString().Contains("\r\n\r\n"))
                                            {
                                                string all = got.ToString();
                                                got.Clear().Append(all.Substring(all.IndexOf("\r\n\r\n") + 4));
                                                var reply = Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nContent-Type: text/html\r\nContent-Length: 200000\r\n\r\n" + new string('x', 200000));   // a full error page
                                                ns.Write(reply, 0, reply.Length);
                                            }
                                        }
                                    }
                                }
                                catch { }
                            }) { IsBackground = true }.Start();
                        }
                    }
                    catch { }
                }) { IsBackground = true };
                serving.Start();
                // a real website gets the app's limit of 12 connections; this PC itself would get no limit at all
                ServicePointManager.FindServicePoint(new Uri("http://127.0.0.1:" + port + "/")).ConnectionLimit = 12;
                int answered = 0, stuck = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 20; i++)
                {
                    try { Http.GetString("http://127.0.0.1:" + port + "/value?i=" + i, 1500); }
                    catch (WebException e) { if (e.Status == WebExceptionStatus.ProtocolError) answered++; else stuck++; }
                }
                listener.Stop();
                Check(answered == 20, "a site that keeps failing: all 20 requests get its error back at once, none wait for a held connection ("
                      + answered + " answered, " + stuck + " timed out, " + sw.ElapsedMilliseconds + " ms)");
            }
            {
                // a page that never ends (a stream, a huge file): the read stops at the limit instead of filling memory
                var endless = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                endless.Start();
                int eport = ((System.Net.IPEndPoint)endless.LocalEndpoint).Port;
                new System.Threading.Thread(delegate()
                {
                    try
                    {
                        using (var c = endless.AcceptTcpClient())
                        {
                            var ns = c.GetStream();
                            var rq = new byte[4096]; ns.Read(rq, 0, rq.Length);
                            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\n");
                            ns.Write(head, 0, head.Length);
                            var chunk = Encoding.ASCII.GetBytes(new string('a', 8192));
                            while (true) ns.Write(chunk, 0, chunk.Length);
                        }
                    }
                    catch { }
                }) { IsBackground = true }.Start();
                var esw = System.Diagnostics.Stopwatch.StartNew();
                string endlessText = null;
                try { endlessText = Http.GetString("http://127.0.0.1:" + eport + "/", 1500, 200000); } catch (Exception e) { endlessText = "error: " + e.Message; }
                endless.Stop();
                Check(endlessText != null && endlessText.Length >= 200000 && endlessText.Length < 400000 && esw.ElapsedMilliseconds < 10000,
                      "a page that never ends is cut at the limit, quickly (" + (endlessText == null ? 0 : endlessText.Length) + " characters, " + esw.ElapsedMilliseconds + " ms)");
            }
            {
                // weeks of running with an error that keeps coming back: the log is trimmed while running, not only at startup
                string was = Log.CurrentFile;
                string big = Path.Combine(Path.GetTempPath(), "tbw-selftest-log-" + Guid.NewGuid().ToString("N") + ".log");
                try
                {
                    File.WriteAllText(big, "");
                    Log.Init(big);
                    File.WriteAllText(big, new string('x', 600 * 1024));   // grew past the limit after startup
                    for (int i = 0; i < 400; i++) Log.Write("line " + i);
                    Check(File.Exists(big + ".old") && new FileInfo(big).Length < 64 * 1024, "a log that grows past 512 KB while running is moved to .old and started afresh");
                }
                finally
                {
                    Log.Init(was);
                    try { File.Delete(big); File.Delete(big + ".old"); } catch { }
                }
            }
            {
                // Windows can drop the mouse hook without telling (after one slow answer): then the sections can't be clicked
                var hw = new HookWatch();
                long t0 = DateTime.UtcNow.Ticks, sec = TimeSpan.TicksPerSecond;
                hw.Heard(t0);
                bool early = hw.Lost(10, 10, t0 + 2 * sec) || hw.Lost(50, 10, t0 + 4 * sec) || hw.Lost(90, 10, t0 + 6 * sec) || hw.Lost(130, 10, t0 + 8 * sec);
                bool still = hw.Lost(130, 10, t0 + 20 * sec) || hw.Lost(130, 10, t0 + 22 * sec) || hw.Lost(130, 10, t0 + 24 * sec) || hw.Lost(130, 10, t0 + 26 * sec);
                bool lost = hw.Lost(170, 10, t0 + 28 * sec) | hw.Lost(210, 10, t0 + 30 * sec) | hw.Lost(250, 10, t0 + 32 * sec);
                bool rest = hw.Lost(290, 10, t0 + 34 * sec);
                Check(!early && !still && lost && !rest,
                      "mouse hook watch: put back after 10 s with the cursor moving and no events; not while events arrive, not while the mouse sits still, not again straight away");
            }
            {
                // the only place WPF units become screen pixels for clicks: a 150% monitor on the left of the main one
                var leftBar = new RECT { Left = -1920, Top = 1032, Right = 0, Bottom = 1080 };
                var r1 = Host.HitArea(leftBar, false, 1.5, 100, 80, 3);
                var side = new RECT { Left = 2560, Top = 0, Right = 2620, Bottom = 1440 };
                var r2 = Host.HitArea(side, true, 1.25, 40, 64, 1);
                Check(r1.Left == -1920 + 150 && r1.Right == -1920 + 270 && r1.Top == 1032 && r1.Bottom == 1080 && r1.Section == 3
                      && r2.Top == 50 && r2.Bottom == 130 && r2.Left == 2560 && r2.Right == 2620 && r1.Contains(-1700, 1050) && !r1.Contains(-1640, 1050),
                      "click areas: section spots scaled to the monitor and placed on its taskbar (left monitor at 150%, side taskbar at 125%)");
            }
            {
                Func<double[], long[], List<KeyValuePair<double, long>>> run = (ts, bs) => ts.Select((t, i) => new KeyValuePair<double, long>(t, bs[i])).ToList();
                var steady = run(new[] { 0.5, 1, 2, 3, 4, 5, 6 }, new long[] { 1, 2, 4, 6, 8, 10, 12 });
                var dropped = run(new[] { 0.5, 1, 2, 3, 4, 5, 6 }, new long[] { 1, 2, 4, 4, 4, 4, 4 });
                var capped = run(new[] { 0.5, 1, 2, 3, 4, 5, 6 }, new long[] { 1, 2, 4, 50, 50, 50, 50 });
                // a slow upload: 192 KB lands every 1.6 s (three 64 KB writes at once), sampled every 50 ms
                var stepped = new List<KeyValuePair<double, long>>();
                for (double t = 0.05; t <= 5.0; t += 0.05) stepped.Add(new KeyValuePair<double, long>(t, (long)Math.Max(0, Math.Floor((t + 1.35) / 1.6)) * 196608));
                Check(!NetMath.Stalled(stepped, 5, 1L << 30), "speed test: a slow upload that moves in big steps isn't mistaken for a stopped one");
                Check(!NetMath.Stalled(steady, 6, 100) && NetMath.Stalled(dropped, 6, 100) && !NetMath.Stalled(capped, 6, 50) && !NetMath.Stalled(null, 6, 1),
                      "speed test: a connection that stops part-way is reported as failed, not as a slow result (the data limit reached early is fine)");
            }
            {
                // updates loop over the widget list on pool threads while Settings adds a custom widget on the UI thread
                var hl = NewHost(new Fake("lp", "lp", 1, 40));
                var ownersBefore = hl.Sections.ToArray();
                var seen = hl.Widgets;
                Exception boom = null;
                int n = 0; try { foreach (var x in seen) if (n++ == 0) hl.SaveCustom(new CustomDef { Name = "Mid-loop", Kind = CustomDef.Text_, Text = "hi" }); }
                catch (Exception e) { boom = e; }
                Check(boom == null && hl.Widgets.Count == seen.Count + 1, "widget list: looping over it while a widget is added doesn't throw" + (boom == null ? "" : " (" + boom.Message + ")"));
                int last = ownersBefore.Length - 1;
                Check(hl.Sections.Count == ownersBefore.Length + 1 && hl.SectionNow(ownersBefore, last) == hl.Sections.IndexOf(ownersBefore[last]) && hl.SectionNow(ownersBefore, -1) == -1,
                      "a click queued just before a section was added still goes to the section it was on");
                hl.Shutdown();
            }
            {
                // fetched at 10 PM, then no network all night: at 8:30 AM the bar must not still say "sunrise 7:20"
                var kept = J.Parse("{'utc_offset_seconds': -21600, 'current': {'time': '2026-12-15T22:00', 'is_day': 0},"
                    + "'daily': {'time': ['2026-12-15', '2026-12-16'], 'sunrise': ['2026-12-15T07:19', '2026-12-16T07:20'], 'sunset': ['2026-12-15T17:35', '2026-12-16T17:36']}}");
                var oldClock = Wx.UtcClock;
                bool rise1, rise2; DateTime when1, when2;
                try
                {
                    Wx.UtcClock = () => new DateTime(2026, 12, 16, 4, 5, 0, DateTimeKind.Utc);   // 10:05 PM there: the reply is fresh
                    bool ok1 = WeatherSun.Next(kept, out rise1, out when1) && rise1 && when1 == new DateTime(2026, 12, 16, 7, 20, 0) && Wx.IsNight(kept);
                    Wx.UtcClock = () => new DateTime(2026, 12, 16, 14, 30, 0, DateTimeKind.Utc);  // 8:30 AM there, same reply
                    bool ok2 = WeatherSun.Next(kept, out rise2, out when2) && !rise2 && when2 == new DateTime(2026, 12, 16, 17, 36, 0) && !Wx.IsNight(kept);
                    var keptDays = J.Parse("{'utc_offset_seconds': -21600, 'current': {'time': '2026-12-15T22:00'}, 'daily': {'time': ['2026-12-15', '2026-12-16'], 'temperature_2m_max': [70, 66], 'temperature_2m_min': [50, 48]}}");
                    var rows = WeatherPanel.Days(keptDays, 4);
                    Check(rows.Count == 1 && rows[0].Date == new DateTime(2026, 12, 16) && rows[0].Hi == 66, "…and its 4-day list starts with today, not yesterday under the name 'Today'");
                    Check(ok1 && ok2, "a forecast kept overnight moves on: 8:30 AM shows today's sunset and a day icon, not last night's (" + when2.ToString("g", CultureInfo.InvariantCulture) + ")");
                }
                finally { Wx.UtcClock = oldClock; }
            }
            {
                var fr = new DateTime(2026, 12, 16, 14, 10, 0);
                Check(RadarFrame.Caption(fr, true, fr.AddMinutes(8)) == "Live  ·  2:10 PM" && RadarFrame.Caption(fr, true, fr.AddHours(2)) == "Radar from 2:10 PM (not updating)"
                      && RadarFrame.Caption(fr, false, fr.AddHours(2)) == "2:10 PM", "radar: an old newest frame isn't called 'Live'");
            }
            Check(WeatherSource.ZoneState("TXZ211") == "TX" && WeatherSource.ZoneState("GMZ455") == null && WeatherSource.ZoneState("AMZ330") == null
                  && WeatherSource.ZoneState("PRZ001") == "PR" && WeatherSource.ZoneState("x") == null, "alert areas: Gulf / Atlantic marine zones aren't listed as states ('GM', 'AM')");
            {
                string sd = Path.Combine(Path.GetTempPath(), "tw-savefail-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(sd);
                string sf = Path.Combine(sd, "config.json");
                try
                {
                    var sc = new Config(sf, "TESTPC");
                    sc.Set("settings", "x", "a", 1); sc.Save();
                    bool first = sc.LastSaveOk;
                    File.SetAttributes(sf, FileAttributes.ReadOnly);   // can't be replaced now
                    sc.Set("settings", "x", "a", 2); sc.Save();
                    Check(first && !sc.LastSaveOk, "a save that didn't reach the disk is known (Settings warns instead of saying 'saved')");
                    File.SetAttributes(sf, FileAttributes.Normal);
                    sc.Set("settings", "x", "a", 3); sc.SaveSoon(); sc.SaveSoon(); sc.SaveSoon();
                    bool notYet = !File.ReadAllText(sf).Contains("3");
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    while (!File.ReadAllText(sf).Contains("3") && waited.ElapsedMilliseconds < 5000) System.Threading.Thread.Sleep(50);
                    Check(notYet && File.ReadAllText(sf).Contains("3") && !sc.LastSaveOk, "a drag's save happens off the UI thread, half a second later (" + waited.ElapsedMilliseconds + " ms)");
                    // OneDrive holding the file: the save retries for most of a second; reading a setting meanwhile must not wait for it
                    long readMs, saveMs = 0;
                    using (new FileStream(sf, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        sc.Set("settings", "x", "a", 4);
                        var saving = new System.Threading.Thread(delegate() { var s1 = System.Diagnostics.Stopwatch.StartNew(); sc.Save(); saveMs = s1.ElapsedMilliseconds; });
                        saving.Start();
                        System.Threading.Thread.Sleep(150);
                        var r1 = System.Diagnostics.Stopwatch.StartNew();
                        sc.Get("settings", "x", "a");
                        readMs = r1.ElapsedMilliseconds;
                        saving.Join(5000);
                    }
                    Check(readMs < 100 && saveMs > 300, "a setting reads at once while a save waits on a held config.json (read " + readMs + " ms, save " + saveMs + " ms)");
                    // a new profile renamed while a save is still writing it under its first name: only the new name stays
                    string made = sc.NewProfile("Fresh");
                    using (new FileStream(sf, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        var saving2 = new System.Threading.Thread(delegate() { sc.Save(); });
                        saving2.Start();
                        System.Threading.Thread.Sleep(150);
                        sc.RenameProfile(made, "Renamed");
                        saving2.Join(5000);
                    }
                    sc.Save(); sc.Save();
                    var reread = new Config(sf, "OTHERPC");
                    Check(sc.Profiles.Contains("Renamed") && !sc.Profiles.Contains(made) && reread.Profiles.Contains("Renamed") && !reread.Profiles.Contains(made),
                          "a new profile renamed during a slow save doesn't come back under its old name (" + string.Join(", ", reread.Profiles) + ")");
                }
                finally { try { File.SetAttributes(sf, FileAttributes.Normal); Directory.Delete(sd, true); } catch { } }
            }
            {
                var central = TimeZoneInfo.CreateCustomTimeZone("test-central", TimeSpan.FromHours(-6), "Central", "Central");
                var atZ = new DateTime(2026, 12, 16, 18, 0, 0, DateTimeKind.Utc);
                Check(Wx.OtherZoneNote(J.Parse("{'utc_offset_seconds': -21600}"), atZ, central) == null
                      && Wx.OtherZoneNote(J.Parse("{'utc_offset_seconds': 3600, 'timezone_abbreviation': 'CET'}"), atZ, central) == "Forecast times are local there (CET), 7 h ahead of this PC."
                      && Wx.OtherZoneNote(J.Parse("{'utc_offset_seconds': -28800}"), atZ, central).EndsWith("2 h behind this PC.") && Wx.OtherZoneNote(J.Parse("{}"), atZ, central) == null,
                      "weather somewhere else: the pop-up says its times are that place's");
            }
            {
                int oemPage = (int)GetOEMCPForTest();   // Windows' console code page, whatever the region format
                var oem = Encoding.GetEncoding(oemPage);
                Check(CustomLogic.DecodeOutput(Encoding.UTF8.GetBytes("café 21°")) == "café 21°" && CustomLogic.DecodeOutput(oem.GetBytes("café")) == "café"
                      && CustomLogic.DecodeOutput(new byte[0]) == "" && CustomLogic.DecodeOutput(Encoding.ASCII.GetBytes("42")) == "42",
                      "command output: UTF-8 or the console code page (cp" + oemPage + "), accents kept either way");
                string echoed = null;
                try { echoed = CustomLogic.RunCommand("echo café"); } catch (Exception e) { echoed = "error: " + e.Message; }
                Check(echoed == "café", "a real 'echo café' through cmd comes back as café (" + echoed + ")");
                string echoed2 = null;
                try { echoed2 = CustomLogic.RunCommand("echo voilà"); } catch (Exception e) { echoed2 = "error: " + e.Message; }
                Check(echoed2 == "voilà", "a word ending in à keeps its last byte (it is 0xA0, which Trim() would strip) (" + echoed2 + ")");
                string quoted = null;
                try { quoted = CustomLogic.RunCommand("\"" + Environment.GetEnvironmentVariable("ComSpec") + "\" /c echo \"a b\""); } catch (Exception e) { quoted = "error: " + e.Message; }
                Check(quoted == "\"a b\"", "a command that starts with a quoted path and has more quotes runs (" + quoted + ")");
            }
            Check(Http.CharsetOf("text/plain; charset=windows-1252").CodePage == 1252 && Http.CharsetOf("application/json").CodePage == 65001
                  && Http.CharsetOf("text/html; charset=\"ISO-8859-1\"").CodePage == 28591 && Http.CharsetOf("text/plain; charset=nonsense").CodePage == 65001 && Http.CharsetOf(null).CodePage == 65001 && Http.CharsetOf("application/geo+json; charset=ISO-8859-1").CodePage == 65001,
                  "web replies read in the charset they name (UTF-8 when they don't)");
            {
                CustomLogic.FindZone("Tokyo");
                var zsw = System.Diagnostics.Stopwatch.StartNew();
                for (int z = 0; z < 200; z++) CustomLogic.FindZone("Tokyo");
                Check(CustomLogic.FindZone("Tokyo").Id == "Tokyo Standard Time" && zsw.ElapsedMilliseconds < 200, "a city clock's zone lookup is cheap enough to do every second (200 lookups in " + zsw.ElapsedMilliseconds + " ms)");
            }
            Check(EnsoLogic.ShortAnom(-0.6, true) == "−1.1°F" && EnsoLogic.ShortAnom(-0.6, false) == "−0.6°C" && EnsoLogic.ShortAnom(0.5, true) == "+0.9°F",
                  "La Niña on the bar in the bar's unit (−0.6 °C is −1.1 °F)");
            {
                var ws = new WxState { Place = "Here" }; ws.Errors.Add("radar");
                var wc = ws.Copy(); wc.Errors.Add("location");
                Check(ws.Errors.Count == 1 && wc.Errors.Count == 2 && wc.Place == "Here", "weather: a kept forecast can carry a new error without changing the one on screen");
            }
            Check(SystemSource.GpuRetryDelay(1) == TimeSpan.FromMinutes(1) && SystemSource.GpuRetryDelay(3) == TimeSpan.FromMinutes(4)
                  && SystemSource.GpuRetryDelay(6) == TimeSpan.FromMinutes(30) && SystemSource.GpuRetryDelay(40) == TimeSpan.FromMinutes(30) && SystemSource.GpuRetryDelay(0) == TimeSpan.FromMinutes(1),
                  "GPU counters missing: looked for again after 1, 2, 4… minutes (at most 30), not given up on for good");
            Check(WeatherSource.RetryDelay(0) == 60 && WeatherSource.RetryDelay(1) == 60 && WeatherSource.RetryDelay(2) == 120 && WeatherSource.RetryDelay(3) == 240
                && WeatherSource.RetryDelay(4) == 480 && WeatherSource.RetryDelay(5) == 600 && WeatherSource.RetryDelay(10) == 600, "weather retries back off from 60 s to the normal 10 minutes");
            var json = J.Parse("{'bitcoin': {'usd': 67123.456}, 'data': [{'price': '1.5', 'ok': true}, {'price': 9}], 'Name': 'x'}");
            Check(CustomLogic.Extract(json, "bitcoin.usd") == "67123.456" && CustomLogic.Extract(json, "data[0].price") == "1.5" && CustomLogic.Extract(json, "data.1.price") == "9"
                && CustomLogic.Extract(json, "data[-1].price") == "9" && CustomLogic.Extract(json, "data[0].ok") == "true" && CustomLogic.Extract(json, "name") == "x",
                "picking a value out of JSON (dots, [index], last one, any letter case)");
            Check(CustomLogic.Extract(json, "nope") == null && CustomLogic.Extract(json, "data[7]") == null && CustomLogic.Extract(json, "bitcoin.usd.more") == null
                && CustomLogic.Extract(null, "a") == null && CustomLogic.Extract(json, "bitcoin").Contains("usd"), "missing pieces give nothing; a whole object comes back as text");
            Check(CustomLogic.FormatValue("67123.456", 2) == "67,123.46" && CustomLogic.FormatValue("67123.456", 0) == "67,123" && CustomLogic.FormatValue("abc", 2) == "abc"
                && CustomLogic.FormatValue("5.5", -1) == "5.5" && CustomLogic.FormatValue(null, 2) == null, "rounding numbers, leaving text alone");
            Check(CustomLogic.Apply("BTC ${value}", "5") == "BTC $5" && CustomLogic.Apply("", "5") == "5" && CustomLogic.Apply("Up", "5") == "Up 5"
                && CustomLogic.Apply("{VALUE}!", "5") == "5!" && CustomLogic.Apply("x", null) == "x", "{value} goes where it's marked, or after the text");
            string longText = new string('x', 300);
            Check(CustomLogic.Shorten("\n   hi \nthere") == "hi" && CustomLogic.Shorten(longText).Length <= CustomLogic.MaxShown && CustomLogic.Shorten(longText).EndsWith("…")
                && CustomLogic.Shorten(null) == null && CustomLogic.Shorten("") == "", "first line only, cut to fit");

            var at = new DateTime(2026, 11, 17, 15, 4, 5, DateTimeKind.Utc);
            Check(CustomLogic.ClockText("HH:mm", "UTC", at) == "15:04" && CustomLogic.ClockText("", "UTC", at) == "3:04 PM" && CustomLogic.ClockText("h", "UTC", at) == "3"
                && CustomLogic.ClockText("ddd MMM d", "UTC", at) == "Tue Nov 17", "clock formats (" + CustomLogic.ClockText("ddd MMM d", "UTC", at) + ")");
            Check(CustomLogic.ClockText("HH:mm", "Tokyo", at) == "00:04" && CustomLogic.ClockText("HH:mm", "Tokyo Standard Time", at) == "00:04", "time zone by city or by Windows name (" + CustomLogic.ClockText("HH:mm", "Tokyo", at) + ")");
            Check(CustomLogic.FindZone("") == TimeZoneInfo.Local && CustomLogic.FindZone("zz nowhere zz") == null && CustomLogic.FindZone("utc") == TimeZoneInfo.Utc, "no zone = yours; an unknown one is reported");
            Check(CustomLogic.FindZone("Eastern").Id == "Eastern Standard Time" && CustomLogic.FindZone("central").Id == "Central Standard Time"
                  && CustomLogic.FindZone("Mountain").Id == "Mountain Standard Time" && CustomLogic.FindZone("Pacific").Id == "Pacific Standard Time"
                  && CustomLogic.FindZone("Tokyo").Id == "Tokyo Standard Time",
                  "US zone words pick the US zones with daylight saving (" + CustomLogic.FindZone("Eastern").Id + ", " + CustomLogic.FindZone("Mountain").Id + ")");
            {
                // across the March change: 2027-03-13 12:00 to 2027-03-15 12:00 local is 47 hours in the US, not 48
                var tzUs = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                var fromUtc = TimeZoneInfo.ConvertTimeToUtc(new DateTime(2027, 3, 13, 12, 0, 0), tzUs);
                var toUtc = TimeZoneInfo.ConvertTimeToUtc(new DateTime(2027, 3, 14, 12, 0, 0), tzUs);
                Check(CustomLogic.CountdownText(toUtc, fromUtc) == "23h", "countdowns measure real time, so a clock change in between doesn't add an hour (" + CustomLogic.CountdownText(toUtc, fromUtc) + ")");
            }
            NoThrow("clock with an unknown zone", delegate { CustomLogic.ClockText("HH:mm", "zz nowhere zz", at); });

            var now = new DateTime(2026, 11, 17, 12, 0, 0);
            Check(CustomLogic.CountdownText(now.AddDays(12).AddHours(4), now) == "12d" && CustomLogic.CountdownText(now.AddDays(1).AddHours(4), now) == "1d 4h"
                && CustomLogic.CountdownText(now.AddHours(5).AddMinutes(12), now) == "5h 12m" && CustomLogic.CountdownText(now.AddMinutes(12), now) == "12m"
                && CustomLogic.CountdownText(now.AddSeconds(20), now) == "<1m" && CustomLogic.CountdownText(now.AddDays(-1), now) == "now"
                && CustomLogic.CountdownText(now.AddHours(3), now) == "3h" && CustomLogic.CountdownText(now.AddDays(1), now) == "1d", "countdown wording");
            Check(CustomLogic.ParseTarget("2026-12-25") == new DateTime(2026, 12, 25) && CustomLogic.ParseTarget("2026-12-25 18:00").Value.Hour == 18
                && CustomLogic.ParseTarget("soon") == null && CustomLogic.ParseTarget("") == null, "countdown dates");
            Check(CustomLogic.IsHttpUrl("https://example.com/a?b=1") && CustomLogic.IsHttpUrl(" http://x.y ") && !CustomLogic.IsHttpUrl("file:///c:/x") && !CustomLogic.IsHttpUrl("example.com")
                && !CustomLogic.IsHttpUrl("") && !CustomLogic.IsHttpUrl(null) && !CustomLogic.IsHttpUrl("javascript:alert(1)"), "only http / https addresses");
            Check(((SolidColorBrush)CustomLogic.BrushFor("red")).Color == ((SolidColorBrush)Theme.Danger).Color && CustomLogic.BrushFor("nope") == Theme.Fg
                && ((SolidColorBrush)CustomLogic.BrushFor("#102030")).Color == Color.FromRgb(0x10, 0x20, 0x30) && CustomLogic.BrushFor("#zzzzzz") == Theme.Fg && CustomLogic.BrushFor(null) == Theme.Fg, "colours by name or #hex");

            Group("custom widgets: saved settings");
            var web = new CustomDef { Id = "W-1 a!", Name = "  BTC ", Kind = CustomDef.Web, Url = " https://example.com/p ", Path = "bitcoin.usd", Text = "BTC ${value}", Decimals = 0, Interval = 1, Size = 99, Color = "orange", Icon = "💰", Bold = true };
            web.Clean();
            Check(web.Id == "w1a" && web.Name == "BTC" && web.Url == "https://example.com/p" && web.Interval == 30 && web.Size == 14, "tidied: id, name, address; limits on size and how often");
            var back = CustomDef.From(J.Parse(J.Write(web.ToJson())));
            Check(back != null && back.Id == web.Id && back.Kind == CustomDef.Web && back.Url == web.Url && back.Path == web.Path && back.Text == web.Text && back.Decimals == 0
                && back.Interval == 30 && back.Size == 14 && back.Color == "orange" && back.Icon == "💰" && back.Bold, "saved and read back the same");
            var odd = CustomDef.From(J.Parse("{'kind': 'zzz', 'size': 'big', 'interval': -50, 'decimals': 99, 'name': 5, 'bold': 'yes'}"));
            Check(odd != null && odd.Kind == CustomDef.Text_ && odd.Size == 10 && odd.Decimals == 6 && odd.Name == "5" && !odd.Bold && CustomDef.From("x") == null && CustomDef.From(null) == null,
                "odd saved values become safe ones");
            Check(new CustomDef { Kind = CustomDef.Web, Url = "ftp://x" }.Problem() != null && new CustomDef { Kind = CustomDef.Command_ }.Problem() != null
                && new CustomDef { Kind = CustomDef.Countdown, Target = "whenever" }.Problem() != null && new CustomDef { Kind = CustomDef.Text_ }.Problem() != null
                && new CustomDef { Kind = CustomDef.Clock, Zone = "zz nowhere zz" }.Problem() != null && web.Problem() == null
                && new CustomDef { Kind = CustomDef.Clock }.Problem() == null && new CustomDef { Kind = CustomDef.Text_, Icon = "★" }.Problem() == null, "what's missing is spotted before saving");
            foreach (string k in CustomDef.Kinds)
            {
                var st = CustomDef.Starter(k);
                Check(st.Kind == k && st.Id.Length > 0 && st.Name.Length > 0 && (k == CustomDef.Web || k == CustomDef.Command_ || st.Problem() == null), "starter for a " + k + " widget");
            }

            {
                // a save that can't reach config.json says so on the My widgets list (it used to say nothing there)
                string cd = Path.Combine(Path.GetTempPath(), "tw-custsave-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(cd);
                string cp = Path.Combine(cd, "config.json");
                try
                {
                    var ccfg = new Config(cp, "TESTPC");
                    ccfg.Save();
                    var chost = new Host(ccfg, true, new Widget[0]) { AutoSchedule = false };
                    chost.Start();
                    chost.SaveCustom(new CustomDef { Id = "t1", Name = "T", Kind = CustomDef.Text_, Text = "hi" });
                    var cview = new SettingsView(chost);
                    cview.Show(SettingsView.Custom);
                    File.SetAttributes(cp, FileAttributes.ReadOnly);
                    cview.Duplicate("t1");
                    Check(cview.StatusText.Contains("couldn't be written"), "duplicating while config.json can't be written: the list warns (" + cview.StatusText + ")");
                    cview.Delete("t1");
                    Check(cview.StatusText.Contains("couldn't be written"), "…and deleting too");
                    File.SetAttributes(cp, FileAttributes.Normal);
                    chost.Shutdown();
                }
                finally { try { File.SetAttributes(cp, FileAttributes.Normal); Directory.Delete(cd, true); } catch { } }
            }

            var oldFetch = CustomLogic.FetchHook; var oldCmd = CustomLogic.CommandHook;
            try
            {
                string reply = "{\"bitcoin\": {\"usd\": 67123.456}}";
                bool down = false;
                int fetches = 0;
                CustomLogic.FetchHook = delegate(string url) { fetches++; if (down) throw new InvalidOperationException("offline"); return reply; };
                CustomLogic.CommandHook = delegate(string c) { return c == "boom" ? null : "42 processes"; };
                Check(CustomLogic.WebValue("https://example.com", "bitcoin.usd") == "67123.456", "web value from JSON");
                reply = "  hello world \nsecond line";
                Check(CustomLogic.WebValue("https://example.com", "") == "hello world", "plain text reply: its first line");
                bool threw = false;
                try { CustomLogic.WebValue("https://example.com", "a.b"); } catch (InvalidOperationException) { threw = true; }
                reply = "{\"a\": 1}";
                bool threw2 = false;
                try { CustomLogic.WebValue("https://example.com", "nope"); } catch (InvalidOperationException) { threw2 = true; }
                Check(threw && threw2, "a path that can't be followed is an error, not a blank");

                Group("custom widgets: on the taskbar");
                reply = "{\"bitcoin\": {\"usd\": 67123.456}}";
                var cfg = new Config(null);
                var text = new CustomDef { Id = "t1", Name = "Note", Kind = CustomDef.Text_, Text = "Hello there", Icon = "★", Caption = "note", Color = "green" };
                var dup = new CustomDef { Id = "t1", Name = "Twin", Kind = CustomDef.Text_, Text = "Twin" };
                cfg.Set("settings", "custom", "widgets", new List<object> { text.ToJson(), "junk", web.ToJson(), null, dup.ToJson() });
                var fake = new Fake("a.one", "a", 1, 50);
                var h = new Host(cfg, true, new Widget[] { fake }) { AutoSchedule = false };
                h.Start();
                var customs = h.CustomWidgets.ToList();
                Check(customs.Count == 3 && customs.Select(c => c.Id).Distinct().Count() == 3 && h.Sections.Count == 5, "loaded from settings: junk skipped, a repeated id gets a new one (" + customs.Count + ", " + h.Sections.Count + " sections)");
                var tw = customs.First(c => c.Def.Id == "t1");
                var ww = customs.First(c => c.Def.Kind == CustomDef.Web);
                foreach (var c in customs) h.UpdateNow(c);
                Check(TextsOf(tw.View) == "★|Hello there|NOTE" && ((TextBlock)FindAll<TextBlock>(tw.View)[1]).Foreground == CustomLogic.BrushFor("green"), "text widget: icon, text, small label, colour (" + TextsOf(tw.View) + ")");
                Check(TextsOf(ww.View) == "💰|BTC $67,123" && ww.Value == "67123.456" && ww.Error == null, "web widget: value fetched, rounded and put in the text (" + TextsOf(ww.View) + ")");
                Check(h.Sections.Where(s => s.Plugin.StartsWith("custom.")).All(s => Shown(s) && s.Placed) && NoOverlap(h), "each gets its own spot, none overlapping");
                Check(ww.IntervalSeconds == 30 && tw.IntervalSeconds >= 600 && new CustomWidget(CustomDef.Starter(CustomDef.Clock)).IntervalSeconds <= 2, "how often each kind updates");

                down = true;
                h.UpdateNow(ww);
                Check(TextsOf(ww.View) == "💰|BTC $67,123" && ww.Error == "offline", "web address down: keeps the last value, remembers why");
                var never = h.SaveCustom(new CustomDef { Id = "n1", Name = "Never", Kind = CustomDef.Web, Url = "https://example.com/x", Path = "a" });
                Check(never != null && TextsOf(never.View) == "…", "a new one waits with … until its first value");
                h.UpdateNow(never);
                Check(TextsOf(never.View) == "⚠", "never worked: a warning sign");
                down = false;

                int before = h.Sections.Count;
                var cmd = h.SaveCustom(new CustomDef { Name = "Procs", Kind = CustomDef.Command_, Command = "count", Text = "{value}!" });
                h.UpdateNow(cmd);
                Check(cmd != null && cmd.Def.Id.Length > 0 && h.Sections.Count == before + 1 && Shown(h.SectionOf(cmd)) && TextsOf(cmd.View) == "42 processes!", "added while running: on the bar straight away (" + (cmd == null ? "-" : TextsOf(cmd.View)) + ")");
                Check(CustomStore.Load(cfg).Count == 5 && CustomStore.Load(cfg).Any(d => d.Command == "count"), "and saved");
                var edited = cmd.Def.Clone(); edited.Text = "Now {value}"; edited.Name = "Processes";
                Check(h.SaveCustom(edited) == cmd && TextsOf(cmd.View) == "Now 42 processes" && cmd.Title == "Processes" && h.Sections.Count == before + 1, "edited: same widget, new text, value kept");
                var moved = cmd.Def.Clone(); moved.Command = "boom";
                h.SaveCustom(moved);
                Check(TextsOf(cmd.View) == "…" && cmd.Value == null, "pointed somewhere else: the old value is dropped");
                h.UpdateNow(cmd);
                Check(TextsOf(cmd.View) == "⚠", "a command that prints nothing: warning sign");

                h.ShowMenu(cmd);
                Check(h.LastMenu.Any(m => m.Label == "Edit this widget…") && h.LastMenu.Any(m => m.Label == "Settings…") && h.LastMenu.Any(m => m.Label == "Processes" && m.Checked == true), "right-click menu: edit, settings, and it's in the show list");
                Check(h.PickMenuByLabel("Edit this widget…") && h.LastSettingsRequest == cmd.Id, "“Edit this widget…” asks for the settings window on it");
                h.ShowMenu(fake);
                Check(h.PickMenuByLabel("Settings…") && h.LastSettingsRequest == "", "“Settings…” on any widget's menu");

                h.OnItemClick(cmd);
                Check(h.PanelOpen && h.PanelWidget == cmd && TextsOf(h.LastPanelRoot).Contains("Processes") && TextsOf(h.LastPanelRoot).Contains("Edit this widget…"), "click: a small pop-up with the details");
                h.ClosePanel(false);
                var clicky = cmd.Def.Clone(); clicky.Click = "https://example.com";
                h.SaveCustom(clicky);
                h.OnItemClick(cmd);
                Check(!h.PanelOpen && cmd.LastOpened == "https://example.com", "click with a target: opens it instead");

                h.TogglePanel(tw);
                h.DeleteCustom("t1");
                Check(!h.PanelOpen && !h.CustomWidgets.Contains(tw) && h.Sections.All(s => s.Plugin != tw.Plugin) && !h.Widgets.Contains(tw), "deleted: off the bar, pop-up closed");
                Check(CustomStore.Load(cfg).All(d => d.Id != "t1") && NoOverlap(h), "and gone from the saved settings");
                NoThrow("an update finishing after the widget was deleted", delegate { h.RequestUpdate(tw); h.NotifyUpdated(tw, true); Pump(50); });
                NoThrow("deleting something that isn't there", delegate { h.DeleteCustom("nope"); h.RemoveWidget(null); h.RemoveWidget(tw); });

                int have = h.CustomWidgets.Count();
                for (int k = have; k < CustomStore.Max; k++) h.SaveCustom(new CustomDef { Name = "N" + k, Kind = CustomDef.Text_, Text = "n" + k });
                Check(h.CustomWidgets.Count() == CustomStore.Max && h.SaveCustom(new CustomDef { Name = "extra", Kind = CustomDef.Text_, Text = "x" }) == null, "no more than " + CustomStore.Max);

                {
                    // two PCs: the laptop adds a widget while the desktop is running; the desktop then edits one of its own
                    string dir2 = Path.Combine(Path.GetTempPath(), "tbw-selftest-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir2);
                    try
                    {
                        string f2 = Path.Combine(dir2, "config.json");
                        var desk = new Config(f2, "DESK");
                        CustomStore.Save(desk, new[] { new CustomDef { Id = "dk1", Name = "Desk note", Kind = CustomDef.Text_, Text = "desk" } });
                        var hd = new Host(desk, true, new Widget[] { new Fake("a.one", "a", 1, 50) }) { AutoSchedule = false };
                        var lap = new Config(f2, "LAP");
                        var lapList = CustomStore.Load(lap);
                        lapList.Add(new CustomDef { Id = "lp1", Name = "Laptop note", Kind = CustomDef.Text_, Text = "lap" });
                        CustomStore.Save(lap, lapList);
                        var edit = hd.CustomWidgets.First(x => x.Def.Id == "dk1").Def.Clone(); edit.Text = "desk 2";
                        hd.SaveCustom(edit);
                        var both = CustomStore.Load(new Config(f2, "X") { ReadOnly = true });
                        Check(both.Any(d => d.Id == "lp1") && both.Any(d => d.Id == "dk1" && d.Text == "desk 2"),
                              "editing a widget on one PC keeps the one the other PC just added (" + string.Join(", ", both.Select(d => d.Id)) + ")");
                        hd.DeleteCustom("dk1");
                        both = CustomStore.Load(new Config(f2, "X") { ReadOnly = true });
                        Check(both.Count == 1 && both[0].Id == "lp1", "…and deleting one removes only that one");
                        hd.Shutdown();
                    }
                    finally { try { Directory.Delete(dir2, true); } catch { } }
                }

                var side = NewHost(new Fake("a.one", "a", 1, 50));
                side.SetTestEdge(side.Bars[0], Edge.Left, 52, 900);
                var sw = side.SaveCustom(new CustomDef { Name = "Side", Kind = CustomDef.Text_, Text = "A long piece of text", Size = 14, Caption = "cap" });
                side.Relayout();
                var st2 = FindAll<TextBlock>(sw.View).Select(t => t.Text).ToList();
                Check(st2.Count == 1 && st2[0].Length <= 8 && st2[0].EndsWith("…"), "side taskbar: cut short, no caption (" + string.Join("|", st2) + ")");
            }
            finally { CustomLogic.FetchHook = oldFetch; CustomLogic.CommandHook = oldCmd; }
        }

        static void TestSettingsWindow()
        {
            Group("settings window");
            var oldFetch = CustomLogic.FetchHook; var oldCmd = CustomLogic.CommandHook;
            var oldIsOn = SettingsView.StartupIsOn; var oldToggle = SettingsView.StartupToggle;
            try
            {
                bool startup = false;
                SettingsView.StartupIsOn = delegate { return startup; };
                SettingsView.StartupToggle = delegate { startup = !startup; };
                bool webOk = true;
                CustomLogic.FetchHook = delegate(string url) { if (!webOk) throw new InvalidOperationException("no connection"); return "{\"price\": 12.3456}"; };
                CustomLogic.CommandHook = delegate(string c) { return "ok"; };

                var a = new Fake("a.one", "a", 1, 50); var b = new Fake("b.one", "b", 2, 50);
                var h = NewHost(a, b);
                var v = new SettingsView(h);
                Check(v.Page == SettingsView.General && ByTag<UiButton>(v.Root, "nav:general") != null && ByTag<UiButton>(v.Root, "nav:widgets") != null && ByTag<UiButton>(v.Root, "nav:custom") != null,
                    "opens on General, with three pages");
                var su = ByTag<UiToggle>(v.Root, "toggle:startup");
                Check(su != null && !su.On, "start with Windows shows as off");
                su.Click();
                Check(startup && ByTag<UiToggle>(v.Root, "toggle:startup").On, "…and switches on");
                var reset = FindAll<UiButton>(v.Root).First(x => x.Label == "Reset layout");
                Sec(h, "a").X = 300; Sec(h, "a").Auto = false; h.Relayout();
                reset.Click();
                Check(Sec(h, "a").Left < 100 && v.StatusText == "Layout reset.", "reset layout button");
                NoThrow("app buttons do nothing in a test", delegate { foreach (var x in FindAll<UiButton>(v.Root).Where(x => x.Label == "Restart" || x.Label == "Quit" || x.Label == "Open app folder")) x.Click(); });

                ByTag<UiButton>(v.Root, "nav:widgets").Click();
                var ta = ByTag<UiToggle>(v.Root, "show:a.one");
                Check(v.Page == SettingsView.WidgetsPage && ta != null && ta.On && ByTag<UiToggle>(v.Root, "show:b.one") != null && TextsOf(v.Root).Contains("core") == false, "Widgets page: a switch per item, none for the built-in handle");
                ta.Click();
                Check(!h.IsItemEnabled(a) && !ByTag<UiToggle>(v.Root, "show:a.one").On, "switching one off takes it off the taskbar");
                ByTag<UiToggle>(v.Root, "show:b.one").Click();
                Check(h.IsItemEnabled(b) && ByTag<UiToggle>(v.Root, "show:b.one").On, "the last one can't be switched off (the switch goes back)");
                ByTag<UiToggle>(v.Root, "show:a.one").Click();
                Check(h.IsItemEnabled(a), "…and back on");

                // a real widget's menu entries become buttons / switches
                var hw = NewHost(new WeatherNow(), new WeatherWind());
                var vw = new SettingsView(hw);
                vw.Show(SettingsView.WidgetsPage);
                Check(TextsOf(vw.Root).Contains("Weather") && ByTag<UiButton>(vw.Root, "opt:weather:Switch °F / °C") != null && ByTag<UiButton>(vw.Root, "opt:weather:Set location…") != null
                    && FindAll<UiButton>(vw.Root).Count(x => x.Label == "Set location…") == 1, "a widget's own options appear once per section");

                ByTag<UiButton>(v.Root, "nav:custom").Click();
                Check(v.Page == SettingsView.Custom && CustomDef.Kinds.All(k => ByTag<UiButton>(v.Root, "new:" + k) != null) && TextsOf(v.Root).Contains("Nothing here yet"), "My widgets: empty, with a button per type");

                ByTag<UiButton>(v.Root, "new:clock").Click();
                Check(v.Draft != null && v.DraftIsNew && v.Draft.Kind == CustomDef.Clock && FindAll<TextBlock>(v.PreviewHost).Any(t => t.Text.Contains(":")), "new clock: editor open with a live preview (" + TextsOf(v.PreviewHost) + ")");
                ByTag<TextBox>(v.Root, "f:format").Text = "yyyy";
                Check(v.Draft.Format == "yyyy" && TextsOf(v.PreviewHost) == DateTime.Now.Year.ToString(), "typing a format changes the preview");
                ByTag<UiButton>(v.Root, "fmt:HH:mm").Click();
                Check(v.Draft.Format == "HH:mm" && ByTag<TextBox>(v.Root, "f:format").Text == "HH:mm", "format shortcuts fill the box");
                ByTag<TextBox>(v.Root, "f:zone").Text = "zz nowhere zz";
                Check(!v.Save() && v.Draft != null && v.StatusText.Contains("time zone") && !h.CustomWidgets.Any(), "an unknown time zone can't be saved, and says why");
                ByTag<TextBox>(v.Root, "f:zone").Text = "UTC";
                ByTag<TextBox>(v.Root, "f:name").Text = "London-ish";
                ByTag<TextBox>(v.Root, "f:text").Text = "UTC {value}";
                ByTag<UiChoice>(v.Root, "f:color").Pick("orange");
                ByTag<UiChoice>(v.Root, "f:size").Pick("12");
                ByTag<UiToggle>(v.Root, "f:bold").Click();
                ByTag<TextBox>(v.Root, "f:icon").Text = "⏰";
                ByTag<TextBox>(v.Root, "f:caption").Text = "utc";
                var pt = FindAll<TextBlock>(v.PreviewHost).FirstOrDefault(t => t.Text.StartsWith("UTC "));
                Check(pt != null && pt.Foreground == CustomLogic.BrushFor("orange") && pt.FontWeight == FontWeights.SemiBold && Math.Abs(pt.FontSize - Theme.Pt(12)) < 0.01
                    && TextsOf(v.PreviewHost).StartsWith("⏰|UTC ") && TextsOf(v.PreviewHost).EndsWith("|UTC"), "look options show in the preview (" + TextsOf(v.PreviewHost) + ")");
                ByTag<UiButton>(v.Root, "save").Click();
                var clock = h.CustomWidgets.FirstOrDefault();
                Check(v.Draft == null && clock != null && clock.Title == "London-ish" && clock.Def.Zone == "UTC" && clock.Def.Color == "orange" && clock.Def.Bold && clock.Def.Size == 12
                    && Shown(h.SectionOf(clock)), "saved: it's on the taskbar");
                h.UpdateNow(clock);
                Check(TextsOf(clock.View).Contains("UTC " + DateTime.UtcNow.ToString("HH:")) && ByTag<UiButton>(v.Root, "edit:" + clock.Def.Id) != null && TextsOf(v.Root).Contains("London-ish"), "and in the list (" + TextsOf(clock.View) + ")");

                ByTag<UiButton>(v.Root, "new:web").Click();
                Check(ByTag<UiButton>(v.Root, "test") != null && ByTag<TextBox>(v.Root, "f:url") != null && ByTag<UiChoice>(v.Root, "f:interval") != null, "web editor: address, path, how often, Test");
                Check(!v.Save() && v.StatusText.Contains("http"), "no address: can't save");
                ByTag<TextBox>(v.Root, "f:url").Text = "https://example.com/price";
                ByTag<TextBox>(v.Root, "f:path").Text = "price";
                ByTag<UiChoice>(v.Root, "f:decimals").Pick("2");
                ByTag<UiChoice>(v.Root, "f:interval").Pick("60");
                ByTag<TextBox>(v.Root, "f:text").Text = "${value}";
                webOk = false;
                v.Test(true);
                Check(v.StatusText.Contains("didn't work") && v.StatusText.Contains("no connection"), "Test says when it fails (" + v.StatusText + ")");
                webOk = true;
                v.Test(true);
                Check(v.StatusText.StartsWith("It works") && TextsOf(v.PreviewHost) == "$12.35", "Test fetches the value and previews it (" + TextsOf(v.PreviewHost) + ")");
                Check(v.Save(), "web widget saved");
                var price = h.CustomWidgets.FirstOrDefault(c => c.Def.Kind == CustomDef.Web);
                Check(price != null && price.Def.Interval == 60 && price.Def.Decimals == 2 && TextsOf(price.View) == "$12.35", "it shows the tested value straight away (" + (price == null ? "-" : TextsOf(price.View)) + ")");

                Check(v.EditCustom(price.Id) && v.Draft != null && !v.DraftIsNew && v.Draft.Url == price.Def.Url && v.Draft != price.Def && ByTag<UiButton>(v.Root, "delete") != null, "editing works on a copy");
                ByTag<TextBox>(v.Root, "f:name").Text = "Price";
                ByTag<UiButton>(v.Root, "cancel").Click();
                Check(v.Draft == null && price.Title != "Price", "Cancel leaves it alone");
                v.EditCustom(price.Def.Id);
                ByTag<TextBox>(v.Root, "f:name").Text = "Price";
                ByTag<UiChoice>(v.Root, "f:kind").Pick(CustomDef.Command_);
                Check(v.Draft.Kind == CustomDef.Command_ && ByTag<TextBox>(v.Root, "f:command") != null && ByTag<TextBox>(v.Root, "f:url") == null && v.Draft.Name == "Price", "changing the type swaps the fields, keeps the name");
                ByTag<TextBox>(v.Root, "f:command").Text = "echo ok";
                Check(v.Save() && h.CustomWidgets.Count() == 2 && price.Def.Kind == CustomDef.Command_ && price.Title == "Price", "saved as the same widget");
                Check(!v.EditCustom("nope"), "editing one that doesn't exist");
                v.EditCustom(price.Def.Id);
                ByTag<UiButton>(v.Root, "delete").Click();
                Check(h.CustomWidgets.Contains(price) && v.Draft != null && ByTag<UiButton>(v.Root, "delete").Label == "Really delete?", "the editor's Delete asks first too (the widget is shared by both PCs)");
                Check(v.KeepOpenEdit(clock.Def.Id) && v.Draft.Id == price.Def.Id && !v.KeepOpenEdit(price.Def.Id), "editing one widget, 'Edit' on another doesn't throw the open changes away");
                v.Cancel();

                ByTag<UiButton>(v.Root, "copy:" + clock.Def.Id).Click();
                Check(h.CustomWidgets.Count() == 3 && h.CustomWidgets.Any(c => c.Title == "London-ish copy" && c.Def.Id != clock.Def.Id), "Copy makes another one");
                var sw = ByTag<UiToggle>(v.Root, "show:" + clock.Id);
                sw.Click();
                Check(!h.IsItemEnabled(clock) && !Shown(h.SectionOf(clock)), "its switch hides it without deleting it");
                var del = ByTag<UiButton>(v.Root, "delete:" + clock.Def.Id);
                del.Click();
                Check(h.CustomWidgets.Contains(clock) && ByTag<UiButton>(v.Root, "delete:" + clock.Def.Id).Label == "Really delete?", "Delete asks first");
                ByTag<UiButton>(v.Root, "delete:" + clock.Def.Id).Click();
                Check(!h.CustomWidgets.Contains(clock) && h.CustomWidgets.Count() == 2 && ByTag<UiButton>(v.Root, "edit:" + clock.Def.Id) == null, "…then deletes");

                NoThrow("every type's editor builds, on every page", delegate
                {
                    foreach (string k in CustomDef.Kinds) { v.NewCustom(k); v.RefreshPreview(); v.Cancel(); }
                    v.NewCustom("zzz"); v.Cancel();
                    v.Show("zzz"); v.Show(SettingsView.Custom); v.Show(SettingsView.WidgetsPage); v.Rebuild();
                    v.Save(); v.Test(true); v.Delete("nope"); v.Duplicate("nope");
                });
                Check(SettingsView.PluginName("steelseries") == "SteelSeries Sonar" && SettingsView.PluginName("weather") == "Weather" && SettingsView.PluginName("") == "", "section names");
            }
            finally
            {
                CustomLogic.FetchHook = oldFetch; CustomLogic.CommandHook = oldCmd;
                SettingsView.StartupIsOn = oldIsOn; SettingsView.StartupToggle = oldToggle;
            }
        }

        static List<T> FindAll<T>(DependencyObject root) where T : DependencyObject
        {
            var found = new List<T>();
            if (root == null) return found;
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var d = queue.Dequeue();
                if (d is T) found.Add((T)d);
                foreach (object child in LogicalTreeHelper.GetChildren(d))
                    if (child is DependencyObject) queue.Enqueue((DependencyObject)child);
            }
            return found;
        }

        // ---- snapshots -----------------------------------------------------------------------
        /// <summary>The Settings window's pages, with a few made-up custom widgets (nothing is saved or fetched).</summary>
        static void SnapshotSettings(string outDir)
        {
            var oldFetch = CustomLogic.FetchHook; var oldCmd = CustomLogic.CommandHook;
            try
            {
                CustomLogic.FetchHook = delegate { return "{\"price\": 67123.45}"; };
                CustomLogic.CommandHook = delegate { return "212"; };
                var h = new Host(new Config(null), true) { AutoSchedule = false };
                h.Start();
                h.SaveCustom(new CustomDef { Name = "Tokyo", Kind = CustomDef.Clock, Format = "h:mm tt", Zone = "Tokyo", Icon = "⏰", Caption = "Tokyo", Color = "blue" });
                h.SaveCustom(new CustomDef { Name = "Finals", Kind = CustomDef.Countdown, Target = DateTime.Now.AddDays(23).ToString("yyyy-MM-dd"), Text = "{value} to finals", Color = "orange", Bold = true });
                h.SaveCustom(new CustomDef { Name = "Bitcoin", Kind = CustomDef.Web, Url = "https://example.com/btc", Path = "price", Text = "BTC ${value}", Decimals = 0, Color = "yellow", Icon = "💰" });
                h.SaveCustom(new CustomDef { Name = "Processes", Kind = CustomDef.Command_, Command = "count", Caption = "procs", Color = "green" });
                h.SaveCustom(new CustomDef { Name = "Note", Kind = CustomDef.Text_, Text = "Drink water", Icon = "☕", Color = "teal" });
                foreach (var c in h.CustomWidgets.ToList()) h.UpdateNow(c);
                foreach (var s in h.Sections) if (!s.Plugin.StartsWith("custom.")) foreach (var w in s.Widgets) h.Config.Set("layout", w.Id, "enabled", false);
                foreach (var s in h.Sections) s.X = null;
                h.Relayout();
                SaveBar(h, Path.Combine(outDir, "test-bar-custom.png"));
                foreach (var s in h.Sections) if (!s.Plugin.StartsWith("custom.")) foreach (var w in s.Widgets) h.Config.Set("layout", w.Id, "enabled", true);
                var v = new SettingsView(h);
                v.Root.Width = SettingsView.Width; v.Root.Height = SettingsView.Height - 40;
                SavePng(v.Root, Path.Combine(outDir, "test-settings-general.png"), Lumen.Surface1);
                var dlg = new InputDialog("Weather location", "City, or city and state:", "Springfield");
                var body = (FrameworkElement)dlg.Content; dlg.Content = null;
                var pane = new Border { Child = body, Background = Lumen.Surface1 };
                pane.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, Lumen.Font);
                SavePng(pane, Path.Combine(outDir, "test-dialog.png"), Lumen.Surface1);
                var msg = new InputDialog("Discord keys", "Use two different combos like Ctrl+Shift+F9, made of Ctrl / Shift / Alt plus F1-F24, a letter or a number.", null, true);
                var msgBody = (FrameworkElement)msg.Content; msg.Content = null;
                var msgPane = new Border { Child = msgBody, Background = Lumen.Surface1 };
                msgPane.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, Lumen.Font);
                SavePng(msgPane, Path.Combine(outDir, "test-message.png"), Lumen.Surface1);
                v.Show(SettingsView.WidgetsPage);
                v.Root.Height = 1500;
                SavePng(v.Root, Path.Combine(outDir, "test-settings-widgets.png"), Lumen.Surface1);
                v.Show(SettingsView.Custom);
                v.Root.Height = SettingsView.Height - 40;
                SavePng(v.Root, Path.Combine(outDir, "test-settings-custom.png"), Lumen.Surface1);
                v.EditCustom(h.CustomWidgets.First(c => c.Def.Kind == CustomDef.Web).Id);
                v.Root.Height = 900;
                SavePng(v.Root, Path.Combine(outDir, "test-settings-edit-web.png"), Lumen.Surface1);
                v.EditCustom(h.CustomWidgets.First(c => c.Def.Kind == CustomDef.Clock).Id);
                SavePng(v.Root, Path.Combine(outDir, "test-settings-edit-clock.png"), Lumen.Surface1);
            }
            finally { CustomLogic.FetchHook = oldFetch; CustomLogic.CommandHook = oldCmd; }
        }

        static void SavePng(FrameworkElement el, string file, Brush background)
        {
            var holder = new Border { Background = background, Child = el, Padding = new Thickness(background == null ? 0 : 0) };
            Theme.Crisp(holder);
            holder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = holder.DesiredSize;
            holder.Arrange(new Rect(size));
            holder.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(size.Width * 2), (int)Math.Ceiling(size.Height * 2), 192, 192, PixelFormats.Pbgra32);
            bmp.Render(holder);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(file)) enc.Save(fs);
            holder.Child = null;
        }

        // The bar's canvas stays inside this frame for good. (WPF stops laying out anything that has
        // been taken out of its parent, so it must never be detached and re-used.)
        static readonly Dictionary<Host, Border> Frames = new Dictionary<Host, Border>();

        static void SaveBar(Host h, string file)
        {
            Border frame;
            if (!Frames.TryGetValue(h, out frame))
            {
                frame = new Border { Background = Theme.Taskbar, Height = h.TbH, ClipToBounds = true, Child = h.Root };
                Theme.Crisp(frame);
                Frames[h] = frame;
            }
            h.Relayout();
            double right = h.Sections.Where(Shown).Select(s => s.Left + s.Width).DefaultIfEmpty(100).Max();
            if (h.Bars[0].Vertical) { frame.Width = h.TbW; frame.Height = Math.Min(h.TbH, right + 30); }   // a side taskbar: as tall as its sections
            else { frame.Width = Math.Min(h.TbW, right + 30); frame.Height = h.TbH; }
            frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            frame.Arrange(new Rect(frame.DesiredSize));
            frame.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(frame.Width * 2), (int)Math.Ceiling(frame.Height * 2), 192, 192, PixelFormats.Pbgra32);
            bmp.Render(frame);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(file)) enc.Save(fs);
        }

        static readonly List<string> PanelTimes = new List<string>();   // pop-up open + layout times (snapshot notes)

        static void SavePanel(Host h, Widget w, string file)
        {
            h.ClosePanel(false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            h.TogglePanel(w);
            var root = h.LastPanelRoot;
            if (root != null) { root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); root.Arrange(new Rect(root.DesiredSize)); root.UpdateLayout(); }
            PanelTimes.Add(Path.GetFileNameWithoutExtension(file) + " " + sw.ElapsedMilliseconds + " ms");
            if (root != null) SavePng(root, file, Theme.B("#101010"));
            h.ClosePanel(false);
        }

        public static int RunSnapshot(string dir, bool live)
        {
            var notes = new List<string>();
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                int i = Array.IndexOf(args, "--snapshot");
                string outDir = i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : Path.Combine(dir, "snapshots");
                Directory.CreateDirectory(outDir);
                Visualizer.AlwaysAnimate = true;
                Host.HandleDelaySeconds = 0;
                try { SnapshotSettings(outDir); } catch (Exception e) { notes.Add("settings snapshots failed: " + e.Message); }
                var cfg = new Config(Path.Combine(dir, "config.json")) { ReadOnly = true };
                var h = new Host(cfg, true) { AutoSchedule = live };
                h.Start();

                var weather = h.Widgets.OfType<WeatherBase>().ToList();
                var spotify = h.Widgets.OfType<SpotifyNowPlaying>().FirstOrDefault();
                if (live)
                {
                    for (int t = 0; t < 80 && WeatherSource.For(h).State == null; t++) Pump(500);
                    Pump(2500);   // let Spotify's art settle
                    var ws = WeatherSource.For(h).State;
                    notes.Add("weather fetched: " + (ws != null) + (ws != null ? ", errors: [" + string.Join(", ", ws.Errors) + "], place: " + ws.Place : ""));
                    if (spotify != null)
                        notes.Add("spotify: present=" + spotify.State.Present + " playing=" + spotify.State.Playing + " title=[" + spotify.State.Title
                                  + "] artist=[" + spotify.State.Artist + "] album=[" + spotify.State.Album + "] art=" + (spotify.State.Art != null));
                    SaveBar(h, Path.Combine(outDir, "live-bar-your-settings.png"));
                    foreach (var w in h.Widgets) if (!(w is HandleWidget)) cfg.Set("layout", w.Id, "enabled", true);
                    foreach (var s in h.Sections) { s.X = null; }
                    h.RefreshNow("spotify");
                    Pump(2500);
                    SaveBar(h, Path.Combine(outDir, "live-bar-everything-on.png"));
                    if (weather.Count > 0)
                    {
                        h.ClosePanel(false);
                        h.TogglePanel(weather[0]);
                        var radar = h.LastPanelRoot == null ? null : FindAll<RadarView>(h.LastPanelRoot).FirstOrDefault();
                        for (int t = 0; t < 120 && radar != null && !radar.Ready; t++) Pump(250);
                        if (radar != null) { radar.Stop(); notes.Add("radar: frames=" + radar.FrameCount + " status=[" + radar.StatusText + "]"); }
                        Pump(300);
                        if (h.LastPanelRoot != null) SavePng(h.LastPanelRoot, Path.Combine(outDir, "live-panel-weather.png"), Theme.B("#101010"));
                        h.ClosePanel(false);
                        // the El Niño part on its own (it's below the fold in the pop-up)
                        var wst = WeatherSource.For(h).State;
                        var epb = new PanelBuilder(WeatherPanel.Width);
                        EnsoLogic.AddToPanel(epb, wst == null ? null : wst.Enso, wst == null || wst.Imperial);
                        SavePng(Chrome.Panel(epb.Root, 900, null), Path.Combine(outDir, "live-enso.png"), Theme.B("#101010"));
                    }
                    if (spotify != null && spotify.State.Present) SavePanel(h, spotify, Path.Combine(outDir, "live-panel-spotify.png"));
                    var canvasW = h.Widgets.OfType<CanvasDue>().FirstOrDefault();
                    if (canvasW != null && CanvasSource.For(h).Configured)
                    {
                        for (int t = 0; t < 40 && CanvasSource.For(h).State == null; t++) Pump(500);
                        var cs = CanvasSource.For(h).State;
                        notes.Add("canvas: " + (cs == null ? "no data" : (cs.FeedMode ? "feed" : "token") + " mode, " + cs.Items.Count + " assignments in range, error: " + (cs.Error ?? "none")));
                        h.UpdateNow(canvasW);
                        SavePanel(h, canvasW, Path.Combine(outDir, "live-panel-canvas.png"));
                    }
                    var sportsW = h.Widgets.OfType<SportsGames>().FirstOrDefault();
                    if (sportsW != null)
                    {
                        var spSrc = SportsSource.For(h);
                        for (int t = 0; t < 60 && spSrc.State == null; t++) Pump(500);
                        var sps = spSrc.State;
                        notes.Add("sports: " + (sps == null ? "no data" : sps.AllGames.Count() + " games, " + sps.AllGames.Count(g => g.Live) + " live, errors: [" + string.Join(", ", sps.Errors.Keys) + "]"));
                        if (sps != null)
                        {
                            // config is read-only here: tracking these is only for the picture
                            foreach (var g in sps.AllGames.Where(g => g.Live).Take(2).Concat(sps.AllGames.Where(g => g.Pre).Take(1))) spSrc.Track(g.Key, true);
                            h.UpdateNow(sportsW);
                            Pump(3000);   // logos
                            h.UpdateNow(sportsW);
                            Pump(500);
                            SaveBar(h, Path.Combine(outDir, "live-bar-with-sports.png"));
                            h.ClosePanel(false);
                            h.TogglePanel(sportsW);
                            Pump(3000);
                            if (h.LastPanelRoot != null) SavePng(h.LastPanelRoot, Path.Combine(outDir, "live-panel-sports.png"), Theme.B("#101010"));
                            h.ClosePanel(false);
                        }
                    }
                    var sys = h.Widgets.OfType<SysWidget>().FirstOrDefault();
                    if (sys != null)
                    {
                        h.ClosePanel(false);
                        h.TogglePanel(sys);
                        Pump(8000);   // let the graphs fill a little with real readings
                        SystemSource.For(h).Panel.Update();
                        if (h.LastPanelRoot != null) SavePng(h.LastPanelRoot, Path.Combine(outDir, "live-panel-system.png"), Theme.B("#101010"));
                        h.ClosePanel(false);
                        SaveBar(h, Path.Combine(outDir, "live-bar-with-system.png"));
                    }
                    var sonarW = h.Widgets.OfType<SonarBar>().FirstOrDefault();
                    if (sonarW != null)
                    {
                        for (int t = 0; t < 20 && SonarSource.For(h).State == null; t++) Pump(500);
                        Pump(3500);   // app routing is read every few seconds
                        var so = SonarSource.For(h).State;
                        notes.Add("sonar: " + (so == null ? "no reading" : so.Running ? (so.Stream ? "streamer" : "classic") + ", " + string.Join(", ", so.Channels.Select(kv => kv.Key + "=" + SonarLogic.Pct(kv.Value.Volume) + (kv.Value.Muted ? " muted" : "")))
                                  + "; apps: " + string.Join("; ", so.Apps.Select(kv => kv.Key + ": " + SonarLogic.AppsText(kv.Value, 6))) : so.Error));
                        SavePanel(h, sonarW, Path.Combine(outDir, "live-panel-sonar.png"));
                        SaveBar(h, Path.Combine(outDir, "live-bar-with-sonar.png"));
                    }
                    var discordW = h.Widgets.OfType<DiscordWidget>().FirstOrDefault();
                    if (discordW != null)
                    {
                        h.UpdateNow(discordW);
                        var ds = DiscordSource.For(h).State;
                        notes.Add("discord: " + (ds == null ? "no reading" : !ds.Running ? "not running" : (ds.View == null ? "in the tray" : "viewing a channel") + ", in call: " + ds.InCall));
                        if (ds != null && ds.Running)
                        {
                            SavePanel(h, discordW, Path.Combine(outDir, "live-panel-discord.png"));
                            SaveBar(h, Path.Combine(outDir, "live-bar-with-discord.png"));
                        }
                    }
                    var clipL = h.Widgets.OfType<ClipperWidget>().FirstOrDefault();
                    if (clipL != null)
                    {
                        h.UpdateNow(clipL);
                        notes.Add("clipper: " + ClipperSource.For(h).State.Key.Replace("\t", " | "));
                        if (clipL.Visible) { SavePanel(h, clipL, Path.Combine(outDir, "live-panel-clipper.png")); SaveBar(h, Path.Combine(outDir, "live-bar-with-clipper.png")); }
                    }
                    var netW = h.Widgets.OfType<NetworkWidget>().FirstOrDefault();
                    if (netW != null)
                    {
                        var ns = NetSource.For(h);
                        for (int t = 0; t < 60 && (ns.State == null || ns.State.Internet.Length < 8); t++) Pump(500);
                        h.ClosePanel(false);
                        h.TogglePanel(netW);
                        if (Environment.GetCommandLineArgs().Contains("--speedtest"))
                        {
                            ns.StartSpeedTest();
                            Pump(1000);
                            for (int t = 0; t < 90 && ns.Speed.Running; t++) Pump(500);
                            var r = ns.Speed;
                            notes.Add("speed test: " + r.Phase + " down " + NetMath.MbpsText(r.DownBps) + " up " + NetMath.MbpsText(r.UpBps) + " latency " + NetMath.PingText(r.PingMs)
                                      + " used " + NetMath.BytesText(r.BytesUsed) + (r.Error != null ? " error: " + r.Error : ""));
                        }
                        var nst = ns.State;
                        if (nst != null)
                            notes.Add("network: " + nst.Info.Kind + " " + nst.Info.Adapter + ", router pings [" + string.Join(",", nst.Router.Select(v => v == null ? "x" : Math.Round(v.Value).ToString()))
                                      + "], internet pings [" + string.Join(",", nst.Internet.Select(v => v == null ? "x" : Math.Round(v.Value).ToString())) + "]");
                        ns.Panel.Update();
                        Pump(300);
                        if (h.LastPanelRoot != null) SavePng(h.LastPanelRoot, Path.Combine(outDir, "live-panel-network.png"), Theme.B("#101010"));
                        h.ClosePanel(false);
                        SaveBar(h, Path.Combine(outDir, "live-bar-with-network.png"));
                    }
                    h.ShowMenu(weather.Count > 0 ? (Widget)weather[0] : h.Widgets[0]);
                    if (h.LastMenuRoot != null) SavePng(h.LastMenuRoot, Path.Combine(outDir, "live-menu.png"), Theme.B("#101010"));
                    h.CloseMenu(false);
                    // the same widgets on a (simulated) left-side taskbar
                    foreach (var s in h.Sections) s.Monitor = null;
                    h.SetTestEdge(h.Bars[0], Edge.Left, 52, 2000);
                    foreach (var s in h.Sections) { s.X = null; }
                    h.Relayout();
                    foreach (var w in h.Widgets) w.Refresh();
                    Pump(3000);   // logos, art
                    foreach (var w in h.Widgets) w.Refresh();
                    h.Relayout();
                    SaveBar(h, Path.Combine(outDir, "live-bar-vertical.png"));
                    var vsys = h.Widgets.OfType<SysWidget>().FirstOrDefault();
                    if (vsys != null) notes.Add("vertical: " + string.Join(", ", h.Sections.Where(Shown).Select(x => x.Plugin + "@" + x.Left + "+" + x.Width)));
                }
                else
                {
                    foreach (var w in h.Widgets) if (!(w is HandleWidget)) cfg.Set("layout", w.Id, "enabled", true);
                    foreach (var s in h.Sections) { s.X = null; }
                    WeatherSource.For(h).SetTestState(CannedWeather(true));
                    if (spotify != null) spotify.SetTestState(new SpotifyState { Present = true, Playing = true, Title = "A Fairly Long Song Title (Remastered 2011)", Artist = "Some Artist feat. Another Artist",
                        DurationSec = 206.5, PositionSec = 83, PositionAtUtc = DateTime.UtcNow, CanSeek = true, Shuffle = true, Repeat = SpotifyState.RepeatOff, CanShuffle = true, CanRepeat = true });
                    foreach (var w in h.Widgets) w.Refresh();   // views only: no real fetch may replace the test data
                    h.Relayout();
                    Pump(700);
                    var cnow = DateTime.Now;
                    var canvasDemo = new CanvasState
                    {
                        Items = new List<CanvasItem>
                        {
                            new CanvasItem { Title = "Lab report 6: Titration", Course = "CHEM 101", Due = cnow.AddDays(-1.5), Url = "https://canvas.example.edu/courses/1/assignments/1", Missing = true },
                            new CanvasItem { Title = "Problem set 9", Course = "MATH 151", Due = cnow.Date.AddDays(1).AddHours(23).AddMinutes(59), Url = "https://canvas.example.edu/courses/2/assignments/2", Points = 20 },
                            new CanvasItem { Title = "Reading quiz: Chapter 12", Course = "HIST 105", Due = cnow.Date.AddDays(3).AddHours(9), Points = 10 },
                            new CanvasItem { Title = "Discussion post", Course = "ENGL 104", Due = cnow.Date.AddDays(5).AddHours(23).AddMinutes(59) },
                            new CanvasItem { Title = "Term paper draft", Course = "ENGL 104", Due = cnow.Date.AddDays(13).AddHours(23).AddMinutes(59), Points = 100 }
                        },
                        Grades = new List<CanvasGrade>
                        {
                            new CanvasGrade { Course = "CHEM 101", Score = 88.4, Letter = "B" }, new CanvasGrade { Course = "ENGL 104", Score = 94.1, Letter = "A" },
                            new CanvasGrade { Course = "HIST 105", Score = 91 }, new CanvasGrade { Course = "MATH 151", Score = 76.5, Letter = "C" }
                        }
                    };
                    CanvasSource.For(h).SetTestState(canvasDemo, "canvas.example.edu");
                    foreach (var w in h.Widgets.OfType<CanvasDue>()) h.UpdateNow(w);
                    var clipW = h.Widgets.OfType<ClipperWidget>().FirstOrDefault();
                    if (clipW != null)
                    {
                        var clipS = ClipperSource.For(h);
                        foreach (var demo in new[] { "idle|0\tIdle\tWaiting for a game\t", "warning|2\tBuffering\tMinecraft · last 30 s\tNo microphone was found. Everything else is being recorded.",
                                                     "problem|3\tNot recording\tMinecraft\tRecording keeps failing: the recorder froze. Trying again.", "recording|1\tBuffering\tMinecraft · last 30 s\t" })
                        {
                            var cs = ClipperLogic.Parse(demo.Substring(demo.IndexOf('|') + 1));
                            cs.Hotkey = "Alt+S"; cs.Seconds = "30"; cs.ClipsFolder = Path.GetTempPath(); cs.ClipsFolderFound = true; cs.LibraryExe = "library.exe";
                            clipS.SetTestState(cs);
                            h.UpdateNow(clipW);
                            string name = demo.Substring(0, demo.IndexOf('|'));
                            SavePanel(h, clipW, Path.Combine(outDir, "test-panel-clipper-" + name + ".png"));
                            SavePng(new Border { Child = new System.Windows.Shapes.Rectangle { Width = 170, Height = 48, Fill = new VisualBrush(clipW.View) { Stretch = Stretch.None } } }, Path.Combine(outDir, "test-item-clipper-" + name + ".png"), Theme.Taskbar);
                        }
                    }
                    SaveBar(h, Path.Combine(outDir, "test-bar-busy.png"));
                    var cw = h.Widgets.OfType<CanvasDue>().FirstOrDefault();
                    if (cw != null) SavePanel(h, cw, Path.Combine(outDir, "test-panel-canvas.png"));
                    var lvW = h.Widgets.OfType<AudioLevelsWidget>().FirstOrDefault();
                    if (lvW != null)
                    {
                        // a mic getting louder and louder, then clipping; music underneath
                        var lsrc = LevelSource.For(h);
                        for (int k = 0; k < LevelSource.History; k++)
                        {
                            float mic = k < 30 ? 0.004f * k : k < 80 ? (float)Math.Pow(10, (-40 + (k - 30) * 0.8) / 20) : (k % 6 == 0 ? 1f : 0.7f);
                            lsrc.SetTest((float)(0.2 + 0.15 * Math.Sin(k * 0.7)), mic, "Headphones (demo)", "Microphone (demo)");
                        }
                        h.ClosePanel(false);
                        h.TogglePanel(lvW);
                        lvW.Draw();
                        if (h.LastPanelRoot != null) SavePng(h.LastPanelRoot, Path.Combine(outDir, "test-panel-levels.png"), Theme.B("#101010"));
                        h.ClosePanel(false);
                    }
                    var nwW = h.Widgets.OfType<NetworkWidget>().FirstOrDefault();
                    if (nwW != null)
                    {
                        var demoInfo = new NetInfo { Connected = true, Kind = "Ethernet", Adapter = "Intel(R) Ethernet Connection", LocalIp = "192.168.1.20", Gateway = "192.168.1.1", Dns = "192.168.1.1", LinkBps = 1000000000 };
                        var demoState = new NetState { Info = demoInfo, Router = Enumerable.Repeat((double?)0.5, 40).ToArray(), Internet = Enumerable.Range(0, 40).Select(k => (double?)(12 + k % 5)).ToArray() };
                        SystemSource.For(h).SetTestState(new SysFast { Down = 2.4e6, Up = 3e5, DownHist = new double[] { 1e5, 2e6, 2.4e6 }, UpHist = new double[] { 1e5, 2e5, 3e5 } }, new SysGpu());
                        NetSource.For(h).SetTestState(demoState, new SpeedTestResult { Phase = "upload", PingMs = 15, DownBps = 410e6, LiveBps = 13.2e6 });
                        SavePanel(h, nwW, Path.Combine(outDir, "test-panel-network-testing.png"));
                        NetSource.For(h).SetTestState(demoState, new SpeedTestResult { Phase = "done", PingMs = 15, DownBps = 410e6, UpBps = 15e6, BytesUsed = 260L << 20, At = DateTime.Now });
                        SavePanel(h, nwW, Path.Combine(outDir, "test-panel-network-done.png"));
                    }
                    foreach (int nightCode in new[] { 0, 2 })
                    {
                        var night = CannedWeather(false);
                        ((Dictionary<string, object>)J.Get(night.Wx, "current"))["is_day"] = 0;
                        ((Dictionary<string, object>)J.Get(night.Wx, "current"))["weather_code"] = nightCode;
                        WeatherSource.For(h).SetTestState(night);
                        foreach (var w in h.Widgets.OfType<WeatherBase>()) h.UpdateNow(w);
                        SaveBar(h, Path.Combine(outDir, "test-bar-night-" + (nightCode == 0 ? "clear" : "partly-cloudy") + ".png"));
                        if (weather.Count > 0) SavePanel(h, weather[0], Path.Combine(outDir, "test-panel-night-" + (nightCode == 0 ? "clear" : "partly-cloudy") + ".png"));
                    }
                    WeatherSource.For(h).SetTestState(CannedWeather(true));
                    foreach (var w in h.Widgets.OfType<WeatherBase>()) h.UpdateNow(w);
                    var multi = CannedWeather(true);
                    multi.LocalAlerts = J.Parse("{'features': [{'properties': {'event': 'Flash Flood Warning', 'headline': 'Flash Flood Warning issued November 13 at 9:12PM CST until 1:15AM CST by NWS Springfield IL'}},"
                        + "{'properties': {'event': 'Severe Thunderstorm Warning', 'headline': 'Severe Thunderstorm Warning until 10:00PM CST'}},"
                        + "{'properties': {'event': 'Wind Advisory', 'headline': 'Wind Advisory until 6 AM CST Friday'}}, {'properties': {'event': 'Freeze Watch'}}]}");
                    WeatherSource.For(h).SetTestState(multi);
                    foreach (var w in h.Widgets.OfType<WeatherBase>()) h.UpdateNow(w);
                    SaveBar(h, Path.Combine(outDir, "test-bar-alerts.png"));
                    if (weather.Count > 0) SavePanel(h, weather[0], Path.Combine(outDir, "test-panel-weather-alerts.png"));
                    WeatherSource.For(h).SetTestState(CannedWeather(false));
                    foreach (var w in h.Widgets.OfType<WeatherBase>()) h.UpdateNow(w);
                    SaveBar(h, Path.Combine(outDir, "test-bar-no-alerts.png"));
                    WeatherSource.For(h).SetTestState(CannedWeather(true));
                    foreach (var w in h.Widgets.OfType<WeatherBase>()) h.UpdateNow(w);
                    if (weather.Count > 0) SavePanel(h, weather[0], Path.Combine(outDir, "test-panel-weather-busy.png"));
                    var gpts = Hourly.From(HourlyWeather(80, false), 72);
                    var graphs = new StackPanel { Width = WeatherPanel.Width };
                    graphs.Children.Add(WeatherGraphs.Rain(gpts, WeatherPanel.Width, WeatherPanel.RainHeight, true));
                    graphs.Children.Add(new Border { Height = 10 });
                    graphs.Children.Add(WeatherGraphs.Temperature(gpts, WeatherPanel.Width, WeatherPanel.TempHeight));
                    graphs.Children.Add(new Border { Height = 10 });
                    graphs.Children.Add(Lumen.Text(WeatherPanel.WindNote(gpts, true), Lumen.Muted, 8));
                    graphs.Children.Add(WeatherGraphs.Wind(gpts, WeatherPanel.Width, WeatherPanel.WindHeight));
                    SavePng(graphs, Path.Combine(outDir, "test-weather-graphs.png"), Theme.B("#101010"));
                    if (spotify != null)
                    {
                        spotify.ReadVolumeFn = delegate(string n) { return new AppVolumeReading { Found = true, Level = 0.65f }; };
                        spotify.SetVolumeFn = delegate(string n, float? l, bool? m) { return true; };
                        spotify.ReadVolume();
                        SavePanel(h, spotify, Path.Combine(outDir, "test-panel-spotify-no-art.png"));
                        spotify.SetTestState(new SpotifyState { Present = true, Playing = false, Title = "Paused Song", Artist = "Artist" });
                        spotify.Refresh();
                        Pump(300);
                        SaveBar(h, Path.Combine(outDir, "test-bar-paused.png"));
                    }
                    var sports = h.Widgets.OfType<SportsGames>().FirstOrDefault();
                    if (sports != null)
                    {
                        // made-up games (no network, no logos) so the sports pop-up can be looked at: a live football game
                        // tracked on the bar, a baseball game, one coming up, a final and a postponed one
                        var oldImg = RadarCache.FetchHook;
                        RadarCache.FetchHook = delegate(string url) { return null; };
                        try
                        {
                            DateTime nu = DateTime.UtcNow;
                            string sit = "{'downDistanceText': '3rd & 4 at UK 8', 'possession': '__POS__', 'isRedZone': true,"
                                + "'lastPlay': {'text': 'Pass complete to the 8', 'probability': {'homeWinPercentage': 0.66}}}";
                            var sst = new SportsState();
                            sst.Games["ncaaf"] = SportsLogic.Parse(SportsBoard(
                                SportsEvent("401", "in", "3:20 - 2nd", "TEX", "10", "LSU", "14", nu.AddHours(-1), sit),
                                SportsEvent("402", "pre", "7:30 PM", "UK", "0", "FLA", "0", nu.AddHours(2)),
                                SportsEvent("403", "post", "Final", "AA", "21", "HH", "17", nu.AddHours(-5)).Replace("'state': 'post'", "'state': 'post', 'completed': true"),
                                SportsEvent("404", "post", "Postponed", "BB", "0", "CC", "0", nu.AddHours(-2)).Replace("'state': 'post'", "'state': 'post', 'completed': false")), "ncaaf");
                            SportsPeriods = 9;
                            sst.Games["mlb"] = SportsLogic.Parse(SportsBoard(SportsEvent("801", "in", "Top 5th", "Arizona Diamondbacks", "4", "Tampa Bay Rays", "1", nu,
                                "{'balls': 2, 'strikes': 1, 'outs': 1, 'onFirst': true, 'onThird': true, 'lastPlay': {'text': 'Single to left'}}")), "mlb");
                            var ssrc = SportsSource.For(h);
                            SportsPeriods = 2;
                            ssrc.SetTestState(sst);
                            ssrc.Track("ncaaf:401", true); ssrc.Track("mlb:801", true);
                            h.UpdateNow(sports);
                            SavePanel(h, sports, Path.Combine(outDir, "test-panel-sports.png"));
                            SaveBar(h, Path.Combine(outDir, "test-bar-sports.png"));
                        }
                        finally { RadarCache.FetchHook = oldImg; }
                    }
                    h.ShowMenu(spotify != null ? (Widget)spotify : h.Widgets[0]);
                    if (h.LastMenuRoot != null) SavePng(h.LastMenuRoot, Path.Combine(outDir, "test-menu.png"), Theme.B("#101010"));
                    h.CloseMenu(false);
                }
                h.Shutdown();
                notes.Add("pop-up build + layout: " + string.Join(", ", PanelTimes));
                notes.Add("done");
                File.WriteAllLines(Path.Combine(outDir, (live ? "live" : "test") + "-notes.txt"), notes, Encoding.UTF8);
                return 0;
            }
            catch (Exception e)
            {
                Log.Error("snapshot", e);
                return 1;
            }
        }
    }
}
