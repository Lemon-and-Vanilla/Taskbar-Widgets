// Live sports: follow any game from ESPN's public scoreboards (no account or key needed).
//
// Taskbar: the games you track (score, clock / period). With nothing tracked: how many games are live.
// Pop-up: your tracked games in detail (situation, last play, win chance, line score), then every live,
// upcoming and finished game in the leagues you've switched on. Click a game to track it; ☆ a team to
// track all of its games automatically.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskbarWidgets.Widgets
{
    // ---- leagues ------------------------------------------------------------------------------------------
    public class SportsLeague
    {
        public string Key, Name, Short, Path, Query, Sport;
        public bool OnByDefault;
        /// <summary>Periods in a regular game (for line-score headings): quarters, halves, periods, innings.</summary>
        public int Regular;

        public string Url { get { return "https://site.api.espn.com/apis/site/v2/sports/" + Path + "/scoreboard" + (Query ?? ""); } }

        static SportsLeague L(string key, string name, string shortName, string path, string query, string sport, int regular, bool on)
        {
            return new SportsLeague { Key = key, Name = name, Short = shortName, Path = path, Query = query, Sport = sport, Regular = regular, OnByDefault = on };
        }

        public static readonly SportsLeague[] All =
        {
            L("nfl", "NFL", "NFL", "football/nfl", null, "football", 4, true),
            L("ncaaf", "College Football", "NCAAF", "football/college-football", "?groups=80&limit=300", "football", 4, true),
            L("nba", "NBA", "NBA", "basketball/nba", null, "basketball", 4, true),
            L("wnba", "WNBA", "WNBA", "basketball/wnba", null, "basketball", 4, false),
            L("ncaam", "Men's College Basketball", "NCAAM", "basketball/mens-college-basketball", "?groups=50&limit=300", "basketball", 2, true),
            L("ncaaw", "Women's College Basketball", "NCAAW", "basketball/womens-college-basketball", "?groups=50&limit=300", "basketball", 4, false),
            L("mlb", "MLB", "MLB", "baseball/mlb", null, "baseball", 9, true),
            L("nhl", "NHL", "NHL", "hockey/nhl", null, "hockey", 3, true),
            L("mls", "MLS", "MLS", "soccer/usa.1", null, "soccer", 2, true),
            L("epl", "Premier League", "EPL", "soccer/eng.1", null, "soccer", 2, true),
            L("ucl", "Champions League", "UCL", "soccer/uefa.champions", null, "soccer", 2, true),
            L("laliga", "LaLiga", "LALIGA", "soccer/esp.1", null, "soccer", 2, false),
            L("ligamx", "Liga MX", "LIGA MX", "soccer/mex.1", null, "soccer", 2, false),
        };

        public static SportsLeague Find(string key) { return All.FirstOrDefault(l => l.Key == key); }
        public static int IndexOf(string key) { for (int i = 0; i < All.Length; i++) if (All[i].Key == key) return i; return All.Length; }
    }

    // ---- games --------------------------------------------------------------------------------------------
    public class SportsTeam
    {
        public string Id = "", Abbr = "?", Name = "", Short = "", Logo, Score = "", Record;
        public int? Rank;
        public Color? Color;
        public bool Home;
        public bool? Winner;
        public List<string> Lines = new List<string>();
        public int ScoreNum { get { int n; return int.TryParse(Score, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0; } }
    }

    public class SportsGame
    {
        public string Id, League, Name, State = "pre", Detail = "", LongDetail = "", Url, Broadcast, Venue, Note, Situation, LastPlay, Possession;
        public int Period;
        public DateTime Start;   // local time
        public SportsTeam Home = new SportsTeam { Home = true }, Away = new SportsTeam();
        public bool RedZone, OnFirst, OnSecond, OnThird;
        /// <summary>Neutral site (bowl games, tournaments): "vs", not "@". Called: over without being played
        /// (postponed, cancelled): no "0 – 0".</summary>
        public bool Neutral, Called;
        /// <summary>Football: where the ball is, in yards from the home team's goal line (0-100); the down (1-4) and yards to go.</summary>
        public int? YardLine, Down, Distance;
        public int? Balls, Strikes, Outs;
        public double? HomeWin;   // 0..1, live games only

        public string Key { get { return League + ":" + Id; } }
        public bool Live { get { return State == "in"; } }
        public bool Final { get { return State == "post"; } }
        public bool Pre { get { return State == "pre"; } }
        public SportsLeague LeagueInfo { get { return SportsLeague.Find(League); } }

        public bool Involves(string teamKey)
        {
            return teamKey != null && (teamKey == League + ":" + Home.Id || teamKey == League + ":" + Away.Id);
        }

        /// <summary>What's on screen: when this changes, the bar / pop-up are redrawn.</summary>
        public string Signature
        {
            get { return Key + "|" + State + "|" + Detail + "|" + Away.Score + "-" + Home.Score + "|" + Situation + "|" + YardLine + "|" + Possession + "|" + LastPlay + "|" + Balls + "." + Strikes + "." + Outs + (OnFirst ? "1" : "-") + (OnSecond ? "2" : "-") + (OnThird ? "3" : "-") + "|" + (HomeWin == null ? "" : HomeWin.Value.ToString("0.00", CultureInfo.InvariantCulture)); }
        }
    }

    public class SportsState
    {
        public Dictionary<string, List<SportsGame>> Games = new Dictionary<string, List<SportsGame>>();
        public Dictionary<string, string> Errors = new Dictionary<string, string>();
        public DateTime Updated = DateTime.Now;

        public IEnumerable<SportsGame> AllGames
        {
            get { return Games.OrderBy(kv => SportsLeague.IndexOf(kv.Key)).SelectMany(kv => kv.Value); }
        }

        public SportsGame Find(string key) { return AllGames.FirstOrDefault(g => g.Key == key); }
    }

    /// <summary>Reading ESPN's scoreboards and wording things (pure, tested without the network).</summary>
    public static class SportsLogic
    {
        /// <summary>Flash for a score only when it went up (not for a correction down, or a score that was missing for a moment).</summary>
        public static bool IsNewScore(string before, string now)
        {
            int a, b;
            if (!int.TryParse(now ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out b) || b <= 0) return false;
            if (!int.TryParse(before ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out a)) return false;
            return b > a;
        }

        /// <summary>Which live games the pop-up lists when there are too many: tracked first, then ranked, then the rest.</summary>
        public static List<SportsGame> PickLive(List<SportsGame> live, IDictionary<string, DateTime> tracked, int max)
        {
            if (live.Count <= max) return live;
            return live.OrderBy(g => tracked != null && tracked.ContainsKey(g.Key) ? 0 : (g.Home.Rank != null || g.Away.Rank != null) ? 1 : 2)
                       .ThenBy(g => Math.Min(g.Home.Rank ?? 99, g.Away.Rank ?? 99)).Take(max).ToList();
        }

        static readonly Regex IdRx = new Regex("^[0-9]{1,15}$"), HexRx = new Regex("^[0-9A-Fa-f]{6}$"),
                              LogoRx = new Regex("^https://a\\.espncdn\\.com/i/teamlogos/([A-Za-z0-9_/.-]{1,120}\\.png)$"),
                              ScoreRx = new Regex("^[0-9]{1,4}$");

        /// <summary>Plain one-line text: no control characters, trimmed, at most <paramref name="max"/> characters.</summary>
        public static string Clean(string s, int max)
        {
            if (s == null) return null;
            var chars = s.Select(c => char.IsControl(c) ? ' ' : c).ToArray();
            string t = Regex.Replace(new string(chars), "\\s+", " ").Trim();
            if (t.Length > max) t = t.Substring(0, Math.Max(0, max - 1)).TrimEnd() + "…";
            return t.Length == 0 ? null : t;
        }

        /// <summary>ESPN team logo, as a small copy from ESPN's own image resizer. Anything else: null.</summary>
        public static string Logo(string url)
        {
            if (url == null) return null;
            var m = LogoRx.Match(url.Trim());
            if (!m.Success || m.Groups[1].Value.Contains("..")) return null;
            return "https://a.espncdn.com/combiner/i?img=/i/teamlogos/" + m.Groups[1].Value + "&w=64&h=64";
        }

        /// <summary>Only ordinary https links to ESPN's own site are opened.</summary>
        public static string SafeUrl(string url)
        {
            Uri u;
            if (url == null || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return null;
            if (u.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(u.UserInfo) || !u.IsDefaultPort) return null;
            string host = u.Host.ToLowerInvariant();
            if (host != "www.espn.com" && host != "espn.com") return null;
            return u.AbsoluteUri;
        }

        public static Color? ParseColor(string hex)
        {
            if (hex == null || !HexRx.IsMatch(hex)) return null;
            int v = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }

        /// <summary>A team colour that shows up on the dark pop-up: very dark ones are lightened.</summary>
        public static Color Visible(Color? c, Color fallback)
        {
            if (c == null) return fallback;
            var x = c.Value;
            double lum = (0.2126 * x.R + 0.7152 * x.G + 0.0722 * x.B) / 255.0;
            if (lum >= 0.28) return x;
            double f = Math.Min(0.75, (0.28 - lum) / 0.28 * 0.8 + 0.2);
            return Color.FromRgb((byte)(x.R + (255 - x.R) * f), (byte)(x.G + (255 - x.G) * f), (byte)(x.B + (255 - x.B) * f));
        }

        static SportsTeam Team(object t, bool home)
        {
            var team = J.Get(t, "team");
            var st = new SportsTeam { Home = home };
            string id = J.Str(team, "id");
            st.Id = id != null && IdRx.IsMatch(id) ? id : "";
            st.Name = Clean(J.Str(team, "displayName"), 60) ?? Clean(J.Str(team, "name"), 60) ?? "";
            st.Short = Clean(J.Str(team, "shortDisplayName"), 30) ?? st.Name;
            string abbr = Clean(J.Str(team, "abbreviation"), 8);
            if (abbr == null && st.Short.Length > 0) abbr = st.Short.Substring(0, Math.Min(4, st.Short.Length)).ToUpperInvariant();
            st.Abbr = abbr ?? "?";
            st.Color = ParseColor(J.Str(team, "color"));
            st.Logo = Logo(J.Str(team, "logo"));
            string score = J.Str(t, "score");
            st.Score = score != null && ScoreRx.IsMatch(score.Trim()) ? score.Trim() : "";
            double? rank = J.Num(t, "curatedRank", "current");
            st.Rank = rank != null && rank.Value >= 1 && rank.Value <= 25 ? (int?)(int)rank.Value : null;
            st.Record = Clean(J.Str(t, "records", 0, "summary"), 12);
            st.Winner = J.Bool(t, "winner");
            foreach (object ls in J.List(t, "linescores").Cast<object>().Take(20))
            {
                double? v = J.Num(ls, "value");
                st.Lines.Add(v == null ? "" : Wx.R(v));
            }
            return st;
        }

        /// <summary>One league's scoreboard. Odd or broken entries are skipped; never throws.</summary>
        public static List<SportsGame> Parse(object board, string league)
        {
            var list = new List<SportsGame>();
            if (SportsLeague.Find(league) == null) return list;
            foreach (object e in J.List(board, "events"))
            {
                try
                {
                    var g = ParseEvent(e, league);
                    if (g != null && !list.Any(x => x.Id == g.Id)) list.Add(g);
                }
                catch (Exception ex) { Log.Error("sports: reading a game", ex); }
            }
            return Sort(list);
        }

        static SportsGame ParseEvent(object e, string league)
        {
            string id = J.Str(e, "id");
            if (id == null || !IdRx.IsMatch(id)) return null;
            object comp = J.Get(e, "competitions", 0);
            var teams = J.List(comp, "competitors");
            if (teams.Count != 2) return null;
            object homeT = teams.Cast<object>().FirstOrDefault(t => J.Str(t, "homeAway") == "home");
            object awayT = teams.Cast<object>().FirstOrDefault(t => J.Str(t, "homeAway") == "away");
            if (homeT == null || awayT == null || homeT == awayT) { homeT = teams[0]; awayT = teams[1]; }   // ESPN lists home first
            var g = new SportsGame { Id = id, League = league, Home = Team(homeT, true), Away = Team(awayT, false) };
            g.Name = Clean(J.Str(e, "name"), 120) ?? (g.Away.Name + " at " + g.Home.Name);

            DateTime start;
            if (DateTime.TryParse(J.Str(e, "date") ?? J.Str(comp, "date"), CultureInfo.InvariantCulture,
                                  DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out start))
                g.Start = DateTime.SpecifyKind(start, DateTimeKind.Utc).ToLocalTime();
            else g.Start = DateTime.MinValue;

            object status = J.Get(e, "status") ?? J.Get(comp, "status");
            string state = J.Str(status, "type", "state");
            g.State = state == "in" || state == "post" ? state : "pre";
            g.Called = g.State == "post" && J.Bool(status, "type", "completed") == false && g.Home.ScoreNum == 0 && g.Away.ScoreNum == 0;   // a game suspended part-way keeps its score
            g.Neutral = J.Bool(comp, "neutralSite") == true;
            g.Detail = Clean(J.Str(status, "type", "shortDetail"), 40) ?? Clean(J.Str(status, "type", "description"), 40) ?? "";
            g.LongDetail = Clean(J.Str(status, "type", "detail"), 60) ?? g.Detail;
            double? period = J.Num(status, "period");
            g.Period = period != null && period.Value >= 0 && period.Value < 100 ? (int)period.Value : 0;

            foreach (object link in J.List(e, "links"))
            {
                var rel = J.List(link, "rel").Cast<object>().Select(r => r as string).ToList();
                string href = SafeUrl(J.Str(link, "href"));
                if (href == null) continue;
                if (g.Url == null || rel.Contains("live") || rel.Contains("summary")) { g.Url = href; if (rel.Contains("live") || rel.Contains("summary")) break; }
            }
            var names = J.List(comp, "broadcasts").Cast<object>().SelectMany(b => J.List(b, "names").Cast<object>()).Select(n => Clean(n as string, 20)).Where(n => n != null).Distinct().Take(2).ToList();
            g.Broadcast = names.Count > 0 ? string.Join(", ", names) : null;
            g.Venue = Clean(J.Str(comp, "venue", "fullName"), 60);
            g.Note = Clean(J.Str(comp, "notes", 0, "headline"), 60);

            object sit = J.Get(comp, "situation");
            if (sit != null && g.Live)
            {
                g.Situation = Clean(J.Str(sit, "downDistanceText"), 40);
                string pos = J.Str(sit, "possession");
                g.Possession = pos != null && IdRx.IsMatch(pos) ? pos : null;
                g.RedZone = J.Bool(sit, "isRedZone") == true;
                Func<string, int?> small = k => { double? v = J.Num(sit, k); return v != null && v.Value >= 0 && v.Value <= 4 ? (int?)(int)v.Value : null; };
                g.Balls = small("balls"); g.Strikes = small("strikes"); g.Outs = small("outs");
                g.OnFirst = J.Bool(sit, "onFirst") == true; g.OnSecond = J.Bool(sit, "onSecond") == true; g.OnThird = J.Bool(sit, "onThird") == true;
                g.LastPlay = Clean(J.Str(sit, "lastPlay", "text"), 160);
                Func<string, int, int, int?> whole = (k, lo, hi) => { double? v = J.Num(sit, k); return v != null && v.Value >= lo && v.Value <= hi ? (int?)(int)Math.Round(v.Value) : null; };
                g.YardLine = whole("yardLine", 0, 100); g.Down = whole("down", 1, 4); g.Distance = whole("distance", 1, 99);
                double? hw = J.Num(sit, "lastPlay", "probability", "homeWinPercentage");
                g.HomeWin = hw != null && hw.Value >= 0 && hw.Value <= 1 ? hw : null;
            }
            return g;
        }

        /// <summary>Where things are on a football field drawn with the away team's end zone on the left and the
        /// home team's on the right. Positions are 0 (away goal line) to 1 (home goal line).</summary>
        public class FieldInfo
        {
            public double Ball;
            /// <summary>The line to gain; null when unknown or when it's goal to go.</summary>
            public double? FirstDown;
            /// <summary>Which way the offence is heading: +1 right, -1 left, 0 unknown.</summary>
            public int Dir;
            public bool GoalToGo;
            public SportsTeam Offense;
        }

        /// <summary>The field picture's numbers for a live football game; null for anything else, or with no ball spot.
        /// ESPN counts the yard line from the home team's goal line; the team with the ball heads for the other end.</summary>
        public static FieldInfo Field(SportsGame g)
        {
            if (g == null || !g.Live || g.YardLine == null) return null;
            var lg = g.LeagueInfo;
            if (lg == null || lg.Sport != "football") return null;
            int fromLeft = 100 - g.YardLine.Value;   // yards from the away goal line
            // ESPN also says it in words ("3rd & 4 at UK 8"): when it does, that decides (it can't be read the wrong way round)
            int? said = SpotFromText(g);
            if (said != null) fromLeft = said.Value;
            var f = new FieldInfo { Ball = fromLeft / 100.0 };
            if (g.Possession != null && g.Possession == g.Home.Id && g.Home.Id.Length > 0) { f.Dir = -1; f.Offense = g.Home; }
            else if (g.Possession != null && g.Possession == g.Away.Id && g.Away.Id.Length > 0) { f.Dir = 1; f.Offense = g.Away; }
            if (f.Dir != 0 && g.Distance != null && g.Down != null)
            {
                int target = fromLeft + f.Dir * g.Distance.Value;
                if (target <= 0 || target >= 100) f.GoalToGo = true;
                else f.FirstDown = target / 100.0;
            }
            return f;
        }

        /// <summary>Yards from the away goal line, from "… at LSU 30" / "… at 50"; null if the words don't say.</summary>
        public static int? SpotFromText(SportsGame g)
        {
            var m = System.Text.RegularExpressions.Regex.Match(g.Situation ?? "", @"\bat\s+(?:([A-Za-z0-9&.'-]{1,8})\s+)?(\d{1,2})\s*$");
            if (!m.Success) return null;
            int n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (n < 1 || n > 50) return null;
            if (n == 50 && !m.Groups[1].Success) return 50;
            string side = m.Groups[1].Value;
            if (side.Length == 0) return null;
            if (string.Equals(side, g.Away.Abbr, StringComparison.OrdinalIgnoreCase)) return n;
            if (string.Equals(side, g.Home.Abbr, StringComparison.OrdinalIgnoreCase)) return 100 - n;
            return null;
        }

        /// <summary>Live first, then upcoming (soonest first), then finished (latest first).</summary>
        public static List<SportsGame> Sort(IEnumerable<SportsGame> games)
        {
            return games.OrderBy(g => g.Live ? 0 : g.Pre ? 1 : 2)
                        .ThenBy(g => g.Final ? -g.Start.Ticks : g.Start.Ticks)
                        .ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        }

        /// <summary>The short status under a game on the taskbar: "2ND 3:20", "HALF", "7:30 PM", "SUN 1:00 PM", "FINAL/OT".</summary>
        public static string Status(SportsGame g, DateTime now)
        {
            if (g.Live)
            {
                string d = g.Detail ?? "";
                var m = Regex.Match(d, "^(\\S+) - (.+)$");
                if (m.Success) d = m.Groups[2].Value + " " + m.Groups[1].Value;
                if (d.Equals("Halftime", StringComparison.OrdinalIgnoreCase)) d = "Half";
                return (d.Length == 0 ? "Live" : d).ToUpperInvariant();
            }
            if (g.Final) return (string.IsNullOrEmpty(g.Detail) ? "Final" : g.Detail).ToUpperInvariant();
            return StartText(g, now).ToUpperInvariant();
        }

        /// <summary>The bar's status as two lines: clock over period ("6:16" / "4TH"), "HALF" / "LIVE",
        /// "FINAL" / "OT", or start time over day ("8:30A" / "TMRW").</summary>
        public static void StatusParts(SportsGame g, DateTime now, out string top, out string bottom)
        {
            if (g.Live)
            {
                string d = (g.Detail ?? "").Trim();
                var m = Regex.Match(d, "^(\\S+) - (.+)$");
                if (m.Success) { top = m.Groups[1].Value; bottom = m.Groups[2].Value.ToUpperInvariant(); return; }
                if (d.Equals("Halftime", StringComparison.OrdinalIgnoreCase)) d = "Half";
                top = d.Length == 0 ? "LIVE" : d.ToUpperInvariant();
                bottom = d.Length == 0 ? "" : "LIVE";
                return;
            }
            if (g.Final)
            {
                string d = string.IsNullOrEmpty(g.Detail) ? "Final" : g.Detail;
                int slash = d.IndexOf('/');
                top = (slash > 0 ? d.Substring(0, slash) : d).ToUpperInvariant();
                bottom = slash > 0 ? d.Substring(slash + 1).ToUpperInvariant() : "";
                return;
            }
            if (g.Start == DateTime.MinValue) { top = string.IsNullOrEmpty(g.Detail) ? "TBD" : g.Detail.ToUpperInvariant(); bottom = ""; return; }
            top = g.Start.ToString(g.Start.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture).Replace(" ", "").Replace("M", "").ToLowerInvariant();
            if (g.Start.Date == now.Date) bottom = "TODAY";
            else if (g.Start.Date == now.Date.AddDays(1)) bottom = "TMRW";
            else if (g.Start.Date > now.Date && g.Start.Date < now.Date.AddDays(7)) bottom = g.Start.ToString("ddd", CultureInfo.InvariantCulture).ToUpperInvariant();
            else bottom = g.Start.ToString("M/d", CultureInfo.InvariantCulture);
        }

        public static string StartText(SportsGame g, DateTime now)
        {
            if (g.Start == DateTime.MinValue) return string.IsNullOrEmpty(g.Detail) ? "TBD" : g.Detail;
            string t = g.Start.ToString("h:mm tt", CultureInfo.InvariantCulture);
            if (g.Start.Date == now.Date) return t;
            if (g.Start.Date == now.Date.AddDays(1)) return "Tmrw " + t;
            if (g.Start.Date > now.Date && g.Start.Date < now.Date.AddDays(7)) return g.Start.ToString("ddd", CultureInfo.InvariantCulture) + " " + t;
            return g.Start.ToString("M/d", CultureInfo.InvariantCulture) + " " + t;
        }

        /// <summary>Heading for line-score column <paramref name="i"/> (0-based): 1 2 3 4 OT 2OT…; extra innings just count on.</summary>
        /// <param name="shootout">Hockey: the game went to a shootout (its status says "SO"). Playoff games have no shootout,
        /// just more overtimes: 2OT, 3OT.</param>
        public static string PeriodLabel(SportsLeague lg, int i, bool shootout = true)
        {
            int regular = lg == null ? 4 : lg.Regular;
            if (i < regular || (lg != null && lg.Sport == "baseball")) return (i + 1).ToString(CultureInfo.InvariantCulture);
            if (lg != null && lg.Sport == "hockey" && i > regular && shootout) return "SO";
            int ot = i - regular + 1;
            return ot == 1 ? "OT" : ot + "OT";
        }

        /// <summary>Baseball: "2-1 · 1 out · 1st & 3rd"</summary>
        public static string Count(SportsGame g)
        {
            if (g.Balls == null && g.Strikes == null && g.Outs == null) return null;
            var parts = new List<string>();
            parts.Add((g.Balls ?? 0) + "-" + (g.Strikes ?? 0));
            int outs = g.Outs ?? 0;
            parts.Add(outs + (outs == 1 ? " out" : " outs"));
            var on = new List<string>();
            if (g.OnFirst) on.Add("1st"); if (g.OnSecond) on.Add("2nd"); if (g.OnThird) on.Add("3rd");
            parts.Add(on.Count == 0 ? "bases empty" : on.Count == 3 ? "bases loaded" : "on " + string.Join(" & ", on));
            return string.Join("  ·  ", parts);
        }
    }

    // ---- what you're tracking -------------------------------------------------------------------------------
    /// <summary>Which games go on the taskbar (pure: tested with made-up games and times).</summary>
    public static class SportsTracking
    {
        public const int MaxOnBar = 3, MaxTracked = 12;
        public static readonly TimeSpan KeepFinal = TimeSpan.FromMinutes(90), FavoriteLead = TimeSpan.FromMinutes(60), Forget = TimeSpan.FromHours(30);

        /// <summary>When a finished game ended (approximately, for games already over when first seen).</summary>
        public static DateTime FinalAt(SportsGame g, IDictionary<string, DateTime> finalSeenUtc, DateTime nowUtc)
        {
            DateTime seen;
            if (finalSeenUtc != null && finalSeenUtc.TryGetValue(g.Key, out seen)) return seen;
            if (g.Start == DateTime.MinValue) return nowUtc;
            var guess = g.Start.ToUniversalTime().AddHours(3);
            return guess < nowUtc ? guess : nowUtc;
        }

        /// <summary>Games for the taskbar: ones you track, plus your teams' games that are on, about to start,
        /// or only just finished. Live first.</summary>
        public static List<SportsGame> Shown(SportsState s, ICollection<string> tracked, ICollection<string> teams,
                                             IDictionary<string, DateTime> finalSeenUtc, DateTime nowUtc)
        {
            var list = new List<SportsGame>();
            if (s == null) return list;
            DateTime nowLocal = nowUtc.ToLocalTime();
            foreach (var g in s.AllGames)
            {
                bool mine = tracked != null && tracked.Contains(g.Key);
                bool fav = teams != null && teams.Any(t => g.Involves(t));
                if (!mine && !fav) continue;
                if (g.Final && nowUtc - FinalAt(g, finalSeenUtc, nowUtc) > KeepFinal) continue;
                if (!mine && g.Pre && (g.Start == DateTime.MinValue || g.Start - nowLocal > FavoriteLead)) continue;
                list.Add(g);
            }
            return SportsLogic.Sort(list);
        }

        /// <summary>Tracked games to forget: finished a while ago, or gone from the scoreboard for a long time
        /// (only judged for leagues that were actually fetched).</summary>
        public static List<string> Expired(SportsState s, IDictionary<string, DateTime> trackedSinceUtc, IDictionary<string, DateTime> finalSeenUtc, DateTime nowUtc)
        {
            var gone = new List<string>();
            if (s == null || trackedSinceUtc == null) return gone;
            foreach (var kv in trackedSinceUtc)
            {
                var g = s.Find(kv.Key);
                string league = kv.Key.Split(':')[0];
                if (g != null)
                {
                    if (g.Final && nowUtc - FinalAt(g, finalSeenUtc, nowUtc) > KeepFinal) gone.Add(kv.Key);
                }
                else if (SportsLeague.Find(league) == null) gone.Add(kv.Key);
                else if (s.Games.ContainsKey(league) && !s.Errors.ContainsKey(league) && nowUtc - kv.Value > Forget) gone.Add(kv.Key);
            }
            return gone;
        }
    }

    // ---- fetching -----------------------------------------------------------------------------------------
    public class SportsSource
    {
        static readonly Dictionary<Host, SportsSource> Sources = new Dictionary<Host, SportsSource>();

        public static SportsSource For(Host host)
        {
            lock (Sources)
            {
                SportsSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new SportsSource(host.Config); Sources[host] = s; }
                return s;
            }
        }

        /// <summary>How often a league is re-read.</summary>
        public const int HotSeconds = 15, LiveSeconds = 60, IdleSeconds = 300, ErrorMaxSeconds = 300;

        readonly Config cfg;
        readonly object fetchLock = new object(), sync = new object();
        volatile SportsState state;
        volatile bool testMode;
        readonly Dictionary<string, DateTime> nextDue = new Dictionary<string, DateTime>();
        readonly Dictionary<string, int> failures = new Dictionary<string, int>();
        readonly Dictionary<string, DateTime> finalSeen = new Dictionary<string, DateTime>();
        readonly Dictionary<string, string> lastScore = new Dictionary<string, string>();
        readonly Dictionary<string, DateTime> scored = new Dictionary<string, DateTime>();

        /// <summary>Test hooks: the clock, and downloads (league key -> parsed JSON; throw for "unreachable").</summary>
        public Func<DateTime> UtcNow = delegate { return DateTime.UtcNow; };
        public Func<string, object> FetchHook;

        public SportsSource(Config config) { cfg = config; }

        public SportsState State { get { return state; } }

        // ---- settings ----
        public List<string> Leagues
        {
            get
            {
                var l = cfg.Get("settings", "sports", "leagues") as System.Collections.IList;
                if (l == null) return SportsLeague.All.Where(x => x.OnByDefault).Select(x => x.Key).ToList();
                return l.Cast<object>().Select(x => x as string).Where(x => SportsLeague.Find(x) != null).Distinct().ToList();
            }
        }

        public void SetLeague(string key, bool on)
        {
            if (SportsLeague.Find(key) == null) return;
            var l = Leagues;
            l.Remove(key);
            if (on) l.Add(key);
            cfg.Set("settings", "sports", "leagues", l.OrderBy(SportsLeague.IndexOf).Cast<object>().ToList());
            cfg.SaveSoon();
            if (on) Poke(key);
        }

        public Dictionary<string, DateTime> Tracked
        {
            get
            {
                var result = new Dictionary<string, DateTime>();
                var d = cfg.Get("settings", "sports", "tracked") as IDictionary<string, object>;
                if (d == null) return result;
                foreach (var kv in d)
                {
                    DateTime t;
                    if (kv.Key == null || !Regex.IsMatch(kv.Key, "^[a-z]{2,8}:[0-9]{1,15}$")) continue;
                    if (!DateTime.TryParse(kv.Value as string, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) t = UtcNow();
                    result[kv.Key] = DateTime.SpecifyKind(t, DateTimeKind.Utc);
                }
                return result;
            }
        }

        // the tracked list is read, changed and written back both by clicks (UI thread) and by the fetch dropping finished
        // games (pool thread): one at a time, or a game tracked at that moment is lost
        readonly object trackLock = new object();

        void SaveTracked(Dictionary<string, DateTime> t)
        {
            var d = new Dictionary<string, object>();
            foreach (var kv in t.OrderBy(k => k.Value).Skip(Math.Max(0, t.Count - SportsTracking.MaxTracked)))   // newest kept
                d[kv.Key] = kv.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            cfg.Set("settings", "sports", "tracked", d);
            cfg.SaveSoon();
        }

        public bool IsTracked(string key) { return key != null && Tracked.ContainsKey(key); }

        public void Track(string key, bool on)
        {
            if (key == null || !Regex.IsMatch(key, "^[a-z]{2,8}:[0-9]{1,15}$")) return;
            lock (trackLock)
            {
                var t = Tracked;
                if (on) { if (!t.ContainsKey(key)) t[key] = UtcNow(); }
                else t.Remove(key);
                SaveTracked(t);
            }
            if (on) Poke(key.Split(':')[0]);
        }

        public void UntrackAll() { lock (trackLock) SaveTracked(new Dictionary<string, DateTime>()); }

        /// <summary>Followed until you change the list: none (you pick your own from a game's menu).</summary>
        public static readonly string[] DefaultTeams = new string[0];

        /// <summary>Favourite teams, as "league:teamId".</summary>
        public List<string> Teams
        {
            get
            {
                var raw = cfg.Get("settings", "sports", "teams");
                if (raw == null) return DefaultTeams.ToList();   // never set: the defaults (an emptied list stays empty)
                var l = raw as System.Collections.IList;
                if (l == null) return new List<string>();
                return l.Cast<object>().Select(x => x as string).Where(x => x != null && Regex.IsMatch(x, "^[a-z]{2,8}:[0-9]{1,15}$")).Distinct().ToList();
            }
        }

        public string TeamName(string teamKey)
        {
            var d = cfg.Get("settings", "sports", "teamNames") as IDictionary<string, object>;
            object v;
            if (d != null && teamKey != null && d.TryGetValue(teamKey, out v) && v is string) return (string)v;
            return teamKey;
        }

        /// <summary>A followed team saved without a name (older settings kept it in the app) gets the name ESPN uses,
        /// the first time one of its games is on a board.</summary>
        void RememberTeamNames(Dictionary<string, List<SportsGame>> boards)
        {
            var names = cfg.Get("settings", "sports", "teamNames") as IDictionary<string, object>;
            Dictionary<string, object> copy = null;
            foreach (string key in Teams)
            {
                if (names != null && names.ContainsKey(key)) continue;
                int colon = key.IndexOf(':');
                List<SportsGame> games;
                if (colon < 0 || !boards.TryGetValue(key.Substring(0, colon), out games)) continue;
                string id = key.Substring(colon + 1);
                var team = games.SelectMany(g => new[] { g.Home, g.Away }).FirstOrDefault(t => t != null && t.Id == id && (t.Name.Length > 0 || t.Abbr.Length > 0));
                if (team == null) continue;
                if (copy == null) copy = names == null ? new Dictionary<string, object>() : new Dictionary<string, object>(names);
                copy[key] = team.Name.Length > 0 ? team.Name : team.Abbr;
            }
            if (copy != null) cfg.Set("settings", "sports", "teamNames", copy);
        }

        public bool IsFavorite(string league, SportsTeam t) { return t != null && t.Id.Length > 0 && Teams.Contains(league + ":" + t.Id); }

        public void SetFavorite(string league, SportsTeam t, bool on)
        {
            if (t == null || t.Id.Length == 0 || SportsLeague.Find(league) == null) return;
            string key = league + ":" + t.Id;
            var l = Teams;
            l.Remove(key);
            if (on) l.Add(key);
            cfg.Set("settings", "sports", "teams", l.Take(30).Cast<object>().ToList());
            var names = cfg.Get("settings", "sports", "teamNames") as IDictionary<string, object>;
            var copy = names == null ? new Dictionary<string, object>() : new Dictionary<string, object>(names);
            if (on) copy[key] = t.Name.Length > 0 ? t.Name : t.Abbr;
            else copy.Remove(key);
            foreach (string stale in copy.Keys.Where(k => !l.Contains(k)).ToList()) copy.Remove(stale);
            cfg.Set("settings", "sports", "teamNames", copy);
            cfg.SaveSoon();
            if (on) Poke(league);
        }

        public void RemoveFavorite(string teamKey)
        {
            var l = Teams;
            if (!l.Remove(teamKey)) return;
            cfg.Set("settings", "sports", "teams", l.Cast<object>().ToList());
            cfg.SaveSoon();
        }

        // ---- what's on the bar ----
        public List<SportsGame> Shown()
        {
            Dictionary<string, DateTime> seen;
            lock (sync) seen = new Dictionary<string, DateTime>(finalSeen);
            return SportsTracking.Shown(state, Tracked.Keys, Teams, seen, UtcNow());
        }

        /// <summary>Did this team's score change in the last <paramref name="seconds"/> seconds?</summary>
        public bool JustScored(SportsGame g, SportsTeam t, double seconds)
        {
            DateTime at;
            lock (sync) return scored.TryGetValue(g.Key + ":" + (t.Home ? "h" : "a"), out at) && (UtcNow() - at).TotalSeconds < seconds;
        }

        // ---- fetching ----
        public void Poke(string league) { lock (sync) nextDue.Remove(league); }
        public void Invalidate() { lock (sync) nextDue.Clear(); }

        public void SetTestState(SportsState s)
        {
            testMode = true;
            Absorb(s, state);
            state = s;
        }

        /// <summary>Background thread. Re-reads the leagues that are due. True when anything on screen changed.</summary>
        public bool EnsureFresh()
        {
            if (testMode) return false;
            lock (fetchLock)
            {
                DateTime now = UtcNow();
                var enabled = Leagues;
                var hot = new HashSet<string>(Shown().Where(g => g.Live || (g.Pre && g.Start != DateTime.MinValue && g.Start.ToUniversalTime() - now < TimeSpan.FromMinutes(15))).Select(g => g.League));   // a game with no time yet isn't about to start
                foreach (string k in Tracked.Keys) { string lg = k.Split(':')[0]; if (!enabled.Contains(lg) && SportsLeague.Find(lg) != null) enabled.Add(lg); }   // a tracked game's league is read even if switched off
                List<string> due;
                lock (sync) due = enabled.Where(l => { DateTime d; return !nextDue.TryGetValue(l, out d) || now >= d; }).ToList();
                var old = state;
                if (due.Count == 0)
                {
                    // leagues switched off since: drop them
                    if (old != null && old.Games.Keys.Any(k => !enabled.Contains(k)))
                    {
                        var trimmed = new SportsState { Updated = old.Updated };
                        foreach (var kv in old.Games.Where(kv => enabled.Contains(kv.Key))) trimmed.Games[kv.Key] = kv.Value;
                        foreach (var kv in old.Errors.Where(kv => enabled.Contains(kv.Key))) trimmed.Errors[kv.Key] = kv.Value;
                        state = trimmed;
                        return true;
                    }
                    return false;
                }
                var results = new Dictionary<string, List<SportsGame>>();
                var errors = new Dictionary<string, string>();
                Parallel.ForEach(due, new ParallelOptions { MaxDegreeOfParallelism = 4 }, league =>
                {
                    List<SportsGame> games = null; string err = null;
                    try
                    {
                        var lg = SportsLeague.Find(league);
                        object json = FetchHook != null ? FetchHook(league) : Http.GetJson(lg.Url, 15000);
                        if (!(J.Get(json, "events") is System.Collections.IList)) throw new FormatException("no game list in the reply");
                        games = SportsLogic.Parse(json, league);
                    }
                    catch (Exception e) { err = e is FormatException ? e.Message : "couldn't reach ESPN"; Log.Error("sports: " + league, e); }
                    lock (results) { if (games != null) results[league] = games; else errors[league] = err; }
                });

                var fresh = new SportsState { Updated = DateTime.Now };
                foreach (string league in enabled)
                {
                    List<SportsGame> g;
                    if (results.TryGetValue(league, out g)) fresh.Games[league] = g;
                    else if (old != null && old.Games.TryGetValue(league, out g)) fresh.Games[league] = g;   // keep the last good read
                    string err;
                    if (errors.TryGetValue(league, out err)) fresh.Errors[league] = err;
                    else if (!results.ContainsKey(league) && old != null && old.Errors.TryGetValue(league, out err)) fresh.Errors[league] = err;
                }
                lock (sync)
                {
                    foreach (string league in due)
                    {
                        int fails;
                        failures.TryGetValue(league, out fails);
                        if (errors.ContainsKey(league))
                        {
                            failures[league] = fails + 1;
                            nextDue[league] = now.AddSeconds(Math.Min(ErrorMaxSeconds, 30 * Math.Pow(2, Math.Min(fails, 6))));
                            continue;
                        }
                        failures[league] = 0;
                        var games = results[league];
                        int secs = IdleSeconds;
                        if (games.Any(x => x.Live) || games.Any(x => x.Pre && x.Start != DateTime.MinValue && x.Start.ToUniversalTime() - now < TimeSpan.FromMinutes(10))) secs = LiveSeconds;
                        if (hot.Contains(league)) secs = HotSeconds;
                        nextDue[league] = now.AddSeconds(secs);
                    }
                }
                Absorb(fresh, old);
                state = fresh;
                RememberTeamNames(results);
                // forget tracked games that are long over or gone
                var expired = SportsTracking.Expired(fresh, Tracked, CopyFinalSeen(), now);
                if (expired.Count > 0)
                {
                    lock (trackLock)
                    {
                        var t = Tracked;   // read again: a game may have been tracked since
                        foreach (string k in expired) t.Remove(k);
                        SaveTracked(t);
                    }
                }
                return old == null || Sig(old) != Sig(fresh) || expired.Count > 0;
            }
        }

        Dictionary<string, DateTime> CopyFinalSeen() { lock (sync) return new Dictionary<string, DateTime>(finalSeen); }

        static string Sig(SportsState s)
        {
            return string.Join("\n", s.AllGames.Select(g => g.Signature)) + "|" + string.Join(",", s.Errors.Keys);
        }

        /// <summary>Notes when games finish and when scores change (for the taskbar's score flash).</summary>
        void Absorb(SportsState fresh, SportsState old)
        {
            if (fresh == null) return;
            DateTime now = UtcNow();
            lock (sync)
            {
                foreach (var g in fresh.AllGames)
                {
                    if (g.Final && !finalSeen.ContainsKey(g.Key))
                    {
                        var before = old == null ? null : old.Find(g.Key);
                        finalSeen[g.Key] = before != null && !before.Final ? now : SportsTracking.FinalAt(g, null, now);
                    }
                    foreach (var t in new[] { g.Home, g.Away })
                    {
                        string k = g.Key + ":" + (t.Home ? "h" : "a");
                        string prev;
                        if (t.Score.Length == 0) continue;   // one reading without a score: keep the last one (no flash when it's back)
                        if (lastScore.TryGetValue(k, out prev) && SportsLogic.IsNewScore(prev, t.Score)) scored[k] = now;
                        lastScore[k] = t.Score;
                    }
                }
                if (finalSeen.Count > 2000) finalSeen.Clear();
                if (lastScore.Count > 4000) { lastScore.Clear(); scored.Clear(); }
            }
        }
    }

    // ---- the taskbar item and pop-up --------------------------------------------------------------------------
    public class SportsGames : Widget
    {
        public override string Id { get { return "sports.games"; } }
        public override string Title { get { return "Sports: live games"; } }
        public override string Plugin { get { return "sports"; } }
        public override int Order { get { return 60; } }
        public override double IntervalSeconds { get { return 5; } }   // cheap: the source decides when to fetch
        public override double PanelWidth { get { return 460; } }

        public const double FlashSeconds = 30;
        static readonly Brush Live = Theme.Danger, CardBg = Lumen.Surface2, RowHover = Lumen.Surface2;

        readonly StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
        string lastLook = "";

        SportsSource Src { get { return SportsSource.For(Host); } }

        public override void Update()
        {
            bool changed = Src.EnsureFresh();
            var shown = Src.Shown();
            // logos for the bar, downloaded here (background) so they're ready when it's drawn
            foreach (var g in shown.Take(SportsTracking.MaxOnBar))
                foreach (var t in new[] { g.Away, g.Home })
                    if (t.Logo != null && RadarCache.Peek(t.Logo) == null) RadarCache.Image(t.Logo);
            string look = Look(shown);
            Changed = changed || look != lastLook;
            lastLook = look;
        }

        /// <summary>Everything that decides how the bar looks (so a score flash ending or a logo arriving redraws it).</summary>
        string Look(List<SportsGame> shown)
        {
            return string.Join(";", shown.Take(SportsTracking.MaxOnBar).Select(g => g.Signature
                + (Src.JustScored(g, g.Home, FlashSeconds) ? "!h" : "") + (Src.JustScored(g, g.Away, FlashSeconds) ? "!a" : "")
                + (RadarCache.Peek(g.Home.Logo) != null ? "L" : "") + (RadarCache.Peek(g.Away.Logo) != null ? "L" : ""))) + "#" + shown.Count;
        }

        public override void ForceRefresh() { Src.Invalidate(); }
        public override void OnClick() { Host.TogglePanel(this); }
        protected override FrameworkElement CreateView() { Fill(); return row; }
        public override void Refresh() { Fill(); }

        void Fill()
        {
            row.Orientation = Vertical ? Orientation.Vertical : Orientation.Horizontal;
            row.HorizontalAlignment = Vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            Seg.Fill(row, Segs());
        }

        static FrameworkElement LiveDot(double size)
        {
            return new Ellipse { Width = size, Height = size, Fill = Live, VerticalAlignment = VerticalAlignment.Center };
        }

        static Image LogoImage(string url, double size)
        {
            var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            if (url == null) return img;
            var have = RadarCache.Peek(url);
            if (have != null) { img.Source = have; return img; }
            var disp = img.Dispatcher;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var src = RadarCache.Image(url);
                if (src != null) disp.BeginInvoke(new Action(delegate { img.Source = src; }));
            });
            return img;
        }

        public List<Seg> Segs()
        {
            var segs = new List<Seg>();
            var s = Src.State;
            var shown = Src.Shown();
            DateTime now = Src.UtcNow().ToLocalTime();
            if (shown.Count == 0)
            {
                if (s == null) { segs.Add(Seg.S("…", Theme.Dim).Under("SPORTS")); return segs; }
                int live = s.AllGames.Count(g => g.Live);
                if (live > 0)
                {
                    segs.Add(Seg.Draw(delegate { return LiveDot(7); }, 0));
                    segs.Add(Seg.S(live.ToString(CultureInfo.InvariantCulture), Theme.Fg, 10, true, false, 5).Under(live == 1 ? "LIVE GAME" : "LIVE GAMES"));
                    return segs;
                }
                var next = s.AllGames.Where(g => g.Pre && g.Start != DateTime.MinValue && g.Start > now).OrderBy(g => g.Start).FirstOrDefault();
                if (next != null) segs.Add(Seg.S(next.Start.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant().Replace(" ", ""), Theme.Fg, 10, true)
                                       .Under(next.Start.Date == now.Date ? "NEXT GAME" : "NEXT: " + next.Start.ToString("ddd", CultureInfo.InvariantCulture).ToUpperInvariant()));
                else segs.Add(Seg.S("–", Theme.Dim, 10, true).Under("NO GAMES"));
                return segs;
            }
            foreach (var g in shown.Take(SportsTracking.MaxOnBar))
            {
                var game = g;
                segs.Add(Seg.Draw(delegate { return Vertical ? BarGameVertical(game, now) : BarGame(game, now); }, segs.Count == 0 ? 0 : 16));
            }
            if (shown.Count > SportsTracking.MaxOnBar) segs.Add(Seg.S("+" + (shown.Count - SportsTracking.MaxOnBar), Theme.Dim, 8.5, true, false, 10));
            return segs;
        }

        /// <summary>A value with a small label under it, centred (the bar's usual look).</summary>
        static StackPanel Stacked(TextBlock top, string under, Brush underColor, string tag)
        {
            top.HorizontalAlignment = HorizontalAlignment.Center;
            var cap = Theme.Text(under ?? "", underColor ?? Theme.Dim, 6.5, true);
            cap.HorizontalAlignment = HorizontalAlignment.Center;
            cap.Margin = new Thickness(0, -2, 0, 0);
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Tag = tag };
            st.Children.Add(top);
            st.Children.Add(cap);
            return st;
        }

        /// <summary>One game on the bar: [logo] score-over-name – score-over-name [logo], with the clock and
        /// period on one line under it all (red while live). Before the game: names over records. The side that's behind is dimmed; a score
        /// that just changed is highlighted for a moment.</summary>
        /// <summary>A side taskbar: one line per team (logo or name, then the score), and the status under them.</summary>
        FrameworkElement BarGameVertical(SportsGame g, DateTime now)
        {
            bool scores = !g.Pre && !g.Called;
            int a = g.Away.ScoreNum, h = g.Home.ScoreNum;
            var whole = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Tag = "bar:" + g.Key, Margin = new Thickness(0, 2, 0, 0) };
            foreach (var t in new[] { g.Away, g.Home })
            {
                var line = new Grid { Width = 40, Tag = t.Home ? "home" : "away" };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (t.Logo != null) line.Children.Add(LogoImage(t.Logo, 13));
                else
                {
                    var ab = Theme.Text(t.Abbr, Theme.Dim, 6, true);
                    ab.VerticalAlignment = VerticalAlignment.Center;
                    line.Children.Add(ab);
                }
                Brush c = !scores || a == h ? Theme.Fg : ((t.Home ? h > a : a > h) ? Theme.Fg : Theme.Dim);
                bool flash = scores && Src.JustScored(g, t, FlashSeconds);
                var val = Theme.Text(scores ? (t.Score.Length > 0 ? t.Score : "0") : t.Abbr, flash ? Theme.Warn : c, scores ? 9.5 : 7.5, true);
                val.HorizontalAlignment = HorizontalAlignment.Right;
                val.VerticalAlignment = VerticalAlignment.Center;
                if (flash) val.Tag = "flash";
                Grid.SetColumn(val, 1);
                line.Children.Add(val);
                whole.Children.Add(line);
            }
            string st;
            if (g.Live || g.Final) st = (g.Live ? "● " : "") + SportsLogic.Status(g, now);
            else { string top, bottom; SportsLogic.StatusParts(g, now, out top, out bottom); st = top; }
            var status = Theme.Text(st, g.Live ? Live : Theme.Dim, 6, true);
            status.HorizontalAlignment = HorizontalAlignment.Center;
            status.MaxWidth = 46;
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            status.Tag = "status";
            whole.Children.Add(status);
            whole.ToolTip = g.Name + "\n" + SportsLogic.Status(g, now);
            return whole;
        }

        FrameworkElement BarGame(SportsGame g, DateTime now)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            bool scores = !g.Pre && !g.Called;
            int a = g.Away.ScoreNum, h = g.Home.ScoreNum;
            Func<SportsTeam, Brush> color = t => !scores || a == h ? Theme.Fg : ((t.Home ? h > a : a > h) ? Theme.Fg : Theme.Dim);
            Func<SportsTeam, FrameworkElement> side = t =>
            {
                TextBlock top;
                string under;
                if (scores)
                {
                    bool flash = Src.JustScored(g, t, FlashSeconds);
                    top = Theme.Text(t.Score.Length > 0 ? t.Score : "0", flash ? Theme.Warn : color(t), 10, true);
                    if (flash) top.Tag = "flash";
                    under = t.Abbr;
                }
                else
                {
                    top = Theme.Text(t.Abbr, Theme.Fg, 9.5, true);
                    under = t.Record ?? "";
                }
                var st = Stacked(top, under, scores ? color(t) : Theme.Dim, t.Home ? "home" : "away");
                st.MinWidth = 20;
                return st;
            };
            if (g.Away.Logo != null) { var li = LogoImage(g.Away.Logo, 14); li.Margin = new Thickness(0, 0, 5, 0); p.Children.Add(li); }
            p.Children.Add(side(g.Away));
            var mid = Theme.Text(scores ? "–" : g.Neutral ? "vs" : "@", Theme.Dim, scores ? 9 : 8.5);
            mid.Margin = new Thickness(5, 0, 5, 0);
            mid.VerticalAlignment = scores ? VerticalAlignment.Top : VerticalAlignment.Center;   // level with the scores, not the names
            if (scores) mid.Margin = new Thickness(5, 1, 5, 0);
            p.Children.Add(mid);
            p.Children.Add(side(g.Home));
            if (g.Home.Logo != null) { var li = LogoImage(g.Home.Logo, 14); li.Margin = new Thickness(5, 0, 0, 0); p.Children.Add(li); }

            // the status on one line under the whole game: red while live
            var status = Theme.Text((g.Live ? "● " : "") + SportsLogic.Status(g, now), g.Live ? Live : Theme.Dim, 6.5, true);
            status.HorizontalAlignment = HorizontalAlignment.Center;
            status.Margin = new Thickness(0, -1, 0, 0);
            status.Tag = "status";
            var whole = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Tag = "bar:" + g.Key };
            p.HorizontalAlignment = HorizontalAlignment.Center;
            whole.Children.Add(p);
            whole.Children.Add(status);
            return whole;
        }

        // ---- right-click menu ----
        public override List<MenuEntry> MenuItems()
        {
            var list = new List<MenuEntry>();
            var on = Src.Leagues;
            list.Add(MenuEntry.Header("Leagues"));
            foreach (var lg in SportsLeague.All)
            {
                var l = lg;
                list.Add(MenuEntry.Check(l.Name, on.Contains(l.Key), delegate { Src.SetLeague(l.Key, !Src.Leagues.Contains(l.Key)); Host.RequestUpdate(this); }));
            }
            var teams = Src.Teams;
            if (teams.Count > 0)
            {
                list.Add(MenuEntry.Separator());
                list.Add(MenuEntry.Header("Your teams (untick to stop following)"));
                foreach (string t in teams)
                {
                    string key = t;
                    list.Add(MenuEntry.Check(Src.TeamName(key), true, delegate { Src.RemoveFavorite(key); Host.NotifyUpdated(this, true); }));
                }
            }
            if (Src.Tracked.Count > 0)
            {
                list.Add(MenuEntry.Separator());
                list.Add(MenuEntry.Item("Stop tracking all games", delegate { Src.UntrackAll(); Host.NotifyUpdated(this, true); }));
            }
            return list;
        }

        // ---- pop-up ----
        static Border Button(string text, Brush color, string tag, string tip, Action click)
        {
            var t = Lumen.Text(text, color, 8, true);
            var b = new Border { Child = t, Padding = new Thickness(7, 2, 7, 2), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent,
                                 Cursor = Cursors.Hand, Tag = tag, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
            b.MouseEnter += delegate { b.Background = Lumen.Surface3; };
            b.MouseLeave += delegate { b.Background = Brushes.Transparent; };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; click(); };
            return b;
        }

        void Open(string url)
        {
            string safe = SportsLogic.SafeUrl(url);
            if (safe == null) return;
            try { Process.Start(safe); } catch (Exception e) { Log.Error("sports: opening a link", e); }
        }

        void Changed2() { Host.NotifyUpdated(this, true); }

        public override void BuildPanel(PanelBuilder p)
        {
            var s = Src.State;
            DateTime now = Src.UtcNow().ToLocalTime();
            var top = new DockPanel { Margin = new Thickness(0, 0, 32, 0) };
            var updated = Lumen.Text(s == null ? "" : "updated " + s.Updated.ToString("h:mm:ss tt", CultureInfo.InvariantCulture), Lumen.Muted, 8);
            DockPanel.SetDock(updated, Dock.Right);
            top.Children.Add(updated);
            top.Children.Add(Lumen.Text("Sports", Lumen.Ink, 13, true));
            p.Add(top);
            if (s == null) { p.Line("Loading scores…", Lumen.Muted, 9); return; }
            if (s.Errors.Count > 0)
                p.Line("Couldn't update " + string.Join(", ", s.Errors.Keys.Select(k => SportsLeague.Find(k)).Where(l => l != null).Select(l => l.Short)) + " (showing the last scores)", Lumen.Warning, 8);

            var shown = Src.Shown();
            var tracked = Src.Tracked;
            if (shown.Count > 0)
            {
                p.Head("TRACKING", Lumen.Blue);
                foreach (var g in shown) p.Add(Card(g, tracked.ContainsKey(g.Key), now));
            }
            else p.Line("Click any game below to put it on the taskbar. Tap ☆ on a team in a tracked game to follow all of its games.", Lumen.Muted, 8.5);

            var all = s.AllGames.ToList();
            var allLive = all.Where(g => g.Live).ToList();
            // a college Saturday has 100+ games on at once: show the ones you track, then ranked teams, up to a limit
            // (every card has two logos, and hundreds of them would push the radar out of the shared image cache)
            var live = SportsLogic.PickLive(allLive, tracked, MaxLive);
            var next = all.Where(g => g.Pre).OrderBy(g => g.Start).Take(24).ToList();
            var done = all.Where(g => g.Final).OrderByDescending(g => g.Start).Take(12).ToList();
            Section(p, "LIVE NOW (" + allLive.Count + ")", live, tracked, now, Live);
            if (live.Count == 0) p.Line("No games on right now.", Lumen.Muted, 8.5);
            else if (allLive.Count > live.Count) p.Line("+" + (allLive.Count - live.Count) + " more live games: track a team to keep its game here", Lumen.Muted, 8);
            if (next.Count > 0) Section(p, "UP NEXT", next, tracked, now, Lumen.Blue);
            if (done.Count > 0) Section(p, "FINAL", done, tracked, now, null);
            if (Src.Leagues.Count == 0) p.Line("No leagues switched on: right-click the sports item to pick some.", Lumen.Warning, 8.5);
            var credit = Lumen.Text("Scores from ESPN · leagues: right-click the sports item", Lumen.Muted, 7);
            credit.Margin = new Thickness(0, 10, 0, 0);
            p.Add(credit);
        }

        public const int MaxLive = 40;

        void Section(PanelBuilder p, string head, List<SportsGame> games, Dictionary<string, DateTime> tracked, DateTime now, Brush color)
        {
            p.Head(head, color);
            string lastLeague = null;
            foreach (var g in games.OrderBy(x => SportsLeague.IndexOf(x.League)).ThenBy(x => x.Final ? -x.Start.Ticks : x.Start.Ticks))
            {
                if (g.League != lastLeague)
                {
                    var lg = g.LeagueInfo;
                    var h = Lumen.Text(lg == null ? g.League : lg.Name.ToUpperInvariant(), Lumen.Muted, 7.5, true);
                    h.Margin = new Thickness(0, 6, 0, 2);
                    p.Add(h);
                    lastLeague = g.League;
                }
                p.Add(Row(g, tracked.ContainsKey(g.Key), now));
            }
        }

        /// <summary>One game in the lists: click to track / stop tracking.</summary>
        FrameworkElement Row(SportsGame g, bool isTracked, DateTime now)
        {
            var row = new Border { Padding = new Thickness(6, 3, 6, 3), CornerRadius = Lumen.RadiusMd, Background = Brushes.Transparent,
                                   Cursor = Cursors.Hand, Tag = "game:" + g.Key, ToolTip = g.Name + (g.LongDetail.Length > 0 ? "\n" + g.LongDetail : "") + "\nClick to " + (isTracked ? "stop tracking" : "track it on the taskbar") };
            var dock = new DockPanel();
            var action = Lumen.Text(isTracked ? "✓ Tracking" : "+ Track", isTracked ? Lumen.Blue : Lumen.Muted, 7.5, true);
            action.Opacity = isTracked ? 1 : 0;
            action.Width = 72; action.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(action, Dock.Right);
            dock.Children.Add(action);
            var status = new StackPanel { Orientation = Orientation.Horizontal, Width = 78 };
            if (g.Live) { var d = LiveDot(5); d.Margin = new Thickness(0, 0, 4, 0); status.Children.Add(d); }
            var st = Lumen.Text(g.Live ? SportsLogic.Status(g, now).ToLowerInvariant() : g.Final ? g.Detail : SportsLogic.StartText(g, now), g.Live ? Live : Lumen.Muted, 7.5, g.Live);
            st.TextTrimming = TextTrimming.CharacterEllipsis;
            status.Children.Add(st);
            DockPanel.SetDock(status, Dock.Left);
            dock.Children.Add(status);
            var teams = new Grid();
            teams.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            teams.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bool scores = !g.Pre && !g.Called;
            int a = g.Away.ScoreNum, h = g.Home.ScoreNum;
            int c = 0;
            foreach (var t in new[] { g.Away, g.Home })
            {
                bool ahead = !scores || a == h || (t.Home ? h > a : a > h);
                var cell = new StackPanel { Orientation = Orientation.Horizontal };
                var logo = LogoImage(t.Logo, 14); logo.Margin = new Thickness(0, 0, 5, 0);
                cell.Children.Add(logo);
                if (t.Rank != null) { var r = Lumen.Text(t.Rank.ToString(), Lumen.Muted, 6.5); r.Margin = new Thickness(0, 0, 3, 0); cell.Children.Add(r); }
                var name = Lumen.Text(t.Abbr, ahead ? Lumen.Ink : Lumen.Muted, 9, true);
                name.Width = 44; name.TextTrimming = TextTrimming.CharacterEllipsis;
                cell.Children.Add(name);
                if (scores) cell.Children.Add(Lumen.Text(t.Score.Length > 0 ? t.Score : "0", ahead ? Lumen.Ink : Lumen.Muted, 9.5, true));
                Grid.SetColumn(cell, c++);
                teams.Children.Add(cell);
            }
            dock.Children.Add(teams);
            row.Child = dock;
            row.MouseEnter += delegate { row.Background = RowHover; action.Opacity = 1; };
            row.MouseLeave += delegate { row.Background = Brushes.Transparent; action.Opacity = isTracked ? 1 : 0; };
            string key = g.Key;
            row.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; Src.Track(key, !Src.IsTracked(key)); Changed2(); };
            return row;
        }

        /// <summary>A tracked game in detail.</summary>
        FrameworkElement Card(SportsGame g, bool isTracked, DateTime now)
        {
            var lg = g.LeagueInfo;
            var card = new Border { Background = CardBg, CornerRadius = Lumen.RadiusMd, Padding = new Thickness(12), Margin = new Thickness(0, 2, 0, 6), Tag = "card:" + g.Key };
            var stack = new StackPanel();
            // league · status, and stop tracking
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            if (isTracked)
            {
                string key = g.Key;
                var x = Button("✕", Lumen.Muted, "untrack:" + key, "Stop tracking", delegate { Src.Track(key, false); Changed2(); });
                DockPanel.SetDock(x, Dock.Right);
                head.Children.Add(x);
            }
            var hs = new StackPanel { Orientation = Orientation.Horizontal };
            hs.Children.Add(Lumen.Text((lg == null ? g.League : lg.Short) + "   ", Lumen.Muted, 7.5, true));
            if (g.Live) { var d = LiveDot(6); d.Margin = new Thickness(0, 0, 5, 0); hs.Children.Add(d); }
            hs.Children.Add(Lumen.Text(g.Live ? g.LongDetail : g.Final ? g.LongDetail : SportsLogic.StartText(g, now) + (g.Broadcast != null ? "  ·  " + g.Broadcast : ""),
                                       g.Live ? Live : Lumen.Muted, 8, true));
            head.Children.Add(hs);
            stack.Children.Add(head);

            // teams with line score
            var grid = new Grid();
            // the team batting / playing first can be a period ahead (top of an inning): show every column, blank where
            // the other side hasn't played it yet; a long game shows its last 10
            int lines = Math.Max(g.Away.Lines.Count, g.Home.Lines.Count);
            int firstLine = Math.Max(0, lines - 10);
            string det = (g.Detail ?? "") + " " + (g.LongDetail ?? "");
            bool shootout = det.IndexOf("SO", StringComparison.Ordinal) >= 0 || det.IndexOf("shootout", StringComparison.OrdinalIgnoreCase) >= 0;
            bool showLines = lines > 0 && !g.Pre && !g.Called;
            lines -= firstLine;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (showLines) for (int i = 0; i < lines; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            int scoreCol = grid.ColumnDefinitions.Count - 1;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (showLines)
            {
                for (int i = 0; i < lines; i++)
                {
                    var hl = Lumen.Text(SportsLogic.PeriodLabel(lg, firstLine + i, shootout), Lumen.Muted, 6.5, true);
                    hl.HorizontalAlignment = HorizontalAlignment.Center;
                    Grid.SetColumn(hl, 2 + i);
                    grid.Children.Add(hl);
                }
                var tl = Lumen.Text("T", Lumen.Muted, 6.5, true);
                tl.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(tl, scoreCol);
                grid.Children.Add(tl);
            }
            int a = g.Away.ScoreNum, h = g.Home.ScoreNum;
            int r = 1;
            foreach (var t in new[] { g.Away, g.Home })
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                bool ahead = g.Pre || a == h || (t.Home ? h > a : a > h);
                var logo = LogoImage(t.Logo, 26);
                logo.Margin = new Thickness(0, 3, 10, 3);
                Grid.SetRow(logo, r); grid.Children.Add(logo);
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
                if (t.Rank != null) { var rk = Lumen.Text(t.Rank.ToString(), Lumen.Muted, 8); rk.Margin = new Thickness(0, 0, 4, 0); nameRow.Children.Add(rk); }
                var nm = Lumen.Text(t.Name.Length > 0 ? t.Name : t.Abbr, ahead ? Lumen.Ink : Lumen.Muted, 10, true);
                nm.TextTrimming = TextTrimming.CharacterEllipsis;
                // a row in a StackPanel never trims by itself: leave room for the logo, the inning columns, the score, the rank,
                // the ball and the star, or a long name ("Arizona Diamondbacks") runs over a 9-inning line score
                nm.MaxWidth = Math.Max(60, 436 - 36 - 42 - (showLines ? lines * 20 : 0) - 70);
                nameRow.Children.Add(nm);
                if (g.Possession != null && g.Possession == t.Id && g.Live)
                {
                    var ball = new System.Windows.Shapes.Path { Data = Geometry.Parse("M7,0 L7,8 L0,4 Z"), Fill = g.RedZone ? Live : Lumen.Warning, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    ball.ToolTip = "Has the ball";
                    nameRow.Children.Add(ball);
                }
                var team = t;
                bool fav = Src.IsFavorite(g.League, t);
                var star = Button(fav ? "★" : "☆", fav ? Lumen.Warning : Lumen.Muted, "fav:" + g.League + ":" + t.Id,
                                  fav ? "Stop following " + t.Name : "Follow " + t.Name + ": its games go on the taskbar automatically",
                                  delegate { Src.SetFavorite(g.League, team, !Src.IsFavorite(g.League, team)); Changed2(); });
                star.Padding = new Thickness(4, 0, 4, 0);
                star.Margin = new Thickness(2, 0, 0, 0);
                if (t.Id.Length > 0) nameRow.Children.Add(star);
                info.Children.Add(nameRow);
                if (t.Record != null) info.Children.Add(Lumen.Text(t.Record, Lumen.Muted, 7.5));
                Grid.SetRow(info, r); Grid.SetColumn(info, 1); grid.Children.Add(info);
                if (showLines)
                {
                    for (int i = 0; i < lines; i++)
                    {
                        var cell = Lumen.Text(firstLine + i < t.Lines.Count ? t.Lines[firstLine + i] : "", Lumen.Muted, 8);
                        cell.HorizontalAlignment = HorizontalAlignment.Center;
                        Grid.SetRow(cell, r); Grid.SetColumn(cell, 2 + i); grid.Children.Add(cell);
                    }
                }
                var sc = Lumen.Text(g.Pre || g.Called ? "" : (t.Score.Length > 0 ? t.Score : "0"), Src.JustScored(g, t, FlashSeconds) ? Lumen.Warning : ahead ? Lumen.Ink : Lumen.Muted, 16, true);
                sc.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetRow(sc, r); Grid.SetColumn(sc, scoreCol); grid.Children.Add(sc);
                r++;
            }
            stack.Children.Add(grid);

            // situation
            string sit = g.Situation ?? SportsLogic.Count(g);
            if (g.Live && sit != null)
            {
                var poss = g.Possession == null ? null : (g.Possession == g.Home.Id ? g.Home : g.Possession == g.Away.Id ? g.Away : null);
                var line = Lumen.Text(sit + (poss != null && g.Situation != null ? "  ·  " + poss.Abbr + " ball" : "") + (g.RedZone ? "  ·  red zone" : ""),
                                      g.RedZone ? Live : Lumen.Ink, 9, true);
                line.Margin = new Thickness(0, 6, 0, 0);
                line.Tag = "situation";
                stack.Children.Add(line);
            }
            if (g.Live && g.LastPlay != null)
            {
                var lp = Lumen.Text(g.LastPlay, Lumen.Muted, 8);
                lp.TextWrapping = TextWrapping.Wrap;
                lp.Margin = new Thickness(0, 3, 0, 0);
                lp.Tag = "lastplay";
                stack.Children.Add(lp);
            }
            var field = SportsLogic.Field(g);
            if (field != null) stack.Children.Add(FieldView(g, field));
            if (g.Live && g.HomeWin != null) stack.Children.Add(WinBar(g));

            // footer: TV · venue · note · link
            var foot = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (g.Url != null)
            {
                string url = g.Url;
                var open = Button("ESPN ↗", Lumen.Muted, "open:" + g.Key, "Open this game on ESPN", delegate { Open(url); });
                DockPanel.SetDock(open, Dock.Right);
                foot.Children.Add(open);
            }
            var bits = new List<string>();
            if (g.Note != null) bits.Add(g.Note);
            if (!g.Pre && g.Broadcast != null) bits.Add(g.Broadcast);
            if (g.Venue != null) bits.Add(g.Venue);
            var ft = Lumen.Text(string.Join("  ·  ", bits), Lumen.Muted, 7.5);
            ft.TextTrimming = TextTrimming.CharacterEllipsis;
            foot.Children.Add(ft);
            stack.Children.Add(foot);
            card.Child = stack;
            return card;
        }

        public static readonly Brush Turf = Theme.B("#1d5a36"), TurfAlt = Theme.B("#21653d"), YardLineBrush = Theme.B("#59FFFFFF"), YardNumber = Theme.B("#B0FFFFFF"),
                                     Scrimmage = Theme.B("#5ca8ff"), FirstDownLine = Theme.B("#ffd84a"), BallFill = Theme.B("#a5622a");

        /// <summary>One vertical line (or the ball) at a spot 0..1 across the field: two star columns meet there.</summary>
        static Grid At(double pos, FrameworkElement mark, double halfWidth)
        {
            pos = Math.Max(0, Math.Min(1, pos));
            var g = new Grid { IsHitTestVisible = true };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, pos), GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - pos), GridUnitType.Star) });
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            mark.Margin = new Thickness(0, mark.Margin.Top, -halfWidth, mark.Margin.Bottom);
            g.Children.Add(mark);
            return g;
        }

        static Border EndZone(SportsTeam t, Color fallback, bool left)
        {
            var c = SportsLogic.Visible(t.Color, fallback);
            var name = Lumen.Text(t.Abbr, Brushes.White, 6.5, true);
            name.LayoutTransform = new RotateTransform(left ? -90 : 90);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.Opacity = 0.95;
            return new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD0, c.R, c.G, c.B)), Child = name, ClipToBounds = true,
                Tag = left ? "endzone:away" : "endzone:home", ToolTip = t.Name.Length > 0 ? t.Name + "'s end zone" : null
            };
        }

        /// <summary>A small football field: away end zone on the left, home on the right, the ball where the play is,
        /// the line of scrimmage in blue, the line to gain in yellow, and an arrow for which way the offence is going.</summary>
        public static FrameworkElement FieldView(SportsGame g, SportsLogic.FieldInfo f)
        {
            var outer = new Grid { Height = 44 };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8, GridUnitType.Star) });
            outer.Children.Add(EndZone(g.Away, Color.FromRgb(0x9a, 0xa4, 0xb2), true));
            var homeZone = EndZone(g.Home, Color.FromRgb(0x59, 0x7f, 0x88), false);
            Grid.SetColumn(homeZone, 2);
            outer.Children.Add(homeZone);

            var turf = new Grid { Background = Turf };
            Grid.SetColumn(turf, 1);
            // ten 10-yard strips, alternating shades, with a line at each 10
            var strips = new Grid();
            for (int i = 0; i < 10; i++)
            {
                strips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var strip = new Border { Background = i % 2 == 0 ? Turf : TurfAlt, BorderBrush = YardLineBrush, BorderThickness = new Thickness(i == 0 ? 1 : 0, 0, 1, 0) };
                Grid.SetColumn(strip, i);
                strips.Children.Add(strip);
            }
            turf.Children.Add(strips);
            // 10 20 30 40 50 40 30 20 10, each centred on its line
            var numbers = new Grid { IsHitTestVisible = false };
            for (int i = 0; i < 20; i++) numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int k = 1; k <= 9; k++)
            {
                var n = Lumen.Text(((k <= 5 ? k : 10 - k) * 10).ToString(CultureInfo.InvariantCulture), YardNumber, 6, true);
                n.HorizontalAlignment = HorizontalAlignment.Center;
                n.VerticalAlignment = VerticalAlignment.Bottom;
                n.Margin = new Thickness(0, 0, 0, 1);
                Grid.SetColumn(n, 2 * k - 1); Grid.SetColumnSpan(n, 2);
                numbers.Children.Add(n);
            }
            turf.Children.Add(numbers);

            if (f.FirstDown != null)
                turf.Children.Add(At(f.FirstDown.Value, new System.Windows.Shapes.Rectangle { Width = 2, Fill = FirstDownLine, Tag = "firstdown", ToolTip = "First down" }, 1));
            turf.Children.Add(At(f.Ball, new System.Windows.Shapes.Rectangle { Width = 2, Fill = Scrimmage, Tag = "scrimmage", ToolTip = "Line of scrimmage" }, 1));
            if (f.Dir != 0)
            {
                // which way the offence is heading, just past the ball
                var arrowColor = f.Offense == null ? Colors.White : SportsLogic.Visible(f.Offense.Color, Colors.White);
                var arrow = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(f.Dir > 0 ? "M0,0 L7,5 L0,10 Z" : "M7,0 L0,5 L7,10 Z"), Fill = Brushes.White, Stroke = new SolidColorBrush(arrowColor), StrokeThickness = 1,
                    Width = 8, Height = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -12, 0, 0), Tag = f.Dir > 0 ? "dir:right" : "dir:left",
                    ToolTip = f.Offense == null ? null : f.Offense.Abbr + " heading this way"
                };
                turf.Children.Add(At(f.Ball, arrow, f.Dir > 0 ? 16 : -8));
            }
            var ball = new System.Windows.Shapes.Ellipse
            {
                Width = 13, Height = 8, Fill = BallFill, Stroke = Brushes.White, StrokeThickness = 1.2, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -12, 0, 0), Tag = "ball", ToolTip = g.Situation ?? "The ball"
            };
            turf.Children.Add(At(f.Ball, ball, 6.5));
            outer.Children.Add(turf);
            return new Border { CornerRadius = Lumen.RadiusMd, ClipToBounds = true, Margin = new Thickness(0, 7, 0, 0), Child = outer, Tag = "field", SnapsToDevicePixels = true };
        }

        /// <summary>Win chance as a two-colour bar in the teams' colours.</summary>
        static FrameworkElement WinBar(SportsGame g)
        {
            double home = Math.Max(0, Math.Min(1, g.HomeWin.Value)), away = 1 - home;
            var box = new StackPanel { Margin = new Thickness(0, 7, 0, 0), Tag = "winbar" };
            var labels = new DockPanel();
            var hl = Lumen.Text(g.Home.Abbr + " " + Wx.R(home * 100) + "%", Lumen.Muted, 7.5, true);
            DockPanel.SetDock(hl, Dock.Right);
            labels.Children.Add(hl);
            labels.Children.Add(Lumen.Text(g.Away.Abbr + " " + Wx.R(away * 100) + "%   ·   chance to win", Lumen.Muted, 7.5, true));
            box.Children.Add(labels);
            var bar = new Grid { Height = 4, Margin = new Thickness(0, 2, 0, 0) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, away), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, home), GridUnitType.Star) });
            var ac = SportsLogic.Visible(g.Away.Color, Color.FromRgb(0x9a, 0xa4, 0xb2));
            var hc = SportsLogic.Visible(g.Home.Color, Color.FromRgb(0x59, 0x7f, 0x88));
            var ar = new Border { Background = new SolidColorBrush(ac), CornerRadius = new CornerRadius(2, 0, 0, 2), Margin = new Thickness(0, 0, 1, 0) };
            var hr = new Border { Background = new SolidColorBrush(hc), CornerRadius = new CornerRadius(0, 2, 2, 0) };
            Grid.SetColumn(hr, 1);
            bar.Children.Add(ar); bar.Children.Add(hr);
            box.Children.Add(bar);
            return box;
        }
    }
}
