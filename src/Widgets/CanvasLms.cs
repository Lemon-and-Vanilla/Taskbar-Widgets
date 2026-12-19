// Canvas (the learning management system) section: what's due, on the taskbar; overdue / today /
// this week / later and current grades in the pop-up.
//
// Connects with a personal access token you create in Canvas (Account -> Settings -> New access
// token). The token is stored encrypted for your Windows account (DPAPI), is only ever sent to your
// school's Canvas address (in a request header, never in a URL), and is never written to the log.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace TaskbarWidgets.Widgets
{
    public enum DueBucket { Done, Overdue, Today, Week, Later }

    public class CanvasItem
    {
        public string Title = "", Course = "", Url, Type = "", Uid;
        public DateTime? Due;            // local time
        public bool Submitted, Missing, Excused, Graded, MarkedDone;
        public double? Points;
        public bool IsDone { get { return Submitted || Excused || Graded || MarkedDone; } }
    }

    public class CanvasGrade { public string Course = ""; public double? Score; public string Letter; }

    /// <summary>One finished fetch. Never changed once published.</summary>
    public class CanvasState
    {
        public List<CanvasItem> Items = new List<CanvasItem>();
        public List<CanvasGrade> Grades = new List<CanvasGrade>();
        public string Error;          // shown in the pop-up; null when all went well
        public bool Stale;            // Error is only "this is the last good reading": the data itself was read fine
        public bool AuthFailed;       // the token / feed link was refused: needs setting up again
        public bool FeedMode;         // from the calendar feed: due dates only (no submissions, no grades)
        public int Hidden;            // feed mode: how many you've marked done
        public int Refusals;          // feed mode: fetches in a row the link was refused (one can be an outage page)
        public DateTime Time = DateTime.Now;
    }

    /// <summary>Pure logic, kept apart so it can be tested without an account.</summary>
    public static class CanvasLogic
    {
        /// <summary>Has the calendar link really been reset? Only once Canvas refused it on two fetches in a row
        /// (a couple of minutes apart): a single 403 / 404 is often an outage page.</summary>
        public static bool FeedGoneForGood(int refusalsInARow) { return refusalsInARow >= 2; }

        static readonly HashSet<string> DueTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "assignment", "quiz", "discussion_topic", "sub_assignment" };

        /// <summary>"https://canvas.example.edu/courses" -> "canvas.example.edu". Null if it isn't a plausible web address.</summary>
        public static string NormalizeDomain(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string d = input.Trim().ToLowerInvariant();
            if (d.StartsWith("https://")) d = d.Substring(8);
            else if (d.StartsWith("http://")) d = d.Substring(7);
            int cut = d.IndexOfAny(new[] { '/', '?', '#' });
            if (cut >= 0) d = d.Substring(0, cut);
            d = d.TrimEnd('.');
            if (d.Length < 4 || d.Length > 253 || !d.Contains(".")) return null;
            if (!Regex.IsMatch(d, @"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$")) return null;
            return d;
        }

        /// <summary>A link that is safe to open: an https address on your Canvas site (relative links are
        /// completed). Anything pointing elsewhere gives null.</summary>
        public static string SafeUrl(string urlOrPath, string domain)
        {
            if (string.IsNullOrWhiteSpace(urlOrPath) || domain == null) return null;
            string u = urlOrPath.Trim();
            if (u.StartsWith("/") && !u.StartsWith("//")) u = "https://" + domain + u;
            Uri uri;
            if (!Uri.TryCreate(u, UriKind.Absolute, out uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, domain, StringComparison.OrdinalIgnoreCase)) return null;
            return uri.AbsoluteUri;
        }

        /// <summary>The "next page" address from Canvas's Link header, only if it stays on the same site.</summary>
        public static string NextPage(string linkHeader, string domain)
        {
            if (string.IsNullOrEmpty(linkHeader)) return null;
            foreach (string part in linkHeader.Split(','))
            {
                var m = Regex.Match(part, @"<([^>]+)>\s*;\s*rel=""?next""?", RegexOptions.IgnoreCase);
                if (m.Success) return SafeUrl(m.Groups[1].Value, domain);
            }
            return null;
        }

        public static DateTime? ParseTime(string s)
        {
            DateTimeOffset t;
            if (string.IsNullOrEmpty(s) || !DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out t)) return null;
            return t.LocalDateTime;
        }

        /// <summary>Turn planner items into assignments with due dates (notes, events etc. are left out).</summary>
        public static List<CanvasItem> ParsePlanner(IEnumerable<object> items, IDictionary<string, string> courseNames, string domain)
        {
            var list = new List<CanvasItem>();
            var seen = new HashSet<string>();
            foreach (object it in items ?? new object[0])
            {
                string type = J.Str(it, "plannable_type") ?? "";
                if (!DueTypes.Contains(type)) continue;
                string id = type + ":" + (J.Str(it, "plannable_id") ?? J.Str(it, "plannable", "id") ?? "");
                if (!seen.Add(id)) continue;   // the same item listed twice (paging overlap)
                var c = new CanvasItem
                {
                    Type = type,
                    Title = (J.Str(it, "plannable", "title") ?? J.Str(it, "plannable", "name") ?? "Untitled").Trim(),
                    Due = ParseTime(J.Str(it, "plannable", "due_at") ?? J.Str(it, "plannable_date")),
                    Url = SafeUrl(J.Str(it, "html_url"), domain),
                    Points = J.Num(it, "plannable", "points_possible")
                };
                string courseId = J.Str(it, "course_id");
                string name;
                c.Course = courseId != null && courseNames != null && courseNames.TryGetValue(courseId, out name) ? name : (J.Str(it, "context_name") ?? "");
                object subs = J.Get(it, "submissions");   // an object, or false when there is nothing to submit
                c.Submitted = J.Bool(subs, "submitted") == true;
                c.Missing = J.Bool(subs, "missing") == true;
                c.Excused = J.Bool(subs, "excused") == true;
                c.Graded = J.Bool(subs, "graded") == true;
                c.MarkedDone = J.Bool(it, "planner_override", "marked_complete") == true;
                if (c.Due == null) continue;
                list.Add(c);
            }
            return list.OrderBy(x => x.Due).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>A Canvas calendar feed link, cleaned up ("webcal://" works too). Null if it isn't one.</summary>
        public static string NormalizeFeedUrl(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string u = input.Trim().Trim('"', '\'', '<', '>');
            if (u.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) u = "https://" + u.Substring(9);
            Uri uri;
            if (!Uri.TryCreate(u, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
            if (NormalizeDomain(uri.Host) == null) return null;
            if (!Regex.IsMatch(uri.AbsolutePath, @"^/feeds/calendars/[A-Za-z0-9_\-]+\.ics$")) return null;
            return "https://" + uri.Host.ToLowerInvariant() + uri.AbsolutePath;
        }

        static string IcsUnescape(string v)
        {
            if (v == null) return "";
            var sb = new StringBuilder(v.Length);
            for (int i = 0; i < v.Length; i++)
            {
                char ch = v[i];
                if (ch == '\\' && i + 1 < v.Length)
                {
                    char n = v[++i];
                    sb.Append(n == 'n' || n == 'N' ? '\n' : n);   // \, \; \\ -> the character itself
                }
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>A due time from the feed. UTC ("...Z") is converted to local time; a date with no time
        /// means "end of that day".</summary>
        public static DateTime? ParseIcsTime(string value, bool dateOnly)
        {
            if (string.IsNullOrEmpty(value)) return null;
            DateTime t;
            string v = value.Trim();
            if (dateOnly || v.Length == 8)
            {
                if (DateTime.TryParseExact(v.Substring(0, Math.Min(8, v.Length)), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                    return t.Date.AddHours(23).AddMinutes(59);
                return null;
            }
            if (v.EndsWith("Z") && DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                                                          DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                return DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
            if (DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                return t;   // "floating" / zone-named time: taken as local
            return null;
        }

        /// <summary>Assignments from a Canvas calendar feed (.ics). Class meetings and other events are left out.</summary>
        public static List<CanvasItem> ParseIcs(string text, string domain)
        {
            var list = new List<CanvasItem>();
            if (string.IsNullOrEmpty(text)) return list;
            // unfold: a line starting with a space or tab continues the previous one
            string unfolded = Regex.Replace(text, @"\r?\n[ \t]", "");
            var seen = new HashSet<string>();
            Dictionary<string, KeyValuePair<string, string>> ev = null;   // name -> (params, value)
            foreach (string raw in Regex.Split(unfolded, @"\r?\n"))
            {
                string line = raw.TrimEnd('\r');
                if (line == "BEGIN:VEVENT") { ev = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase); continue; }
                if (line == "END:VEVENT")
                {
                    if (ev != null)
                    {
                        var item = FromEvent(ev, domain);
                        if (item != null && seen.Add(item.Uid)) list.Add(item);
                    }
                    ev = null;
                    continue;
                }
                if (ev == null) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string head = line.Substring(0, colon), value = line.Substring(colon + 1);
                int semi = head.IndexOf(';');
                string name = semi < 0 ? head : head.Substring(0, semi), prms = semi < 0 ? "" : head.Substring(semi + 1);
                if (!ev.ContainsKey(name)) ev[name] = new KeyValuePair<string, string>(prms, value);
            }
            return list.OrderBy(x => x.Due).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static CanvasItem FromEvent(Dictionary<string, KeyValuePair<string, string>> ev, string domain)
        {
            KeyValuePair<string, string> uid, sum, start, url;
            if (!ev.TryGetValue("UID", out uid)) return null;
            string id = uid.Value.Trim();
            // Canvas: "event-assignment-123" (and sub-assignments); class meetings are "event-calendar-event-..."
            if (id.IndexOf("assignment", StringComparison.OrdinalIgnoreCase) < 0 || id.IndexOf("calendar-event", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            if (!ev.TryGetValue("DTSTART", out start)) return null;
            var due = ParseIcsTime(start.Value, start.Key.IndexOf("VALUE=DATE", StringComparison.OrdinalIgnoreCase) >= 0
                                                && start.Key.IndexOf("DATE-TIME", StringComparison.OrdinalIgnoreCase) < 0);
            if (due == null) return null;
            string title = ev.TryGetValue("SUMMARY", out sum) ? IcsUnescape(sum.Value).Trim() : "";
            string course = "";
            var m = Regex.Match(title, @"^(.*?)\s*\[([^\]]+)\]\s*$");   // "Problem set 9 [MATH-151-503]"
            if (m.Success) { title = m.Groups[1].Value.Trim(); course = ShortCourse(m.Groups[2].Value, null); }
            return new CanvasItem
            {
                Uid = id, Type = "assignment", Title = title.Length > 0 ? title : "Untitled", Course = course, Due = due,
                Url = ev.TryGetValue("URL", out url) ? SafeUrl(IcsUnescape(url.Value), domain) : null
            };
        }

        /// <summary>Items still to do. A calendar feed can't say what's been handed in, so one whose due time has just
        /// passed is dropped at once (the next fetch would drop it anyway) instead of showing as "late" for a while.</summary>
        public static List<CanvasItem> OpenItems(CanvasState s, DateTime now)
        {
            return s.Items.Where(i => Bucket(i, now) != DueBucket.Done && !(s.FeedMode && i.Due != null && i.Due.Value < now)).ToList();
        }

        public static DueBucket Bucket(CanvasItem c, DateTime now)
        {
            if (c.IsDone) return DueBucket.Done;
            if (c.Due == null) return DueBucket.Later;
            DateTime due = c.Due.Value;
            if (due < now) return DueBucket.Overdue;
            if (due.Date == now.Date) return DueBucket.Today;
            if (due < now.AddDays(7)) return DueBucket.Week;
            return DueBucket.Later;
        }

        /// <summary>"Today 11:59 PM", "Tomorrow 9:00 AM", "Fri 11:59 PM", "Nov 28", "2 days late".</summary>
        public static string DueText(DateTime due, DateTime now)
        {
            string time = due.ToString("h:mm tt", CultureInfo.InvariantCulture);
            if (due < now)
            {
                var late = now - due;
                if (late.TotalHours < 1) return "due " + Math.Max(1, (int)late.TotalMinutes) + " min ago";
                if (late.TotalHours < 24) return (int)late.TotalHours + " h late";
                int days = (int)late.TotalDays;
                return days + (days == 1 ? " day late" : " days late");
            }
            if (due.Date == now.Date) return "Today " + time;
            if (due.Date == now.Date.AddDays(1)) return "Tomorrow " + time;
            if (due < now.AddDays(7)) return due.ToString("ddd", CultureInfo.InvariantCulture) + " " + time;
            return due.ToString("MMM d", CultureInfo.InvariantCulture);
        }

        /// <summary>Short course label: "CHEM 101" from "CHEM-101-501" style codes; the name otherwise.</summary>
        public static string ShortCourse(string code, string name)
        {
            string s = !string.IsNullOrWhiteSpace(code) ? code.Trim() : (name ?? "").Trim();
            var m = Regex.Match(s, @"^([A-Za-z]{2,5})[\s_-]*(\d{3,4})");
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant() + " " + m.Groups[2].Value;
            return s.Length > 18 ? s.Substring(0, 17).TrimEnd() + "…" : s;
        }
    }

    /// <summary>The access token, encrypted for this Windows user. Never logged.</summary>
    public static class CanvasToken
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TaskbarWidgets.Canvas.v1");

        public static string Protect(string token)
        {
            byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(enc);
        }

        /// <summary>Null if missing or it can't be decrypted (e.g. config copied from another account).</summary>
        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return null; }
        }
    }

    public class CanvasSource
    {
        const int RefreshSeconds = 600, RetrySeconds = 120;
        static readonly Dictionary<Host, CanvasSource> Sources = new Dictionary<Host, CanvasSource>();

        public static CanvasSource For(Host host)
        {
            lock (Sources)
            {
                CanvasSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new CanvasSource(host.Config); Sources[host] = s; }
                return s;
            }
        }

        readonly Config cfg;
        readonly object fetchLock = new object();
        volatile CanvasState state;
        long freshUntilTicks;
        volatile bool testMode;

        public CanvasSource(Config config) { cfg = config; }

        public CanvasState State { get { return state; } }
        public string Domain { get { return cfg.GetStr("settings", "canvas", "domain"); } }
        public string UserName { get { return cfg.GetStr("settings", "canvas", "user"); } }
        public bool FeedMode { get { return cfg.GetStr("settings", "canvas", "mode") == "feed"; } }
        public bool Configured
        {
            get
            {
                if (FeedMode) return cfg.GetStr("settings", "canvas", "feed") != null;
                return Domain != null && cfg.GetStr("settings", "canvas", "token") != null;
            }
        }
        string Token { get { return CanvasToken.Unprotect(cfg.GetStr("settings", "canvas", "token")); } }
        string FeedUrl { get { return CanvasToken.Unprotect(cfg.GetStr("settings", "canvas", "feed")); } }

        // ---- assignments you've marked done (feed mode: the feed can't say what's submitted) ----
        List<string> HiddenList()
        {
            var l = cfg.Get("settings", "canvas", "done") as System.Collections.IList;
            return l == null ? new List<string>() : l.Cast<object>().Select(x => x as string).Where(x => x != null).ToList();
        }

        public bool IsHidden(string uid) { return uid != null && HiddenList().Contains(uid); }
        public int HiddenCount { get { return HiddenList().Count; } }

        public void Hide(string uid)
        {
            if (uid == null) return;
            var l = HiddenList();
            if (!l.Contains(uid)) l.Add(uid);
            if (l.Count > 500) l.RemoveRange(0, l.Count - 500);   // keep the list small
            cfg.Set("settings", "canvas", "done", l.Cast<object>().ToList());
            cfg.SaveSoon();
            ApplyHidden();
        }

        public void UnhideAll()
        {
            cfg.Set("settings", "canvas", "done", new List<object>());
            cfg.SaveSoon();
            ApplyHidden();
        }

        /// <summary>Re-mark the current data after the hidden list changed (no refetch needed).</summary>
        void ApplyHidden() { MarkHidden(state); }

        void MarkHidden(CanvasState cur)
        {
            if (cur == null || !cur.FeedMode) return;
            var hidden = HiddenList();
            foreach (var i in cur.Items) i.MarkedDone = i.Uid != null && hidden.Contains(i.Uid);
            cur.Hidden = cur.Items.Count(i => i.MarkedDone);
        }

        public void SetTestState(CanvasState s, string domain)
        {
            testMode = true;
            state = s;
            if (domain != null) cfg.Set("settings", "canvas", "domain", domain);
            cfg.Set("settings", "canvas", "token", s == null ? null : "test");
        }

        public void Invalidate() { Interlocked.Exchange(ref freshUntilTicks, 0); }

        public bool EnsureFresh()
        {
            if (testMode || !Configured) return false;
            if (state != null && Host.Mono() < Interlocked.Read(ref freshUntilTicks)) return false;
            if (!Monitor.TryEnter(fetchLock)) return false;
            try
            {
                var prev = state;
                var s = Fetch(prev);
                MarkHidden(s);   // with the hidden list as it is now: an item hidden while this downloaded stays hidden
                state = s;
                int wait = s.Error == null ? RefreshSeconds : (s.AuthFailed ? int.MaxValue / 2 : RetrySeconds);
                Interlocked.Exchange(ref freshUntilTicks, Host.Mono() + Math.Min((long)wait, 86400L * 365) * TimeSpan.TicksPerSecond);
                return true;
            }
            finally { Monitor.Exit(fetchLock); }
        }

        // ---- talking to Canvas ----------------------------------------------------------------------
        /// <summary>Always https; the self-test points it at a local stand-in (http://localhost) instead of a real school.</summary>
        internal static string ApiScheme = "https://";

        public class AuthException : Exception { public AuthException() : base("Canvas refused the access token") { } }

        /// <summary>GET with the token in the Authorization header, following Canvas's paging (same site
        /// only, at most <paramref name="maxPages"/> pages). Returns every item from every page.</summary>
        static List<object> GetAll(string domain, string token, string pathAndQuery, int maxPages = 5)
        {
            var all = new List<object>();
            string url = ApiScheme + domain + pathAndQuery;
            for (int page = 0; page < maxPages && url != null; page++)
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = Http.UserAgent;
                req.Accept = "application/json";
                req.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
                req.Timeout = req.ReadWriteTimeout = 20000;
                req.AllowAutoRedirect = false;   // never carry the token to another site
                req.AutomaticDecompression = DecompressionMethods.GZip;
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        if ((int)resp.StatusCode >= 300) throw new WebException("Canvas replied " + (int)resp.StatusCode + " (moved?)");
                        object body = J.Parse(reader.ReadToEnd());
                        var list = body as System.Collections.IList;
                        if (list != null) foreach (object o in list) all.Add(o);
                        else all.Add(body);
                        url = CanvasLogic.NextPage(resp.Headers["Link"], domain);
                    }
                }
                catch (WebException e)
                {
                    var r = e.Response as HttpWebResponse;
                    if (r == null && e.Message.StartsWith("Canvas")) throw;   // one of ours (a redirect): keep its words
                    HttpStatusCode? code = r != null ? r.StatusCode : (HttpStatusCode?)null;
                    string desc = r != null ? r.StatusDescription : null;
                    if (r != null) r.Close();   // an unclosed error reply holds one of the two connections to this host
                    if (code == HttpStatusCode.Unauthorized) throw new AuthException();
                    throw new WebException("Canvas: " + (code != null ? (int)code.Value + " " + desc : e.Status.ToString()));   // no URL / token in the message
                }
            }
            return all;
        }

        /// <summary>Check an address + token; returns the account's name. Throws AuthException or WebException.</summary>
        public static string Check(string domain, string token)
        {
            var me = GetAll(domain, token, "/api/v1/users/self", 1).FirstOrDefault();
            return J.Str(me, "name") ?? J.Str(me, "short_name") ?? "your account";
        }

        public void Connect(string domain, string token, string userName)
        {
            cfg.Set("settings", "canvas", "mode", "token");
            cfg.Set("settings", "canvas", "feed", null);
            cfg.Set("settings", "canvas", "domain", domain);
            cfg.Set("settings", "canvas", "token", CanvasToken.Protect(token));
            cfg.Set("settings", "canvas", "user", userName);
            cfg.SaveSoon();
            state = null;
            Invalidate();
            Log.Write("canvas: connected to " + domain);
        }

        /// <summary>Feed mode: a calendar feed link instead of an access token.</summary>
        public void ConnectFeed(string feedUrl)
        {
            var uri = new Uri(feedUrl);
            cfg.Set("settings", "canvas", "mode", "feed");
            cfg.Set("settings", "canvas", "feed", CanvasToken.Protect(feedUrl));
            cfg.Set("settings", "canvas", "domain", uri.Host);
            cfg.Set("settings", "canvas", "token", null);
            cfg.Set("settings", "canvas", "user", null);
            cfg.SaveSoon();
            state = null;
            Invalidate();
            Log.Write("canvas: connected to the calendar feed on " + uri.Host);
        }

        public void Disconnect()
        {
            cfg.Set("settings", "canvas", "mode", null);
            cfg.Set("settings", "canvas", "feed", null);
            cfg.Set("settings", "canvas", "token", null);
            cfg.Set("settings", "canvas", "user", null);
            cfg.SaveSoon();
            state = null;
            Invalidate();
            Log.Write("canvas: disconnected");
        }

        public class FeedRefusedException : Exception { public FeedRefusedException() : base("Canvas refused the calendar link") { } }

        /// <summary>Download a calendar feed. Redirects are followed only on the same site; at most 5 MB.
        /// Error messages never contain the link (it holds a secret).</summary>
        public static string GetFeed(string feedUrl)
        {
            string url = feedUrl;
            string host = new Uri(feedUrl).Host;
            for (int hop = 0; hop < 4; hop++)
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = Http.UserAgent;
                req.Accept = "text/calendar, */*";
                req.Timeout = req.ReadWriteTimeout = 20000;
                req.AllowAutoRedirect = false;
                req.AutomaticDecompression = DecompressionMethods.GZip;
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        int code = (int)resp.StatusCode;
                        if (code >= 300 && code < 400)
                        {
                            string next = CanvasLogic.SafeUrl(resp.Headers["Location"], host);
                            if (next == null) throw new WebException("Canvas: the calendar link redirects somewhere else");
                            url = next;
                            continue;
                        }
                        using (var stream = resp.GetResponseStream())
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            // up to 5 million characters, read in small pieces (not one 10 MB block every fetch)
                            var sb = new StringBuilder();
                            var piece = new char[64 * 1024];
                            int n;
                            while (sb.Length < 5 * 1024 * 1024 && (n = reader.Read(piece, 0, piece.Length)) > 0) sb.Append(piece, 0, n);
                            string text = sb.ToString();
                            if (text.IndexOf("BEGIN:VCALENDAR", StringComparison.Ordinal) < 0) throw new WebException("Canvas: that link didn't return a calendar");
                            return text;
                        }
                    }
                }
                catch (WebException e)
                {
                    var r = e.Response as HttpWebResponse;
                    int code = r != null ? (int)r.StatusCode : 0;
                    string desc = r != null ? r.StatusDescription : null;
                    if (r != null) r.Close();   // an unclosed error reply holds one of the two connections to this host
                    if (code == 400 || code == 401 || code == 403 || code == 404 || code == 410) throw new FeedRefusedException();
                    if (r == null && e.Message.StartsWith("Canvas:")) throw;
                    throw new WebException("Canvas: " + (code != 0 ? code + " " + desc : e.Status.ToString()));
                }
            }
            throw new WebException("Canvas: too many redirects");
        }

        /// <summary>Upcoming assignments in a feed (setup check). Throws FeedRefusedException / WebException.</summary>
        public static int CheckFeed(string feedUrl)
        {
            var host = new Uri(feedUrl).Host;
            return CanvasLogic.ParseIcs(GetFeed(feedUrl), host).Count(i => i.Due >= DateTime.Now);
        }

        CanvasState FetchFeed(CanvasState prev)
        {
            var s = new CanvasState { FeedMode = true };
            string feed = FeedUrl;
            if (feed == null) { s.AuthFailed = true; s.Error = "The saved calendar link couldn't be read. Set up Canvas again."; return s; }
            try
            {
                DateTime now = DateTime.Now;
                var hidden = HiddenList();
                // the feed can't say what's submitted: past-due items are dropped rather than shown as late
                s.Items = CanvasLogic.ParseIcs(GetFeed(feed), Domain)
                    .Where(i => i.Due >= now && i.Due <= now.AddDays(21)).ToList();
                foreach (var i in s.Items) i.MarkedDone = hidden.Contains(i.Uid);
                s.Hidden = s.Items.Count(i => i.MarkedDone);
            }
            catch (FeedRefusedException)
            {
                int inARow = (prev != null ? prev.Refusals : 0) + 1;
                Log.Write("canvas: the calendar link was refused (" + inARow + " in a row)");
                if (!CanvasLogic.FeedGoneForGood(inARow))
                {
                    // one "not found" / "forbidden" can be a maintenance page or a firewall hiccup: look again soon
                    if (prev != null && !prev.AuthFailed && HoldsRealData(prev))
                    {
                        prev.Refusals = inARow;
                        prev.Stale = true; prev.Error = "Canvas didn't accept the calendar link just now; trying again soon. Showing data from " + prev.Time.ToString("h:mm tt", CultureInfo.InvariantCulture) + ".";
                        return prev;
                    }
                    s.Refusals = inARow;
                    s.Error = "Canvas didn't accept the calendar link just now. Trying again in a couple of minutes.";
                    return s;
                }
                s.Refusals = inARow;
                s.AuthFailed = true;
                s.Error = "Canvas says the calendar link isn't valid any more (it may have been reset). Set up Canvas again with the current link.";
            }
            catch (Exception e)
            {
                Log.Error("canvas: calendar feed", e);
                if (prev != null && !prev.AuthFailed && HoldsRealData(prev))
                {
                    prev.Refusals = 0;   // refusals only count when they come one after another
                    prev.Stale = true; prev.Error = "Couldn't reach Canvas just now; showing data from " + prev.Time.ToString("h:mm tt", CultureInfo.InvariantCulture) + ".";
                    return prev;
                }
                s.Error = "Couldn't reach Canvas. Retrying in a couple of minutes.";
            }
            return s;
        }

        /// <summary>Is this the result of a fetch that worked (possibly with a "showing data from…" note), as opposed to one that
        /// failed and has nothing in it? Only the first is worth showing again when the next fetch fails too.</summary>
        static bool HoldsRealData(CanvasState prev) { return prev.Error == null || prev.Stale; }

        CanvasState Fetch(CanvasState prev)
        {
            if (FeedMode) return FetchFeed(prev);
            string domain = Domain, token = Token;
            var s = new CanvasState();
            if (domain == null || token == null)
            {
                s.AuthFailed = true;
                s.Error = "The saved access token couldn't be read. Set up Canvas again.";
                return s;
            }
            try
            {
                var courses = new Dictionary<string, string>();
                foreach (object c in GetAll(domain, token, "/api/v1/courses?enrollment_state=active&per_page=100"))
                {
                    string id = J.Str(c, "id");
                    if (id != null) courses[id] = CanvasLogic.ShortCourse(J.Str(c, "course_code"), J.Str(c, "name"));
                }
                DateTime now = DateTime.UtcNow;
                string from = now.AddDays(-14).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                string to = now.AddDays(21).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var planner = GetAll(domain, token, "/api/v1/planner/items?start_date=" + Uri.EscapeDataString(from)
                                                   + "&end_date=" + Uri.EscapeDataString(to) + "&per_page=100");
                s.Items = CanvasLogic.ParsePlanner(planner, courses, domain);
                try
                {
                    foreach (object e in GetAll(domain, token, "/api/v1/users/self/enrollments?type[]=StudentEnrollment&state[]=active&per_page=100"))
                    {
                        string cid = J.Str(e, "course_id"), name;
                        double? score = J.Num(e, "grades", "current_score");
                        if (cid == null || score == null || !courses.TryGetValue(cid, out name)) continue;
                        s.Grades.Add(new CanvasGrade { Course = name, Score = score, Letter = J.Str(e, "grades", "current_grade") });
                    }
                    s.Grades = s.Grades.OrderBy(g => g.Course, StringComparer.OrdinalIgnoreCase).ToList();
                }
                catch (AuthException) { Log.Write("canvas: grades not allowed for this token (assignments still shown)"); }   // the token just worked for the assignments: a 401 here is about this one request, not a dead token
                catch (Exception e) { Log.Error("canvas: grades", e); }   // grades are a bonus: keep the assignments
            }
            catch (AuthException)
            {
                s.AuthFailed = true;
                s.Error = "Canvas refused the access token (it may have expired or been deleted). Set up Canvas again.";
                Log.Write("canvas: the access token was refused");
                return s;
            }
            catch (Exception e)
            {
                Log.Error("canvas: fetch", e);
                if (prev != null && !prev.AuthFailed && HoldsRealData(prev))
                {
                    // keep showing the last good data, with a note
                    prev.Stale = true; prev.Error = "Couldn't reach Canvas just now; showing data from " + prev.Time.ToString("h:mm tt", CultureInfo.InvariantCulture) + ".";
                    return prev;
                }
                s.Error = "Couldn't reach Canvas. Retrying in a couple of minutes.";
            }
            return s;
        }
    }

    // ---- the taskbar item -------------------------------------------------------------------------------
    public class CanvasDue : Widget
    {
        public static readonly Brush CanvasRed = Theme.B("#ef4f4f");

        public override string Id { get { return "canvas.due"; } }
        public override string Title { get { return "Canvas: what's due"; } }
        public override string Plugin { get { return "canvas"; } }
        public override int Order { get { return 40; } }
        public override double IntervalSeconds { get { return 30; } }   // cheap: the source decides when to fetch

        CanvasSource Src { get { return CanvasSource.For(Host); } }

        /// <summary>For the self-test: the time to compare due dates with.</summary>
        public Func<DateTime> Now = () => DateTime.Now;

        TextBlock count, countLabel, title, sub;
        readonly SolidColorBrush capPaint = new SolidColorBrush(((SolidColorBrush)Theme.B("#ef4f4f")).Color);

        /// <summary>A graduation cap, drawn (emoji draw in one flat colour and the book stack turns to mush).</summary>
        public static FrameworkElement Cap(Brush color, double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M6.2,11.6 L6.2,15.6 C6.2,18.1 17.8,18.1 17.8,15.6 L17.8,11.6 L12,14.4 Z"), Fill = color, Opacity = 0.8 });
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M12,4.5 L22.5,9.4 L12,14.3 L1.5,9.4 Z"), Fill = color });
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M20.2,10.4 L20.2,16.2"), Stroke = color, StrokeThickness = 1.3, StrokeEndLineCap = PenLineCap.Round });
            canvas.Children.Add(new System.Windows.Shapes.Ellipse { Width = 2.6, Height = 2.6, Fill = color, Margin = new Thickness(18.9, 15.6, 0, 0) });
            return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
        }
        StackPanel countStack, textStack;

        public override void Update() { Changed = Src.EnsureFresh(); }
        public override void ForceRefresh() { Src.Invalidate(); }

        StackPanel barRow;

        protected override FrameworkElement CreateView()
        {
            bool v = Vertical;
            var icon = Cap(capPaint, 20);
            if (v) icon.HorizontalAlignment = HorizontalAlignment.Center;
            count = Theme.Text("", Theme.Fg, 10, true);
            countStack = Seg.Stack(count, "DUE");
            countLabel = (TextBlock)countStack.Children[1];
            countStack.Margin = v ? new Thickness(0, 1, 0, 0) : new Thickness(8, 0, 0, 0);
            title = Theme.Text("", Theme.Fg, 9.5, true);
            sub = Theme.Text("", Theme.Dim, 7);
            title.TextTrimming = sub.TextTrimming = TextTrimming.CharacterEllipsis;
            title.MaxWidth = sub.MaxWidth = 210;
            sub.Margin = new Thickness(0, -1, 0, 0);
            textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0), Visibility = v ? Visibility.Collapsed : Visibility.Visible };
            textStack.Children.Add(title);
            textStack.Children.Add(sub);
            // a side taskbar: the cap over the count (the next assignment is in the tooltip)
            var row = new StackPanel { Orientation = v ? Orientation.Vertical : Orientation.Horizontal, HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left };
            barRow = row;
            row.Children.Add(icon);
            row.Children.Add(countStack);
            row.Children.Add(textStack);
            Refresh();
            return row;
        }

        /// <summary>What the bar shows, worked out from the data (tested separately from drawing).</summary>
        public class Summary { public int Count, Overdue; public CanvasItem Next; public string Line1, Line2; public Brush Color; public bool ShowCount; }

        public static Summary Summarize(CanvasSource src, CanvasState s, DateTime now)
        {
            var r = new Summary { Color = Theme.Fg };
            if (!src.Configured) { r.Line1 = "Set up Canvas"; r.Line2 = "CLICK TO CONNECT"; r.Color = Theme.Dim; return r; }
            if (s == null) { r.Line1 = "Canvas"; r.Line2 = "LOADING…"; r.Color = Theme.Dim; return r; }
            if (s.AuthFailed) { r.Line1 = "Reconnect Canvas"; r.Line2 = s.FeedMode ? "CALENDAR LINK REFUSED" : "ACCESS TOKEN REFUSED"; r.Color = Theme.Warn; return r; }
            // nothing was ever read (no network yet): say so, rather than "all caught up"
            if (s.Error != null && !s.Stale && s.Items.Count == 0) { r.Line1 = "Canvas"; r.Line2 = "CAN'T REACH CANVAS"; r.Color = Theme.Dim; return r; }
            var open = CanvasLogic.OpenItems(s, now);
            var overdue = open.Where(i => CanvasLogic.Bucket(i, now) == DueBucket.Overdue).ToList();
            var soon = open.Where(i => { var b = CanvasLogic.Bucket(i, now); return b == DueBucket.Today || b == DueBucket.Week; }).ToList();
            r.Overdue = overdue.Count;
            r.Count = overdue.Count + soon.Count;
            r.ShowCount = true;
            r.Next = overdue.LastOrDefault() ?? soon.FirstOrDefault();   // most recent overdue first, else the next one due
            if (r.Next == null)
            {
                r.Line1 = "All caught up";
                var later = open.FirstOrDefault(i => CanvasLogic.Bucket(i, now) == DueBucket.Later);
                r.Line2 = later != null ? ("NEXT: " + CanvasLogic.DueText(later.Due.Value, now)).ToUpperInvariant() : "NOTHING DUE THIS WEEK";
                r.Color = Theme.Dim;
                return r;
            }
            r.Line1 = r.Next.Title;
            r.Line2 = ((r.Next.Course.Length > 0 ? r.Next.Course + " · " : "") + CanvasLogic.DueText(r.Next.Due.Value, now)).ToUpperInvariant();
            var b2 = CanvasLogic.Bucket(r.Next, now);
            r.Color = b2 == DueBucket.Overdue ? Theme.Danger : (r.Next.Due.Value - now).TotalHours < 24 ? Theme.Warn : Theme.Fg;
            return r;
        }

        public override void Refresh()
        {
            if (title == null) return;
            var src = Src;
            var sm = Summarize(src, src.State, Now());
            title.Text = sm.Line1;
            title.Foreground = sm.Color == Theme.Danger || sm.Color == Theme.Warn ? sm.Color : (sm.Color == Theme.Dim ? Theme.Dim : Theme.Fg);
            sub.Text = sm.Line2;
            countStack.Visibility = sm.ShowCount ? Visibility.Visible : Visibility.Collapsed;
            count.Text = sm.Count.ToString(CultureInfo.InvariantCulture);
            count.Foreground = sm.Overdue > 0 ? Theme.Danger : sm.Count > 0 ? Theme.Fg : Theme.Dim;
            countLabel.Text = sm.Overdue > 0 ? sm.Overdue + " LATE" : "DUE";
            capPaint.Color = ((SolidColorBrush)(src.Configured ? CanvasRed : Theme.Dim)).Color;
            if (barRow != null) barRow.ToolTip = Vertical ? sm.Line1 + "\n" + sm.Line2 : null;
        }

        // ---- clicks, menu, pop-up -------------------------------------------------------------------------
        public override void OnClick()
        {
            if (!Src.Configured || (Src.State != null && Src.State.AuthFailed)) { SetUp(); return; }
            Host.TogglePanel(this);
        }

        public override List<MenuEntry> MenuItems()
        {
            var list = new List<MenuEntry>();
            if (Src.Domain != null && Src.Configured) list.Add(MenuEntry.Item("Open Canvas", delegate { OpenUrl("https://" + Src.Domain + "/"); }));
            list.Add(MenuEntry.Item(Src.Configured ? "Change account…" : "Set up Canvas…", SetUp));
            if (Src.Configured && Src.FeedMode && Src.HiddenCount > 0)
                list.Add(MenuEntry.Item("Show hidden assignments (" + Src.HiddenCount + ")", delegate { Src.UnhideAll(); Host.NotifyUpdated(this, true); }));
            if (Src.Configured) list.Add(MenuEntry.Item("Disconnect", delegate { Src.Disconnect(); Host.ClosePanel(false); Host.NotifyUpdated(this, true); }));
            return list;
        }

        public Action<string> OpenUrlHook;   // self-test: never open a browser

        void OpenUrl(string url)
        {
            string safe = CanvasLogic.SafeUrl(url, Src.Domain);
            if (safe == null) { Log.Write("canvas: refused to open a link that isn't on your Canvas site"); return; }
            if (OpenUrlHook != null) { OpenUrlHook(safe); return; }
            try { Process.Start(safe); } catch (Exception e) { Log.Error("canvas: opening a link", e); }
        }

        void SetUp()
        {
            Host.ClosePanel(false);
            var result = CanvasSetupDialog.Ask(Src.Domain);
            if (result == null) return;
            if (result.Feed != null) Src.ConnectFeed(result.Feed);
            else Src.Connect(result.Domain, result.Token, result.UserName);
            Host.RefreshNow(Plugin);
        }

        public override void BuildPanel(PanelBuilder p)
        {
            var src = Src;
            var s = src.State;
            DateTime now = Now();
            var top = new DockPanel { Margin = new Thickness(0, 0, 32, 0) };
            if (s != null)
            {
                var upd = Lumen.Text("updated " + s.Time.ToString("h:mm tt", CultureInfo.InvariantCulture), Lumen.Muted, 8);
                upd.VerticalAlignment = VerticalAlignment.Bottom;
                DockPanel.SetDock(upd, Dock.Right);
                top.Children.Add(upd);
            }
            var head = new StackPanel();
            head.Children.Add(Lumen.Text("Canvas", Lumen.Ink, 13, true));
            head.Children.Add(Lumen.Text(string.Join("  ·  ", new[] { src.UserName, src.Domain }.Where(x => !string.IsNullOrWhiteSpace(x))), Lumen.Muted, 8));
            top.Children.Add(head);
            p.Add(top);

            if (s == null) { p.Line("Loading…", Lumen.Muted, 9); return; }
            if (s.Error != null) { var e = Lumen.Text(s.Error, s.AuthFailed ? Lumen.Warning : Lumen.Muted, 8.5); e.TextWrapping = TextWrapping.Wrap; e.Margin = new Thickness(0, 6, 0, 0); p.Add(e); }
            if (s.AuthFailed) return;

            var open = CanvasLogic.OpenItems(s, now);
            Section(p, "OVERDUE", Lumen.Danger, open.Where(i => CanvasLogic.Bucket(i, now) == DueBucket.Overdue).OrderByDescending(i => i.Due).ToList(), now, 6);
            Section(p, "DUE TODAY", Lumen.Warning, open.Where(i => CanvasLogic.Bucket(i, now) == DueBucket.Today).ToList(), now, 8);
            Section(p, "NEXT 7 DAYS", Lumen.Blue, open.Where(i => CanvasLogic.Bucket(i, now) == DueBucket.Week).ToList(), now, 10);
            Section(p, "LATER", Lumen.Muted, open.Where(i => CanvasLogic.Bucket(i, now) == DueBucket.Later).ToList(), now, 5);
            if (open.Count == 0 && !(s.Error != null && !s.Stale && s.Items.Count == 0)) { p.Head("ASSIGNMENTS"); p.Line("Nothing due in the next three weeks.", Lumen.Muted, 9); }
            if (s.FeedMode)
            {
                var note = Lumen.Text("From your calendar feed: due dates only. Mark finished work with ✓ to hide it. "
                                      + "Grades and submission status need an access token, which your school has turned off.", Lumen.Muted, 8);
                note.TextWrapping = TextWrapping.Wrap;
                note.Margin = new Thickness(0, 10, 0, 0);
                p.Add(note);
                if (s.Hidden > 0)
                {
                    var show = Lumen.Link("Show " + s.Hidden + " hidden", "unhide", delegate { Src.UnhideAll(); Host.NotifyUpdated(this, true); });
                    show.Margin = new Thickness(0, 4, 0, 0);
                    p.Add(show);
                }
            }

            if (s.Grades.Count > 0)
            {
                p.Head("CURRENT GRADES", Lumen.Success);
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                for (int i = 0; i < s.Grades.Count; i++)
                {
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var name = Lumen.Text(s.Grades[i].Course, Lumen.Ink, 9.5);
                    var sc = s.Grades[i].Score.Value;
                    var score = Lumen.Text(sc.ToString("0.#", CultureInfo.InvariantCulture) + "%" + (string.IsNullOrEmpty(s.Grades[i].Letter) ? "" : "  " + s.Grades[i].Letter),
                                           sc >= 90 ? Lumen.Success : sc >= 80 ? Lumen.Ink : sc >= 70 ? Lumen.Warning : Lumen.Danger, 9.5, true);
                    Grid.SetRow(name, i); Grid.SetRow(score, i); Grid.SetColumn(score, 1);
                    name.Margin = score.Margin = new Thickness(0, 1, 0, 1);
                    g.Children.Add(name); g.Children.Add(score);
                }
                p.Add(g);
            }
        }

        void Section(PanelBuilder p, string heading, Brush color, List<CanvasItem> items, DateTime now, int max)
        {
            if (items.Count == 0) return;
            p.Head(heading + " (" + items.Count + ")", color);
            foreach (var it in items.Take(max))
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent };
                var when = Lumen.Text(CanvasLogic.DueText(it.Due.Value, now), color, 8.5);
                when.VerticalAlignment = VerticalAlignment.Top;
                when.Margin = new Thickness(10, 1, 0, 0);
                DockPanel.SetDock(when, Dock.Right);
                row.Children.Add(when);
                if (Src.FeedMode && it.Uid != null)
                {
                    // the feed can't say what's submitted: let you tick finished work off yourself
                    string uid = it.Uid;
                    var done = new Border
                    {
                        Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderBrush = Lumen.EdgeStrong, BorderThickness = new Thickness(1.5),
                        Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Mark as done (hides it)", Margin = new Thickness(0, 1, 9, 0),
                        VerticalAlignment = VerticalAlignment.Top, Tag = "done:" + uid
                    };
                    var tick = Lumen.Text("✓", Lumen.Muted, 8, true);
                    tick.HorizontalAlignment = HorizontalAlignment.Center;
                    tick.Opacity = 0;
                    done.Child = tick;
                    done.MouseEnter += delegate { tick.Opacity = 1; tick.Foreground = Lumen.Success; done.BorderBrush = Lumen.Success; };
                    done.MouseLeave += delegate { tick.Opacity = 0; done.BorderBrush = Lumen.EdgeStrong; };
                    done.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
                    {
                        e.Handled = true;
                        Src.Hide(uid);
                        Host.NotifyUpdated(this, true);
                    };
                    DockPanel.SetDock(done, Dock.Left);
                    row.Children.Add(done);
                }
                var text = new StackPanel();
                var t = Lumen.Text(it.Title, Lumen.Ink, 9.5, true);
                t.TextTrimming = TextTrimming.CharacterEllipsis;
                text.Children.Add(t);
                text.Children.Add(Lumen.Text(it.Course + (it.Points != null ? "  ·  " + it.Points.Value.ToString("0.##", CultureInfo.InvariantCulture) + " pts" : ""), Lumen.Muted, 8));
                row.Children.Add(text);
                if (it.Url != null)
                {
                    string url = it.Url;
                    row.Cursor = Cursors.Hand;
                    row.ToolTip = "Open in Canvas";
                    row.MouseEnter += delegate { t.TextDecorations = TextDecorations.Underline; };
                    row.MouseLeave += delegate { t.TextDecorations = null; };
                    row.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) { e.Handled = true; OpenUrl(url); };
                }
                p.Add(row);
            }
            if (items.Count > max) p.Line("+ " + (items.Count - max) + " more", Lumen.Muted, 8);
        }
    }

    // ---- setup window ---------------------------------------------------------------------------------------
    public class CanvasSetupDialog : Window
    {
        public class Result { public string Domain, Token, UserName, Feed; }
        bool closed;

        readonly TextBox feed = new TextBox();
        readonly TextBox address = new TextBox();
        readonly PasswordBox token = new PasswordBox();
        readonly StackPanel tokenPanel = new StackPanel { Visibility = Visibility.Collapsed };
        readonly TextBlock status;
        readonly Button ok;
        Result result;

        /// <summary>For the self-test: replace the real checks against Canvas.</summary>
        public static Func<string, string, string> CheckHook;
        public static Func<string, int> CheckFeedHook;

        CanvasSetupDialog(string domain)
        {
            Title = "Connect Canvas";
            Closed += delegate { closed = true; };
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = false;
            Lumen.Dialog(this);

            var stack = new StackPanel { Margin = new Thickness(18), Width = 380 };
            stack.Children.Add(Label("Your Canvas calendar feed link", true));
            feed.Margin = new Thickness(0, 4, 0, 2);
            feed.Style = Lumen.TextInput;
            stack.Children.Add(feed);
            stack.Children.Add(Label("In Canvas: Calendar → “Calendar Feed” (bottom right) → copy the link. It starts with "
                                     + "https://…/feeds/calendars/. It's stored encrypted for your Windows account and only used to read your due dates.", false));

            var toggle = Label("Have an access token instead? ▸", false);
            toggle.Foreground = Lumen.Ink;
            toggle.Cursor = Cursors.Hand;
            toggle.Margin = new Thickness(0, 12, 0, 0);
            toggle.MouseLeftButtonUp += delegate
            {
                bool show = tokenPanel.Visibility != Visibility.Visible;
                tokenPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                toggle.Text = show ? "Have an access token instead? ▾" : "Have an access token instead? ▸";
            };
            stack.Children.Add(toggle);
            tokenPanel.Children.Add(Label("Canvas address", true));
            address.Text = domain ?? "";
            address.Margin = new Thickness(0, 4, 0, 6);
            address.Style = Lumen.TextInput;
            tokenPanel.Children.Add(address);
            tokenPanel.Children.Add(Label("Access token", true));
            token.Margin = new Thickness(0, 4, 0, 2);
            token.Style = Lumen.PasswordInput;
            tokenPanel.Children.Add(token);
            tokenPanel.Children.Add(Label("Account → Settings → “+ New access token” (if your school allows it). With a token you also get "
                                          + "submission status, overdue work and grades.", false));
            stack.Children.Add(tokenPanel);

            status = Label("", false);
            status.Margin = new Thickness(0, 10, 0, 0);
            stack.Children.Add(status);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            ok = new Button { Content = "Connect", Style = Lumen.PrimaryButton, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", Style = Lumen.SecondaryButton, IsCancel = true };
            ok.Click += delegate { Connect(); };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            stack.Children.Add(buttons);
            Content = stack;
            Loaded += delegate
            {
                Native.ForceForeground(new WindowInteropHelper(this).Handle);
                Activate();
                feed.Focus();
            };
        }

        static TextBlock Label(string text, bool strong)
        {
            var l = Lumen.Text(text, strong ? Lumen.Ink : Lumen.Muted, strong ? 9.5 : 8.5, strong);
            l.TextWrapping = TextWrapping.Wrap;
            return l;
        }

        void Fail(string text) { status.Foreground = Lumen.Warning; status.Text = text; ok.IsEnabled = true; }

        void Connect()
        {
            bool useToken = tokenPanel.Visibility == Visibility.Visible && (token.Password ?? "").Trim().Length > 0;
            if (!useToken)
            {
                string link = CanvasLogic.NormalizeFeedUrl(feed.Text);
                if (link == null)
                {
                    Fail(string.IsNullOrWhiteSpace(feed.Text) ? "Paste your calendar feed link (Calendar → Calendar Feed in Canvas)."
                         : "That isn't a Canvas calendar feed link. It should look like https://canvas.….edu/feeds/calendars/user_….ics");
                    return;
                }
                ok.IsEnabled = false;
                status.Foreground = Lumen.Muted;
                status.Text = "Checking the link…";
                ThreadPool.QueueUserWorkItem(delegate
                {
                    int count = 0; string problem = null;
                    try { count = CheckFeedHook != null ? CheckFeedHook(link) : CanvasSource.CheckFeed(link); }
                    catch (Exception e) { problem = Explain(new Uri(link).Host, e); }
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (closed) return;   // cancelled while it was checking
                        if (problem != null) { Fail(problem); return; }
                        result = new Result { Feed = link, Domain = new Uri(link).Host };
                        DialogResult = true;
                    }));
                });
                return;
            }
            string domain = CanvasLogic.NormalizeDomain(address.Text);
            string tok = (token.Password ?? "").Trim();
            if (domain == null) { Fail("That doesn't look like a web address (for example canvas.example.edu)."); return; }
            if (tok.Length < 20 || tok.Contains(" ")) { Fail("Paste the whole access token (a long string of letters and numbers)."); return; }
            ok.IsEnabled = false;
            status.Foreground = Lumen.Muted;
            status.Text = "Checking with " + domain + "…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string name = null, problem = null;
                try { name = CheckHook != null ? CheckHook(domain, tok) : CanvasSource.Check(domain, tok); }
                catch (Exception e) { problem = Explain(domain, e); }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (closed) return;   // cancelled while it was checking
                        if (problem != null) { Fail(problem); return; }
                    result = new Result { Domain = domain, Token = tok, UserName = name };
                    DialogResult = true;
                }));
            });
        }

        /// <summary>A plain-language reason the connection didn't work.</summary>
        public static string Explain(string domain, Exception e)
        {
            if (e is CanvasSource.AuthException) return "Canvas didn't accept that token. Check you copied all of it, and that it isn't expired.";
            if (e is CanvasSource.FeedRefusedException) return "Canvas says that calendar link isn't valid. Copy it again from Calendar → Calendar Feed (it changes if it's ever reset).";
            string m = e == null ? "" : e.Message ?? "";
            if (m.StartsWith("Canvas: 5")) return "Canvas couldn't use that token (it replied with a server error). Check you pasted the whole token, exactly as Canvas showed it.";
            if (m.StartsWith("Canvas: 404")) return "There's no Canvas at " + domain + ". Check the address.";
            if (m.StartsWith("Canvas: that link") || m.StartsWith("Canvas: the calendar link")) return m.Substring(8) + ". Copy the link again from Calendar → Calendar Feed.";
            return "Couldn't reach " + domain + " (" + m + "). Check your connection.";
        }

        public static Result Ask(string domain)
        {
            try
            {
                var d = new CanvasSetupDialog(domain);
                return d.ShowDialog() == true ? d.result : null;
            }
            catch (Exception e) { Log.Error("canvas setup window", e); return null; }
        }
    }
}
