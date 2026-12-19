// Small shared pieces: logging, JSON, HTTP, config, theme.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskbarWidgets
{
    // ---- logging ---------------------------------------------------------------------
    public static class Log
    {
        static readonly object Sync = new object();
        static string path;
        const long MaxBytes = 512 * 1024;

        static int writes;

        /// <summary>The log file in use (self-test).</summary>
        public static string CurrentFile { get { lock (Sync) return path; } }

        public static void Init(string file)
        {
            lock (Sync)
            {
                path = file;
                Rotate();
            }
        }

        /// <summary>Over the size limit: keep it as widget.log.old and start a new one. Call inside lock (Sync).</summary>
        static void Rotate()
        {
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    string old = path + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
            }
            catch { }
        }

        public static void Write(string msg)
        {
            lock (Sync)
            {
                if (path == null) return;
                // the app can run for weeks: look at the size now and then, not just at startup
                if (++writes % 200 == 0) Rotate();
                try
                {
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                                             + " " + msg + Environment.NewLine, Encoding.UTF8);
                }
                catch { /* logging must never break the app */ }
            }
        }

        // The same error repeating every frame would flood the log: write each distinct one
        // at most once a minute.
        static readonly Dictionary<string, DateTime> LastError = new Dictionary<string, DateTime>();

        public static void Error(string where, Exception e)
        {
            string key = where + "|" + (e == null ? "" : e.GetType().Name + e.Message);
            lock (Sync)
            {
                DateTime last;
                if (LastError.TryGetValue(key, out last) && (DateTime.UtcNow - last).TotalSeconds < 60) return;
                if (LastError.Count > 200) LastError.Clear();
                LastError[key] = DateTime.UtcNow;
            }
            Write("ERROR in " + where + ": " + (e == null ? "(null)" : e.ToString()));
        }
    }

    // ---- JSON -------------------------------------------------------------------------
    /// <summary>Null-tolerant JSON access. Nothing here throws on missing or mistyped data.</summary>
    public static class J
    {
        public static object Parse(string text)
        {
            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            ser.RecursionLimit = 256;
            return ser.DeserializeObject(text);
        }

        /// <summary>Walk a path of string keys / int indexes; null if anything is missing.</summary>
        public static object Get(object o, params object[] path)
        {
            foreach (object step in path)
            {
                if (o == null) return null;
                if (step is string)
                {
                    var d = o as IDictionary<string, object>;
                    object v;
                    if (d == null || !d.TryGetValue((string)step, out v)) return null;
                    o = v;
                }
                else if (step is int)
                {
                    var l = o as IList;
                    int i = (int)step;
                    if (l == null || i < 0 || i >= l.Count) return null;
                    o = l[i];
                }
                else return null;
            }
            return o;
        }

        public static double? ToNum(object v)
        {
            try
            {
                if (v == null || v is bool) return null;
                if (v is double) { double d = (double)v; return double.IsNaN(d) || double.IsInfinity(d) ? (double?)null : d; }
                if (v is int || v is long || v is decimal || v is float || v is short || v is uint || v is ulong)
                    return Convert.ToDouble(v, CultureInfo.InvariantCulture);
                var s = v as string;
                double r;
                if (s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out r)
                    && !double.IsNaN(r) && !double.IsInfinity(r)) return r;
            }
            catch { }
            return null;
        }

        public static double? Num(object o, params object[] path) { return ToNum(Get(o, path)); }

        public static string Str(object o, params object[] path)
        {
            object v = Get(o, path);
            if (v == null) return null;
            var s = v as string;
            if (s != null) return s;
            if (v is IDictionary<string, object> || v is IList) return null;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        static readonly object[] Empty = new object[0];

        /// <summary>Never null: an empty list when the path is missing or not a list.</summary>
        public static IList List(object o, params object[] path)
        {
            return (Get(o, path) as IList) ?? Empty;
        }

        public static bool? Bool(object o, params object[] path)
        {
            object v = Get(o, path);
            return v is bool ? (bool)v : (bool?)null;
        }

        // -- writer (indented, for a config file a person can read) --
        public static string Write(object o)
        {
            var sb = new StringBuilder();
            WriteValue(sb, o, 0);
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, object v, int depth)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is string) { WriteString(sb, (string)v); return; }
            var dict = v as IDictionary<string, object>;
            if (dict != null)
            {
                if (dict.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int i = 0;
                foreach (var kv in dict)
                {
                    sb.Append(' ', (depth + 1) * 2);
                    WriteString(sb, kv.Key);
                    sb.Append(": ");
                    WriteValue(sb, kv.Value, depth + 1);
                    if (++i < dict.Count) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', depth * 2).Append('}');
                return;
            }
            var list = v as IList;
            if (list != null)
            {
                sb.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    WriteValue(sb, list[i], depth + 1);
                }
                sb.Append(']');
                return;
            }
            double? n = ToNum(v);
            if (n == null) { sb.Append("null"); return; }
            if (n.Value == Math.Floor(n.Value) && Math.Abs(n.Value) < 1e15)
                sb.Append(((long)n.Value).ToString(CultureInfo.InvariantCulture));
            else sb.Append(n.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // ---- HTTP -------------------------------------------------------------------------
    public static class Http
    {
        public const string UserAgent = "TaskbarWidgets/2.0 (personal desktop widget)";

        public static void Init()
        {
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; } catch { } }
            ServicePointManager.DefaultConnectionLimit = 12;
            ServicePointManager.Expect100Continue = false;
        }

        /// <summary>The text encoding a reply says it uses ("text/plain; charset=windows-1252"); UTF-8 when it doesn't
        /// say, or names one Windows doesn't know. (JSON is always UTF-8; a plain-text page may not be.)</summary>
        public static Encoding CharsetOf(string contentType)
        {
            var m = System.Text.RegularExpressions.Regex.Match(contentType ?? "", @"charset\s*=\s*""?([A-Za-z0-9_.:-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (!m.Success || (contentType ?? "").IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) return Encoding.UTF8;   // JSON is UTF-8 by definition, whatever the header claims
            try { return Encoding.GetEncoding(m.Groups[1].Value.ToLowerInvariant()); } catch { return Encoding.UTF8; }   // invariant: on a Turkish PC "ISO" would become "ıso"
        }

        public static string GetString(string url, int timeoutMs, int maxChars = 50000000)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Accept = "application/geo+json, application/json";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            // gzip only: some servers send zlib-wrapped "deflate", which .NET cannot read
            req.AutomaticDecompression = DecompressionMethods.GZip;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, CharsetOf(resp.ContentType)))
                {
                    // not ReadToEnd: a stream that never ends (a radio stream, a huge file, a slow drip) would fill memory and
                    // keep the widget busy for ever. Cut at maxChars (generous for the app's own feeds, tight for a custom web widget
                    // that may be pointed at anything) or after a generous total time.
                    var sb = new StringBuilder();
                    var buf = new char[65536];
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    long deadlineMs = Math.Max(30000L, timeoutMs * 3L);
                    int n;
                    while (sb.Length < maxChars && clock.ElapsedMilliseconds < deadlineMs && (n = reader.Read(buf, 0, buf.Length)) > 0) sb.Append(buf, 0, n);
                    return sb.ToString();
                }
            }
            catch (WebException e)
            {
                // an error reply (503 and the like) holds one of the few connections to that site until it is closed;
                // left to the garbage collector, a site that keeps failing can block every later request to it
                if (e.Response != null) try { e.Response.Close(); } catch { }
                throw;
            }
        }

        public static object GetJson(string url, int timeoutMs = 20000) { return J.Parse(GetString(url, timeoutMs)); }

        public static string Enc(string s) { return Uri.EscapeDataString(s ?? ""); }
        public static string Num(double d, string fmt = "0.####") { return d.ToString(fmt, CultureInfo.InvariantCulture); }
    }

    // ---- config ------------------------------------------------------------------------
    /// <summary>config.json. Three parts:
    /// "profiles": named layouts (which widgets are on, where they sit, their order);
    /// "machines": which profile each PC uses, plus the few settings that only work on that PC (see <see cref="PerPc"/>);
    /// "settings": everything else, per plugin, shared by every PC.
    /// Callers still just say Get("layout", …) / Get("settings", …): "layout" means this PC's profile.
    /// The file may be shared between PCs (a synced folder), so saving merges with what is on disk instead of
    /// overwriting what another PC wrote. All access goes through one lock, so widgets may use it from
    /// background threads.</summary>
    public class Config
    {
        /// <summary>Plugins whose settings belong to one PC: Canvas keeps its link encrypted by Windows for that PC; Discord's
        /// keybinds are set in each PC's own Discord, and its mute state is that PC's.</summary>
        public static readonly HashSet<string> PerPc = new HashSet<string> { "canvas", "discord" };
        public const int MaxProfileName = 30;

        readonly object sync = new object();
        readonly string path;
        Dictionary<string, object> data = new Dictionary<string, object>();
        public bool ReadOnly;
        // config.json was busy, empty or unreadable at startup, so this run started with defaults. If it reads fine later
        // (a sync finished), saving would write those defaults over it: Save refuses then. If it is still broken, saving
        // goes ahead (the broken file was kept as config.json.bad).
        bool unreadAtStart, toldReadable;
        /// <summary>Raised once (on the saving thread) when config.json, unreadable at startup, reads fine again. The app
        /// restarts then, to load the real settings; until it does, nothing is saved.</summary>
        public event Action ReadableAgain;
        /// <summary>This PC's name.</summary>
        public readonly string Machine;
        /// <summary>The file was in an older shape (or this PC is new to it) and should be saved once.</summary>
        public bool Migrated { get; private set; }

        string active;
        // this PC's own profile was in the file when it was read. If not (a new PC, or another PC's out-of-date copy
        // of the file replaced it), this run never refreshes this PC's backups: they may hold the layout that was lost.
        bool foundMine;
        bool mergeDropped;   // the last merge removed another PC's profile or entry
        // for merging with another PC's changes when saving
        readonly Dictionary<string, string> baseline = new Dictionary<string, string>();   // shared settings as last read / written
        readonly Dictionary<string, string> renamed = new Dictionary<string, string>();    // old profile name -> new, since the last save
        readonly HashSet<string> deleted = new HashSet<string>(), created = new HashSet<string>();

        public Config(string file, string machine = null)
        {
            path = file;
            Machine = string.IsNullOrWhiteSpace(machine) ? SafeMachineName() : machine.Trim();
            Load();
        }

        // ---- backups (all named config.json.*, kept beside it and never committed) ----
        public const int DailyBackupsKept = 3, BeforeBackupsKept = 5;

        string SafeMachine { get { return new string(Machine.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == '.' ? '_' : ch).ToArray()); } }

        /// <summary>This PC's last good copy: the file as this PC last saved it with its own layout in it.</summary>
        public string BackupPath { get { return path + "." + SafeMachine + ".bak"; } }

        /// <summary>This PC's copy for one day (one per day, the last few days kept).</summary>
        public string DailyBackupPath(DateTime day) { return path + "." + SafeMachine + "." + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".bak"; }

        /// <summary>The file as it was just before a save that converted an old-format file or removed another PC's layout.</summary>
        public string BeforeBackupPath(DateTime at) { return path + ".before-" + at.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture) + ".bak"; }

        /// <summary>Keep the newest few files matching pattern in the config's folder (names sort by date).</summary>
        void Prune(string pattern, int keep)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            foreach (var f in Directory.GetFiles(dir, pattern).OrderByDescending(x => x, StringComparer.Ordinal).Skip(keep))
                try { File.Delete(f); } catch { }
        }

        /// <summary>After a good save: refresh this PC's last good copy and today's copy.</summary>
        string lastBackedUp;

        void BackUpMine(string text)
        {
            try
            {
                // nothing changed since the last copy (a save with the same settings): leave the files alone, since
                // OneDrive uploads every file that is written
                if (text == lastBackedUp && File.Exists(BackupPath) && File.Exists(DailyBackupPath(DateTime.Now))) return;
                File.WriteAllText(BackupPath, text, new UTF8Encoding(false));
                File.WriteAllText(DailyBackupPath(DateTime.Now), text, new UTF8Encoding(false));
                lastBackedUp = text;   // only once both are written: a half-written copy (disk full) is written again next time
                Prune(Path.GetFileName(path) + "." + SafeMachine + ".????-??-??.bak", DailyBackupsKept);
            }
            catch (Exception e) { Log.Error("backing up config", e); }
        }

        /// <summary>Where a save is written before it replaces config.json. One per PC: both PCs saving into the same
        /// synced folder must never pick up each other's half-done file.</summary>
        public string TmpPath
        {
            get
            {
                string m = new string(Machine.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
                return path + "." + m + ".tmp";
            }
        }

        static string SafeMachineName()
        {
            try { string n = Environment.MachineName; return string.IsNullOrWhiteSpace(n) ? "This PC" : n; }
            catch { return "This PC"; }
        }

        static Dictionary<string, object> Dict(object o) { return o as Dictionary<string, object>; }

        static Dictionary<string, object> Child(Dictionary<string, object> parent, string key)
        {
            object v;
            var d = parent.TryGetValue(key, out v) ? Dict(v) : null;
            if (d == null) { d = new Dictionary<string, object>(); parent[key] = d; }
            return d;
        }

        static Dictionary<string, object> Copy(Dictionary<string, object> d)
        {
            try { return Dict(J.Parse(J.Write(d ?? new Dictionary<string, object>()))) ?? new Dictionary<string, object>(); }
            catch { return new Dictionary<string, object>(); }
        }

        /// <summary>A layout copied for another PC: which widgets are on and their order, but not where the sections sat.
        /// Those spots (and monitor names) belong to the other PC's screens; left out, each section is placed afresh,
        /// around this PC's app icons.</summary>
        public static Dictionary<string, object> WithoutPlaces(Dictionary<string, object> layout)
        {
            foreach (var kv in layout)
            {
                var entry = Dict(kv.Value);
                if (entry == null || !kv.Key.StartsWith("section:", StringComparison.Ordinal)) continue;
                foreach (string k in new[] { "x", "y", "auto", "autoy", "monitor" }) entry.Remove(k);
            }
            return layout;
        }

        const string EmptyMessage = "config.json is empty";
        int busySkips;

        static Dictionary<string, object> ReadFile(string file)
        {
            if (file == null || !File.Exists(file)) return null;
            string text = File.ReadAllText(file, Encoding.UTF8);
            if (text.Trim().Length == 0) throw new FormatException(EmptyMessage);   // a sync part-way through, usually
            var d = Dict(J.Parse(text));
            if (d == null) throw new FormatException("config root is not an object");
            return d;
        }

        void Load()
        {
            Dictionary<string, object> loaded = null;
            // a save cut short at the worst moment (Windows had already set the old config.json aside) leaves only
            // this PC's finished copy: use it
            try
            {
                if (path != null && !File.Exists(path) && File.Exists(TmpPath) && ReadFile(TmpPath) != null)
                {
                    File.Move(TmpPath, path);
                    Log.Write("config.json was missing: put back this PC's last save");
                }
            }
            catch (Exception e) { Log.Error("recovering config from the last save", e); }
            // a sync client or virus scanner can hold the file for a moment: that is not a broken config, so retry first
            for (int attempt = 0; ; attempt++)
            {
                try { loaded = ReadFile(path); break; }
                catch (IOException e)
                {
                    if (attempt < 4) { System.Threading.Thread.Sleep(250); continue; }
                    Log.Error("reading config (file busy; starting with defaults and not saving until a restart reads it)", e);
                    unreadAtStart = true;
                    loaded = null;
                    break;
                }
                catch (Exception e)
                {
                    // half-written by a sync that is still running looks just like a broken file: wait a moment first
                    if (attempt < 4) { System.Threading.Thread.Sleep(250); continue; }
                    Log.Error("reading config (starting with defaults; the bad file is kept as config.json.bad)", e);
                    try { File.Copy(path, path + ".bad", true); } catch { }
                    unreadAtStart = true;
                    loaded = null;
                    break;
                }
            }
            data = loaded ?? new Dictionary<string, object>();
            Child(data, "settings");
            var profiles = Child(data, "profiles");
            foreach (string k in profiles.Keys.ToList())
            {
                if (Dict(profiles[k]) == null || k.Trim().Length == 0) profiles.Remove(k);
                else Child(Dict(profiles[k]), "layout");
            }
            var machines = Child(data, "machines");
            foreach (string k in machines.Keys.ToList()) if (Dict(machines[k]) == null) machines.Remove(k);

            // the old shape: one "layout" for everyone. It becomes the first profile.
            object legacyObj;
            var legacy = data.TryGetValue("layout", out legacyObj) ? Dict(legacyObj) : null;
            bool hadLegacyKey = data.ContainsKey("layout");
            data.Remove("layout");

            var me = Child(machines, Machine);
            active = me.ContainsKey("profile") ? me["profile"] as string : null;
            foundMine = active != null && profiles.ContainsKey(active);
            if (active == null || !profiles.ContainsKey(active))
            {
                // a PC this file hasn't seen: it gets a profile of its own, starting as a copy of what there was
                string name = UniqueName(profiles, Machine);
                var layout = legacy != null ? legacy : profiles.Count > 0 ? WithoutPlaces(Copy(Child(Dict(profiles.Values.First()), "layout"))) : new Dictionary<string, object>();
                profiles[name] = new Dictionary<string, object> { { "layout", layout } };
                me["profile"] = name;
                active = name;
                created.Add(name);
                Migrated = loaded != null;
            }
            else if (hadLegacyKey) Migrated = true;

            // settings that only work on the PC that made them move under that PC
            var shared = Dict(data["settings"]);
            // Discord's keybinds: a PC that hasn't any yet starts from another PC's (most use the same keys), as before
            // they were kept per PC. Not Canvas: its link is encrypted for the PC that saved it.
            if (!shared.ContainsKey("discord") && !Child(me, "settings").ContainsKey("discord"))
                foreach (var other in machines.Where(kv => kv.Key != Machine).Select(kv => Dict(kv.Value)))
                {
                    var theirs = other != null && other.ContainsKey("settings") ? Dict(other["settings"]) : null;
                    if (theirs == null || !theirs.ContainsKey("discord") || Dict(theirs["discord"]) == null) continue;
                    var copy = Copy(Dict(theirs["discord"]));
                    copy.Remove("muted"); copy.Remove("deafened");   // that PC's state right now, not this one's
                    Child(me, "settings")["discord"] = copy;
                    break;
                }
            foreach (string plugin in PerPc)
            {
                object v;
                if (!shared.TryGetValue(plugin, out v)) continue;
                var mine = Child(me, "settings");
                if (!mine.ContainsKey(plugin) && Dict(v) != null) mine[plugin] = v;
                shared.Remove(plugin);
                Migrated = loaded != null;
            }
            Snapshot();
        }

        void Snapshot()
        {
            layoutBaseProfile = SnapshotInto(baseline, layoutBase);
        }

        /// <summary>What is about to be on disk: shared settings and the active profile's layout, as text. Returns the profile.</summary>
        string SnapshotInto(Dictionary<string, string> settings, Dictionary<string, string> layout)
        {
            settings.Clear();
            foreach (var kv in Dict(data["settings"])) settings[kv.Key] = J.Write(kv.Value);
            layout.Clear();
            if (active != null) foreach (var kv in Child(Child(ProfilesDict, active), "layout")) layout[kv.Key] = J.Write(kv.Value);
            return active;
        }

        // the profile in use, as last read / written: another PC using the same profile may have moved things since
        readonly Dictionary<string, string> layoutBase = new Dictionary<string, string>();
        string layoutBaseProfile;

        /// <summary>Two PCs on one profile: take the other PC's version of every layout entry this PC hasn't changed.</summary>
        void MergeActiveLayout(Dictionary<string, object> theirProfiles)
        {
            if (active == null || layoutBaseProfile != active) return;
            // the other PC may still have it under the name it had before a rename made here
            string theirKey = theirProfiles.ContainsKey(active) ? active : renamed.Where(kv => kv.Value == active && theirProfiles.ContainsKey(kv.Key)).Select(kv => kv.Key).FirstOrDefault();
            if (theirKey == null) return;
            var theirsP = Dict(theirProfiles[theirKey]);
            var theirs = theirsP != null && theirsP.ContainsKey("layout") ? Dict(theirsP["layout"]) : null;
            if (theirs == null) return;
            var mine = Child(Child(ProfilesDict, active), "layout");
            foreach (string k in mine.Keys.Concat(theirs.Keys).Distinct().ToList())
            {
                string was;
                bool known = layoutBase.TryGetValue(k, out was);
                string now = mine.ContainsKey(k) ? J.Write(mine[k]) : null;
                bool untouched = known ? now == was : (now == null || now == "{}");   // an entry only created by reading it (no value in it) isn't an edit
                if (!untouched) continue;
                if (theirs.ContainsKey(k)) mine[k] = theirs[k]; else mine.Remove(k);
            }
        }

        static string UniqueName(Dictionary<string, object> profiles, string want)
        {
            string name = CleanName(want) ?? "Profile";
            if (!profiles.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase))) return name;
            for (int i = 2; ; i++)
            {
                string n = name + " " + i;
                if (!profiles.Keys.Any(k => string.Equals(k, n, StringComparison.OrdinalIgnoreCase))) return n;
            }
        }

        /// <summary>A profile name tidied up; null if nothing usable is left.</summary>
        public static string CleanName(string name)
        {
            string n = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (n.Length > MaxProfileName) n = n.Substring(0, MaxProfileName).Trim();
            return n.Length == 0 ? null : n;
        }

        Dictionary<string, object> ProfilesDict { get { return Child(data, "profiles"); } }
        Dictionary<string, object> MachinesDict { get { return Child(data, "machines"); } }

        Dictionary<string, object> Group(string group, string name)
        {
            Dictionary<string, object> g;
            if (group == "layout") g = Child(Child(ProfilesDict, active), "layout");
            else if (group == "settings" && PerPc.Contains(name)) g = Child(Child(MachinesDict, Machine), "settings");
            else g = Child(data, group);
            return Child(g, name);
        }

        public object Get(string group, string name, string key)
        {
            lock (sync) { object v; return Group(group, name).TryGetValue(key, out v) ? v : null; }
        }

        public void Set(string group, string name, string key, object value)
        {
            lock (sync) { Group(group, name)[key] = value; }
        }

        public double? GetNum(string group, string name, string key) { return J.ToNum(Get(group, name, key)); }
        public string GetStr(string group, string name, string key) { return Get(group, name, key) as string; }

        public bool GetBool(string group, string name, string key, bool fallback)
        {
            object v = Get(group, name, key);
            return v is bool ? (bool)v : fallback;
        }

        // ---- profiles ---------------------------------------------------------------------
        /// <summary>The profile this PC uses.</summary>
        public string Profile { get { lock (sync) return active; } }

        public List<string> Profiles { get { lock (sync) return ProfilesDict.Keys.ToList(); } }

        /// <summary>The PCs that use a profile (this one included).</summary>
        public List<string> PcsUsing(string profile)
        {
            lock (sync)
                return MachinesDict.Where(kv => Dict(kv.Value) != null && (Dict(kv.Value).ContainsKey("profile") ? Dict(kv.Value)["profile"] as string : null) == profile)
                                   .Select(kv => kv.Key).ToList();
        }

        /// <summary>Use another profile on this PC. False if there is no such profile.</summary>
        public bool SwitchProfile(string name)
        {
            lock (sync)
            {
                if (name == null || !ProfilesDict.ContainsKey(name)) return false;
                active = name;
                Child(MachinesDict, Machine)["profile"] = name;
                // this PC's copy of the new profile, as it is right now, is the baseline: at the next save whatever the other
                // PC has changed since it was read is taken (anything edited here after the switch is kept). Without it the
                // save would write this possibly older copy over the other PC's latest layout.
                layoutBase.Clear();
                foreach (var kv in Child(Child(ProfilesDict, name), "layout")) layoutBase[kv.Key] = J.Write(kv.Value);
                layoutBaseProfile = name;
                return true;
            }
        }

        /// <summary>Make a profile as a copy of another (the one in use when none is given). Returns the name it
        /// got (tidied, and numbered if taken), or null when the name is empty. This PC keeps using its current one.</summary>
        public string NewProfile(string name, string copyFrom = null)
        {
            lock (sync)
            {
                if (CleanName(name) == null) return null;
                string n = UniqueName(ProfilesDict, name);
                string from = copyFrom != null && ProfilesDict.ContainsKey(copyFrom) ? copyFrom : active;
                ProfilesDict[n] = new Dictionary<string, object> { { "layout", Copy(Child(Child(ProfilesDict, from), "layout")) } };
                created.Add(n);
                deleted.Remove(n);
                return n;
            }
        }

        /// <summary>False if the old one doesn't exist, or the new name is empty or taken.</summary>
        public bool RenameProfile(string oldName, string newName)
        {
            lock (sync)
            {
                string n = CleanName(newName);
                if (n == null || oldName == null || !ProfilesDict.ContainsKey(oldName)) return false;
                if (n == oldName) return true;
                if (ProfilesDict.Keys.Any(k => k != oldName && string.Equals(k, n, StringComparison.OrdinalIgnoreCase))) return false;
                // rebuilt in order, so the list doesn't shuffle
                var rebuilt = new Dictionary<string, object>();
                foreach (var kv in ProfilesDict) rebuilt[kv.Key == oldName ? n : kv.Key] = kv.Value;
                data["profiles"] = rebuilt;
                foreach (var m in MachinesDict.Values.Select(Dict))
                    if (m != null && m.ContainsKey("profile") && m["profile"] as string == oldName) m["profile"] = n;
                if (active == oldName) { active = n; if (layoutBaseProfile == oldName) layoutBaseProfile = n; }
                // remember it for the merge: another PC may still be saved under the old name
                foreach (string k in renamed.Keys.ToList()) if (renamed[k] == oldName) renamed[k] = n;
                if (created.Remove(oldName))
                {
                    created.Add(n);
                    if (inFlightCreated.Contains(oldName)) renamed[oldName] = n;   // a save is writing it under the old name right now
                }
                else renamed[oldName] = n;
                return true;
            }
        }

        /// <summary>False for the profile in use here, one another PC uses, or one that doesn't exist.</summary>
        public bool DeleteProfile(string name)
        {
            lock (sync)
            {
                if (name == null || name == active || !ProfilesDict.ContainsKey(name) || PcsUsing(name).Count > 0) return false;
                ProfilesDict.Remove(name);
                if (!created.Remove(name) || inFlightCreated.Contains(name)) deleted.Add(name);   // (being written right now: delete it there too)
                foreach (string k in renamed.Keys.ToList()) if (renamed[k] == name) { renamed.Remove(k); deleted.Add(k); }
                return true;
            }
        }

        // ---- saving -----------------------------------------------------------------------
        /// <summary>Bring in what another PC saved since we last read the file: its profiles, its own entry, and any
        /// shared settings we haven't touched ourselves. What this PC changed always wins.</summary>
        void MergeFrom(Dictionary<string, object> disk)
        {
            FollowRename(disk);
            var theirProfiles = disk.ContainsKey("profiles") ? Dict(disk["profiles"]) : null;
            if (theirProfiles != null)
            {
                MergeActiveLayout(theirProfiles);
                var mine = ProfilesDict;
                foreach (var kv in theirProfiles)
                {
                    if (kv.Key == active || deleted.Contains(kv.Key) || renamed.ContainsKey(kv.Key) || Dict(kv.Value) == null) continue;
                    if (created.Contains(kv.Key)) continue;
                    mine[kv.Key] = kv.Value;
                }
                // gone from the file and not something we just made: another PC deleted it
                foreach (string k in mine.Keys.ToList())
                    if (k != active && !theirProfiles.ContainsKey(k) && !created.Contains(k) && !renamed.ContainsValue(k)) { mine.Remove(k); mergeDropped = true; }
            }
            var theirMachines = disk.ContainsKey("machines") ? Dict(disk["machines"]) : null;
            if (theirMachines != null)
            {
                var mine = MachinesDict;
                foreach (string k in mine.Keys.ToList()) if (k != Machine && !theirMachines.ContainsKey(k)) { mine.Remove(k); mergeDropped = true; }
                foreach (var kv in theirMachines)
                {
                    var entry = Dict(kv.Value);
                    if (kv.Key == Machine || entry == null) continue;
                    string p = entry.ContainsKey("profile") ? entry["profile"] as string : null;
                    if (p != null && renamed.ContainsKey(p)) entry["profile"] = renamed[p];
                    mine[kv.Key] = entry;
                }
                // a profile deleted here that another PC switched to meanwhile: keep it, or that PC loses its layout
                var profilesNow = ProfilesDict;
                foreach (var entry in mine.Where(kv => kv.Key != Machine).Select(kv => Dict(kv.Value)))
                {
                    string p = entry != null && entry.ContainsKey("profile") ? entry["profile"] as string : null;
                    if (p == null || profilesNow.ContainsKey(p) || theirProfiles == null || !theirProfiles.ContainsKey(p) || Dict(theirProfiles[p]) == null) continue;
                    profilesNow[p] = theirProfiles[p];
                    deleted.Remove(p);
                    Log.Write("profile \"" + p + "\" kept: another PC is using it");
                }
            }
            var theirSettings = disk.ContainsKey("settings") ? Dict(disk["settings"]) : null;
            if (theirSettings != null)
            {
                var mine = Dict(data["settings"]);
                foreach (var kv in theirSettings)
                {
                    if (PerPc.Contains(kv.Key)) continue;
                    string was;
                    bool known = baseline.TryGetValue(kv.Key, out was);
                    bool empty = mine.ContainsKey(kv.Key) && Dict(mine[kv.Key]) != null && Dict(mine[kv.Key]).Count == 0;
                    bool untouched = !mine.ContainsKey(kv.Key) ? !known : known ? J.Write(mine[kv.Key]) == was : empty;
                    if (untouched) mine[kv.Key] = kv.Value;
                }
            }
        }

        /// <summary>Another PC renamed the profile this PC is using, while this PC was running: take the new name
        /// (keeping this PC's own layout), instead of bringing the old name back next to a stale copy.</summary>
        void FollowRename(Dictionary<string, object> disk)
        {
            var theirMachines = disk.ContainsKey("machines") ? Dict(disk["machines"]) : null;
            var meThere = theirMachines != null && theirMachines.ContainsKey(Machine) ? Dict(theirMachines[Machine]) : null;
            string theirName = meThere != null && meThere.ContainsKey("profile") ? meThere["profile"] as string : null;
            var theirProfiles = disk.ContainsKey("profiles") ? Dict(disk["profiles"]) : null;
            if (theirName == null || theirName == active || theirProfiles == null || theirProfiles.ContainsKey(active)
                || !theirProfiles.ContainsKey(theirName) || created.Contains(active) || renamed.ContainsValue(active)) return;
            var rebuilt = new Dictionary<string, object>();
            foreach (var kv in ProfilesDict)
            {
                if (kv.Key == theirName) continue;
                rebuilt[kv.Key == active ? theirName : kv.Key] = kv.Value;
            }
            data["profiles"] = rebuilt;
            foreach (var m in MachinesDict.Values.Select(Dict))
                if (m != null && m.ContainsKey("profile") && m["profile"] as string == active) m["profile"] = theirName;
            Log.Write("this PC's profile was renamed on another PC: now \"" + theirName + "\"");
            string oldActive = active;
            active = theirName;
            if (layoutBaseProfile == oldActive) layoutBaseProfile = theirName;   // the same layout under its new name: keep merging it
        }

        int saveQueued;

        /// <summary>Save half a second from now, on a pool thread (several requests in a row become one save). For saves
        /// made on the UI thread while you use the bar: reading, merging and replacing config.json in the OneDrive
        /// folder usually takes ~10 ms, but up to about a second when OneDrive or antivirus holds the file.
        /// The save at exit stays a direct Save().</summary>
        public void SaveSoon()
        {
            if (ReadOnly || path == null) return;
            if (System.Threading.Interlocked.Exchange(ref saveQueued, 1) == 1) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                System.Threading.Thread.Sleep(500);
                System.Threading.Interlocked.Exchange(ref saveQueued, 0);
                Save();
            });
        }

        /// <summary>Did the last save reach the disk? (Settings says so when it didn't, rather than "saved".)</summary>
        /// Per thread: a background save finishing meanwhile mustn't change what the UI thread's own save reported.
        public bool LastSaveOk { get { return !lastSaveFailed; } }
        [ThreadStatic] static bool lastSaveFailed;

        /// <summary>One save at a time. The config lock (sync) is held only while merging and turning the settings into
        /// text, not while reading and replacing the file: in the OneDrive folder that can take a second when the file
        /// is held, and every widget (and the bar's layout, on the UI thread) reads settings through sync.</summary>
        readonly object saveLock = new object();
        /// <summary>New profiles a save is writing at this moment (under sync): renamed or deleted meanwhile, they must be
        /// recorded as renamed / deleted, or the file's copy would come back at the next merge.</summary>
        HashSet<string> inFlightCreated = new HashSet<string>();

        public void Save() { Save(false); }

        /// <summary>The save at quit, restart or sign-out: nothing runs after it to try again, so when the file stays
        /// held or empty it is written anyway (as the app did before the retry), rather than dropped.</summary>
        public void SaveFinal() { Save(true); }

        void Save(bool final)
        {
            if (ReadOnly || path == null) return;
            lock (saveLock)
            {
                lastSaveFailed = true;
                try
                {
                    Dictionary<string, object> disk = null;
                    bool busy = false, transient = false, broken = false, formatFail = false;
                    // OneDrive or antivirus may hold the file, or a sync may have it empty for a moment: look again a few
                    // times. Writing without having seen what the other PC saved would replace its changes with our older view.
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        busy = false; transient = false; broken = false; formatFail = false; disk = null;
                        try { disk = ReadFile(path); busySkips = 0; break; }
                        catch (IOException) { busy = true; transient = true; }
                        catch (FormatException) { transient = busySkips < 10; broken = !transient; formatFail = true; }
                        catch (ArgumentException) { transient = busySkips < 10; broken = !transient; formatFail = true; }   // what the JSON reader throws for text cut off part-way   // half-synced or empty: look again; if it stays that way it is overwritten, after a copy is kept
                        catch { /* broken right now (kept as config.json.bad at startup): write ours */ }
                        if (!transient) break;
                        System.Threading.Thread.Sleep(150);
                    }
                    // a cut-off file that is still cut off at quit (or at a start that couldn't read it) is written over: keep a copy
                    if (transient && formatFail && (final || unreadAtStart)) broken = true;
                    if (transient && !unreadAtStart && !final)
                    {
                        // still held or empty: don't write blind. Try again in a moment (a few times; the next change saves too)
                        if (busySkips++ < 10) { Log.Write("config not saved yet: config.json is busy; trying again"); SaveSoon(); }
                        else Log.Write("config not saved: config.json stayed busy; the next change saves it");
                        return;
                    }
                    busySkips = 0;
                    string text, savedProfile;
                    var savedSettings = new Dictionary<string, string>();
                    var savedLayout = new Dictionary<string, string>();
                    List<KeyValuePair<string, string>> savedRenames;
                    string[] savedDeleted, savedCreated;
                    bool risky, backUpMine, dropped;
                    string preMerge = null;
                    lock (sync)
                    {
                        if (busy && unreadAtStart) return;   // busy again: no backup was made of it, so don't write over it
                        if (unreadAtStart && disk != null)
                        {
                            // it reads fine now, but this run started from defaults: writing would replace the real settings
                            Log.Write("config not saved: it couldn't be read at startup and is readable now" + (ReadableAgain != null ? "; restarting to load it" : ""));
                            if (!toldReadable && ReadableAgain != null) { toldReadable = true; try { ReadableAgain(); } catch (Exception e) { Log.Error("config readable again", e); } }
                            return;
                        }
                        mergeDropped = false;
                        preMerge = disk != null ? J.Write(data) : null;   // what this PC knew before the file's version was merged in
                        if (disk != null) MergeFrom(disk);
                        // an old build's file (a single "layout"), or another PC's layout about to go: keep the file as it is now
                        risky = broken || (disk != null && (disk.ContainsKey("layout") || mergeDropped));
                        dropped = disk != null && mergeDropped;
                        // a save that drops another PC's profile must not also overwrite this PC's last good copy with the post-drop text
                        backUpMine = foundMine && !dropped && Child(Child(ProfilesDict, active), "layout").Count > 0;   // never let an empty layout become the "last good" copy
                        text = J.Write(data);
                        // what this file will hold; it becomes "what's on disk" only once the file is really written
                        savedProfile = SnapshotInto(savedSettings, savedLayout);
                        savedRenames = renamed.ToList(); savedDeleted = deleted.ToArray(); savedCreated = created.ToArray();
                        inFlightCreated = new HashSet<string>(savedCreated);
                    }
                    if (risky)
                    {
                        try
                        {
                            string before = BeforeBackupPath(DateTime.Now);
                            // when something is being dropped, what this PC knew has it and the file no longer does: keep that
                            if (dropped && preMerge != null && !disk.ContainsKey("layout")) File.WriteAllText(before, preMerge, new UTF8Encoding(false));
                            else File.Copy(path, before, true);
                            Prune(Path.GetFileName(path) + ".before-*.bak", BeforeBackupsKept);
                            Log.Write("config: kept a copy as " + Path.GetFileName(before) + " before saving (it was an old-format file, or another PC's layout was gone from it)");
                        }
                        catch (Exception e) { Log.Error("backing up config before a save", e); }
                    }
                    string tmp = TmpPath;
                    File.WriteAllText(tmp, text, new UTF8Encoding(false));
                    ReplaceWithRetry(tmp, path);
                    if (backUpMine) BackUpMine(text);
                    lock (sync)
                    {
                        baseline.Clear(); foreach (var kv in savedSettings) baseline[kv.Key] = kv.Value;
                        layoutBase.Clear(); foreach (var kv in savedLayout) layoutBase[kv.Key] = kv.Value;
                        layoutBaseProfile = savedProfile;
                        // only what this file carried: a rename / delete made while it was being written waits for the next save
                        foreach (var kv in savedRenames) { string now; if (renamed.TryGetValue(kv.Key, out now) && now == kv.Value) renamed.Remove(kv.Key); }
                        foreach (string d in savedDeleted) deleted.Remove(d);
                        foreach (string c in savedCreated) created.Remove(c);
                        unreadAtStart = false;   // what is on disk is ours from here on
                        Migrated = false;
                    }
                    lastSaveFailed = false;
                }
                catch (Exception e) { Log.Error("saving config", e); }
                finally { lock (sync) inFlightCreated = new HashSet<string>(); }
            }
        }

        /// <summary>Put tmp in place of path. OneDrive, antivirus or the indexer often hold config.json open
        /// for a moment ("Unable to remove the file to be replaced"), so try a few times before giving up;
        /// a failed save at exit would otherwise lose every change since the last good one.</summary>
        public static void ReplaceWithRetry(string tmp, string path)
        {
            const int tries = 6;
            for (int i = 1; ; i++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                    return;
                }
                catch (IOException)
                {
                    if (i >= tries) throw;
                    System.Threading.Thread.Sleep(50 * i);
                }
                catch (UnauthorizedAccessException)
                {
                    if (i >= tries) throw;
                    System.Threading.Thread.Sleep(50 * i);
                }
            }
        }
    }

    // ---- theme -------------------------------------------------------------------------
    public static class Theme
    {
        public static readonly Brush Fg = B("#e8eaed"), Dim = B("#9aa0a6"), Accent = B("#7cc4ff"), Sea = B("#4fd1c5"),
            Warn = B("#f6c344"), Danger = B("#ff6b6b"), Good = B("#7ee787"), Green = B("#1DB954"),
            PanelBg = B("#1b1d23"), PanelBg2 = B("#23262e"), PanelBorder = B("#3a3f4b"),
            Taskbar = B("#1c1c1c"), MenuBorder = B("#333333"), Divider = B("#55585f"),
            TrendUp = B("#ff5c5c"), TrendDown = B("#5ca8ff"),   // temperature trend arrows: red up, blue down
            Hit = B("#01000000"),        // invisible, but solid enough to take clicks
            Hover = B("#0DFFFFFF"),      // section hover: white at 5%
            MenuHover = B("#26FFFFFF");  // menu row hover: white at 15%

        public static readonly FontFamily Font = new FontFamily("Segoe UI");
        public static readonly FontFamily Emoji = new FontFamily("Segoe UI Emoji, Segoe UI Symbol, Segoe UI");

        public static Brush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        /// <summary>Point size to WPF units.</summary>
        public static double Pt(double pt) { return pt * 96.0 / 72.0; }

        public static TextBlock Text(string s, Brush color, double pt = 10, bool bold = false, bool emoji = false)
        {
            return new TextBlock
            {
                Text = s ?? "",
                Foreground = color ?? Fg,
                FontSize = Pt(pt),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                FontFamily = emoji ? Emoji : Font,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static void Crisp(DependencyObject root)
        {
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
        }
    }

    /// <summary>One run of text on the taskbar.</summary>
    public class Seg
    {
        public string Text; public Brush Color; public double Pt = 10; public bool Bold, Emoji; public double Gap = 6;
        /// <summary>Optional small label drawn under the text (like the system section's CPU / RAM).</summary>
        public string Caption;
        /// <summary>Optional: keep the text at least as wide as this, so the item doesn't change width.</summary>
        public string Widest;

        /// <summary>Optional: draw this instead of text (made fresh each time the row is filled).</summary>
        public Func<FrameworkElement> Make;

        /// <summary>A drawn element (an icon) in place of text.</summary>
        public static Seg Draw(Func<FrameworkElement> make, double gap = 6) { return new Seg { Make = make, Text = "", Gap = gap }; }

        /// <summary>For drawn pieces with a caption: its size and colour.</summary>
        public double CaptionPt = 6.5;
        public Brush CaptionColor;

        /// <summary>This run with a small caption under it.</summary>
        public Seg Under(string caption, string widest = null) { Caption = caption; Widest = widest; return this; }

        public static Seg S(string text, Brush color, double pt = 10, bool bold = false, bool emoji = false, double gap = 6)
        {
            return new Seg { Text = text, Color = color, Pt = pt, Bold = bold, Emoji = emoji, Gap = gap };
        }

        /// <summary>A value with a small dim caption under it, centred: the same look everywhere on the bar.</summary>
        public static StackPanel Stack(TextBlock value, string caption)
        {
            value.TextAlignment = TextAlignment.Center;
            value.HorizontalAlignment = HorizontalAlignment.Center;
            var cap = Theme.Text(caption, Theme.Dim, 6.5, true);
            cap.HorizontalAlignment = HorizontalAlignment.Center;
            cap.Margin = new Thickness(0, -2, 0, 0);
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(value);
            stack.Children.Add(cap);
            return stack;
        }

        /// <summary>Replace a horizontal panel's contents with these runs.</summary>
        public static void Fill(StackPanel panel, IList<Seg> segs)
        {
            panel.Children.Clear();
            bool down = panel.Orientation == Orientation.Vertical;   // a side taskbar: one under the other, centred
            for (int i = 0; i < segs.Count; i++)
            {
                var sg = segs[i];
                if (sg == null) continue;
                FrameworkElement el;
                if (sg.Make != null)
                {
                    FrameworkElement made = null;
                    try { made = sg.Make(); } catch (Exception e) { Log.Error("drawing an icon", e); }
                    if (made != null)
                    {
                        made.VerticalAlignment = VerticalAlignment.Center;
                        FrameworkElement put = made;
                        if (sg.Caption != null)
                        {
                            // drawing with a small label under it (e.g. the sun icon over its time)
                            made.HorizontalAlignment = HorizontalAlignment.Center;
                            var cap = Theme.Text(sg.Caption, sg.CaptionColor ?? Theme.Dim, sg.CaptionPt, true);
                            cap.HorizontalAlignment = HorizontalAlignment.Center;
                            cap.Margin = new Thickness(0, -1, 0, 0);
                            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                            st.Children.Add(made);
                            st.Children.Add(cap);
                            put = st;
                        }
                        if (down) { put.HorizontalAlignment = HorizontalAlignment.Center; if (i > 0) put.Margin = new Thickness(0, 2, 0, 0); }
                        else if (i > 0) put.Margin = new Thickness(sg.Gap, 0, 0, 0);
                        panel.Children.Add(put);
                    }
                    continue;
                }
                var t = Theme.Text(sg.Text, sg.Color, sg.Pt, sg.Bold, sg.Emoji);
                if (!string.IsNullOrEmpty(sg.Widest))
                {
                    var probe = Theme.Text(sg.Widest, sg.Color, sg.Pt, sg.Bold, sg.Emoji);
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    t.MinWidth = Math.Ceiling(probe.DesiredSize.Width);
                    t.TextAlignment = TextAlignment.Center;
                }
                if (sg.Caption != null) el = Stack(t, sg.Caption);
                else el = t;
                if (down) { el.HorizontalAlignment = HorizontalAlignment.Center; if (i > 0) el.Margin = new Thickness(0, 1, 0, 0); }
                else if (i > 0) el.Margin = new Thickness(sg.Gap, 0, 0, 0);
                panel.Children.Add(el);
            }
        }
    }
}
