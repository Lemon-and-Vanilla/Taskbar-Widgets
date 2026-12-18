// Widgets you make yourself in the Settings window: a piece of text, a clock, a countdown, a value read from
// a web address, or the output of a command. Each one is its own section on the taskbar.
// They are saved in config.json under settings → custom → widgets.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskbarWidgets
{
    /// <summary>What one custom widget is: where its value comes from and how it looks.</summary>
    public class CustomDef
    {
        public const string Text_ = "text", Clock = "clock", Countdown = "countdown", Web = "web", Command_ = "command";
        public static readonly string[] Kinds = { Text_, Clock, Countdown, Web, Command_ };

        public string Id = "", Name = "", Kind = Text_;
        /// <summary>What to show. For a text widget this is the text; for the others, "{value}" marks where the value goes.</summary>
        public string Text = "";
        public string Icon = "", Caption = "", Color = "";
        public double Size = 10;
        public bool Bold;
        public string Format = "", Zone = "";      // clock
        public string Target = "";                 // countdown
        public string Url = "", Path = "";         // web
        public string Command = "";                // command
        public int Interval = 300;                 // web / command: seconds between updates
        public int Decimals = -1;                  // web / command: round numbers to this many places (-1 = leave alone)
        public string Click = "";                  // optional: a web address, file or app to open on click

        static string S(object o, string key, int max)
        {
            string s = J.Str(o, key) ?? "";
            return s.Length > max ? s.Substring(0, max) : s;
        }

        /// <summary>From saved settings. Anything missing or odd gets a safe value. Null if it isn't an object.</summary>
        public static CustomDef From(object o)
        {
            if (!(o is IDictionary<string, object>)) return null;
            var d = new CustomDef
            {
                Id = S(o, "id", 40), Name = S(o, "name", 60), Kind = S(o, "kind", 20), Text = S(o, "text", 200),
                Icon = S(o, "icon", 8), Caption = S(o, "caption", 30), Color = S(o, "color", 20),
                Format = S(o, "format", 60), Zone = S(o, "zone", 80), Target = S(o, "target", 40),
                Url = S(o, "url", 2000), Path = S(o, "path", 200), Command = S(o, "command", 2000), Click = S(o, "click", 2000),
                Bold = J.Bool(o, "bold") == true
            };
            d.Size = J.Num(o, "size") ?? 10;
            d.Interval = (int)Math.Max(-1, Math.Min(86400, J.Num(o, "interval") ?? 300));
            d.Decimals = (int)Math.Max(-1, Math.Min(6, J.Num(o, "decimals") ?? -1));
            d.Clean();
            return d;
        }

        /// <summary>Keep every field inside sensible limits.</summary>
        public void Clean()
        {
            Id = new string((Id ?? "").Where(c => char.IsLetterOrDigit(c) && c < 128).ToArray()).ToLowerInvariant();
            if (!Kinds.Contains(Kind)) Kind = Text_;
            Name = (Name ?? "").Trim();
            if (Name.Length == 0) Name = CustomLogic.KindName(Kind);
            Text = Text ?? ""; Icon = (Icon ?? "").Trim(); Caption = (Caption ?? "").Trim(); Color = (Color ?? "").Trim();
            Format = Format ?? ""; Zone = (Zone ?? "").Trim(); Target = (Target ?? "").Trim();
            Url = (Url ?? "").Trim(); Path = (Path ?? "").Trim(); Command = (Command ?? "").Trim(); Click = (Click ?? "").Trim();
            if (double.IsNaN(Size) || Size < 7) Size = 7;
            if (Size > 14) Size = 14;
            if (Interval < MinInterval(Kind)) Interval = MinInterval(Kind);
            if (Interval > 86400) Interval = 86400;
            if (Decimals < -1) Decimals = -1;
            if (Decimals > 6) Decimals = 6;
        }

        /// <summary>The fastest a web / command widget may update (so a typo can't hammer a site).</summary>
        public static int MinInterval(string kind) { return kind == Web ? 30 : 5; }

        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object>
            {
                { "id", Id }, { "name", Name }, { "kind", Kind }, { "text", Text }, { "icon", Icon }, { "caption", Caption },
                { "color", Color }, { "size", Size }, { "bold", Bold }, { "format", Format }, { "zone", Zone }, { "target", Target },
                { "url", Url }, { "path", Path }, { "command", Command }, { "interval", Interval }, { "decimals", Decimals }, { "click", Click }
            };
        }

        public CustomDef Clone() { return (CustomDef)MemberwiseClone(); }

        /// <summary>Did the place the value comes from change (so the old value must not be shown any more)?</summary>
        public bool SameSource(CustomDef o)
        {
            return o != null && Kind == o.Kind && Url == o.Url && Path == o.Path && Command == o.Command
                && Format == o.Format && Zone == o.Zone && Target == o.Target;
        }

        /// <summary>A starting point for a new widget of this kind.</summary>
        public static CustomDef Starter(string kind)
        {
            var d = new CustomDef { Kind = kind, Id = CustomStore.NewId() };
            if (kind == Text_) { d.Name = "My text"; d.Text = "Hello"; }
            else if (kind == Clock) { d.Name = "Clock"; d.Format = "h:mm tt"; }
            else if (kind == Countdown) { d.Name = "Countdown"; d.Target = DateTime.Now.Date.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); d.Text = "{value} to go"; }
            else if (kind == Web) { d.Name = "Web value"; d.Text = "{value}"; d.Interval = 300; }
            else if (kind == Command_) { d.Name = "Command"; d.Text = "{value}"; d.Interval = 60; }
            d.Clean();
            return d;
        }

        /// <summary>What's wrong with it, in plain words; null when it can be saved.</summary>
        public string Problem()
        {
            if (Kind == Text_ && Text.Trim().Length == 0 && Icon.Length == 0) return "Type the text to show.";
            if (Kind == Countdown && CustomLogic.ParseTarget(Target) == null) return "Enter the date to count down to, like 2026-12-25 or 2026-12-25 18:00.";
            if (Kind == Web && !CustomLogic.IsHttpUrl(Url)) return "Enter a web address starting with http:// or https://.";
            if (Kind == Command_ && Command.Length == 0) return "Enter the command to run.";
            if (Kind == Clock && Zone.Length > 0 && CustomLogic.FindZone(Zone) == null) return "No time zone matches “" + Zone + "”. Try a city (Tokyo, London) or leave it empty for your own time.";
            return null;
        }
    }

    /// <summary>The pure parts (no windows, no network), so they can be tested.</summary>
    public static class CustomLogic
    {
        public const int MaxShown = 48;

        public static readonly string[][] Colors =
        {
            new[] { "", "White", "#e8eaed" }, new[] { "dim", "Grey", "#9aa0a6" }, new[] { "blue", "Blue", "#7cc4ff" },
            new[] { "teal", "Teal", "#4fd1c5" }, new[] { "green", "Green", "#7ee787" }, new[] { "yellow", "Yellow", "#f6c344" },
            new[] { "orange", "Orange", "#ff9f43" }, new[] { "red", "Red", "#ff6b6b" }, new[] { "purple", "Purple", "#c4a7ff" }
        };

        public static string KindName(string kind)
        {
            switch (kind)
            {
                case CustomDef.Clock: return "Clock";
                case CustomDef.Countdown: return "Countdown";
                case CustomDef.Web: return "Web value";
                case CustomDef.Command_: return "Command";
                default: return "Text";
            }
        }

        /// <summary>A colour name from the list above, or "#rrggbb"; anything else is white.</summary>
        static readonly Dictionary<string, Brush> Brushes_ = new Dictionary<string, Brush>();

        public static Brush BrushFor(string color)
        {
            color = (color ?? "").Trim().ToLowerInvariant();
            if (color.Length == 0) return Theme.Fg;
            lock (Brushes_)
            {
                Brush b;
                if (Brushes_.TryGetValue(color, out b)) return b;
                b = Theme.Fg;
                var named = Colors.FirstOrDefault(c => c[0] == color);
                if (named != null) b = Theme.B(named[2]);
                else if (color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit))
                {
                    try { b = Theme.B(color); } catch { }
                }
                if (Brushes_.Count < 200) Brushes_[color] = b;
                return b;
            }
        }

        public static bool IsHttpUrl(string url)
        {
            Uri u;
            return !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)
                && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && u.Host.Length > 0;
        }

        /// <summary>Pick one value out of JSON: "bitcoin.usd", "data[0].price", "items.2.name". An empty path means the whole thing.</summary>
        public static string Extract(object json, string path)
        {
            object cur = json;
            foreach (string raw in (path ?? "").Split(new[] { '.', '[', ']', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string step = raw.Trim().Trim('"', '\'');
                if (step.Length == 0) continue;
                var dict = cur as IDictionary<string, object>;
                var list = cur as IList;
                object next;
                int index;
                if (dict != null)
                {
                    if (!dict.TryGetValue(step, out next))
                    {
                        string found = dict.Keys.FirstOrDefault(k => string.Equals(k, step, StringComparison.OrdinalIgnoreCase));
                        if (found == null) return null;
                        next = dict[found];
                    }
                    cur = next;
                }
                else if (list != null && int.TryParse(step, NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
                {
                    if (index < 0) index += list.Count;   // -1 = the last one
                    if (index < 0 || index >= list.Count) return null;
                    cur = list[index];
                }
                else return null;
            }
            if (cur == null) return null;
            if (cur is string) return (string)cur;
            if (cur is bool) return (bool)cur ? "true" : "false";
            if (cur is IDictionary<string, object> || cur is IList)
                return J.Write(cur).Replace("\n", " ");
            return Convert.ToString(cur, CultureInfo.InvariantCulture);
        }

        /// <summary>Round a number (and group its thousands) when asked to; text is left alone.</summary>
        public static string FormatValue(string raw, int decimals)
        {
            if (raw == null || decimals < 0) return raw;
            double n;
            if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out n) || double.IsNaN(n) || double.IsInfinity(n)) return raw;
            return n.ToString("N" + Math.Min(6, decimals), CultureInfo.InvariantCulture);
        }

        /// <summary>The first line that says something, trimmed and cut to a length that fits the taskbar.</summary>
        public static string Shorten(string s, int max = MaxShown)
        {
            if (s == null) return null;
            string line = s.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
            line = new string(line.Where(c => !char.IsControl(c)).ToArray());
            return line.Length <= max ? line : line.Substring(0, Math.Max(1, max - 1)).TrimEnd() + "…";
        }

        /// <summary>Put the value into the text: "{value}" marks the spot; with no mark the value goes after the text.</summary>
        public static string Apply(string template, string value)
        {
            value = value ?? "";
            if (string.IsNullOrWhiteSpace(template)) return value;
            int at = template.IndexOf("{value}", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return (template.TrimEnd() + " " + value).Trim();
            return template.Substring(0, at) + value + template.Substring(at + 7);
        }

        /// <summary>A time zone by its Windows name, or by a word in it ("Tokyo", "London", "Pacific"). Null if none fits.</summary>
        public static TimeZoneInfo FindZone(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return TimeZoneInfo.Local;
            if (text.Equals("UTC", StringComparison.OrdinalIgnoreCase) || text.Equals("GMT", StringComparison.OrdinalIgnoreCase)) return TimeZoneInfo.Utc;
            try { return TimeZoneInfo.FindSystemTimeZoneById(text); } catch { }
            try
            {
                // the best fit first: "Eastern" is "Eastern Standard Time" (New York), not the first zone that merely
                // contains the word ("Eastern Standard Time (Mexico)", which has no daylight saving)
                var all = TimeZoneInfo.GetSystemTimeZones();
                return all.FirstOrDefault(z => z.Id.Equals(text + " Standard Time", StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(z => z.Id.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(z => z.Id.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? all.FirstOrDefault(z => z.DisplayName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            catch { return null; }
        }

        public const string DefaultClock = "h:mm tt";

        /// <summary>The time in a zone, written with a .NET date format ("h:mm tt", "ddd MMM d"…). A bad format falls back to the default.</summary>
        public static string ClockText(string format, string zone, DateTime utcNow)
        {
            var tz = FindZone(zone) ?? TimeZoneInfo.Local;
            DateTime t;
            try { t = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), tz); }
            catch { t = utcNow.ToLocalTime(); }
            string f = string.IsNullOrWhiteSpace(format) ? DefaultClock : format;
            try
            {
                // one letter alone would mean a ready-made .NET format; "%" makes it the plain piece people expect
                return t.ToString(f.Trim().Length == 1 ? "%" + f.Trim() : f, CultureInfo.InvariantCulture);
            }
            catch (FormatException) { return t.ToString(DefaultClock, CultureInfo.InvariantCulture); }
        }

        public static DateTime? ParseTarget(string text)
        {
            DateTime t;
            if (string.IsNullOrWhiteSpace(text)) return null;
            // the form the editor suggests first, then the way this PC writes dates (05/06 is 5 June in the UK), then US
            if (DateTime.TryParseExact(text.Trim(), new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss" },
                                       CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out t)) return t;
            if (DateTime.TryParse(text.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out t)) return t;
            if (DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out t)) return t;
            return null;
        }

        /// <summary>How long until then: "12d", "1d 4h", "5h 12m", "12m", "&lt;1m", or "now" once it has passed.</summary>
        public static string CountdownText(DateTime target, DateTime now)
        {
            TimeSpan left = target - now;
            if (left <= TimeSpan.Zero) return "now";
            if (left.TotalDays >= 2) return (int)Math.Floor(left.TotalDays) + "d";
            if (left.TotalDays >= 1) return left.Hours > 0 ? "1d " + left.Hours + "h" : "1d";
            if (left.TotalHours >= 1) return left.Minutes > 0 ? left.Hours + "h " + left.Minutes + "m" : left.Hours + "h";
            if (left.TotalMinutes >= 1) return left.Minutes + "m";
            return "<1m";
        }

        /// <summary>For the self-test: stand in for the network and for running commands.</summary>
        public static Func<string, string> FetchHook, CommandHook;

        public static string Fetch(string url)
        {
            if (FetchHook != null) return FetchHook(url);
            if (!IsHttpUrl(url)) throw new InvalidOperationException("not a web address");
            return Http.GetString(url.Trim(), 15000, 2000000);   // the value is cut at 2 million characters anyway
        }

        /// <summary>The value at a web address: the piece the path points at when the reply is JSON, else its first line.</summary>
        public static string WebValue(string url, string path)
        {
            string body = Fetch(url) ?? "";
            if (body.Length > 2000000) body = body.Substring(0, 2000000);
            string trimmed = body.TrimStart();
            bool looksJson = trimmed.StartsWith("{") || trimmed.StartsWith("[");
            if (string.IsNullOrWhiteSpace(path) && !looksJson) return Shorten(body, 200);
            object json;
            try { json = J.Parse(body); }
            catch { throw new InvalidOperationException("the reply isn't JSON, so a value path can't be used"); }
            string v = Extract(json, path);
            if (v == null) throw new InvalidOperationException("nothing found at “" + path + "”");
            return Shorten(v, 200);
        }

        /// <summary>Ends cmd.exe and everything it started (a bare Kill leaves the children running).</summary>
        static void KillTree(Process p)
        {
            try
            {
                using (var k = Process.Start(new ProcessStartInfo("taskkill.exe", "/T /F /PID " + p.Id) { UseShellExecute = false, CreateNoWindow = true }))
                    if (k != null) k.WaitForExit(3000);
            }
            catch { }
            try { if (!p.HasExited) p.Kill(); } catch { }
        }

        /// <summary>Run a command (hidden) and return the first line it prints. Gives up after 10 seconds.</summary>
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        /// <summary>A command's output: UTF-8 when it is valid UTF-8 (PowerShell 7, Python, most new tools), else the
        /// console's own code page (cmd's built-ins, Windows PowerShell, older tools).</summary>
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetOEMCP();

        public static string DecodeOutput(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { }
            // the console's code page is Windows' (system locale), not the one the region format (the culture) implies
            try { return Encoding.GetEncoding((int)GetOEMCP()).GetString(bytes); }
            catch { return Encoding.Default.GetString(bytes); }
        }

        public static string RunCommand(string command)
        {
            if (CommandHook != null) return CommandHook(command);
            if (string.IsNullOrWhiteSpace(command)) throw new InvalidOperationException("no command");
            // the whole command inside one pair of quotes, with /s: otherwise cmd drops the first and last quote of a command that
            // starts with a quoted path ("C:\Program Files\x.exe" --a "b") and it fails
            var psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + command + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                // read the bytes as they are (Latin-1 keeps every byte as one char), then decide: UTF-8 if they are valid
                // UTF-8, otherwise the console code page cmd and most tools print in ("café" came out as "cafÚ")
                StandardOutputEncoding = Latin1, WorkingDirectory = Host.AppDir
            };
            using (var p = new Process { StartInfo = psi })
            using (var outputDone = new System.Threading.ManualResetEvent(false))
            {
                var sb = new StringBuilder();
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) { try { outputDone.Set(); } catch (ObjectDisposedException) { } return; }   // end of output
                    if (sb.Length < 4000) lock (sb) sb.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate { };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(10000))
                {
                    KillTree(p);
                    throw new TimeoutException("the command took longer than 10 seconds");
                }
                // let the last output arrive. WaitForExit(ms) doesn't wait for it (only the untimed one does), so wait for
                // the end of output itself; bounded, because a child the command left running keeps the pipe open
                outputDone.WaitOne(2000);
                string text;
                lock (sb) text = sb.ToString();
                string first = text.Split('\n').Select(x => x.Trim(' ', '\t', '\r')).FirstOrDefault(x => x.Length > 0) ?? "";   // only the line shown decides its encoding (not Trim(): it would eat the last byte of "à", 0xA0, read as Latin-1)
                string line = Shorten(DecodeOutput(Latin1.GetBytes(first)), 200);
                if (string.IsNullOrEmpty(line)) throw new InvalidOperationException("the command printed nothing");
                return line;
            }
        }

        /// <summary>The value a widget shows right now. Clock, countdown and text never fail; web and command may throw.</summary>
        public static string ValueOf(CustomDef d, DateTime utcNow)
        {
            switch (d.Kind)
            {
                case CustomDef.Clock: return ClockText(d.Format, d.Zone, utcNow);
                case CustomDef.Countdown:
                    var t = ParseTarget(d.Target);
                    // in UTC, so a daylight-saving change in between doesn't put it an hour off
                    return t == null ? "?" : CountdownText(t.Value.ToUniversalTime(), DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
                case CustomDef.Web: return WebValue(d.Url, d.Path);
                case CustomDef.Command_: return RunCommand(d.Command);
                default: return "";
            }
        }

        /// <summary>The words on the taskbar for a value (null = none yet).</summary>
        public static string Display(CustomDef d, string value, bool failed)
        {
            if (d.Kind == CustomDef.Text_) return Shorten(d.Text) ?? "";
            if (value == null) return failed ? "⚠" : "…";
            return Shorten(Apply(d.Text, FormatValue(value, d.Decimals)));
        }
    }

    /// <summary>Reading and saving the list of custom widgets.</summary>
    public static class CustomStore
    {
        public const int Max = 24;
        static readonly Random Rng = new Random();

        public static string NewId()
        {
            lock (Rng) return "w" + Rng.Next(0x100000, 0xFFFFFF).ToString("x", CultureInfo.InvariantCulture);
        }

        public static List<CustomDef> Load(Config config)
        {
            var list = new List<CustomDef>();
            try
            {
                var seen = new HashSet<string>();
                foreach (object o in J.List(config.Get("settings", "custom", "widgets")))
                {
                    var d = CustomDef.From(o);
                    if (d == null || list.Count >= Max) continue;
                    if (d.Id.Length == 0 || !seen.Add(d.Id)) { d.Id = NewId(); seen.Add(d.Id); }
                    list.Add(d);
                }
            }
            catch (Exception e) { Log.Error("reading custom widgets", e); }
            return list;
        }

        public static void Save(Config config, IEnumerable<CustomDef> defs)
        {
            config.Set("settings", "custom", "widgets", defs.Select(d => (object)d.ToJson()).ToList());
            config.Save();
        }
    }

    public class CustomWidget : Widget
    {
        public CustomDef Def;
        readonly string id;
        readonly object sync = new object();
        string value, error, shownKey;
        bool failed;
        DateTime? updated;
        StackPanel row;

        public CustomWidget(CustomDef def)
        {
            Def = def;
            id = "custom." + def.Id;
        }

        public override string Id { get { return id; } }
        public override string Title { get { return string.IsNullOrWhiteSpace(Def.Name) ? "Custom widget" : Def.Name; } }
        public override string Plugin { get { return id; } }   // a section of its own
        public override int Order { get { return 500; } }
        public override double PanelWidth { get { return 300; } }

        public override double IntervalSeconds
        {
            get
            {
                var d = Def;
                switch (d.Kind)
                {
                    case CustomDef.Clock: return (d.Format ?? "").Contains("s") || (d.Format ?? "").Contains("f") ? 0.5 : 2;
                    case CustomDef.Countdown: return 5;
                    case CustomDef.Web: return Math.Max(CustomDef.MinInterval(CustomDef.Web), d.Interval);
                    case CustomDef.Command_: return Math.Max(CustomDef.MinInterval(CustomDef.Command_), d.Interval);
                    default: return 3600;
                }
            }
        }

        public string Value { get { lock (sync) return value; } }
        public string Error { get { lock (sync) return error; } }
        public string Shown { get { string v; bool f; lock (sync) { v = value; f = failed; } return CustomLogic.Display(Def, v, f); } }

        /// <summary>The definition was edited: forget the old value if it came from somewhere else.</summary>
        public void Apply(CustomDef def)
        {
            lock (sync)
            {
                bool same = def.SameSource(Def);
                Def = def;
                if (!same) { value = null; error = null; failed = false; updated = null; }
            }
            Changed = true;
        }

        /// <summary>Show this value without fetching (the Settings window's preview and "Test").</summary>
        public void SetValue(string v)
        {
            lock (sync) { value = v; failed = false; error = null; updated = DateTime.Now; }
            Changed = true;
        }

        public override void Update()
        {
            var d = Def;
            if (d.Kind == CustomDef.Text_) { Changed = false; return; }
            string v = null, err = null;
            try { v = CustomLogic.ValueOf(d, DateTime.UtcNow); }
            catch (Exception e)
            {
                err = e is System.Net.WebException ? "couldn't reach the web address (" + e.Message + ")" : e.Message;
            }
            lock (sync)
            {
                if (d != Def) return;   // edited meanwhile: this answer is for the old settings (checked under the lock Apply takes)
                bool was = failed; string old = value;
                if (v != null) { value = v; failed = false; error = null; updated = DateTime.Now; }
                else { failed = true; error = err; }   // keep showing the last good value
                Changed = old != value || was != failed;
            }
        }

        public override void ForceRefresh() { }

        protected override FrameworkElement CreateView()
        {
            row = new StackPanel { Orientation = Vertical ? Orientation.Vertical : Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Tag = "custom" };
            shownKey = null;
            Fill();
            return row;
        }

        public override void Refresh() { if (row != null) Fill(); }

        void Fill()
        {
            var d = Def;
            string text = Shown;
            if (Vertical) text = CustomLogic.Shorten(text, 8);
            double size = Vertical ? Math.Min(d.Size, 8) : d.Size;
            string key = string.Join("\u0001", new[] { d.Name, text, d.Icon, d.Caption, d.Color, size.ToString(CultureInfo.InvariantCulture), d.Bold ? "b" : "", Vertical ? "v" : "" });
            if (key == shownKey) return;
            shownKey = key;
            var brush = CustomLogic.BrushFor(d.Color);
            var segs = new List<Seg>();
            if (d.Icon.Length > 0) segs.Add(Seg.S(d.Icon, brush, size + 1, false, true));
            if (text.Length > 0 || d.Icon.Length == 0)
            {
                var seg = Seg.S(text.Length > 0 ? text : "…", brush, size, d.Bold, false, 5);
                if (d.Caption.Length > 0 && !Vertical) seg.Under(d.Caption.ToUpperInvariant());
                segs.Add(seg);
            }
            Seg.Fill(row, segs);
            row.ToolTip = d.Name;
        }

        /// <summary>How a definition would look on the taskbar, without putting it there.</summary>
        public static FrameworkElement Preview(CustomDef def, string sampleValue)
        {
            var w = new CustomWidget(def.Clone());
            if (def.Kind == CustomDef.Clock || def.Kind == CustomDef.Countdown)
            {
                try { w.SetValue(CustomLogic.ValueOf(def, DateTime.UtcNow)); } catch { }
            }
            else if (def.Kind != CustomDef.Text_ && sampleValue != null) w.SetValue(sampleValue);
            return w.View;
        }

        public override void OnClick()
        {
            string target = Def.Click;
            if (target.Length == 0) { Host.TogglePanel(this); return; }
            if (Host.Headless) { LastOpened = target; return; }
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception e) { Log.Error("custom widget: opening its click target", e); }
        }

        /// <summary>Self-test: what a click would have opened.</summary>
        public string LastOpened;

        public override void BuildPanel(PanelBuilder p)
        {
            var d = Def;
            string v; string err; DateTime? at;
            lock (sync) { v = value; err = error; at = updated; }
            p.Line(Title, Lumen.Ink, 13, true);
            p.Line(CustomLogic.KindName(d.Kind) + " widget", Lumen.Muted, 9);
            var big = Lumen.Text(Shown, CustomLogic.BrushFor(d.Color), 16, true);
            big.TextWrapping = TextWrapping.Wrap;
            big.Margin = new Thickness(0, 8, 0, 6);
            p.Add(big);
            var rows = new List<string>();
            if (d.Kind == CustomDef.Clock)
            {
                var tz = CustomLogic.FindZone(d.Zone);
                rows.Add("Time zone"); rows.Add(tz == null ? "?" : d.Zone.Length == 0 ? "Yours" : tz.DisplayName);
            }
            if (d.Kind == CustomDef.Countdown)
            {
                var t = CustomLogic.ParseTarget(d.Target);
                rows.Add("Until"); rows.Add(t == null ? "?" : t.Value.ToString("ddd, MMM d yyyy  h:mm tt", CultureInfo.InvariantCulture));
            }
            if (d.Kind == CustomDef.Web)
            {
                Uri u;
                rows.Add("From"); rows.Add(Uri.TryCreate(d.Url, UriKind.Absolute, out u) ? u.Host : "?");
                if (d.Path.Length > 0) { rows.Add("Value"); rows.Add(d.Path); }
            }
            if (d.Kind == CustomDef.Command_) { rows.Add("Command"); rows.Add(d.Command); }
            if (d.Kind == CustomDef.Web || d.Kind == CustomDef.Command_)
            {
                if (v != null) { rows.Add("Raw value"); rows.Add(v); }
                rows.Add("Updated"); rows.Add(at == null ? "not yet" : at.Value.ToString("h:mm:ss tt", CultureInfo.InvariantCulture));
                rows.Add("Every"); rows.Add(IntervalSeconds >= 120 ? Math.Round(IntervalSeconds / 60) + " min" : IntervalSeconds + " s");
            }
            if (rows.Count > 0) p.Table(rows.ToArray());
            if (err != null) p.Line("Last try failed: " + err, Lumen.Warning, 8.5);
            var edit = Lumen.Link("Edit this widget…", "edit", delegate { var h = Host; h.ClosePanel(false); h.OpenSettings(Id); });
            edit.Margin = new Thickness(0, 12, 0, 0);
            p.Add(edit);
        }

        public override List<MenuEntry> MenuItems()
        {
            return new List<MenuEntry> { MenuEntry.Item("Edit this widget…", delegate { Host.OpenSettings(Id); }) };
        }
    }
}
