// Weather section: conditions, wind, ocean, alerts. They share one data source and one pop-up.
// Data (free, no keys): Open-Meteo forecast + marine, NWS alerts, NHC storms, USGS earthquakes,
// ip-api.com for automatic location.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TaskbarWidgets.Widgets
{
    /// <summary>One finished fetch. Never changed after it is published.</summary>
    public class WxState
    {
        public object Wx, Marine, LocalAlerts, NaAlerts, Storms, Quakes;
        public EnsoInfo Enso;             // El Niño / La Niña (NOAA), the same for every location
        public double? MarineDistKm;
        public double? Lat, Lon;          // where the forecast is for (centres the radar)
        public bool Imperial = true;
        public string Place, LocKey;
        public List<string> Errors = new List<string>();
        public DateTime Time = DateTime.Now;

        public WxState Copy() { var c = (WxState)MemberwiseClone(); c.Errors = new List<string>(Errors); return c; }
    }

    public class WeatherSource
    {
        const int RefreshSeconds = 600, RetrySeconds = 60;

        /// <summary>Wait before retrying after the given number of failed fetches in a row: 60 s, 120 s, 240 s, ... up to the normal 600 s.</summary>
        public static int RetryDelay(int failures)
        {
            if (failures <= 1) return RetrySeconds;
            int n = Math.Min(failures - 1, 5);
            return Math.Min(RetrySeconds << n, RefreshSeconds);
        }
        static readonly Dictionary<Host, WeatherSource> Sources = new Dictionary<Host, WeatherSource>();

        public static WeatherSource For(Host host)
        {
            lock (Sources)
            {
                WeatherSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new WeatherSource(host.Config); Sources[host] = s; }
                return s;
            }
        }

        readonly Config cfg;
        readonly object fetchLock = new object();
        volatile WxState state;
        long freshUntilTicks;
        int failedFetches;   // in a row; spaces out retries so a long outage isn't hit every minute
        int version;
        EnsoInfo ensoCache;                          // NOAA updates it weekly: downloaded at most every few hours
        DateTime ensoAtUtc = DateTime.MinValue;
        const double EnsoHours = 6;

        public WeatherSource(Config config) { cfg = config; }

        public WxState State { get { return state; } }

        /// <summary>Test hook: show this data and never fetch.</summary>
        volatile bool testMode;

        public void SetTestState(WxState s)
        {
            testMode = true;   // never touch the network again (even when s is null)
            state = s;
            Interlocked.Exchange(ref freshUntilTicks, long.MaxValue);
        }

        public bool Imperial { get { return cfg.GetStr("settings", "weather", "units") != "metric"; } }

        object Setting(string key) { return cfg.Get("settings", "weather", key); }
        void Set(string key, object value) { cfg.Set("settings", "weather", key, value); }

        /// <summary>Held around "is the place still X? then save Y": a place typed in at that moment must not land in between.</summary>
        readonly object placeLock = new object();

        /// <summary>Is the place set in Settings still this one? A fetch takes a while; if the place was changed
        /// meanwhile, what it found must not be saved over the new choice.</summary>
        bool StillAt(double? lat, double? lon)
        {
            double? nowLat = J.ToNum(Setting("lat")), nowLon = J.ToNum(Setting("lon"));
            if (!ValidLatLon(lat, lon)) return !ValidLatLon(nowLat, nowLon);
            return nowLat == lat && nowLon == lon;
        }

        public void Invalidate()
        {
            Interlocked.Increment(ref version);
            Interlocked.Exchange(ref freshUntilTicks, 0);
        }

        /// <summary>Fetch if the data is old. Only one caller fetches; the rest return at once.
        /// Returns true when new data was published.</summary>
        public bool EnsureFresh()
        {
            if (testMode) return false;
            if (state != null && Host.Mono() < Interlocked.Read(ref freshUntilTicks)) return false;
            if (!Monitor.TryEnter(fetchLock)) return false;
            try
            {
                if (state != null && Host.Mono() < Interlocked.Read(ref freshUntilTicks)) return false;
                int v = Thread.VolatileRead(ref version);
                WxState before = state;
                WxState s = Fetch(before);
                state = s;
                bool settingsChanged = v != Thread.VolatileRead(ref version);   // units / location changed mid-fetch
                bool ok = s.Wx != null && s.Errors.Count == 0;
                failedFetches = ok || settingsChanged ? 0 : Math.Min(failedFetches + 1, 10);
                int wait = settingsChanged ? 0 : (ok ? RefreshSeconds : RetryDelay(failedFetches));
                Interlocked.Exchange(ref freshUntilTicks, Host.Mono() + wait * TimeSpan.TicksPerSecond);
                return !ReferenceEquals(s, before);
            }
            finally { Monitor.Exit(fetchLock); }
        }

        static readonly Dictionary<string, string> UsStates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "AL", "Alabama" }, { "AK", "Alaska" }, { "AZ", "Arizona" }, { "AR", "Arkansas" }, { "CA", "California" }, { "CO", "Colorado" }, { "CT", "Connecticut" }, { "DE", "Delaware" }, { "FL", "Florida" }, { "GA", "Georgia" }, { "HI", "Hawaii" }, { "ID", "Idaho" }, { "IL", "Illinois" }, { "IN", "Indiana" }, { "IA", "Iowa" }, { "KS", "Kansas" }, { "KY", "Kentucky" }, { "LA", "Louisiana" }, { "ME", "Maine" }, { "MD", "Maryland" }, { "MA", "Massachusetts" }, { "MI", "Michigan" }, { "MN", "Minnesota" }, { "MS", "Mississippi" }, { "MO", "Missouri" }, { "MT", "Montana" }, { "NE", "Nebraska" }, { "NV", "Nevada" }, { "NH", "New Hampshire" }, { "NJ", "New Jersey" }, { "NM", "New Mexico" }, { "NY", "New York" }, { "NC", "North Carolina" }, { "ND", "North Dakota" }, { "OH", "Ohio" }, { "OK", "Oklahoma" }, { "OR", "Oregon" }, { "PA", "Pennsylvania" }, { "RI", "Rhode Island" }, { "SC", "South Carolina" }, { "SD", "South Dakota" }, { "TN", "Tennessee" }, { "TX", "Texas" }, { "UT", "Utah" }, { "VT", "Vermont" }, { "VA", "Virginia" }, { "WA", "Washington" }, { "WV", "West Virginia" }, { "WI", "Wisconsin" }, { "WY", "Wyoming" }, { "DC", "District of Columbia" }
        };

        /// <summary>The state an NWS zone code ("TXZ211") is in; null for marine zones ("GMZ…", "AMZ…": Gulf, Atlantic…).</summary>
        public static string ZoneState(string ugc)
        {
            if (ugc == null || ugc.Length < 3) return null;
            string st = ugc.Substring(0, 2).ToUpperInvariant();
            return UsStates.ContainsKey(st) || st == "PR" || st == "GU" || st == "VI" || st == "AS" || st == "MP" ? st : null;
        }

        /// <summary>The search result to use. "Austin, TX" / "Paris, Texas" / "Paris, France": prefer the one whose state or
        /// country matches what follows the comma (US states by their two-letter code too); otherwise the first.</summary>
        public static object PickPlace(IList hits, string hint)
        {
            var list = hits == null ? new List<object>() : hits.Cast<object>().ToList();
            hint = (hint ?? "").Trim();
            if (hint.Length > 0)
            {
                string state;
                if (UsStates.TryGetValue(hint, out state))
                {
                    var us = list.FirstOrDefault(h => string.Equals(J.Str(h, "admin1"), state, StringComparison.OrdinalIgnoreCase)
                                                      && string.Equals(J.Str(h, "country_code"), "US", StringComparison.OrdinalIgnoreCase));
                    if (us != null) return us;
                }
                var match = list.FirstOrDefault(h => new[] { J.Str(h, "admin1"), J.Str(h, "country"), J.Str(h, "country_code") }
                    .Any(v => v != null && (v.Equals(hint, StringComparison.OrdinalIgnoreCase) || v.StartsWith(hint, StringComparison.OrdinalIgnoreCase))));
                if (match != null) return match;
            }
            return list.FirstOrDefault();
        }

        public static bool ValidLatLon(double? lat, double? lon)
        {
            return lat.HasValue && lon.HasValue && lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180;
        }

        WxState Fetch(WxState prev)
        {
            bool imperial = Imperial;
            double? lat = J.ToNum(Setting("lat")), lon = J.ToNum(Setting("lon"));
            string place = Setting("place") as string;
            if (!ValidLatLon(lat, lon))
            {
                try
                {
                    object r = Http.GetJson("http://ip-api.com/json/?fields=lat,lon,city,regionName,countryCode", 10000);
                    lat = J.Num(r, "lat"); lon = J.Num(r, "lon");
                    if (!ValidLatLon(lat, lon)) throw new Exception("no usable location in the reply");
                    place = string.Join(", ", new[] { J.Str(r, "city"), J.Str(r, "regionName") }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (place.Length == 0) place = "Current location";
                    lock (placeLock)
                    {
                        if (StillAt(null, null))   // still "find it for me" (no place was typed in while this ran)
                        {
                            Set("lat", lat); Set("lon", lon); Set("place", place); Set("ocean_lat", null); Set("ocean_lon", null);
                            cfg.Save();
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.Error("weather: finding location", e);
                    if (prev != null)
                    {
                        // keep showing what we had, but say the location lookup failed (and retry sooner)
                        var kept = prev.Copy();
                        if (!kept.Errors.Contains("location")) kept.Errors.Add("location");
                        return kept;
                    }
                    var failed = new WxState { Imperial = imperial, Place = place };
                    failed.Errors.Add("location");
                    return failed;
                }
            }
            double la = lat.Value, lo = lon.Value;
            string locKey = Http.Num(la, "0.000") + "|" + Http.Num(lo, "0.000");
            var s = new WxState { Imperial = imperial, Place = place, LocKey = locKey, Lat = la, Lon = lo };

            double? oLat = J.ToNum(Setting("ocean_lat")), oLon = J.ToNum(Setting("ocean_lon"));
            var jobs = new Dictionary<string, Func<object>>();
            jobs["wx"] = delegate
            {
                return Http.GetJson("https://api.open-meteo.com/v1/forecast?latitude=" + Http.Num(la) + "&longitude=" + Http.Num(lo)
                    + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,dew_point_2m,wind_speed_10m,"
                    + "wind_direction_10m,wind_gusts_10m,weather_code,pressure_msl,uv_index,visibility,precipitation,cloud_cover,is_day"
                    + "&hourly=temperature_2m,precipitation_probability,precipitation,wind_speed_10m,wind_gusts_10m&forecast_hours=73"   // trend arrow + the 3-day graphs
                    + "&precipitation_unit=" + (imperial ? "inch" : "mm")
                    + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,"
                    + "wind_speed_10m_max,wind_gusts_10m_max,wind_direction_10m_dominant,sunrise,sunset"
                    + "&temperature_unit=" + (imperial ? "fahrenheit" : "celsius")
                    + "&wind_speed_unit=" + (imperial ? "mph" : "kmh") + "&timezone=auto&forecast_days=" + WeatherPanel.ForecastDays);
            };
            double? marineDist = null;
            jobs["marine"] = delegate
            {
                if (!ValidLatLon(oLat, oLon))
                {
                    var found = FindOceanPoint(la, lo);
                    if (found == null) return null;
                    oLat = found[0]; oLon = found[1];
                    lock (placeLock) if (StillAt(la, lo)) { Set("ocean_lat", oLat); Set("ocean_lon", oLon); cfg.Save(); }   // not if the place changed meanwhile
                }
                object m = Http.GetJson("https://marine-api.open-meteo.com/v1/marine?latitude=" + Http.Num(oLat.Value, "0.###")
                    + "&longitude=" + Http.Num(oLon.Value, "0.###")
                    + "&current=sea_surface_temperature,wave_height,wave_period,wave_direction,swell_wave_height"
                    + "&temperature_unit=" + (imperial ? "fahrenheit" : "celsius")
                    + "&length_unit=" + (imperial ? "imperial" : "metric"));
                marineDist = HaversineKm(la, lo, oLat.Value, oLon.Value);
                return m;
            };
            jobs["local_alerts"] = delegate
            {
                try { return Http.GetJson("https://api.weather.gov/alerts/active?point=" + Http.Num(la) + "," + Http.Num(lo)); }
                catch (System.Net.WebException e)
                {
                    // the US National Weather Service answers 400 or 404 for points it doesn't cover: not an error.
                    // Any other answer (429 "slow down", 403) is a failure: keep the last real alerts and try again
                    var resp = e.Response as System.Net.HttpWebResponse;
                    if (resp == null || (resp.StatusCode != System.Net.HttpStatusCode.BadRequest && resp.StatusCode != System.Net.HttpStatusCode.NotFound)) throw;
                    return new Dictionary<string, object> { { "features", new object[0] }, { "unsupported", true } };
                }
            };
            jobs["na_alerts"] = delegate { return Http.GetJson("https://api.weather.gov/alerts/active?status=actual&severity=Extreme,Severe", 30000); };
            jobs["storms"] = delegate { return Http.GetJson("https://www.nhc.noaa.gov/CurrentStorms.json"); };
            jobs["quakes"] = delegate { return Http.GetJson("https://earthquake.usgs.gov/earthquakes/feed/v1.0/summary/4.5_day.geojson"); };
            jobs["enso"] = delegate
            {
                var cached = ensoCache;
                if (cached != null && (DateTime.UtcNow - ensoAtUtc).TotalHours < EnsoHours) return cached;
                try
                {
                    var fresh = EnsoLogic.Fetch();
                    ensoCache = fresh;
                    ensoAtUtc = DateTime.UtcNow;
                    return fresh;
                }
                catch (Exception e)
                {
                    if (cached == null) throw;
                    Log.Error("weather: El Niño (keeping last week's numbers)", e);
                    ensoAtUtc = DateTime.UtcNow.AddHours(-EnsoHours + 0.5);   // try again in half an hour, not every refresh
                    return cached;
                }
            };

            var results = new Dictionary<string, object>();
            var errors = new List<string>();
            var tasks = jobs.Select(kv => Task.Factory.StartNew(delegate
            {
                try
                {
                    object v = kv.Value();
                    lock (results) results[kv.Key] = v;
                }
                catch (Exception e)
                {
                    lock (results) errors.Add(kv.Key);
                    Log.Error("weather: " + kv.Key, e);
                }
            }, TaskCreationOptions.LongRunning)).ToArray();
            try { Task.WaitAll(tasks, 50000); } catch { }

            Dictionary<string, object> got;
            lock (results) { got = new Dictionary<string, object>(results); s.Errors = new List<string>(errors); }
            foreach (var name in jobs.Keys)
                if (!got.ContainsKey(name) && !s.Errors.Contains(name)) s.Errors.Add(name);   // timed out

            // a feed that failed this time keeps its last good data (same place and units only)
            bool reuse = prev != null && prev.LocKey == locKey && prev.Imperial == imperial;
            s.Wx = Pick(got, "wx", reuse ? prev.Wx : null);
            if (!got.ContainsKey("wx") && s.Wx != null) s.Time = prev.Time;   // the forecast shown is the old one: say when it is from
            s.Marine = Pick(got, "marine", reuse ? prev.Marine : null);
            s.MarineDistKm = got.ContainsKey("marine") ? marineDist : (reuse ? prev.MarineDistKm : null);
            s.LocalAlerts = Pick(got, "local_alerts", reuse ? prev.LocalAlerts : null);
            s.NaAlerts = Pick(got, "na_alerts", reuse ? prev.NaAlerts : null);
            s.Storms = Pick(got, "storms", reuse ? prev.Storms : null);
            s.Quakes = Pick(got, "quakes", reuse ? prev.Quakes : null);
            s.Enso = Pick(got, "enso", prev != null ? prev.Enso : null) as EnsoInfo;
            return s;
        }

        static object Pick(Dictionary<string, object> got, string key, object fallback)
        {
            object v;
            return got.TryGetValue(key, out v) && v != null ? v : fallback;
        }

        /// <summary>Nearest point with sea-surface data, found with one batched request.</summary>
        static double[] FindOceanPoint(double lat, double lon)
        {
            var pts = new List<double[]> { new[] { lat, lon } };
            double cos = Math.Max(0.2, Math.Cos(lat * Math.PI / 180));
            foreach (double d in new[] { 0.4, 0.8, 1.3, 2.0, 3.0, 4.5, 6.5, 9.0 })
                for (int b = 0; b < 360; b += 30)
                    pts.Add(new[] { lat + d * Math.Cos(b * Math.PI / 180), lon + d * Math.Sin(b * Math.PI / 180) / cos });
            foreach (var p in pts)
            {
                p[0] = Math.Max(-89, Math.Min(89, p[0]));
                p[1] = ((p[1] + 180) % 360 + 360) % 360 - 180;
            }
            object res = Http.GetJson("https://marine-api.open-meteo.com/v1/marine?latitude="
                + string.Join(",", pts.Select(p => Http.Num(p[0], "0.000"))) + "&longitude="
                + string.Join(",", pts.Select(p => Http.Num(p[1], "0.000"))) + "&current=sea_surface_temperature", 30000);
            IList list = res as IList ?? new object[] { res };
            double[] best = null;
            double bestDist = double.MaxValue;
            for (int i = 0; i < list.Count && i < pts.Count; i++)
            {
                if (J.Num(list[i], "current", "sea_surface_temperature") == null) continue;
                double dist = HaversineKm(lat, lon, pts[i][0], pts[i][1]);
                if (dist < bestDist) { bestDist = dist; best = new[] { Math.Round(pts[i][0], 3), Math.Round(pts[i][1], 3) }; }
            }
            return best;
        }

        public static double HaversineKm(double aLat, double aLon, double bLat, double bLon)
        {
            double p1 = aLat * Math.PI / 180, p2 = bLat * Math.PI / 180, dp = p2 - p1, dl = (bLon - aLon) * Math.PI / 180;
            double h = Math.Sin(dp / 2) * Math.Sin(dp / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
            return 2 * 6371.0 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
        }

        // ---- changing settings ----
        public void ToggleUnits()
        {
            Set("units", Imperial ? "metric" : "imperial");
            cfg.SaveSoon();
            Invalidate();
        }

        public void UseAutoLocation()
        {
            lock (placeLock)
            {
                Set("lat", null); Set("lon", null); Set("place", null); Set("ocean_lat", null); Set("ocean_lon", null);
                cfg.SaveSoon();
            }
            Invalidate();
        }

        /// <summary>"39.8, -89.6" style input. False for anything that isn't two in-range numbers.</summary>
        public static bool TryParseLatLon(string text, out double lat, out double lon)
        {
            lat = lon = 0;
            if (text == null) return false;
            var parts = text.Split(',');
            if (parts.Length != 2) return false;
            return double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lat)
                && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lon)
                && ValidLatLon(lat, lon);
        }

        /// <summary>Background thread. Returns false if the place can't be found.</summary>
        public bool SetLocation(string query)
        {
            double lat, lon;
            string place;
            if (TryParseLatLon(query, out lat, out lon))
                place = Http.Num(lat, "0.##") + ", " + Http.Num(lon, "0.##");
            else
            {
                var parts = query.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                if (parts.Length == 0) return false;
                object r = Http.GetJson("https://geocoding-api.open-meteo.com/v1/search?count=10&name=" + Http.Enc(parts[0]));
                IList hits = J.List(r, "results");
                object hit = PickPlace(hits, parts.Length > 1 ? parts[1] : null);
                double? hLat = J.Num(hit, "latitude"), hLon = J.Num(hit, "longitude");
                if (!ValidLatLon(hLat, hLon)) return false;
                lat = hLat.Value; lon = hLon.Value;
                place = string.Join(", ", new[] { J.Str(hit, "name"), J.Str(hit, "admin1"), J.Str(hit, "country_code") }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            lock (placeLock)
            {
                Set("lat", lat); Set("lon", lon); Set("place", place); Set("ocean_lat", null); Set("ocean_lon", null);
                cfg.SaveSoon();
            }
            Invalidate();
            return true;
        }
    }

    /// <summary>Formatting helpers. All of them cope with missing values.</summary>
    public static class Wx
    {
        /// <summary>The clock (a test can set it).</summary>
        public static Func<DateTime> UtcClock = () => DateTime.UtcNow;

        /// <summary>"Now" at the forecast's place, in its local time like every time in the reply. A kept forecast
        /// (the network was down) still moves on: its own "current" time is when it was fetched, maybe hours ago.</summary>
        public static bool Now(object wx, out DateTime now)
        {
            if (!DateTime.TryParse(J.Str(wx, "current", "time"), CultureInfo.InvariantCulture, DateTimeStyles.None, out now)) return false;
            double? offset = J.Num(wx, "utc_offset_seconds");
            if (offset != null && Math.Abs(offset.Value) <= 18 * 3600)
            {
                var clock = DateTime.SpecifyKind(UtcClock().AddSeconds(offset.Value), DateTimeKind.Unspecified);
                if (clock > now) now = clock;
            }
            return true;
        }

        /// <summary>The forecast's times (sunrise, hours, days) are the place's own; "updated" and radar are this PC's.
        /// When the two clocks differ, say so; null when they're the same.</summary>
        public static string OtherZoneNote(object wx, DateTime utcNow, TimeZoneInfo pcZone)
        {
            double? offset = J.Num(wx, "utc_offset_seconds");
            if (offset == null) return null;
            double diffH = (offset.Value - pcZone.GetUtcOffset(utcNow).TotalSeconds) / 3600;
            if (Math.Abs(diffH) < 0.01) return null;
            string abbr = J.Str(wx, "timezone_abbreviation");
            string h = Math.Abs(diffH).ToString("0.##", CultureInfo.InvariantCulture);
            return "Forecast times are local there" + (string.IsNullOrWhiteSpace(abbr) ? "" : " (" + abbr.Trim() + ")") + ", " + h + " h " + (diffH > 0 ? "ahead of" : "behind") + " this PC.";
        }

        /// <summary>Is the reply's "current" block more than 20 minutes behind the real time (a kept forecast)?</summary>
        public static bool Stale(object wx)
        {
            DateTime said, now;
            return DateTime.TryParse(J.Str(wx, "current", "time"), CultureInfo.InvariantCulture, DateTimeStyles.None, out said)
                && Now(wx, out now) && (now - said).TotalMinutes > 20;
        }

        /// <summary>Visibility as shown. Open-Meteo gives it in metres, or in feet when inches are asked for (as the °F / mph
        /// setting does): <paramref name="unit"/> is its "current_units" entry.</summary>
        public static string Visibility(double? value, string unit, bool imperial)
        {
            if (value == null) return "–";
            double metres = string.Equals(unit, "ft", StringComparison.OrdinalIgnoreCase) ? value.Value * 0.3048 : value.Value;
            double far = imperial ? metres / 1609.344 : metres / 1000.0;
            // fog: 400 m is "0.2 mi", not "0 mi" (whole numbers only from 10 up)
            return (far < 10 ? F(far, "0.#") : R(far)) + (imperial ? " mi" : " km");
        }

        static readonly string[] Points = { "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW" };

        public static string Compass(double? deg)
        {
            if (deg == null) return "";
            double d = ((deg.Value % 360) + 360) % 360;
            return Points[(int)(d / 22.5 + 0.5) % 16];
        }

        /// <summary>Whole number, or "–" when missing.</summary>
        public static string R(double? v)
        {
            return v == null ? "–" : ((long)Math.Round(v.Value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
        }

        public static string F(double? v, string fmt) { return v == null ? "–" : v.Value.ToString(fmt, CultureInfo.InvariantCulture); }

        public static string Time(string iso)
        {
            DateTime t;
            return iso != null && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)
                ? t.ToString("h:mm tt", CultureInfo.InvariantCulture) : "?";
        }

        public static string Day(string iso)
        {
            DateTime t;
            return iso != null && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)
                ? t.ToString("ddd", CultureInfo.InvariantCulture) : "?";
        }

        public const double TrendHours = 2;

        /// <summary>Which way the temperature is heading: +1 rising, -1 falling, 0 steady or unknown.
        /// Compares now with the forecast <see cref="TrendHours"/> ahead (interpolated between forecast
        /// hours). A change under 1°F / 0.5°C counts as steady, so tiny wobbles don't flip the arrow.</summary>
        public static int Trend(object wx, bool imperial, out double? projected, out DateTime? at)
        {
            projected = null; at = null;
            double? now = J.Num(wx, "current", "temperature_2m");
            DateTime nowTime;
            if (now == null || !DateTime.TryParse(J.Str(wx, "current", "time"), CultureInfo.InvariantCulture, DateTimeStyles.None, out nowTime)) return 0;

            var times = J.List(wx, "hourly", "time");
            var temps = J.List(wx, "hourly", "temperature_2m");
            var pts = new List<KeyValuePair<DateTime, double>>();
            for (int i = 0; i < times.Count && i < temps.Count; i++)
            {
                DateTime t;
                double? v = J.ToNum(temps[i]);
                if (v != null && DateTime.TryParse(times[i] as string, CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                    pts.Add(new KeyValuePair<DateTime, double>(t, v.Value));
            }
            pts.Sort((x, y) => x.Key.CompareTo(y.Key));
            DateTime target = nowTime.AddHours(TrendHours);
            for (int i = 1; i < pts.Count; i++)
            {
                if (pts[i - 1].Key <= target && target <= pts[i].Key)
                {
                    double span = (pts[i].Key - pts[i - 1].Key).TotalMinutes;
                    double f = span <= 0 ? 0 : (target - pts[i - 1].Key).TotalMinutes / span;
                    projected = pts[i - 1].Value + (pts[i].Value - pts[i - 1].Value) * f;
                    at = target;
                    break;
                }
            }
            if (projected == null) return 0;   // the forecast doesn't reach far enough
            double delta = projected.Value - now.Value, threshold = imperial ? 1.0 : 0.5;
            return delta >= threshold ? 1 : delta <= -threshold ? -1 : 0;
        }

        /// <summary>Is it night where the weather is? Uses the forecast's own day/night flag; if that's
        /// missing, compares the time there with today's sunrise and sunset; if those are missing too, day.</summary>
        public static bool IsNight(object wx)
        {
            double? isDay = J.Num(wx, "current", "is_day");
            if (isDay != null && !Wx.Stale(wx)) return isDay.Value < 0.5;
            DateTime now, rise, set;
            if (!Wx.Now(wx, out now)) return false;
            // today's row (a kept forecast's first row may be yesterday)
            int day = 0;
            var days = J.List(wx, "daily", "time");
            for (int i = 0; i < days.Count; i++) { DateTime d; if (DateTime.TryParse(days[i] as string, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && d.Date == now.Date) { day = i; break; } }
            if (DateTime.TryParse(J.Str(wx, "daily", "sunrise", day), CultureInfo.InvariantCulture, DateTimeStyles.None, out rise)
                && DateTime.TryParse(J.Str(wx, "daily", "sunset", day), CultureInfo.InvariantCulture, DateTimeStyles.None, out set)
                && rise < set)
                return now < rise || now >= set;
            return false;
        }

        /// <summary>Which drawn night icon a weather code gets, or null for "use the normal symbol".</summary>
        public static string NightDrawing(double? code)
        {
            int c = code == null ? -1 : (int)code.Value;
            if (c == 0 || c == 1) return "moon";          // clear / mostly clear
            if (c == 2) return "moon-cloud";              // partly cloudy
            return null;
        }

        /// <summary>The symbol for a weather code by day or night (codes whose daytime symbol has a sun in it
        /// lose the sun at night; clear / partly cloudy nights use the drawn moon icons instead).</summary>
        public static string Symbol(double? code, bool night)
        {
            string icon, desc;
            Code(code, out icon, out desc);
            if (!night) return icon;
            int c = code == null ? -1 : (int)code.Value;
            if (icon == "🌦") return "🌧";                // sun behind rain cloud -> rain cloud
            if (c == 0 || c == 1) return "🌙";
            if (c == 2) return "☁";
            return icon;
        }

        public static readonly Brush SunColor = Theme.Warn, CloudColor = Theme.B("#c9d1d9"), RainColor = Theme.B("#7cb8ff"),
                                     SnowColor = Theme.B("#eef3ff"), StormColor = Theme.B("#c4a7ff");

        /// <summary>The colour to draw a weather symbol in (emoji come out in a single colour here, so it has
        /// to suit the weather): sun yellow, clouds and fog grey, rain blue, snow white, storms violet.
        /// At night clear and cloudy skies use the pale moonlight tint.</summary>
        public static Brush SymbolColor(double? code, bool night)
        {
            int c = code == null ? -1 : (int)code.Value;
            if (c >= 95 || c == 82) return StormColor;
            if ((c >= 71 && c <= 77) || c == 85 || c == 86) return SnowColor;
            if ((c >= 51 && c <= 67) || (c >= 80 && c <= 81)) return RainColor;
            if (night) return WxIcons.NightTint;
            if (c == 0 || c == 1) return SunColor;
            return CloudColor;   // partly cloudy, overcast, fog, unknown
        }

        public static void Code(double? code, out string icon, out string desc)
        {
            int c = code == null ? -1 : (int)code.Value;
            switch (c)
            {
                case 0: icon = "☀"; desc = "Clear"; break;
                case 1: icon = "🌤"; desc = "Mostly clear"; break;
                case 2: icon = "⛅"; desc = "Partly cloudy"; break;
                case 3: icon = "☁"; desc = "Overcast"; break;
                case 45: icon = "🌫"; desc = "Fog"; break;
                case 48: icon = "🌫"; desc = "Rime fog"; break;
                case 51: icon = "🌦"; desc = "Light drizzle"; break;
                case 53: icon = "🌦"; desc = "Drizzle"; break;
                case 55: icon = "🌧"; desc = "Heavy drizzle"; break;
                case 56: case 57: icon = "🌧"; desc = "Freezing drizzle"; break;
                case 61: icon = "🌦"; desc = "Light rain"; break;
                case 63: icon = "🌧"; desc = "Rain"; break;
                case 65: icon = "🌧"; desc = "Heavy rain"; break;
                case 66: case 67: icon = "🌧"; desc = "Freezing rain"; break;
                case 71: icon = "🌨"; desc = "Light snow"; break;
                case 73: icon = "🌨"; desc = "Snow"; break;
                case 75: icon = "❄"; desc = "Heavy snow"; break;
                case 77: icon = "🌨"; desc = "Snow grains"; break;
                case 80: icon = "🌦"; desc = "Showers"; break;
                case 81: icon = "🌧"; desc = "Showers"; break;
                case 82: icon = "⛈"; desc = "Violent showers"; break;
                case 85: icon = "🌨"; desc = "Snow showers"; break;
                case 86: icon = "❄"; desc = "Snow showers"; break;
                case 95: icon = "⛈"; desc = "Thunderstorm"; break;
                case 96: case 99: icon = "⛈"; desc = "Thunderstorm with hail"; break;
                default: icon = "?"; desc = "Unknown"; break;
            }
        }
    }

    /// <summary>Drawn night icons (emoji have no moon-behind-a-cloud, and draw everything in one colour).</summary>
    public static class WxIcons
    {
        public static readonly Brush NightTint = Theme.B("#d9dcf2");   // moonlight: a cool, pale tint for night symbols
        static readonly Brush Moon = Theme.B("#f3e7b3"), Cloud = Theme.B("#c9ced8"), CloudShade = Theme.B("#9aa1ae");

        // crescent: a full disc with a second disc cut out of its upper right
        static Geometry Crescent(double cx, double cy, double r)
        {
            var disc = new EllipseGeometry(new Point(cx, cy), r, r);
            var bite = new EllipseGeometry(new Point(cx + r * 0.55, cy - r * 0.38), r * 0.86, r * 0.86);
            var g = new CombinedGeometry(GeometryCombineMode.Exclude, disc, bite);
            g.Freeze();
            return g;
        }

        // a soft cloud: three bumps on a rounded base
        const string CloudPath = "M6.5,20 C3.9,20 2.2,18.3 2.2,16.1 C2.2,13.9 3.9,12.4 6,12.3 C6.7,9.6 9,7.9 11.7,7.9 C14.6,7.9 16.9,9.9 17.4,12.6 C19.7,12.7 21.6,14.4 21.6,16.5 C21.6,18.5 19.9,20 17.8,20 Z";

        /// <summary>"moon" or "moon-cloud", drawn on a 24 x 24 grid and scaled to <paramref name="size"/>.</summary>
        public static FrameworkElement Make(string kind, double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            if (kind == "moon")
            {
                canvas.Children.Add(new System.Windows.Shapes.Path { Data = Crescent(11.5, 12.5, 8.5), Fill = Moon });
            }
            else
            {
                canvas.Children.Add(new System.Windows.Shapes.Path { Data = Crescent(14.5, 8.5, 6.2), Fill = Moon });
                var cloud = Geometry.Parse(CloudPath);
                canvas.Children.Add(new System.Windows.Shapes.Path { Data = cloud, Fill = CloudShade, RenderTransform = new TranslateTransform(0.6, 0.8) });
                canvas.Children.Add(new System.Windows.Shapes.Path { Data = cloud, Fill = Cloud });
            }
            return new Viewbox { Width = size, Height = size, Child = canvas, Tag = kind };
        }
    }

    public abstract class WeatherBase : Widget
    {
        protected readonly StackPanel Row = new StackPanel { Orientation = Orientation.Horizontal };

        public override string Plugin { get { return "weather"; } }
        public override string PanelKey { get { return "weather"; } }
        public override double PanelWidth { get { return WeatherPanel.Width; } }
        public override double IntervalSeconds { get { return 15; } }   // cheap: the source decides when to hit the network
        public override bool Ready { get { return Src.State != null; } }

        protected WeatherSource Src { get { return WeatherSource.For(Host); } }

        public override void Update()
        {
            Changed = Src.EnsureFresh();
            // the alerts item is only on the bar while there is an alert for your location
            foreach (var w in Host.Widgets)
            {
                var a = w as WeatherAlerts;
                if (a != null) a.Visible = WeatherAlerts.LocalAlerts(Src.State).Count > 0;
                var sun = w as WeatherSun;
                bool rise; DateTime when;
                if (sun != null) sun.Visible = Src.State != null && WeatherSun.Next(Src.State.Wx, out rise, out when);
            }
        }
        public override void ForceRefresh() { Src.Invalidate(); }
        public override void OnClick() { Host.TogglePanel(this); }
        protected override FrameworkElement CreateView() { Fill(); return Row; }

        /// <summary>The runs side by side, or one under the other on a side taskbar.</summary>
        void Fill()
        {
            Row.Orientation = Vertical ? Orientation.Vertical : Orientation.Horizontal;
            Row.HorizontalAlignment = Vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            Seg.Fill(Row, Segs(Src.State));
        }
        public override void Refresh() { Fill(); }
        public override void BuildPanel(PanelBuilder p) { WeatherPanel.Build(p, Src.State); }

        /// <summary>What to show on the taskbar; <paramref name="s"/> is null before the first fetch.</summary>
        public abstract List<Seg> Segs(WxState s);

        /// <summary>Is another weather item shown to the left of this one?</summary>
        protected bool AfterAnother
        {
            get
            {
                try
                {
                    var sec = Host == null ? null : Host.SectionOf(this);
                    var vis = sec == null ? null : sec.VisibleWidgets();
                    return vis != null && vis.Count > 0 && vis[0] != this;
                }
                catch { return false; }
            }
        }

        /// <summary>A value with a small line under it, left-aligned (the weather items' look).</summary>
        public static StackPanel TwoLines(FrameworkElement top, FrameworkElement under, string tag)
        {
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Tag = tag };
            st.Children.Add(top);
            under.Margin = new Thickness(0, -2, 0, 0);
            st.Children.Add(under);
            return st;
        }

        public override List<MenuEntry> MenuItems()
        {
            return new List<MenuEntry>
            {
                MenuEntry.Item("Switch °F / °C", delegate { Src.ToggleUnits(); Host.RefreshNow(Plugin); }),
                MenuEntry.Item("Set location…", delegate { AskLocation(null, ""); }),
                MenuEntry.Item("Use automatic location", delegate { Src.UseAutoLocation(); Host.RefreshNow(Plugin); })
            };
        }

        void AskLocation(string problem, string initial)
        {
            string q = InputDialog.Ask("Weather location",
                (problem != null ? problem + "\n\n" : "") + "City name (for example: Austin, TX)\nor latitude, longitude:", initial);
            if (q == null) return;
            IntPtr before = Native.GetForegroundWindow();   // what the user was in once the dialog closed
            bool ok = false;
            var src = Src;
            Host.RunInBackground("set location",
                delegate { ok = src.SetLocation(q); },
                delegate
                {
                    if (ok) Host.RefreshNow(Plugin);
                    else if (Native.GetForegroundWindow() == before || Native.IsOursOrTaskbar(Native.GetForegroundWindow())) AskLocation("Couldn't find “" + q + "” (or there is no connection).", q);
                    else Log.Write("weather: couldn't find the place \"" + q + "\"; not asking again over another app");   // a full-screen game must not lose focus to a dialog
                });
        }
    }

    public class WeatherNow : WeatherBase
    {
        public static readonly Brush HighColor = Theme.B("#ff8a8a"), LowColor = Theme.Accent;

        /// <summary>The bar's high / low text ("61° / 44°"), or null if the forecast doesn't say.</summary>
        public static string HighLowText(WxState s)
        {
            double? hi = s == null ? null : J.Num(s.Wx, "daily", "temperature_2m_max", 0), lo = s == null ? null : J.Num(s.Wx, "daily", "temperature_2m_min", 0);
            return hi == null || lo == null ? null : Wx.R(hi) + "° / " + Wx.R(lo) + "°";
        }

        public override string Id { get { return "weather.now"; } }
        public override string Title { get { return "Weather: conditions"; } }
        public override int Order { get { return 10; } }

        public override List<Seg> Segs(WxState s)
        {
            object c = s == null ? null : J.Get(s.Wx, "current");
            if (c == null) return new List<Seg> { Seg.S("⟳", Theme.Dim, 12, false, true) };
            double? code = J.Num(c, "weather_code");
            bool night = Wx.IsNight(s.Wx);
            string drawn = night ? Wx.NightDrawing(code) : null;
            var list = new List<Seg>
            {
                drawn != null ? Seg.Draw(delegate { return WxIcons.Make(drawn, 20); })
                              : Seg.S(Wx.Symbol(code, night), Wx.SymbolColor(code, night), 13, false, true)
            };
            string temp = Wx.R(J.Num(c, "temperature_2m")) + "°";
            double? projected; DateTime? at;
            int trend = Wx.Trend(s.Wx, s.Imperial, out projected, out at);
            double? hi = J.Num(s.Wx, "daily", "temperature_2m_max", 0), lo = J.Num(s.Wx, "daily", "temperature_2m_min", 0);
            bool vertical = Vertical;
            list.Add(Seg.Draw(delegate
            {
                // temperature (and trend arrow), with today's high / low under it
                var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left };
                var t = Theme.Text(temp, Theme.Fg, 12.5, true);
                t.Tag = "temp";
                top.Children.Add(t);
                if (trend != 0)
                {
                    var a = Theme.Text(trend > 0 ? "↑" : "↓", trend > 0 ? Theme.TrendUp : Theme.TrendDown, 10.5, true);
                    a.Margin = new Thickness(2, 0, 0, 0);
                    a.VerticalAlignment = VerticalAlignment.Center;
                    a.Tag = "trend";
                    top.Children.Add(a);
                }
                var hl = new TextBlock { FontFamily = Theme.Font, FontSize = Theme.Pt(6.5), FontWeight = FontWeights.SemiBold, Tag = "hilo" };
                if (hi != null && lo != null)
                {
                    hl.Inlines.Add(new System.Windows.Documents.Run(Wx.R(hi) + "°") { Foreground = HighColor });
                    hl.Inlines.Add(new System.Windows.Documents.Run(" / ") { Foreground = Theme.Dim });
                    hl.Inlines.Add(new System.Windows.Documents.Run(Wx.R(lo) + "°") { Foreground = LowColor });
                }
                else hl.Inlines.Add(new System.Windows.Documents.Run("NOW") { Foreground = Theme.Dim });
                if (vertical) hl.HorizontalAlignment = HorizontalAlignment.Center;
                return TwoLines(top, hl, "now");
            }, 5));
            return list;
        }
    }

    /// <summary>The next sunrise or sunset where the weather is.</summary>
    public class WeatherSun : WeatherBase
    {
        public override string Id { get { return "weather.sun"; } }
        public override string Title { get { return "Weather: sunrise / sunset"; } }
        public override int Order { get { return 14; } }

        public static readonly Brush RiseColor = Theme.B("#ffb547"), SetColor = Theme.B("#ff7a4d");

        /// <summary>Next event: before today's sunrise -> sunrise; before today's sunset -> sunset;
        /// after that -> tomorrow's sunrise. False if the forecast doesn't say (no data, polar day / night).</summary>
        public static bool Next(object wx, out bool isSunrise, out DateTime when)
        {
            isSunrise = false; when = DateTime.MinValue;
            DateTime now;
            if (!Wx.Now(wx, out now)) return false;
            var events = new List<KeyValuePair<DateTime, bool>>();
            var rises = J.List(wx, "daily", "sunrise");
            var sets = J.List(wx, "daily", "sunset");
            foreach (object r in rises) { DateTime t; if (DateTime.TryParse(r as string, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) events.Add(new KeyValuePair<DateTime, bool>(t, true)); }
            foreach (object r in sets) { DateTime t; if (DateTime.TryParse(r as string, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) events.Add(new KeyValuePair<DateTime, bool>(t, false)); }
            foreach (var e in events.OrderBy(x => x.Key))
            {
                if (e.Key > now) { isSunrise = e.Value; when = e.Key; return true; }
            }
            return false;
        }

        public static string TimeText(DateTime t) { return t.ToString("h:mm tt", CultureInfo.InvariantCulture); }
        /// <summary>On the bar the icon says rise or set, so the time goes without AM / PM.</summary>
        public static string BarTime(DateTime t) { return t.ToString("h:mm", CultureInfo.InvariantCulture); }

        /// <summary>A half sun on the horizon with rays, and a small up (sunrise) or down (sunset) arrow.</summary>
        public static FrameworkElement Icon(bool sunrise, double size)
        {
            var color = sunrise ? RiseColor : SetColor;
            var canvas = new Canvas { Width = 24, Height = 24 };
            // sun: upper half of a disc resting on the horizon
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M6.5,16 A5.5,5.5 0 0 1 17.5,16 Z"), Fill = color });
            // rays
            foreach (string ray in new[] { "M12,6.2 L12,8.4", "M5.2,9.4 L6.8,10.9", "M18.8,9.4 L17.2,10.9", "M2.8,14.2 L4.8,14.6", "M21.2,14.2 L19.2,14.6" })
                canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(ray), Stroke = color, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            // horizon
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M2.5,16.8 L21.5,16.8"), Stroke = Theme.Dim, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            // arrow under the horizon: up for sunrise, down for sunset
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(sunrise ? "M9.5,22 L12,19.4 L14.5,22" : "M9.5,19.4 L12,22 L14.5,19.4"),
                Stroke = color, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            return new Viewbox { Width = size, Height = size, Child = canvas, Tag = sunrise ? "sunrise" : "sunset" };
        }

        public override List<Seg> Segs(WxState s)
        {
            bool rise; DateTime when;
            if (s == null || !Next(s.Wx, out rise, out when)) return new List<Seg> { Seg.S("–", Theme.Dim, 10) };   // only seen if about to hide
            var list = new List<Seg>();
            list.Add(Seg.Draw(delegate { return Icon(rise, 18); }, list.Count > 0 ? 6 : 0));
            list.Add(Seg.S(BarTime(when), Theme.Fg, 10, true, false, 4));
            return list;
        }
    }

    /// <summary>Humidity now, with the dew point under it.</summary>
    public class WeatherHumidity : WeatherBase
    {
        public override string Id { get { return "weather.humidity"; } }
        public override string Title { get { return "Weather: humidity"; } }
        public override int Order { get { return 12; } }

        /// <summary>"48%", or "–" when the forecast doesn't say.</summary>
        public static string HumidityText(WxState s)
        {
            double? h = s == null ? null : J.Num(s.Wx, "current", "relative_humidity_2m");
            return h == null ? "–" : Wx.R(Math.Max(0, Math.Min(100, h.Value))) + "%";
        }

        /// <summary>"DEW 41°", or null without a dew point.</summary>
        public static string DewText(WxState s)
        {
            double? d = s == null ? null : J.Num(s.Wx, "current", "dew_point_2m");
            return d == null ? null : "DEW " + Wx.R(d) + "°";
        }

        /// <summary>A water drop.</summary>
        public static FrameworkElement Drop(double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M12,2.5 C12,2.5 5,10.5 5,15 A7,7 0 0 0 19,15 C19,10.5 12,2.5 12,2.5 Z"), Fill = Wx.RainColor });
            return new Viewbox { Width = size, Height = size, Child = canvas, Tag = "drop" };
        }

        public override List<Seg> Segs(WxState s)
        {
            object c = s == null ? null : J.Get(s.Wx, "current");
            var list = new List<Seg>();
            if (c == null) { list.Add(Seg.S("💧", Theme.Dim, 11, false, true)); return list; }
            string text = HumidityText(s), dew = DewText(s);
            bool vertical = Vertical;
            list.Add(Seg.Draw(delegate { return Drop(15); }, 0));
            list.Add(Seg.Draw(delegate
            {
                var top = Theme.Text(text, text == "–" ? Theme.Dim : Theme.Fg, vertical ? 9 : 10, true);
                top.Tag = "humidity";
                if (vertical) top.HorizontalAlignment = HorizontalAlignment.Center;
                if (dew == null) return top;
                var under = Theme.Text(dew, Theme.Dim, 6.5, true);
                under.Tag = "dew";
                if (vertical) under.HorizontalAlignment = HorizontalAlignment.Center;
                return TwoLines(top, under, "humid");
            }, 4));
            return list;
        }
    }

    public class WeatherWind : WeatherBase
    {
        public override string Id { get { return "weather.wind"; } }
        public override string Title { get { return "Weather: wind"; } }
        public override int Order { get { return 11; } }

        public static readonly Brush ArrowColor = Theme.Accent;

        /// <summary>"8 mph E" (km/h in metric); "–" without a speed.</summary>
        public static string SpeedText(WxState s)
        {
            object c = s == null ? null : J.Get(s.Wx, "current");
            double? speed = J.Num(c, "wind_speed_10m");
            if (speed == null) return "–";
            string dir = Wx.Compass(J.Num(c, "wind_direction_10m"));
            return Wx.R(speed) + (s.Imperial ? " mph" : " km/h") + (dir.Length > 0 ? " " + dir : "");
        }

        /// <summary>An arrow pointing where the wind is blowing to (the forecast gives where it comes from).</summary>
        public static FrameworkElement Arrow(double fromDegrees, double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M12,2.5 L19,20.5 L12,16.5 L5,20.5 Z"), Fill = ArrowColor });
            return new Viewbox
            {
                Width = size, Height = size, Child = canvas, Tag = "windarrow",
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(((fromDegrees + 180) % 360 + 360) % 360)
            };
        }

        public override List<Seg> Segs(WxState s)
        {
            object c = s == null ? null : J.Get(s.Wx, "current");
            var list = new List<Seg>();
            if (c == null) { list.Add(Seg.S("💨", Theme.Dim, 11, false, true)); return list; }
            double? speed = J.Num(c, "wind_speed_10m"), gust = J.Num(c, "wind_gusts_10m"), from = J.Num(c, "wind_direction_10m");
            string text = SpeedText(s);
            if (from != null && speed != null && speed > 0) list.Add(Seg.Draw(delegate { return Arrow(from.Value, 16); }, list.Count > 0 ? 6 : 0));
            else list.Add(Seg.S("💨", Theme.Dim, 11, false, true, list.Count > 0 ? 6 : 0));
            bool gusty = speed != null && gust != null && gust - speed > 5;
            if (Vertical)
            {
                // a side taskbar: "13 mph" / "ENE" / "gusts 19", centred under the arrow
                string dir = Wx.Compass(J.Num(c, "wind_direction_10m"));
                list.Add(Seg.Draw(delegate
                {
                    var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Tag = "wind" };
                    var sp = Theme.Text(speed == null ? "–" : Wx.R(speed) + (s.Imperial ? " mph" : " km/h"), speed == null ? Theme.Dim : Theme.Fg, 9, true);
                    sp.Tag = "windspeed";
                    sp.HorizontalAlignment = HorizontalAlignment.Center;
                    st.Children.Add(sp);
                    if (dir.Length > 0)
                    {
                        var d = Theme.Text(dir, Theme.Dim, 6.5, true);
                        d.HorizontalAlignment = HorizontalAlignment.Center;
                        d.Margin = new Thickness(0, -2, 0, 0);
                        st.Children.Add(d);
                    }
                    if (gust != null && speed != null)
                    {
                        var g = new TextBlock { FontFamily = Theme.Font, FontSize = Theme.Pt(6.5), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Tag = "gust" };
                        g.Inlines.Add(new System.Windows.Documents.Run("GUST ") { Foreground = Theme.Dim });
                        g.Inlines.Add(new System.Windows.Documents.Run(Wx.R(gust)) { Foreground = gusty ? Theme.Warn : Theme.Dim });
                        st.Children.Add(g);
                    }
                    return st;
                }, 0));
                return list;
            }
            list.Add(Seg.Draw(delegate
            {
                var top = Theme.Text(text, speed == null ? Theme.Dim : Theme.Fg, 10, true);
                top.Tag = "windspeed";
                var under = new TextBlock { FontFamily = Theme.Font, FontSize = Theme.Pt(6.5), FontWeight = FontWeights.SemiBold, Tag = "gust" };
                if (gust != null && speed != null)
                {
                    under.Inlines.Add(new System.Windows.Documents.Run("GUST ") { Foreground = Theme.Dim });
                    under.Inlines.Add(new System.Windows.Documents.Run(Wx.R(gust)) { Foreground = gusty ? Theme.Warn : Theme.Dim });
                }
                else under.Inlines.Add(new System.Windows.Documents.Run("wind") { Foreground = Theme.Dim });
                var windStack = TwoLines(top, under, "wind");
                under.Margin = new Thickness(0, 0, 0, 0);   // the gusts sit 2 px lower than the usual small line
                return windStack;
            }, 5));
            return list;
        }
    }

    public class WeatherOcean : WeatherBase
    {
        public override string Id { get { return "weather.ocean"; } }
        public override string Title { get { return "Weather: ocean"; } }
        public override int Order { get { return 12; } }

        public override List<Seg> Segs(WxState s)
        {
            object m = s == null ? null : J.Get(s.Marine, "current");
            double? sst = J.Num(m, "sea_surface_temperature");
            var list = new List<Seg>();
            if (sst == null) { list.Add(Seg.S("🌊", Theme.Dim, 11, false, true, list.Count > 0 ? 6 : 0)); list.Add(Seg.S("–", Theme.Dim, 10)); return list; }
            list.Add(Seg.S("🌊", Theme.Sea, 11, false, true, list.Count > 0 ? 6 : 0));
            list.Add(Seg.S(Wx.R(sst) + "°", Theme.Sea, 10, true));
            if (Vertical) return list;
            double? wave = J.Num(m, "wave_height");
            if (wave != null) list.Add(Seg.S(Wx.F(wave, "0.0") + (s.Imperial ? " ft" : " m") + " waves", Theme.Dim, 9));
            var enso = s.Enso == null ? null : s.Enso.Latest;
            if (enso != null)
                list.Add(Seg.S(EnsoLogic.Phase(enso.Anom) + " " + EnsoLogic.ShortAnom(enso.Anom, s.Imperial),
                               EnsoLogic.Color(enso.Anom), 8.5, true, false, 8));
            return list;
        }
    }

    /// <summary>One alert type in effect for your location.</summary>
    public class LocalAlert
    {
        public string Event;
        public int Priority, Count;
        public List<string> Headlines = new List<string>();
    }

    public class WeatherAlerts : WeatherBase
    {
        public const int MaxNamesOnBar = 1;

        /// <summary>"⚠ Wind Advisory", or the most serious one and how many more: "⚠ Tornado Warning +2".</summary>
        public static string BadgeText(List<LocalAlert> alerts)
        {
            if (alerts == null || alerts.Count == 0) return "";
            return "⚠ " + alerts[0].Event + (alerts.Count > 1 ? " +" + (alerts.Count - 1) : "");
        }

        public override string Id { get { return "weather.alerts"; } }
        public override string Title { get { return "Weather: alerts for your area"; } }
        public override int Order { get { return 13; } }

        public WeatherAlerts() { Visible = false; }   // shown only while there is an alert

        /// <summary>Alert types for your location, most serious first (NWS priority), each listed once.</summary>
        public static List<LocalAlert> LocalAlerts(WxState s) { return LocalAlerts(s, DateTime.UtcNow); }

        /// <summary>Has this alert ended? Its "ends" time, or "expires" when there is none. The feed itself only lists
        /// active alerts, but when it can't be reached the last list is kept, and that may hold alerts that are over.</summary>
        public static bool Over(object feature, DateTime nowUtc)
        {
            string end = J.Str(feature, "properties", "ends") ?? J.Str(feature, "properties", "expires");
            DateTimeOffset t;
            return end != null && DateTimeOffset.TryParse(end, CultureInfo.InvariantCulture, DateTimeStyles.None, out t) && t.UtcDateTime <= nowUtc;
        }

        public static List<LocalAlert> LocalAlerts(WxState s, DateTime nowUtc)
        {
            var byEvent = new Dictionary<string, LocalAlert>(StringComparer.OrdinalIgnoreCase);
            var order = new List<LocalAlert>();
            foreach (object f in J.List(s == null ? null : s.LocalAlerts, "features"))
            {
                string ev = (J.Str(f, "properties", "event") ?? "").Trim();
                if (ev.Length == 0) continue;   // not a usable alert
                // "status: Test / Exercise / Draft" messages are not real alerts
                string status = J.Str(f, "properties", "status");
                if (status != null && !status.Equals("Actual", StringComparison.OrdinalIgnoreCase)) continue;
                if (Over(f, nowUtc)) continue;
                LocalAlert a;
                if (!byEvent.TryGetValue(ev, out a))
                {
                    a = new LocalAlert { Event = ev, Priority = NwsColors.Priority(ev) };
                    byEvent[ev] = a;
                    order.Add(a);
                }
                a.Count++;
                string headline = J.Str(f, "properties", "headline");
                if (!string.IsNullOrWhiteSpace(headline) && !a.Headlines.Contains(headline.Trim())) a.Headlines.Add(headline.Trim());
            }
            return order.OrderBy(x => x.Priority).ThenBy(x => x.Event, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public override List<Seg> Segs(WxState s)
        {
            var alerts = LocalAlerts(s);
            if (alerts.Count == 0) return new List<Seg> { Seg.S("⚠", Theme.Dim, 11, false, true) };   // only seen if it's about to hide
            string text = BadgeText(alerts);
            var color = NwsColors.TextBrush(alerts[0].Event);
            string tip = string.Join("\n", alerts.Select(x => x.Event));
            if (Vertical)
                return new List<Seg>
                {
                    Seg.Draw(delegate
                    {
                        var warn = Theme.Text(alerts.Count > 1 ? "⚠" + alerts.Count : "⚠", color, 12, true, true);
                        warn.ToolTip = tip;
                        warn.Tag = "alertbadge";
                        return warn;
                    }, 0)
                };
            return new List<Seg>
            {
                Seg.Draw(delegate
                {
                    var t = Theme.Text(text, color, 7, true);
                    return new Border { Child = t, BorderBrush = color, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                                        Padding = new Thickness(6, 1, 6, 2), Tag = "alertbadge", ToolTip = tip };
                }, AfterAnother ? 10 : 0)
            };
        }
    }

    public static class WeatherPanel
    {
        public const double Width = 500;
        public const int RadarHeight = 270, RainHeight = 92, TempHeight = 116, WindHeight = 100;

        public static bool IsSevere(string severity) { return severity == "Extreme" || severity == "Severe"; }

        /// <summary>A section heading with a dim note on the right.</summary>
        static void HeadWithNote(PanelBuilder p, string head, string note)
        {
            var row = new DockPanel { Margin = new Thickness(0, 16, 0, 6), LastChildFill = true };
            var n = Lumen.Text(note ?? "", Lumen.Muted, 8);
            DockPanel.SetDock(n, Dock.Right);
            row.Children.Add(n);
            row.Children.Add(Lumen.Overline(head));
            p.Add(row);
        }

        /// <summary>Alerts for the user's own area. Active ones go near the top of the pop-up, right under
        /// the current conditions: a warning is the most urgent thing there.</summary>
        static void AddLocalAlerts(PanelBuilder p, WxState s, List<LocalAlert> local)
        {
            p.Head("ALERTS FOR YOUR AREA (" + local.Count + ")", local.Count > 0 ? NwsColors.TextBrush(local[0].Event) : null);
            if (local.Count > 0)
            {
                foreach (var a in local.Take(5))
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                    row.Children.Add(new System.Windows.Shapes.Ellipse
                    {
                        Width = 9, Height = 9, Fill = NwsColors.OfficialBrush(a.Event), Margin = new Thickness(0, 1, 7, 0),
                        VerticalAlignment = VerticalAlignment.Center, ToolTip = "Official NWS colour"
                    });
                    row.Children.Add(Lumen.Text(a.Event + (a.Count > 1 ? "  ×" + a.Count : ""), NwsColors.TextBrush(a.Event), 10, true));
                    p.Add(row);
                    foreach (string headline in a.Headlines.Take(2))
                    {
                        var h = Lumen.Text(headline, Lumen.Muted, 8);
                        h.TextWrapping = TextWrapping.Wrap;
                        h.Margin = new Thickness(16, 0, 0, 0);
                        p.Add(h);
                    }
                }
                if (local.Count > 5) p.Line("+ " + (local.Count - 5) + " more alert types", Lumen.Muted, 8);
            }
            else p.Line(J.Bool(s.LocalAlerts, "unsupported") == true ? "Not available here (US National Weather Service only)."
                : s.LocalAlerts == null ? "Alert feed isn't available right now." : "No active alerts.", Lumen.Muted, 9);
        }

        static void AddRadar(PanelBuilder p, WxState s)
        {
            bool placed = !(s.Lat == null || s.Lon == null || double.IsNaN(s.Lat.Value) || double.IsNaN(s.Lon.Value));
            // the note describes the radar: without one it would promise something that isn't there
            HeadWithNote(p, "RADAR", placed ? "last 2 hours · click to pause" : "");
            if (!placed)
            {
                p.Line("Radar needs your location.", Lumen.Muted, 9);
                return;
            }
            p.Add(new RadarView(s.Lat.Value, s.Lon.Value, (int)p.Width, RadarHeight));
        }

        static void AddGraphs(PanelBuilder p, WxState s)
        {
            var pts = Hourly.From(s.Wx, 72);
            string unit = s.Imperial ? " in" : " mm";
            var chances = pts.Where(x => x.RainChance != null).Select(x => x.RainChance.Value).ToList();
            double total = pts.Sum(x => Math.Max(0, x.RainAmount ?? 0));
            string rainNote = chances.Count == 0 ? "" : "up to " + Wx.R(chances.Max()) + "% chance"
                + (total > 0 ? "  ·  " + (s.Imperial ? Wx.F(total, "0.00") : Wx.F(total, "0.0")) + unit + " total" : "  ·  none expected");
            HeadWithNote(p, "RAIN · NEXT 3 DAYS", rainNote);
            p.Add(WeatherGraphs.Rain(pts, p.Width, RainHeight, s.Imperial));
            var temps = pts.Where(x => x.Temp != null).Select(x => x.Temp.Value).ToList();
            HeadWithNote(p, "TEMPERATURE · NEXT 3 DAYS", temps.Count == 0 ? "" : Wx.R(temps.Min()) + "° to " + Wx.R(temps.Max()) + "°");
            p.Add(WeatherGraphs.Temperature(pts, p.Width, TempHeight));
            HeadWithNote(p, "WIND · NEXT 3 DAYS", WindNote(pts, s.Imperial));
            p.Add(WeatherGraphs.Wind(pts, p.Width, WindHeight));
        }

        /// <summary>The wind graph's note: "up to 18 mph · gusts (dashed) to 31"; "" without wind data.</summary>
        public static string WindNote(List<HourPoint> pts, bool imperial)
        {
            var winds = pts == null ? new List<double>() : pts.Where(x => x.Wind != null).Select(x => x.Wind.Value).ToList();
            if (winds.Count < 2) return "";
            var gusts = pts.Where(x => x.Gust != null).Select(x => x.Gust.Value).ToList();
            return "up to " + Wx.R(winds.Max()) + (imperial ? " mph" : " km/h") + (gusts.Count > 0 ? "  ·  gusts (dashed) to " + Wx.R(gusts.Max()) : "");
        }

        public const int ForecastDays = 10;

        public class DayForecast
        {
            public DateTime? Date;
            public double? Code, Hi, Lo, RainChance, Wind, Gust, WindFrom;
        }

        /// <summary>The daily forecast as rows (up to <paramref name="max"/>), skipping days with no temperatures.</summary>
        public static List<DayForecast> Days(object wx, int max)
        {
            var list = new List<DayForecast>();
            var times = J.List(wx, "daily", "time");
            DateTime now;
            DateTime? today = Wx.Now(wx, out now) ? now.Date : (DateTime?)null;   // a kept forecast's first day may be yesterday
            for (int i = 0; i < times.Count && list.Count < max; i++)
            {
                var d = new DayForecast
                {
                    Code = J.Num(wx, "daily", "weather_code", i),
                    Hi = J.Num(wx, "daily", "temperature_2m_max", i),
                    Lo = J.Num(wx, "daily", "temperature_2m_min", i),
                    RainChance = J.Num(wx, "daily", "precipitation_probability_max", i),
                    Wind = J.Num(wx, "daily", "wind_speed_10m_max", i),
                    Gust = J.Num(wx, "daily", "wind_gusts_10m_max", i),
                    WindFrom = J.Num(wx, "daily", "wind_direction_10m_dominant", i)
                };
                DateTime t;
                if (DateTime.TryParse(times[i] as string, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) d.Date = t.Date;
                if (d.Hi == null && d.Lo == null) continue;
                if (today != null && d.Date != null && d.Date.Value < today.Value) continue;
                list.Add(d);
            }
            return list;
        }

        /// <summary>"Today", "Tomorrow" is left out on purpose (too wide); otherwise "Mon 17".</summary>
        public static string DayLabel(DayForecast d, int index)
        {
            if (index == 0) return "Today";
            return d.Date == null ? "–" : d.Date.Value.ToString("ddd d", CultureInfo.InvariantCulture);
        }

        /// <summary>Gusts at or above this are worth noticing (about 25 mph): the day's wind is shown in the warning colour.</summary>
        public static bool Gusty(double? gust, bool imperial)
        {
            return gust != null && gust.Value >= (imperial ? 25 : 40);
        }

        /// <summary>The 10-day row's wind tooltip: "Wind up to 14 mph from the NE, gusts to 22 mph".</summary>
        public static string WindTip(DayForecast d, bool imperial)
        {
            if (d == null || d.Wind == null) return null;
            string u = imperial ? " mph" : " km/h", dir = Wx.Compass(d.WindFrom);
            return "Wind up to " + Wx.R(d.Wind) + u + (dir.Length > 0 ? " from the " + dir : "")
                + (d.Gust != null ? ", gusts to " + Wx.R(d.Gust) + u : "");
        }

        /// <summary>The 10-day row's wind cell: an arrow (where it blows to) and the day's top speed. Null without a speed.</summary>
        public static FrameworkElement WindCell(DayForecast d, bool imperial)
        {
            if (d == null || d.Wind == null) return null;
            var cell = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Tag = "daywind", Background = Brushes.Transparent };
            if (d.WindFrom != null && d.Wind.Value > 0)
            {
                var arrow = WeatherWind.Arrow(d.WindFrom.Value, 10);
                arrow.Margin = new Thickness(0, 0, 3, 0); arrow.VerticalAlignment = VerticalAlignment.Center;
                cell.Children.Add(arrow);
            }
            var speed = Lumen.Text(Wx.R(d.Wind), Gusty(d.Gust, imperial) ? Theme.Warn : Lumen.Muted, 8.5, true);
            speed.VerticalAlignment = VerticalAlignment.Center;
            cell.Children.Add(speed);
            cell.ToolTip = WindTip(d, imperial);
            return cell;
        }

        static readonly Color Cold = Color.FromRgb(0x5a, 0xa9, 0xff), Mild = Color.FromRgb(0x7e, 0xe0, 0xa8), Hot = Color.FromRgb(0xff, 0x9f, 0x43);

        /// <summary>Colour along the cold → hot scale for a 0..1 fraction of the 10-day range.</summary>
        public static Color TempShade(double f)
        {
            f = Math.Max(0, Math.Min(1, double.IsNaN(f) ? 0.5 : f));
            Color a = f < 0.5 ? Cold : Mild, b = f < 0.5 ? Mild : Hot;
            double k = f < 0.5 ? f * 2 : (f - 0.5) * 2;
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));
        }

        static void AddTenDay(PanelBuilder p, WxState s)
        {
            var days = Days(s.Wx, ForecastDays);
            if (days.Count == 0) return;
            var temps = days.SelectMany(d => new[] { d.Lo, d.Hi }).Where(v => v != null).Select(v => v.Value).ToList();
            double min = temps.Min(), max = temps.Max(), span = Math.Max(1, max - min);
            bool anyWind = days.Any(d => d.Wind != null);
            HeadWithNote(p, days.Count + "-DAY FORECAST", Wx.R(min) + "° to " + Wx.R(max) + "°" + (anyWind ? "  ·  wind in " + (s.Imperial ? "mph" : "km/h") : ""));
            double? now = J.Num(s.Wx, "current", "temperature_2m");

            var grid = new Grid { Tag = "tenday" };
            foreach (double w in new[] { 62.0, 30, 46, 48, 36, -1, 40 })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
            for (int i = 0; i < days.Count; i++)
            {
                var d = days[i];
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
                Action<UIElement, int> put = delegate(UIElement e, int col) { Grid.SetRow(e, i); Grid.SetColumn(e, col); grid.Children.Add(e); };

                var name = Lumen.Text(DayLabel(d, i), i == 0 ? Lumen.Ink : Lumen.Muted, 9.5, i == 0);
                name.VerticalAlignment = VerticalAlignment.Center;
                put(name, 0);

                var icon = Lumen.Text(Wx.Symbol(d.Code, false), Wx.SymbolColor(d.Code, false), 13, false, true);
                string desc, ic; Wx.Code(d.Code, out ic, out desc);
                icon.ToolTip = desc;
                icon.HorizontalAlignment = HorizontalAlignment.Center; icon.VerticalAlignment = VerticalAlignment.Center;
                put(icon, 1);

                if (d.RainChance != null && d.RainChance.Value >= 10)
                {
                    var rain = Lumen.Text(Wx.R(d.RainChance) + "%", Wx.RainColor, 8.5, true);
                    rain.VerticalAlignment = VerticalAlignment.Center; rain.Margin = new Thickness(4, 0, 0, 0);
                    rain.ToolTip = "Chance of rain";
                    put(rain, 2);
                }

                var wind = WindCell(d, s.Imperial);
                if (wind != null) put(wind, 3);

                var lo = Lumen.Text(Wx.R(d.Lo) + "°", Lumen.Muted, 9.5);
                lo.HorizontalAlignment = HorizontalAlignment.Right; lo.VerticalAlignment = VerticalAlignment.Center; lo.Margin = new Thickness(0, 0, 8, 0);
                put(lo, 4);

                double fLo = ((d.Lo ?? d.Hi).Value - min) / span, fHi = ((d.Hi ?? d.Lo).Value - min) / span;
                double? fNow = i == 0 && now != null ? (now.Value - min) / span : (double?)null;
                put(RangeBar(fLo, fHi, fNow), 5);

                var hi = Lumen.Text(Wx.R(d.Hi) + "°", Lumen.Ink, 9.5, true);
                hi.VerticalAlignment = VerticalAlignment.Center; hi.Margin = new Thickness(8, 0, 0, 0);
                put(hi, 6);
            }
            p.Add(grid);
        }

        /// <summary>A rounded track with the day's low→high span coloured cold→hot; today also gets a dot for now.</summary>
        static FrameworkElement RangeBar(double fLo, double fHi, double? fNow)
        {
            fLo = Math.Max(0, Math.Min(1, fLo)); fHi = Math.Max(fLo, Math.Min(1, fHi));
            var g = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center, Tag = "range" };
            g.Children.Add(new Border { Background = Lumen.Surface3, CornerRadius = new CornerRadius(2.5) });
            var fill = new Border
            {
                CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left,
                Background = new LinearGradientBrush(TempShade(fLo), TempShade(fHi), 0)
            };
            g.SizeChanged += delegate
            {
                double w = g.ActualWidth;
                fill.Margin = new Thickness(w * fLo, 0, 0, 0);
                fill.Width = Math.Max(5, w * (fHi - fLo));
            };
            g.Children.Add(fill);
            if (fNow != null)
            {
                double fn = Math.Max(0, Math.Min(1, fNow.Value));
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 7, Height = 7, Fill = Lumen.Ink, Stroke = Lumen.Surface1, StrokeThickness = 1.5,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, -1), ToolTip = "Now", Tag = "now"
                };
                g.SizeChanged += delegate { dot.Margin = new Thickness(Math.Max(0, g.ActualWidth * fn - 3.5), -1, 0, -1); };
                g.Children.Add(dot);
            }
            return g;
        }

        public static void Build(PanelBuilder p, WxState s)
        {
            if (s == null)
            {
                p.Line("Weather", Lumen.Ink, 13, true);
                p.Line("Still loading…", Lumen.Muted, 9);
                return;
            }
            bool imp = s.Imperial;
            string tu = imp ? "°F" : "°C", wu = imp ? "mph" : "km/h";

            var top = new DockPanel { Margin = new Thickness(0, 0, 32, 0) };
            var updated = Lumen.Text("updated " + s.Time.ToString("h:mm tt", CultureInfo.InvariantCulture), Lumen.Muted, 8);
            updated.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(updated, Dock.Right);
            top.Children.Add(updated);
            var place = Lumen.Text(string.IsNullOrWhiteSpace(s.Place) ? "Weather" : s.Place, Lumen.Ink, 13, true);
            place.TextTrimming = TextTrimming.CharacterEllipsis;
            top.Children.Add(place);
            p.Add(top);
            string zoneNote = Wx.OtherZoneNote(s.Wx, DateTime.UtcNow, TimeZoneInfo.Local);
            if (zoneNote != null) p.Line(zoneNote, Lumen.Muted, 8);

            object c = J.Get(s.Wx, "current"), d = J.Get(s.Wx, "daily");
            if (c != null)
            {
                string icon, desc;
                Wx.Code(J.Num(c, "weather_code"), out icon, out desc);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
                bool night = Wx.IsNight(s.Wx);
                string drawn = night ? Wx.NightDrawing(J.Num(c, "weather_code")) : null;
                if (drawn != null) row.Children.Add(WxIcons.Make(drawn, 46));
                else row.Children.Add(Lumen.Text(Wx.Symbol(J.Num(c, "weather_code"), night), Wx.SymbolColor(J.Num(c, "weather_code"), night), 30, false, true));
                var temp = Lumen.Text(Wx.R(J.Num(c, "temperature_2m")) + "°", Lumen.Ink, 30, true);
                temp.Margin = new Thickness(8, 0, 10, 0);
                row.Children.Add(temp);
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(Lumen.Text(desc, Lumen.Ink, 11));
                info.Children.Add(Lumen.Text("Feels " + Wx.R(J.Num(c, "apparent_temperature")) + "°  ·  H "
                    + Wx.R(J.Num(d, "temperature_2m_max", 0)) + "°  L " + Wx.R(J.Num(d, "temperature_2m_min", 0)) + "°", Lumen.Muted, 9));
                double? projected; DateTime? at;
                int trend = Wx.Trend(s.Wx, imp, out projected, out at);
                if (projected != null && at != null)
                {
                    string when = at.Value.ToString("h:mm tt", CultureInfo.InvariantCulture);
                    info.Children.Add(Lumen.Text(
                        (trend > 0 ? "↑ Rising" : trend < 0 ? "↓ Falling" : "Steady") + "  ·  about " + Wx.R(projected) + "° by " + when,
                        trend > 0 ? Theme.TrendUp : trend < 0 ? Theme.TrendDown : Lumen.Muted, 9));
                }
                row.Children.Add(info);
                p.Add(row);

                double? vis = J.Num(c, "visibility");
                p.TableN(3,
                    "Wind", (Wx.Compass(J.Num(c, "wind_direction_10m")) + " " + Wx.R(J.Num(c, "wind_speed_10m")) + " " + wu).Trim(),
                    "Gusts", Wx.R(J.Num(c, "wind_gusts_10m")) + " " + wu,
                    "Humidity", Wx.R(J.Num(c, "relative_humidity_2m")) + "%",
                    "Dew point", Wx.R(J.Num(c, "dew_point_2m")) + "°",
                    "Pressure", Wx.R(J.Num(c, "pressure_msl")) + " hPa",
                    "UV index", Wx.R(J.Num(c, "uv_index")),
                    "Clouds", Wx.R(J.Num(c, "cloud_cover")) + "%",
                    "Visibility", Wx.Visibility(vis, J.Str(s.Wx, "current_units", "visibility"), imp),
                    "Sunrise", Wx.Time(J.Str(d, "sunrise", 0)),
                    "Sunset", Wx.Time(J.Str(d, "sunset", 0)));

            }
            else p.Line("Current conditions aren't available right now.", Lumen.Muted, 9);

            var local = WeatherAlerts.LocalAlerts(s);
            bool alertsOnTop = local.Count > 0;
            if (alertsOnTop) AddLocalAlerts(p, s, local);
            AddRadar(p, s);
            AddGraphs(p, s);
            AddTenDay(p, s);


            p.Head("OCEAN", Lumen.Teal);
            object m = J.Get(s.Marine, "current");
            if (J.Num(m, "sea_surface_temperature") != null)
            {
                string hu = imp ? " ft" : " m";
                p.Table(
                    "Sea temp", Wx.F(J.Num(m, "sea_surface_temperature"), "0.0") + tu,
                    "Waves", J.Num(m, "wave_height") == null ? "–" : Wx.F(J.Num(m, "wave_height"), "0.0") + hu + (J.Num(m, "wave_period") == null ? "" : " @ " + Wx.R(J.Num(m, "wave_period")) + "s"),
                    "Swell", J.Num(m, "swell_wave_height") == null ? "–" : Wx.F(J.Num(m, "swell_wave_height"), "0.0") + hu,
                    "Wave dir", J.Num(m, "wave_direction") == null ? "–" : Wx.Compass(J.Num(m, "wave_direction")));
                if (s.MarineDistKm != null)
                    p.Line("Nearest open water ≈ " + (imp ? Wx.R(s.MarineDistKm * 0.621) + " mi" : Wx.R(s.MarineDistKm) + " km") + " away", Lumen.Muted, 8);
            }
            else p.Line("No ocean data found near this location.", Lumen.Muted, 9);
            EnsoLogic.AddToPanel(p, s.Enso, imp);

            if (!alertsOnTop) AddLocalAlerts(p, s, local);

            IList storms = J.List(s.Storms, "activeStorms");
            p.Head("TROPICAL ACTIVITY (" + storms.Count + ")", storms.Count > 0 ? Lumen.Danger : null);
            if (storms.Count > 0)
            {
                foreach (object st in storms.Cast<object>().Take(8))
                {
                    if (string.IsNullOrWhiteSpace(J.Str(st, "name")) && string.IsNullOrWhiteSpace(J.Str(st, "classification"))) continue;
                    double? kt = J.Num(st, "intensity");
                    string line = ((J.Str(st, "classification") ?? "") + " " + (J.Str(st, "name") ?? "")).Trim();
                    if (kt != null) line += " · " + (s.Imperial ? Wx.R(kt * 1.15078) + " mph" : Wx.R(kt * 1.852) + " km/h");   // NHC gives knots
                    if (J.Str(st, "movementDir") != null) line += " · moving " + Wx.Compass(J.Num(st, "movementDir")) + " at " + (J.Str(st, "movementSpeed") ?? "?") + " kt";
                    p.Line(line, Lumen.Warning, 10, true);
                }
            }
            else p.Line("No active Atlantic / East Pacific storms.", Lumen.Muted, 9);

            // the feed may be a kept copy (the last fetch failed): leave out alerts that have ended since
            var nowUtc = DateTime.UtcNow;
            var na = J.List(s.NaAlerts, "features").Cast<object>().Where(f => !WeatherAlerts.Over(f, nowUtc)).ToList();
            p.Head("BIG WEATHER ACROSS NORTH AMERICA");
            if (na.Count > 0)
            {
                var all = na.Select(f => J.Get(f, "properties")).Where(x => x != null).ToList();
                int extreme = all.Count(x => J.Str(x, "severity") == "Extreme");
                p.Line(na.Count + " severe/extreme NWS alerts active" + (extreme > 0 ? " · " + extreme + " EXTREME" : ""), Lumen.Ink, 9);
                foreach (var group in all.GroupBy(x => J.Str(x, "event") ?? "Alert").OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(6))
                {
                    var states = group.SelectMany(x => J.List(x, "geocode", "UGC").Cast<object>().Take(20))
                        .Select(u => WeatherSource.ZoneState(u as string)).Where(u => u != null)
                        .GroupBy(x => x).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(4).Select(g => g.Key).ToArray();
                    p.Line("• " + group.Key + " ×" + group.Count() + (states.Length > 0 ? "  —  " + string.Join(", ", states) : ""),
                        NwsColors.TextBrush(group.Key), 9);
                }
            }
            else p.Line(s.NaAlerts == null ? "Alert feed isn't available right now." : "No severe or extreme alerts in the US right now.", Lumen.Muted, 9);

            // earthquakes inside a rough North America box (incl. Caribbean / Central America)
            var quakes = J.List(s.Quakes, "features").Cast<object>().Where(f =>
            {
                double? lon = J.Num(f, "geometry", "coordinates", 0), lat = J.Num(f, "geometry", "coordinates", 1);
                return lat != null && lon != null && lat >= 5 && lat <= 85 && lon >= -170 && lon <= -50;
            }).Where(f => J.Num(f, "properties", "mag") != null).OrderByDescending(f => J.Num(f, "properties", "mag").Value).ToList();
            if (quakes.Count > 0)
            {
                p.Head("EARTHQUAKES M4.5+ (24h, " + quakes.Count + ")");
                double nowMs = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                foreach (object f in quakes.Take(4))
                {
                    double? t = J.Num(f, "properties", "time");
                    string ago = t == null ? "" : "  · " + Wx.R(Math.Max(0, (nowMs - t.Value) / 3600000.0)) + "h ago";
                    p.Line("M" + Wx.F(J.Num(f, "properties", "mag"), "0.0") + "  " + (J.Str(f, "properties", "place") ?? "unknown location") + ago, Lumen.Ink, 9);
                }
            }

            if (s.Errors.Count > 0)
            {
                var names = new Dictionary<string, string>
                {
                    { "wx", "forecast" }, { "marine", "ocean" }, { "local_alerts", "local alerts" }, { "na_alerts", "US alerts" },
                    { "storms", "storms" }, { "quakes", "earthquakes" }, { "location", "location" }, { "enso", "El Niño data" }
                };
                var shown = s.Errors.Select(e => names.ContainsKey(e) ? names[e] : e).Distinct().ToArray();
                if (shown.Length > 0) p.Line("Couldn't update: " + string.Join(", ", shown) + " (showing the last data, retrying).", Lumen.Muted, 8);
            }
        }
    }
}
