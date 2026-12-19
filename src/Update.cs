// Updates from this repo's GitHub releases, and "Setup" mode: the same exe, named TaskbarWidgets-Setup.exe,
// installs itself for a friend.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace TaskbarWidgets
{
    public static class Updater
    {
        /// <summary>This build's version. Each release on GitHub is tagged v&lt;Version&gt;: raise it by one for a release.</summary>
        public const int Version = 1;
        public const string AssetName = "TaskbarWidgets-Setup.exe";
        public const string RepoUrl = "https://github.com/Lemon-and-Vanilla/Taskbar-Widgets";
        public static string ApiUrl = "https://api.github.com/repos/Lemon-and-Vanilla/Taskbar-Widgets/releases/latest";
        /// <summary>Tests only: lets a stand-in on this PC (http://localhost) serve releases.</summary>
        public static bool AllowLocalhost;
        /// <summary>The public half of the owner's release key. Every release carries TaskbarWidgets-Setup.exe.sig, made by
        /// release.ps1 with the private half (kept outside the repo, on the owner's PC only). An update without a matching
        /// signature is never installed, so someone who gets into the GitHub account still can't push one.</summary>
        public static string PublicKey = "<RSAKeyValue><Modulus>wAbMB6tP262yCYDGhI4p2z9wupjv8GSWNDXAaMSaSVZAVzE6WPO8aGsydmv3wpLG1C+n15mNAm0K6bwZH2V038Xi9femIK4VNQDSH3/7Gn7NZt2UQPtAPajRZAuBfzBdzqrK48VNFOPv66md73QQLbqzR8uys1vzU0Tmt4RjMMkKfIFP4ZlFm12PPUA4RftcMdw3xQbUsp19dG2/dHLmbhNWb//OHFS7r+ezm0ohaN9XU6co28tJVj59P+70dMCZFYMYj983fMifQbqEPc2dGr37o3ZktdVZbLIgwxE0pSpGlQPyi2L4bDRL1v/IhlcbY4kH0E5E6c1Oufp+S4Oq5ZUoLqnxa3tqkp1RS2pziDGr98TFLu6e/wND5VFHcf5PqICU7dUfP3HqdmvasU5h224ugYP5yp0UC66ldWahPb0vCNq3iRJC1SHgnu4HWJLAdLC/NsDNowEuP7N/NPelv1rJbFnVC2cBxhsXnEmRorBGoxukCuBAhTeSW6HZ+VYh</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        /// <summary>True when sig (base64) is the release key's signature of data.</summary>
        public static bool Signed(byte[] data, string sig)
        {
            try
            {
                using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider())
                {
                    rsa.FromXmlString(PublicKey);
                    return rsa.VerifyData(data, "SHA256", Convert.FromBase64String((sig ?? "").Trim()));
                }
            }
            catch { return false; }
        }

        public class Release { public int Version; public string Url; }

        /// <summary>A newer release, once a check has found one; null otherwise.</summary>
        public static volatile Release Available;
        /// <summary>Why the last update attempt failed, for the menu; null when it didn't.</summary>
        public static volatile string Failed;
        static int applying;
        static Timer timer;

        /// <summary>The release GitHub's "latest release" reply describes, or null if it isn't a usable one.</summary>
        public static Release Parse(string json)
        {
            object o;
            try { o = J.Parse(json); } catch { return null; }
            string tag = J.Str(o, "tag_name") ?? "";
            int v;
            if (!tag.StartsWith("v") || !int.TryParse(tag.Substring(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out v)) return null;
            foreach (var a in J.List(o, "assets"))
            {
                if (J.Str(a, "name") != AssetName) continue;
                string url = J.Str(a, "browser_download_url");
                return Trusted(url) ? new Release { Version = v, Url = url } : null;
            }
            return null;
        }

        /// <summary>Only ever download from GitHub over https (or, in tests, the stand-in on this PC).</summary>
        public static bool Trusted(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out u)) return false;
            if (AllowLocalhost && u.Scheme == "http" && u.IsLoopback) return true;
            return u.Scheme == "https" && u.Host == "github.com" && u.AbsolutePath.StartsWith("/Lemon-and-Vanilla/Taskbar-Widgets/releases/download/");
        }

        /// <summary>Ask GitHub for the latest release; sets <see cref="Available"/> if it is newer than this build.</summary>
        public static Release Check()
        {
            var r = Parse(Http.GetString(ApiUrl, 20000, 2000000));
            Available = r != null && r.Version > Version && r.Version > Skip ? r : null;
            return Available;
        }

        /// <summary>A release that was tried and didn't start: not offered again (a later one is).</summary>
        public static int Skip;
        /// <summary>Tests only: go back without starting the exe.</summary>
        public static bool NoStartInTests;

        // ---- going back when an update doesn't start ----
        // Before restarting into a downloaded update, Apply leaves "update.pending" beside the exe. The new copy marks it
        // "tried" as it starts and deletes it once it has run for a minute. A start that finds "tried" (the update crashed
        // or never got going), or a new copy that fails to start, puts TaskbarWidgets.prev.exe back.
        const string MarkerName = "update.pending", SkipName = "update.skip";

        /// <summary>Call as the app starts. True when it went back to the previous version and started it: exit then.</summary>
        public static bool GoBackIfBroken(string exe)
        {
            string marker = Path.Combine(Path.GetDirectoryName(exe), MarkerName);
            try
            {
                if (!File.Exists(marker)) return false;
                if (File.ReadAllText(marker).Trim() == "tried") return GoBack(exe);
                File.WriteAllText(marker, "tried");
            }
            catch (Exception e) { Log.Error("update: checking the last update", e); }
            return false;
        }

        /// <summary>The update failed to start: put the previous exe back and start it. True if it did.</summary>
        public static bool GoBack(string exe)
        {
            string dir = Path.GetDirectoryName(exe), marker = Path.Combine(dir, MarkerName), prev = Path.Combine(dir, "TaskbarWidgets.prev.exe");
            try
            {
                if (!File.Exists(marker)) return false;
                File.Delete(marker);
                if (!File.Exists(prev)) return false;
                string bad = Path.Combine(dir, "TaskbarWidgets.bad.exe");
                if (File.Exists(bad)) File.Delete(bad);
                File.Move(exe, bad);
                File.Move(prev, exe);
                File.WriteAllText(Path.Combine(dir, SkipName), Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Log.Write("update: version " + Version + " didn't start; went back to the previous version");
                if (!NoStartInTests) Process.Start(new ProcessStartInfo(exe, "--restarted") { WorkingDirectory = dir, UseShellExecute = false });
                return true;
            }
            catch (Exception e) { Log.Error("update: going back to the previous version", e); return false; }
        }

        /// <summary>Only the installed copy checks (a test build is never named TaskbarWidgets.exe): a minute after
        /// starting, then every 6 hours. Also clears the update marker once this copy has run for a minute.</summary>
        public static void StartChecking()
        {
            string exe = Assembly.GetExecutingAssembly().Location, dir = Path.GetDirectoryName(exe);
            if (!string.Equals(Path.GetFileName(exe), "TaskbarWidgets.exe", StringComparison.OrdinalIgnoreCase)) return;
            try { int.TryParse(File.ReadAllText(Path.Combine(dir, SkipName)).Trim(), out Skip); } catch { }
            timer = new Timer(delegate
            {
                try { File.Delete(Path.Combine(dir, MarkerName)); } catch { }   // ran a minute: this version works
                try
                {
                    var r = Check();
                    if (r != null) Log.Write("update: version " + r.Version + " is available (this is " + Version + ")");
                }
                catch (Exception e) { Log.Write("update check failed: " + e.Message); }
            }, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));
        }

        /// <summary>Download the release to file. Throws unless it is a whole Taskbar Widgets exe signed with the owner's key.</summary>
        public static void Download(Release r, string file)
        {
            if (!Trusted(r.Url)) throw new InvalidOperationException("not a GitHub release address");
            byte[] exe = Fetch(r.Url, 100000000);
            string sig = System.Text.Encoding.ASCII.GetString(Fetch(r.Url + ".sig", 10000));
            if (!Signed(exe, sig)) throw new InvalidDataException("the update isn't signed with the owner's key");
            File.WriteAllBytes(file, exe);
            // belt and braces: it must load as this program's assembly
            string name = AssemblyName.GetAssemblyName(file).Name;
            if (!name.StartsWith("TaskbarWidgets", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("the download isn't Taskbar Widgets");
        }

        static byte[] Fetch(string url, long max)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = Http.UserAgent;
            req.Accept = "application/octet-stream";
            req.Timeout = req.ReadWriteTimeout = 60000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var mem = new MemoryStream())
            {
                var buf = new byte[65536];
                int n;
                while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    if (mem.Length + n > max) throw new InvalidDataException("the download is far too big");
                    mem.Write(buf, 0, n);
                }
                if (resp.ContentLength >= 0 && mem.Length != resp.ContentLength) throw new InvalidDataException("the download was cut off");
                return mem.ToArray();
            }
        }

        /// <summary>Download the update, put it in place of the running exe (kept as TaskbarWidgets.prev.exe) and
        /// restart into it. Runs the download off the UI thread; restart happens on it.</summary>
        public static void Apply()
        {
            var r = Available;
            if (r == null || Interlocked.Exchange(ref applying, 1) == 1) return;
            var ui = Application.Current != null ? Application.Current.Dispatcher : null;
            Task.Run(delegate
            {
                string exe = Assembly.GetExecutingAssembly().Location, dir = Path.GetDirectoryName(exe);
                string upd = Path.Combine(dir, "TaskbarWidgets.update.exe"), prev = Path.Combine(dir, "TaskbarWidgets.prev.exe");
                try
                {
                    if (ReplacedSinceStart(exe))
                    {
                        // the other PC (same OneDrive folder) or install.ps1 already put a newer exe here: just start it
                        Log.Write("update: the exe was already replaced; restarting into it");
                        if (ui != null) ui.BeginInvoke(new Action(Program.Restart));
                        return;
                    }
                    Log.Write("update: downloading version " + r.Version);
                    Download(r, upd);
                    Swap(exe, upd, prev);
                    File.WriteAllText(Path.Combine(dir, MarkerName), "pending");   // so a new version that won't start is undone
                    Failed = null;
                    Log.Write("update: installed version " + r.Version + "; restarting");
                    if (ui != null) ui.BeginInvoke(new Action(Program.Restart));
                }
                catch (Exception e)
                {
                    Log.Error("update", e);
                    Failed = e.Message;
                    try { File.Delete(upd); } catch { }
                }
                finally { Interlocked.Exchange(ref applying, 0); }
            });
        }

        /// <summary>True when the file at exe was written after this process started (so it isn't the one running).</summary>
        public static bool ReplacedSinceStart(string exe)
        {
            try { return File.GetLastWriteTimeUtc(exe) > Process.GetCurrentProcess().StartTime.ToUniversalTime().AddSeconds(5); }
            catch { return false; }
        }

        /// <summary>Windows lets a running exe be renamed, not overwritten: move it aside, then the new one in.</summary>
        public static void Swap(string exe, string fresh, string prev)
        {
            if (File.Exists(prev)) File.Delete(prev);
            File.Move(exe, prev);
            try { File.Move(fresh, exe); }
            catch { File.Move(prev, exe); throw; }
        }
    }

    /// <summary>Setup mode: installs this exe for the current Windows user, with a starter set of widgets.</summary>
    public static class Installer
    {
        /// <summary>Started as TaskbarWidgets-Setup.exe (what a friend downloads).</summary>
        public static bool IsSetup(string exe)
        {
            return Path.GetFileName(exe).IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string DefaultFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Taskbar Widgets"); }
        }

        /// <summary>Widgets a friend starts without (they need an app, an account or a team picked); Settings turns them on.</summary>
        static readonly string[] StartOff = { "canvas", "clipper", "steelseries", "discord", "sports", "audio" };

        public static int Run()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Lumen.StyleToolTips(app.Resources);
            var w = new Window
            {
                Title = "Install Taskbar Widgets",
                WindowStyle = WindowStyle.ToolWindow,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
            };
            Lumen.Dialog(w);
            var stack = new StackPanel { Margin = new Thickness(20), Width = 380 };
            stack.Children.Add(new TextBlock { Text = "Taskbar Widgets", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Lumen.Ink });
            var info = new TextBlock
            {
                Text = "Puts small widgets on your Windows taskbar. It starts with weather, system, network and Spotify; "
                     + "right-click any widget for Settings to turn on more.\n\n"
                     + "Installs for you only (no admin needed), starts with Windows, and offers updates when there's a new version.",
                TextWrapping = TextWrapping.Wrap, Foreground = Lumen.Muted, Margin = new Thickness(0, 8, 0, 0)
            };
            stack.Children.Add(info);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var ok = new Button { Content = "Install", Style = Lumen.PrimaryButton, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", Style = Lumen.SecondaryButton, IsCancel = true };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            stack.Children.Add(buttons);
            w.Content = stack;
            ok.Click += delegate
            {
                ok.IsEnabled = cancel.IsEnabled = false;
                try
                {
                    string exe = Install(Assembly.GetExecutingAssembly().Location, DefaultFolder);
                    Startup.Set(exe, true);
                    Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false });
                    w.Close();
                }
                catch (Exception e)
                {
                    Log.Error("install", e);
                    info.Text = "Couldn't install: " + e.Message;
                    info.Foreground = Lumen.Ink;
                    cancel.IsEnabled = true;
                }
            };
            w.Closed += delegate { app.Shutdown(); };
            w.Show();
            return app.Run();
        }

        /// <summary>Copy setupExe into folder as TaskbarWidgets.exe (closing a copy already running from there), add
        /// the fonts, and on a first install a starter config. Returns the installed exe.</summary>
        public static string Install(string setupExe, string folder)
        {
            Directory.CreateDirectory(folder);
            string exe = Path.Combine(folder, "TaskbarWidgets.exe");
            foreach (var p in Process.GetProcessesByName("TaskbarWidgets"))
            {
                try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(10000); } }
                catch { }
            }
            for (int i = 0; ; i++)
            {
                try { File.Copy(setupExe, exe, true); break; }
                catch (IOException) { if (i >= 9) throw; Thread.Sleep(1000); }   // Windows lets go of a closed exe a moment later
            }
            DeleteFile(exe + ":Zone.Identifier");   // the "downloaded from the internet" mark: the installed app shouldn't warn on every start

            string fonts = Path.Combine(folder, "fonts");
            Directory.CreateDirectory(fonts);
            var asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
            {
                string dest = Path.Combine(fonts, name);
                if (File.Exists(dest)) continue;
                using (var src = asm.GetManifestResourceStream(name))
                using (var outFile = File.Create(dest)) src.CopyTo(outFile);
            }

            string configFile = Path.Combine(folder, "config.json");
            if (!File.Exists(configFile))
            {
                var config = new Config(configFile);
                var host = new Host(config, true);
                foreach (var widget in host.Widgets)
                    if (StartOff.Contains(widget.Plugin)) config.Set("layout", widget.Id, "enabled", false);
                config.SaveFinal();
            }
            return exe;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool DeleteFile(string path);
    }
}
