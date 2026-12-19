// Spotify section: album art, song / artist, and a small visualizer; the pop-up adds a playhead.
// Everything comes from Windows' own media controls (the same source as the media card in the
// volume flyout), so the song, art and play state are Spotify's real ones. Nothing is sent
// anywhere. The section only shows while Spotify has a song loaded (playing or paused).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Path = System.Windows.Shapes.Path;   // the drawn shape, not file paths

namespace TaskbarWidgets.Widgets
{
    /// <summary>What Spotify is doing right now. Never changed after it is published.</summary>
    public class SpotifyState
    {
        public bool Present, Playing;
        public string Title = "", Artist = "", Album = "";
        public ImageSource Art;   // frozen, safe on any thread

        // where in the song it is (from Windows' media controls). DurationSec 0 = not known: no playhead.
        public double PositionSec, DurationSec, StartSec;
        public DateTime PositionAtUtc;   // when PositionSec was true; while playing it moves on from there
        public bool CanSeek;

        // shuffle and repeat, as Spotify reports them (null = not known). Repeat: 0 off, 1 this song, 2 all.
        public bool? Shuffle;
        public int? Repeat;
        public bool CanShuffle, CanRepeat;

        public const int RepeatOff = 0, RepeatOne = 1, RepeatAll = 2;

        /// <summary>What a click on repeat changes it to, as in Spotify: off → all → this song → off.</summary>
        public static int NextRepeat(int? now)
        {
            return now == RepeatAll ? RepeatOne : now == RepeatOne ? RepeatOff : RepeatAll;
        }

        public string TrackKey { get { return Title + "\n" + Artist + "\n" + Album; } }

        public SpotifyState Clone() { return (SpotifyState)MemberwiseClone(); }

        /// <summary>Seconds into the song at this moment: moves on while playing, stands still while paused,
        /// never before the start or past the end.</summary>
        public double PositionAt(DateTime utcNow)
        {
            if (!(DurationSec > 0)) return 0;
            double pos = PositionSec;
            if (Playing && PositionAtUtc != DateTime.MinValue) pos += Math.Max(0, (utcNow - PositionAtUtc).TotalSeconds);
            if (double.IsNaN(pos)) pos = 0;
            return Math.Max(0, Math.Min(DurationSec, pos));
        }

        /// <summary>"1:23", or "1:02:03" past an hour.</summary>
        public static string Clock(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) seconds = 0;
            var t = TimeSpan.FromSeconds(Math.Floor(Math.Min(seconds, 359999)));
            return t.Hours > 0 ? t.Hours + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00")
                               : t.Minutes + ":" + t.Seconds.ToString("00");
        }
    }

    public class SpotifyNowPlaying : Widget
    {
        public override string Id { get { return "spotify.now"; } }
        public override string Title { get { return "Spotify: now playing"; } }
        public override string Plugin { get { return "spotify"; } }
        public override int Order { get { return 50; } }
        /// <summary>With Windows' change notifications working, the regular check is only a safety net.
        /// Back to every second while new album art is still arriving, or if notifications aren't available.</summary>
        public override double IntervalSeconds { get { return NotificationsActive && artTries <= 0 ? 5 : 1; } }

        // ---- change notifications ----
        GlobalSystemMediaTransportControlsSession notifySession;   // the session our handlers are attached to
        bool sessionsHooked;
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> onPlayback;
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> onProperties;
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> onTimeline;
        TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, SessionsChangedEventArgs> onSessions;
        long lastNotifyTicks;   // when Windows last told us something changed (for the verbose timing log)
        volatile bool notificationsActive;
        public bool NotificationsActive { get { return notificationsActive; } }

        // ---- instant play/pause from our own button ----
        readonly object optLock = new object();
        bool? optimisticPlaying;
        string optimisticTrack;
        DateTime optimisticUntilUtc;
        /// <summary>How long to keep showing the clicked state while Spotify catches up.</summary>
        public static double OptimisticSeconds = 2.5;
        bool? optShuffle;          // shuffle / repeat clicked in the pop-up, shown until Spotify agrees
        int? optRepeat;
        DateTime optModesUntilUtc;

        // ---- a jump from the playhead: shown at once, kept while Spotify catches up ----
        double? seekTarget;
        string seekTrack;
        DateTime seekAtUtc, seekUntilUtc;
        public static double SeekGraceSeconds = 6;   // Spotify reports its spot every 4-5 s

        volatile SpotifyState state = new SpotifyState();
        public SpotifyState State { get { return state; } }

        // background-thread state
        GlobalSystemMediaTransportControlsSessionManager manager;
        volatile GlobalSystemMediaTransportControlsSession session;
        DateTime managerRetryUtc = DateTime.MinValue;
        string artTrack, artAlbum;
        ImageSource art;
        string artHash, prevTrackHash;
        int artTries, artMisses;
        bool testMode;

        // volume (Spotify's slider in the Windows volume mixer)
        volatile AppVolumeReading volume;           // last reading; null = not read yet
        VolumeCommander volumeCommander;
        DateTime lastVolumeChangeUtc = DateTime.MinValue;   // when you last moved the slider / pressed mute
        VolumeSlider volumeSlider;
        TextBlock volumeText, muteButton, volumeNote;
        public Func<string, AppVolumeReading> ReadVolumeFn = AppVolume.Read;          // swapped out by the self-test
        public Func<string, float?, bool?, bool> SetVolumeFn = AppVolume.Set;

        // view
        Grid artHost;
        readonly ScaleTransform artScale = new ScaleTransform(1, 1);
        readonly SolidColorBrush titleBrush = new SolidColorBrush(((SolidColorBrush)Theme.Fg).Color),
                                 noteBrush = new SolidColorBrush(((SolidColorBrush)Theme.Dim).Color);
        bool? shownPlaying;   // the look currently on screen (null = nothing shown yet)

        public const double PausedOpacity = 0.55, PausedScale = 0.88, LookSeconds = 0.35;

        /// <summary>Test hooks: the look right now, animations included.</summary>
        public double ArtOpacity { get { return artHost == null ? 1 : artHost.Opacity; } }
        public double ArtScale { get { return artScale.ScaleX; } }
        public Color TitleColor { get { return titleBrush.Color; } }
        public Color NoteColor { get { return noteBrush.Color; } }

        // song-change fade
        StackPanel trackBox;           // art + title + artist: what fades when the song changes
        string shownTrack;             // track key currently on screen (null = none)
        bool fading;                   // a song-change fade is running
        int fadeVersion;               // ignores finished-events from fades that were replaced
        bool barShown = true;
        public const double FadeOutSeconds = 0.15, FadeInSeconds = 0.25, ArtFadeSeconds = 0.25;

        /// <summary>Test hooks.</summary>
        public double TrackOpacity { get { return trackBox == null ? 1 : trackBox.Opacity; } }
        public string ShownTitle { get { return titleText == null ? null : titleText.Text; } }
        public double ArtImageOpacity { get { return artImage == null ? 1 : artImage.Opacity; } }

        Image artImage, bigArt;
        TextBlock note, titleText, artistText;
        Visualizer bars;

        public SpotifyNowPlaying() { Visible = false; }

        // ---- reading Spotify (background thread) -------------------------------------------
        static T Wait<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            int waited = 0;
            while (op.Status == AsyncStatus.Started)
            {
                if (waited >= timeoutMs) { try { op.Cancel(); } catch { } throw new TimeoutException("media controls did not answer"); }
                Thread.Sleep(5);
                waited += 5;
            }
            if (op.Status != AsyncStatus.Completed) throw new Exception("media controls call ended as " + op.Status);
            return op.GetResults();
        }

        static bool IsSpotify(GlobalSystemMediaTransportControlsSession s)
        {
            try { return (s.SourceAppUserModelId ?? "").IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0; }
            catch { return false; }
        }

        public override void Update()
        {
            if (testMode) return;
            SpotifyState next;
            try { next = Read(); }
            catch (Exception e)
            {
                Log.Error("spotify: reading media controls", e);
                Unhook();
                manager = null;   // start over next time (after a pause)
                session = null;
                next = new SpotifyState();
            }
            Publish(next);
            if (Host != null && Host.PanelWidget == this) ReadVolume();
        }

        /// <summary>Background thread. Cheap (a few ms), and only done while the pop-up is open.</summary>
        public void ReadVolume()
        {
            try { volume = ReadVolumeFn("Spotify"); }
            catch (Exception e) { Log.Error("spotify: reading volume", e); }
        }

        /// <summary>The same song, playing or paused. The playhead stops (or starts again) where it is now.</summary>
        public static SpotifyState WithPlaying(SpotifyState s, bool playing, DateTime utcNow)
        {
            var c = s.Clone();
            if (c.Playing != playing && c.DurationSec > 0) { c.PositionSec = s.PositionAt(utcNow); c.PositionAtUtc = utcNow; }
            c.Playing = playing;
            return c;
        }

        static SpotifyState WithPlaying(SpotifyState s, bool playing) { return WithPlaying(s, playing, DateTime.UtcNow); }

        /// <summary>The same song with the playhead at this point from this moment.</summary>
        static SpotifyState WithPosition(SpotifyState s, double seconds, DateTime utcNow)
        {
            var c = s.Clone();
            c.PositionSec = seconds; c.PositionAtUtc = utcNow;
            return c;
        }

        void Publish(SpotifyState next)
        {
            lock (optLock)
            {
                if (optimisticPlaying != null)
                {
                    if (DateTime.UtcNow > optimisticUntilUtc || !next.Present || next.TrackKey != optimisticTrack)
                        optimisticPlaying = null;                       // Spotify never confirmed, or moved on: show the truth
                    else if (next.Playing == optimisticPlaying.Value)
                        optimisticPlaying = null;                       // confirmed
                    else
                        next = WithPlaying(next, optimisticPlaying.Value);   // Spotify hasn't caught up yet
                }
                if (seekTarget != null)
                {
                    if (DateTime.UtcNow > seekUntilUtc || !next.Present || next.TrackKey != seekTrack) seekTarget = null;
                    else
                    {
                        // where the jump has got to by now (a reading taken just before the jump still has the old spot)
                        double moved = next.Playing ? Math.Max(0, (DateTime.UtcNow - seekAtUtc).TotalSeconds) : 0;
                        double expected = seekTarget.Value + moved;
                        // Spotify's own reading is already there (or near): trust it again from now on
                        if (Math.Abs(next.PositionAt(DateTime.UtcNow) - expected) < 1.5) seekTarget = null;
                        else next = WithPosition(next, expected, DateTime.UtcNow);
                    }
                }
                // still under the lock: a click (FlipNow) between the check above and this write would be undone
                SpotifyState old = state;
                if (optShuffle != null)
                {
                    if (DateTime.UtcNow > optModesUntilUtc || !next.Present || next.Shuffle == optShuffle) optShuffle = null;
                    else { next = next.Clone(); next.Shuffle = optShuffle; }
                }
                if (optRepeat != null)
                {
                    if (DateTime.UtcNow > optModesUntilUtc || !next.Present || next.Repeat == optRepeat) optRepeat = null;
                    else { next = next.Clone(); next.Repeat = optRepeat; }
                }
                Changed = old.Present != next.Present || old.Playing != next.Playing || old.TrackKey != next.TrackKey
                          || !ReferenceEquals(old.Art, next.Art) || old.Shuffle != next.Shuffle || old.Repeat != next.Repeat
                          || old.CanShuffle != next.CanShuffle || old.CanRepeat != next.CanRepeat;
                state = next;
            }
            Visible = next.Present;
        }

        SpotifyState Read()
        {
            if (manager == null)
            {
                if (DateTime.UtcNow < managerRetryUtc) return new SpotifyState();
                managerRetryUtc = DateTime.UtcNow.AddSeconds(30);
                manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), 5000);
                HookSessions();
            }
            GlobalSystemMediaTransportControlsSession s = null;
            foreach (var candidate in manager.GetSessions())
                if (IsSpotify(candidate)) { s = candidate; break; }
            session = s;
            HookSession(s);
            if (s == null) { ForgetArt(); return new SpotifyState(); }

            GlobalSystemMediaTransportControlsSessionMediaProperties props;
            GlobalSystemMediaTransportControlsSessionPlaybackStatus status;
            bool? shuffle = null; int? repeat = null; bool canShuffle = false, canRepeat = false;
            try
            {
                var info = s.GetPlaybackInfo();
                if (info == null) { ForgetArt(); return new SpotifyState(); }
                status = info.PlaybackStatus;
                try
                {
                    shuffle = info.IsShuffleActive;
                    var mode = info.AutoRepeatMode;
                    if (mode != null) repeat = mode.Value == Windows.Media.MediaPlaybackAutoRepeatMode.Track ? SpotifyState.RepeatOne
                                           : mode.Value == Windows.Media.MediaPlaybackAutoRepeatMode.List ? SpotifyState.RepeatAll : SpotifyState.RepeatOff;
                    canShuffle = info.Controls != null && info.Controls.IsShuffleEnabled && shuffle != null;
                    canRepeat = info.Controls != null && info.Controls.IsRepeatEnabled && repeat != null;
                }
                catch (Exception e) { Log.Error("spotify: reading shuffle / repeat", e); }
                props = Wait(s.TryGetMediaPropertiesAsync(), 3000);
            }
            catch (TimeoutException) { throw; }
            catch (Exception)
            {
                // the session went away between listing it and asking it (Spotify just closed)
                session = null;
                ForgetArt();
                return new SpotifyState();
            }
            bool playing = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool paused = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
            string title = props == null ? "" : (props.Title ?? "").Trim();
            if (props == null || title.Length == 0 || !(playing || paused)) { ForgetArt(); return new SpotifyState(); }

            var next = new SpotifyState
            {
                Present = true, Playing = playing, Title = title,
                Artist = (props.Artist ?? "").Trim(), Album = (props.AlbumTitle ?? "").Trim(),
                Shuffle = shuffle, Repeat = repeat, CanShuffle = canShuffle, CanRepeat = canRepeat
            };
            ReadTimeline(s, next);
            LoadArt(next, props);
            next.Art = art;
            return next;
        }

        /// <summary>Where in the song Spotify is. Left at "not known" (no playhead) if Windows can't say.</summary>
        static void ReadTimeline(GlobalSystemMediaTransportControlsSession s, SpotifyState next)
        {
            try
            {
                var tl = s.GetTimelineProperties();
                if (tl == null) return;
                double start = tl.StartTime.TotalSeconds, end = tl.EndTime.TotalSeconds;
                if (!(end - start > 0)) return;
                next.StartSec = start;
                next.DurationSec = end - start;
                next.PositionSec = Math.Max(0, Math.Min(end - start, tl.Position.TotalSeconds - start));
                next.PositionAtUtc = ReadingTime(tl.LastUpdatedTime.UtcDateTime, DateTime.UtcNow, next.Playing);
                try { var info = s.GetPlaybackInfo(); next.CanSeek = info != null && info.Controls != null && info.Controls.IsPlaybackPositionEnabled; }
                catch { next.CanSeek = false; }
            }
            catch (Exception e)
            {
                next.DurationSec = 0;
                Log.Error("spotify: reading the song position", e);
            }
        }

        /// <summary>When a position reading was true. Spotify refreshes it every few seconds while playing; a missing,
        /// future or (while playing) stale time stamp, e.g. one left from before a long pause, counts as now, so the
        /// playhead never races ahead by the length of the pause.</summary>
        public static DateTime ReadingTime(DateTime stampUtc, DateTime nowUtc, bool playing)
        {
            if (stampUtc.Year < 2000 || stampUtc > nowUtc.AddSeconds(5)) return nowUtc;
            if (playing && stampUtc < nowUtc.AddSeconds(-10)) return nowUtc;
            return stampUtc;
        }

        // ---- notifications ------------------------------------------------------------------
        void Notified()
        {
            Interlocked.Exchange(ref lastNotifyTicks, DateTime.UtcNow.Ticks);
            if (Host != null) Host.RequestUpdate(this);
        }

        /// <summary>Spotify starting or closing (its session appearing / going away).</summary>
        void HookSessions()
        {
            if (sessionsHooked || manager == null) return;
            try
            {
                if (onSessions == null) onSessions = delegate { Notified(); };
                manager.SessionsChanged += onSessions;
                sessionsHooked = true;
            }
            catch (Exception e) { Log.Error("spotify: listening for sessions", e); }
        }

        /// <summary>Play / pause and song changes. Re-attached when Spotify's session is replaced.</summary>
        void HookSession(GlobalSystemMediaTransportControlsSession s)
        {
            // Windows hands back the same session object each time; a restarted Spotify is a new one
            if (ReferenceEquals(s, notifySession))
            {
                notificationsActive = sessionsHooked && (s == null || notifySession != null);
                return;
            }
            UnhookSession();
            if (s != null)
            {
                try
                {
                    if (onPlayback == null) onPlayback = delegate { Notified(); };
                    if (onProperties == null) onProperties = delegate { Notified(); };
                    // Spotify reports the position every few seconds: only worth a read while the pop-up shows it
                    if (onTimeline == null) onTimeline = delegate { if (Host != null && Host.PanelWidget == this) Notified(); };
                    s.PlaybackInfoChanged += onPlayback;
                    s.MediaPropertiesChanged += onProperties;
                    s.TimelinePropertiesChanged += onTimeline;
                    notifySession = s;
                }
                catch (Exception e)
                {
                    Log.Error("spotify: listening for changes (falling back to checking every second)", e);
                    UnhookSession();
                }
            }
            notificationsActive = sessionsHooked && (s == null || notifySession != null);
        }

        void UnhookSession()
        {
            var old = notifySession;
            notifySession = null;
            if (old == null) return;
            try { old.PlaybackInfoChanged -= onPlayback; } catch { }
            try { old.MediaPropertiesChanged -= onProperties; } catch { }
            try { old.TimelinePropertiesChanged -= onTimeline; } catch { }
        }

        void Unhook()
        {
            UnhookSession();
            if (sessionsHooked && manager != null) { try { manager.SessionsChanged -= onSessions; } catch { } }
            sessionsHooked = false;
            notificationsActive = false;
        }

        void ForgetArt() { artTrack = null; artAlbum = null; art = null; artHash = null; prevTrackHash = null; artTries = 0; artMisses = 0; }

        /// <summary>Spotify announces a new song a moment before its picture, so for the first few
        /// reads after a change the "new" picture may still be the old one. Read it a few times and
        /// don't show a picture identical to the previous song's until the last try (two songs from
        /// one album really do share it).</summary>
        void LoadArt(SpotifyState next, GlobalSystemMediaTransportControlsSessionMediaProperties props)
        {
            string track = next.TrackKey;
            if (track != artTrack)
            {
                bool sameAlbum = artTrack != null && next.Album.Length > 0 && next.Album == artAlbum;
                prevTrackHash = sameAlbum ? null : artHash;
                if (!sameAlbum) art = null;
                artTrack = track;
                artAlbum = next.Album;
                artTries = 4; artMisses = 0;
            }
            if (artTries <= 0) return;
            artTries--;
            try
            {
                // no picture yet is not a try used up: Spotify is sometimes slow to hand it over, and four looks in four
                // seconds would give up for the whole song (a few more looks, then it really has none)
                if (props.Thumbnail == null) { if (artMisses++ < 8) artTries++; return; }
                byte[] bytes = ReadThumbnail(props.Thumbnail);
                if (bytes == null || bytes.Length == 0) { if (artMisses++ < 8) artTries++; return; }
                string hash = Hash(bytes);
                if (hash == artHash && art != null) return;                    // unchanged
                if (hash == prevTrackHash && artTries > 0) return;             // probably still the old song's
                var img = Decode(bytes);
                if (img != null) { art = img; artHash = hash; }
            }
            catch (Exception e) { Log.Error("spotify: album art", e); }
        }

        static byte[] ReadThumbnail(IRandomAccessStreamReference reference)
        {
            IRandomAccessStreamWithContentType stream = Wait(reference.OpenReadAsync(), 3000);
            try
            {
                ulong size = stream.Size;
                if (size == 0 || size > 20 * 1024 * 1024) return null;
                using (var reader = new DataReader(stream))   // let go of it now, not whenever the GC runs (every track change)
                {
                    uint loaded = Wait(reader.LoadAsync((uint)size), 3000);
                    var buffer = new byte[loaded];
                    if (loaded > 0) reader.ReadBytes(buffer);
                    reader.DetachStream();   // the stream is closed below
                    return buffer;
                }
            }
            finally
            {
                var d = stream as IDisposable;
                if (d != null) try { d.Dispose(); } catch { }
            }
        }

        static string Hash(byte[] bytes)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return Convert.ToBase64String(md5.ComputeHash(bytes));
        }

        static ImageSource Decode(byte[] bytes)
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 240;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img;
        }

        /// <summary>Test hooks: replace what the buttons do (so tests never control the real Spotify).</summary>
        public Action<int> CommandHook;
        public Action<double> SeekHook;   // seconds into the song
        public Action OpenSpotifyHook;

        /// <summary>UI thread: show the clicked play/pause state at once, before Spotify confirms it.</summary>
        void FlipNow()
        {
            var cur = state;
            if (!cur.Present) return;
            bool want = !cur.Playing;
            lock (optLock)
            {
                optimisticPlaying = want;
                optimisticTrack = cur.TrackKey;
                optimisticUntilUtc = DateTime.UtcNow.AddSeconds(OptimisticSeconds);
                // a jump made a moment ago is still being waited for: count from where the song is now, or pausing
                // would snap the playhead back to the jump's spot (and resuming would count the paused time)
                if (seekTarget != null) { seekTarget = cur.PositionAt(DateTime.UtcNow); seekAtUtc = DateTime.UtcNow; }
                state = WithPlaying(state.Present ? state : cur, want);
            }
            if (Host == null) return;
            if (Host.Verbose) Log.Write("spotify: " + (want ? "play" : "pause") + " clicked: shown at once");
            Host.NotifyUpdated(this, true);
            // if Spotify never confirms, check again just after the grace period so the truth shows
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(OptimisticSeconds + 0.15) };
            t.Tick += delegate { t.Stop(); Host.RequestUpdate(this); };
            t.Start();
        }

        /// <summary>0 = previous, 1 = play/pause, 2 = next. Sent to Spotify itself, not as media keys.</summary>
        /// <summary>0 = previous, 1 = play/pause, 2 = next, 3 = shuffle on/off, 4 = next repeat mode.
        /// Sent to Spotify itself, not as media keys.</summary>
        void Command(int which)
        {
            if (which == 1) FlipNow();
            bool shuffleTo = false; int repeatTo = 0;
            if (which == 3 || which == 4)
            {
                var cur = state;
                if (!cur.Present || (which == 3 ? !cur.CanShuffle : !cur.CanRepeat)) return;
                lock (optLock)
                {
                    var c = state.Clone();
                    if (which == 3) { shuffleTo = !(cur.Shuffle ?? false); optShuffle = shuffleTo; c.Shuffle = shuffleTo; }
                    else { repeatTo = SpotifyState.NextRepeat(cur.Repeat); optRepeat = repeatTo; c.Repeat = repeatTo; }
                    optModesUntilUtc = DateTime.UtcNow.AddSeconds(OptimisticSeconds);
                    state = c;
                }
                if (Host != null)
                {
                    Host.NotifyUpdated(this, true);   // the pop-up shows it at once
                    var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(OptimisticSeconds + 0.15) };
                    t.Tick += delegate { t.Stop(); Host.RequestUpdate(this); };   // if Spotify never agrees, show the truth
                    t.Start();
                }
            }
            if (CommandHook != null) { CommandHook(which); return; }
            var s = session;
            if (s == null) return;
            Host.RunInBackground("spotify command", delegate
            {
                if (which == 0) Wait(s.TrySkipPreviousAsync(), 3000);
                else if (which == 1) Wait(s.TryTogglePlayPauseAsync(), 3000);
                else if (which == 2) Wait(s.TrySkipNextAsync(), 3000);
                else if (which == 3) Wait(s.TryChangeShuffleActiveAsync(shuffleTo), 3000);
                else if (which == 4) Wait(s.TryChangeAutoRepeatModeAsync(repeatTo == SpotifyState.RepeatOne ? Windows.Media.MediaPlaybackAutoRepeatMode.Track
                    : repeatTo == SpotifyState.RepeatAll ? Windows.Media.MediaPlaybackAutoRepeatMode.List : Windows.Media.MediaPlaybackAutoRepeatMode.None), 3000);
            }, delegate { Host.RefreshNow(Plugin); });
        }

        /// <summary>UI thread: jump to this point in the song. Shown at once; Spotify is told in the background.</summary>
        public void SeekTo(double seconds)
        {
            var cur = state;
            if (!cur.Present || !(cur.DurationSec > 0) || !cur.CanSeek) return;
            seconds = Math.Max(0, Math.Min(cur.DurationSec, double.IsNaN(seconds) ? 0 : seconds));
            DateTime now = DateTime.UtcNow;
            lock (optLock)
            {
                seekTarget = seconds; seekTrack = cur.TrackKey; seekAtUtc = now;
                seekUntilUtc = now.AddSeconds(SeekGraceSeconds);
                state = WithPosition(state, seconds, now);
            }
            UpdatePlayhead(now);
            if (SeekHook != null) { SeekHook(seconds); return; }
            var s = session;
            if (s == null || Host == null) return;
            long ticks = (long)((cur.StartSec + seconds) * TimeSpan.TicksPerSecond);
            Host.RunInBackground("spotify: jumping in the song", delegate { Wait(s.TryChangePlaybackPositionAsync(ticks), 3000); },
                delegate { Host.RefreshNow(Plugin); });
        }

        // ---- the pop-up's playhead (UI thread) ----
        VolumeSlider seekSlider;
        TextBlock elapsedText, lengthText;
        FrameworkElement playheadRow;
        System.Windows.Threading.DispatcherTimer playheadTimer;
        public const double PlayheadTickSeconds = 0.25;

        /// <summary>Test hooks.</summary>
        public VolumeSlider SeekSlider { get { return seekSlider; } }
        public bool PlayheadTicking { get { return playheadTimer != null && playheadTimer.IsEnabled; } }

        FrameworkElement BuildPlayhead(SpotifyState s)
        {
            var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0), Tag = "playhead" };
            elapsedText = Lumen.Text("0:00", Lumen.Muted, 8);
            elapsedText.Width = 38; elapsedText.TextAlignment = TextAlignment.Right; elapsedText.VerticalAlignment = VerticalAlignment.Center;
            elapsedText.Tag = "elapsed";
            DockPanel.SetDock(elapsedText, Dock.Left);
            row.Children.Add(elapsedText);
            lengthText = Lumen.Text("0:00", Lumen.Muted, 8);
            lengthText.Width = 38; lengthText.VerticalAlignment = VerticalAlignment.Center;
            lengthText.Tag = "length";
            DockPanel.SetDock(lengthText, Dock.Right);
            row.Children.Add(lengthText);
            var slider = new VolumeSlider { Margin = new Thickness(4, 0, 4, 0), FillColor = Lumen.SpotifyGreen, WheelSteps = false, Tag = "seek" };
            if (!s.CanSeek) { slider.IsHitTestVisible = false; slider.Cursor = null; }
            else slider.ToolTip = "Click or drag to jump";
            slider.ValueChanged += delegate(double v)
            {
                var cur = state;
                if (cur.DurationSec > 0) elapsedText.Text = SpotifyState.Clock(v * cur.DurationSec);   // follows your drag
            };
            slider.DragEnded += delegate(double v) { SeekTo(v * state.DurationSec); };
            row.Children.Add(slider);
            seekSlider = slider;
            playheadRow = row;
            UpdatePlayhead(DateTime.UtcNow);
            return row;
        }

        /// <summary>Moves the playhead and its times to where the song is now (not while you drag it).</summary>
        public void UpdatePlayhead(DateTime utcNow)
        {
            if (playheadRow == null) return;
            var s = state;
            bool show = s.Present && s.DurationSec > 0;
            playheadRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            // a song can lose or gain the ability to jump (an ad, a new track) while the pop-up stays open
            if (seekSlider.IsHitTestVisible != s.CanSeek) { seekSlider.IsHitTestVisible = s.CanSeek; seekSlider.Cursor = s.CanSeek ? Cursors.Hand : null; seekSlider.ToolTip = s.CanSeek ? "Click or drag to jump" : null; }
            lengthText.Text = SpotifyState.Clock(s.DurationSec);
            if (seekSlider.IsDragging) return;
            double pos = s.PositionAt(utcNow);
            seekSlider.Value = pos / s.DurationSec;
            elapsedText.Text = SpotifyState.Clock(pos);
        }

        void StartPlayheadTimer()
        {
            StopPlayheadTimer();
            var mine = seekSlider;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(PlayheadTickSeconds) };
            t.Tick += delegate
            {
                // the pop-up closed or was rebuilt: this timer's playhead is gone
                if (Host == null || Host.PanelWidget != this || !ReferenceEquals(seekSlider, mine)) { t.Stop(); if (ReferenceEquals(playheadTimer, t)) playheadTimer = null; return; }
                UpdatePlayhead(DateTime.UtcNow);
            };
            playheadTimer = t;
            t.Start();
        }

        void StopPlayheadTimer()
        {
            if (playheadTimer != null) { playheadTimer.Stop(); playheadTimer = null; }
        }

        // ---- taskbar view (UI thread) ----------------------------------------------------------
        protected override FrameworkElement CreateView()
        {
            double artSize = 30;
            artImage = new Image { Width = artSize, Height = artSize, Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
            artImage.Clip = new RectangleGeometry(new Rect(0, 0, artSize, artSize), 5, 5);
            RenderOptions.SetBitmapScalingMode(artImage, BitmapScalingMode.HighQuality);
            note = Theme.Text("♫", noteBrush, 13);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            artHost = new Grid
            {
                Width = artSize, Height = artSize, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = artScale, RenderTransformOrigin = new Point(0.5, 0.5)   // shrinks / grows about its centre
            };
            artHost.Children.Add(note);
            artHost.Children.Add(artImage);

            titleText = Theme.Text("", titleBrush, 10, true);
            artistText = Theme.Text("", Theme.Dim, 7);
            titleText.TextTrimming = artistText.TextTrimming = TextTrimming.CharacterEllipsis;
            titleText.MaxWidth = artistText.MaxWidth = 230;
            artistText.Margin = new Thickness(0, -1, 0, 0);
            bool v = Vertical;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0), Visibility = v ? Visibility.Collapsed : Visibility.Visible };
            text.Children.Add(titleText);
            text.Children.Add(artistText);

            bars = new Visualizer { Margin = v ? new Thickness(0, 5, 0, 0) : new Thickness(12, 0, 0, 0), HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left };

            trackBox = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left };
            trackBox.Children.Add(artHost);
            trackBox.Children.Add(text);
            // a side taskbar: the art over the bars (the song and artist are in the tooltip)
            var row = new StackPanel { Orientation = v ? Orientation.Vertical : Orientation.Horizontal, HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left };
            row.Children.Add(trackBox);
            row.Children.Add(bars);
            Refresh();
            return row;
        }

        public override void Refresh()
        {
            if (titleText == null) return;
            var s = state;
            string key = s.Present ? s.TrackKey : null;
            if (key == null || shownTrack == null || !barShown)
            {
                // nothing to fade between (first song, Spotify closed) or nobody can see it: switch at once
                CancelFade();
                ShowTrack(s, false);
            }
            else if (key != shownTrack)
            {
                if (!fading) FadeToNewTrack();   // while one is running, it picks up the newest song when it swaps
            }
            else if (!fading) ShowTrack(s, true);   // same song: e.g. its album art just arrived
            if (!s.Present) shownPlaying = null;   // gone: the next appearance starts with the right look at once
            else ShowPlayState(s.Playing, shownPlaying != null);
            bars.SetPlaying(s.Present && s.Playing);
            ShowVolume(false);
            trackBox.ToolTip = Vertical && s.Present ? (s.Title ?? "") + (string.IsNullOrEmpty(s.Artist) ? "" : "\n" + s.Artist) : null;
        }

        /// <summary>Don't overwrite the slider while you're dragging it, or for a moment after you
        /// changed it (the new value takes a moment to come back from Windows).</summary>
        public static bool ShouldSyncSlider(bool dragging, DateTime lastUserChangeUtc, DateTime nowUtc)
        {
            return !dragging && (nowUtc - lastUserChangeUtc).TotalSeconds > 1.5;
        }

        public static string VolumeText(float level) { return ((int)Math.Round(Math.Max(0, Math.Min(1, level)) * 100, MidpointRounding.AwayFromZero)) + "%"; }

        void ShowVolume(bool force)
        {
            if (volumeSlider == null) return;
            var v = volume;
            bool found = v != null && v.Found;
            volumeSlider.IsEnabled = found;
            volumeSlider.Opacity = found ? 1 : 0.4;
            muteButton.Opacity = found ? 1 : 0.4;
            volumeNote.Visibility = v != null && !found ? Visibility.Visible : Visibility.Collapsed;
            if (!found) { volumeText.Text = "–"; return; }
            if (!force && !ShouldSyncSlider(volumeSlider.IsDragging, lastVolumeChangeUtc, DateTime.UtcNow)) return;
            volumeSlider.Value = v.Level;
            volumeText.Text = VolumeText(v.Level);
            muteButton.Text = v.Muted || v.Level <= 0.001 ? SonarWidget.SpeakerOff : SonarWidget.Speaker;
        }

        VolumeCommander Commander
        {
            get
            {
                if (volumeCommander == null)
                    volumeCommander = new VolumeCommander(delegate(float? level, bool? mute) { SetVolumeFn("Spotify", level, mute); });
                return volumeCommander;
            }
        }

        void OnSliderMoved(double value)
        {
            var v = volume;
            if (v == null || !v.Found) return;
            lastVolumeChangeUtc = DateTime.UtcNow;
            bool unmute = v.Muted && value > 0.001;   // like the Windows mixer: moving the slider up unmutes
            volume = new AppVolumeReading { Found = true, Level = (float)value, Muted = v.Muted && !unmute };
            volumeText.Text = VolumeText((float)value);
            muteButton.Text = volume.Muted || value <= 0.001 ? SonarWidget.SpeakerOff : SonarWidget.Speaker;
            Commander.Request((float)value, unmute ? (bool?)false : null);
        }

        void OnMuteClicked()
        {
            var v = volume;
            if (v == null || !v.Found) return;
            lastVolumeChangeUtc = DateTime.UtcNow;
            bool mute = !v.Muted;
            volume = new AppVolumeReading { Found = true, Level = v.Level, Muted = mute };
            muteButton.Text = mute || v.Level <= 0.001 ? SonarWidget.SpeakerOff : SonarWidget.Speaker;
            Commander.Request(null, mute);
        }

        /// <summary>Playing: full brightness and size, white title, green note. Paused: art / icon dimmed and
        /// a little smaller, grey title and note. Animated only on a real change; a later call with the same
        /// state leaves a running animation alone.</summary>
        void ShowPlayState(bool playing, bool animate)
        {
            if (shownPlaying == playing) return;
            shownPlaying = playing;
            long notified = Interlocked.Read(ref lastNotifyTicks);
            if (animate && Host != null && Host.Verbose && notified > 0 && DateTime.UtcNow.Ticks - notified < TimeSpan.TicksPerSecond * 3)
                Log.Write("spotify: " + (playing ? "playing" : "paused") + " on screen " + ((DateTime.UtcNow.Ticks - notified) / TimeSpan.TicksPerMillisecond)
                          + " ms after Windows' notification");
            double opacity = playing ? 1 : PausedOpacity, scale = playing ? 1 : PausedScale;
            Color title = ((SolidColorBrush)(playing ? Theme.Fg : Theme.Dim)).Color;
            Color noteColor = ((SolidColorBrush)(playing ? Theme.Green : Theme.Dim)).Color;
            if (!animate)
            {
                artHost.BeginAnimation(UIElement.OpacityProperty, null); artHost.Opacity = opacity;
                artScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); artScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                artScale.ScaleX = artScale.ScaleY = scale;
                titleBrush.BeginAnimation(SolidColorBrush.ColorProperty, null); titleBrush.Color = title;
                noteBrush.BeginAnimation(SolidColorBrush.ColorProperty, null); noteBrush.Color = noteColor;
                return;
            }
            var time = new Duration(TimeSpan.FromSeconds(LookSeconds));
            // pausing settles gently; playing comes back with a small springy pop
            IEasingFunction ease = playing ? (IEasingFunction)new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 }
                                           : new CubicEase { EasingMode = EasingMode.EaseOut };
            // no From: each animation starts from the current (possibly mid-animation) value, so quick
            // pause / play toggles never jump
            artHost.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(opacity, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            artScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, time) { EasingFunction = ease });
            artScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, time) { EasingFunction = ease });
            titleBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(title, time));
            noteBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(noteColor, time));
        }

        /// <summary>Put a song's art and text on screen. <paramref name="artFade"/>: if the picture changed,
        /// fade it in (album art often arrives a moment after the title).</summary>
        void ShowTrack(SpotifyState s, bool artFade)
        {
            titleText.Text = s.Title;
            artistText.Text = s.Artist;
            artistText.Visibility = s.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool newPicture = !ReferenceEquals(artImage.Source, s.Art);
            artImage.Source = s.Art;
            artImage.Visibility = s.Art != null ? Visibility.Visible : Visibility.Collapsed;
            note.Visibility = s.Art != null ? Visibility.Collapsed : Visibility.Visible;
            if (newPicture && s.Art != null && artFade && barShown)
                artImage.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0, 1, new Duration(TimeSpan.FromSeconds(ArtFadeSeconds))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else if (newPicture) { artImage.BeginAnimation(UIElement.OpacityProperty, null); artImage.Opacity = 1; }
            shownTrack = s.Present ? s.TrackKey : null;
        }

        /// <summary>Fade the old song out, swap while it's invisible (and lay the bar out again then, since
        /// the width may change), and fade the new one in. Always swaps to the newest song.</summary>
        void FadeToNewTrack()
        {
            fading = true;
            int version = ++fadeVersion;
            var fadeOut = new DoubleAnimation(0, new Duration(TimeSpan.FromSeconds(FadeOutSeconds))) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            fadeOut.Completed += delegate
            {
                if (version != fadeVersion) return;   // replaced by a newer fade or cancelled
                var now = state;
                ShowTrack(now, false);
                if (Host != null) Host.Relayout();
                fading = false;
                trackBox.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(1, new Duration(TimeSpan.FromSeconds(FadeInSeconds))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                // the song may have changed again during the fade-out: catch up on the next refresh
            };
            trackBox.BeginAnimation(UIElement.OpacityProperty, fadeOut);   // from the current opacity: no jump
        }

        void CancelFade()
        {
            fadeVersion++;
            fading = false;
            if (trackBox == null) return;
            trackBox.BeginAnimation(UIElement.OpacityProperty, null);
            trackBox.Opacity = 1;
        }

        public override void OnBarShownChanged(bool shown)
        {
            barShown = shown;
            if (bars != null) bars.SetBarShown(shown);
            if (!shown && fading) { CancelFade(); if (titleText != null) ShowTrack(state, false); }   // finish at once, unseen
        }

        // ---- click / menu / pop-up ----------------------------------------------------------------
        public override void OnClick() { Host.TogglePanel(this); }

        public override List<MenuEntry> MenuItems()
        {
            return new List<MenuEntry>
            {
                MenuEntry.Item("Play / pause", delegate { Command(1); }),
                MenuEntry.Item("Next track", delegate { Command(2); }),
                MenuEntry.Item("Previous track", delegate { Command(0); })
            };
        }

        public override void BuildPanel(PanelBuilder p)
        {
            var s = state;
            var top = new DockPanel { Margin = new Thickness(0, 0, 14, 0) };
            if (s.Art != null)
            {
                bigArt = new Image { Width = 120, Height = 120, Stretch = Stretch.UniformToFill, Source = s.Art, Margin = new Thickness(0, 0, 14, 0) };
                bigArt.Clip = new RectangleGeometry(new Rect(0, 0, 120, 120), 4, 4);
                RenderOptions.SetBitmapScalingMode(bigArt, BitmapScalingMode.HighQuality);
                DockPanel.SetDock(bigArt, Dock.Left);
                top.Children.Add(bigArt);
            }
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Lumen.Overline("SPOTIFY", Lumen.SpotifyGreen));
            var title = Lumen.Text(s.Present ? s.Title : "Nothing playing", Lumen.Ink, 13, true);
            title.TextWrapping = TextWrapping.Wrap;
            title.Margin = new Thickness(0, 2, 0, 0);
            info.Children.Add(title);
            if (s.Artist.Length > 0) { var a = Lumen.Text(s.Artist, Lumen.Ink, 10); a.TextWrapping = TextWrapping.Wrap; info.Children.Add(a); }
            if (s.Album.Length > 0) { var al = Lumen.Text(s.Album, Lumen.Muted, 9); al.TextWrapping = TextWrapping.Wrap; info.Children.Add(al); }
            var status = Lumen.Text(!s.Present ? "" : s.Playing ? "Playing" : "Paused", s.Playing ? Lumen.SpotifyGreen : Lumen.Muted, 8);
            status.Margin = new Thickness(0, 4, 0, 0);
            info.Children.Add(status);
            top.Children.Add(info);
            p.Add(top);
            p.Add(BuildPlayhead(s));
            StartPlayheadTimer();

            var controls = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
            var logo = SpotifyLogo(26);
            logo.ToolTip = "Open Spotify";
            logo.Tag = "open";
            Clickable(logo, delegate
            {
                if (OpenSpotifyHook != null) { OpenSpotifyHook(); return; }
                try { Process.Start("spotify:"); } catch (Exception e) { Log.Error("opening Spotify", e); }
            });
            DockPanel.SetDock(logo, Dock.Right);
            controls.Children.Add(logo);
            // previous / play-pause / next: plain drawn icons, no boxes. Play-pause shows what a click will do.
            var prev = IconButton(PrevIcon, 30, "Previous track", 0);
            var play = PlayButton(s.Playing);
            var next = IconButton(NextIcon, 30, "Next track", 2);
            play.Margin = new Thickness(10, 0, 10, 0);
            var buttons = new List<FrameworkElement>();
            // shuffle and repeat sit either side, as in Spotify (only when Spotify lets them be changed)
            if (s.Present && s.CanShuffle) { var sh = ModeButton(ShuffleIcon, s.Shuffle == true, s.Shuffle == true ? "Turn off shuffle" : "Turn on shuffle", 3); sh.Margin = new Thickness(0, 0, 6, 0); buttons.Add(sh); }
            buttons.Add(prev); buttons.Add(play); buttons.Add(next);
            if (s.Present && s.CanRepeat)
            {
                int r = s.Repeat ?? SpotifyState.RepeatOff;
                var rp = ModeButton(r == SpotifyState.RepeatOne ? RepeatOneIcon : RepeatIcon, r != SpotifyState.RepeatOff,
                    r == SpotifyState.RepeatAll ? "Repeat this song" : r == SpotifyState.RepeatOne ? "Turn off repeat" : "Repeat all", 4);
                rp.Margin = new Thickness(6, 0, 0, 0);
                buttons.Add(rp);
            }
            foreach (var b in buttons) { DockPanel.SetDock(b, Dock.Left); controls.Children.Add(b); }
            p.Add(controls);

            // volume
            var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            muteButton = SonarWidget.Icon(SonarWidget.Speaker, Lumen.Muted, 12);
            muteButton.Width = 26;
            muteButton.Cursor = Cursors.Hand;
            muteButton.Background = Brushes.Transparent;
            muteButton.ToolTip = "Mute Spotify";
            muteButton.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) { e.Handled = true; OnMuteClicked(); };
            DockPanel.SetDock(muteButton, Dock.Left);
            row.Children.Add(muteButton);
            volumeText = Lumen.Text("–", Lumen.Muted, 9);
            volumeText.Width = 38;
            volumeText.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(volumeText, Dock.Right);
            row.Children.Add(volumeText);
            volumeSlider = new VolumeSlider { Margin = new Thickness(6, 0, 4, 0), FillColor = Lumen.SpotifyGreen };
            volumeSlider.ValueChanged += OnSliderMoved;
            row.Children.Add(volumeSlider);
            p.Add(row);
            volumeNote = Lumen.Text("Spotify's volume can be set once it has played something since it started.", Lumen.Muted, 8);
            volumeNote.TextWrapping = TextWrapping.Wrap;
            volumeNote.Margin = new Thickness(32, 2, 0, 0);
            volumeNote.Visibility = Visibility.Collapsed;
            p.Add(volumeNote);
            ShowVolume(true);
            // first reading right away rather than at the next update
            if (!testMode)
                Host.RunInBackground("spotify: reading volume", ReadVolume, delegate { ShowVolume(true); });
        }

        // icon shapes on a 24 x 24 grid
        public const string PrevIcon = "M5,6 L7.4,6 L7.4,18 L5,18 Z M19,6 L19,18 L8.6,12 Z";
        public const string NextIcon = "M19,6 L16.6,6 L16.6,18 L19,18 Z M5,6 L5,18 L15.4,12 Z";
        public const string PlayIcon = "M8.5,5.5 L19,12 L8.5,18.5 Z";
        public const string PauseIcon = "M7,5.5 L10.6,5.5 L10.6,18.5 L7,18.5 Z M13.4,5.5 L17,5.5 L17,18.5 L13.4,18.5 Z";
        // drawn as lines
        public const string ShuffleIcon = "M3.5,7 L6.5,7 C11,7 13,17 17.5,17 L20.5,17 M3.5,17 L6.5,17 C11,17 13,7 17.5,7 L20.5,7 M18,4.5 L20.5,7 L18,9.5 M18,14.5 L20.5,17 L18,19.5";
        public const string RepeatIcon = "M4.5,12 L4.5,9.5 C4.5,8.1 5.6,7 7,7 L19.5,7 M17,4.5 L19.5,7 L17,9.5 M19.5,12 L19.5,14.5 C19.5,15.9 18.4,17 17,17 L4.5,17 M7,14.5 L4.5,17 L7,19.5";
        public const string RepeatOneIcon = RepeatIcon + " M11,10.6 L12.3,9.6 L12.3,14.4";

        static FrameworkElement Icon(string data, Brush fill, double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new Path { Data = Geometry.Parse(data), Fill = fill });
            return new Viewbox { Width = size, Height = size, Child = canvas };
        }

        /// <summary>Hand cursor and a click; also brightens slightly on hover.</summary>
        static void Clickable(FrameworkElement el, Action onClick)
        {
            el.Cursor = Cursors.Hand;
            var scale = new ScaleTransform(1, 1);
            el.RenderTransform = scale;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            el.MouseEnter += delegate { scale.ScaleX = scale.ScaleY = 1.08; };
            el.MouseLeave += delegate { scale.ScaleX = scale.ScaleY = 1; };
            el.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        }

        FrameworkElement IconButton(string data, double size, string tip, int which)
        {
            var paint = new SolidColorBrush(((SolidColorBrush)Lumen.Muted).Color);
            var holder = new Grid { Background = Brushes.Transparent, Width = size + 8, Height = size + 8, ToolTip = tip, Tag = which };
            var icon = Icon(data, paint, size * 0.62);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            holder.Children.Add(icon);
            holder.MouseEnter += delegate { paint.Color = ((SolidColorBrush)Lumen.Ink).Color; };
            holder.MouseLeave += delegate { paint.Color = ((SolidColorBrush)Lumen.Muted).Color; };
            Clickable(holder, delegate { Command(which); });
            return holder;
        }

        /// <summary>Shuffle or repeat: grey when off; Spotify green with a dot under it when on, as in Spotify.</summary>
        FrameworkElement ModeButton(string data, bool on, string tip, int which)
        {
            var paint = new SolidColorBrush(((SolidColorBrush)(on ? Lumen.SpotifyGreen : Lumen.Muted)).Color);
            var holder = new Grid { Background = Brushes.Transparent, Width = 32, Height = 38, ToolTip = tip, Tag = which };
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse(data), Stroke = paint, StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            var icon = new Viewbox { Width = 19, Height = 19, Child = canvas, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            holder.Children.Add(icon);
            if (on)
                holder.Children.Add(new Ellipse
                {
                    Width = 4, Height = 4, Fill = Lumen.SpotifyGreen, Tag = "on",
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2)
                });
            if (!on)
            {
                holder.MouseEnter += delegate { paint.Color = ((SolidColorBrush)Lumen.Ink).Color; };
                holder.MouseLeave += delegate { paint.Color = ((SolidColorBrush)Lumen.Muted).Color; };
            }
            Clickable(holder, delegate { Command(which); });
            return holder;
        }

        /// <summary>The main button: a Spotify-green circle with a dark play or pause symbol.</summary>
        FrameworkElement PlayButton(bool playing)
        {
            var holder = new Grid { Width = 36, Height = 36, ToolTip = playing ? "Pause" : "Play", Tag = 1 };
            holder.Children.Add(new Ellipse { Fill = Lumen.SpotifyGreen });
            var icon = Icon(playing ? PauseIcon : PlayIcon, Lumen.Bg, 18);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            if (!playing) icon.Margin = new Thickness(2, 0, 0, 0);   // a play triangle looks centred a touch right of centre
            holder.Children.Add(icon);
            Clickable(holder, delegate { Command(1); });
            return holder;
        }

        /// <summary>The Spotify logo, drawn: a green circle with three arcs.</summary>
        static FrameworkElement SpotifyLogo(double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24, Background = Brushes.Transparent };
            canvas.Children.Add(new Ellipse { Width = 24, Height = 24, Fill = Theme.Green });
            var dark = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x12));
            dark.Freeze();
            string[] arcs = { "M5.6,9.1 C10,7.5 14.6,7.8 18.6,10", "M6.4,12.6 C10,11.4 13.7,11.7 16.9,13.4", "M7.2,15.9 C10,15 12.9,15.2 15.4,16.6" };
            double[] widths = { 2.3, 1.95, 1.6 };
            for (int i = 0; i < 3; i++)
                canvas.Children.Add(new Path
                {
                    Data = Geometry.Parse(arcs[i]), Stroke = dark, StrokeThickness = widths[i],
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                });
            return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
        }

        /// <summary>Test hook: show this state instead of reading Spotify.</summary>
        public void SetTestState(SpotifyState s)
        {
            testMode = true;
            Publish(s ?? new SpotifyState());
        }
    }

    /// <summary>A thin volume slider: drag or click to set, mouse wheel for 5% steps.</summary>
    public class VolumeSlider : Grid
    {
        const double Thumb = 18, TrackH = 6;
        readonly Border track, fill;
        readonly Ellipse thumb;
        double value;
        bool dragging;

        /// <summary>Raised whenever you change it (not when set from code).</summary>
        public event Action<double> ValueChanged;
        /// <summary>Raised once when you let go after a click or a drag, with where it ended.</summary>
        public event Action<double> DragEnded;
        /// <summary>Mouse-wheel steps of 5% (on unless turned off).</summary>
        public bool WheelSteps = true;
        public bool IsDragging { get { return dragging; } }

        /// <summary>Colour of the filled part (Lumen's accent unless set).</summary>
        public Brush FillColor { get { return fill.Background; } set { fill.Background = value; } }

        public VolumeSlider()
        {
            Height = 24;
            Background = Brushes.Transparent;   // the whole strip takes clicks, not just the thin track
            Cursor = Cursors.Hand;
            track = new Border { Height = TrackH, CornerRadius = new CornerRadius(TrackH / 2), Background = Lumen.Surface3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Thumb / 2, 0, Thumb / 2, 0) };
            fill = new Border { Height = TrackH, CornerRadius = new CornerRadius(TrackH / 2), Background = Lumen.Accent, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(Thumb / 2, 0, 0, 0) };
            thumb = new Ellipse { Width = Thumb, Height = Thumb, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            Children.Add(track);
            Children.Add(fill);
            Children.Add(thumb);
            SizeChanged += delegate { Place(); };
            MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (!IsEnabled) return;
                e.Handled = true;
                dragging = CaptureMouse();
                SetFromUser(e.GetPosition(this).X);
            };
            MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) SetFromUser(e.GetPosition(this).X); };
            MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (!dragging) return;
                e.Handled = true;
                ReleaseMouseCapture();
                EndDrag();
            };
            LostMouseCapture += delegate { dragging = false; };
            MouseWheel += delegate(object s, MouseWheelEventArgs e)
            {
                if (!IsEnabled || !WheelSteps) return;
                e.Handled = true;
                SetUser(Value + (e.Delta > 0 ? 0.05 : -0.05));
            };
        }

        public double Value
        {
            get { return value; }
            set { this.value = Clamp(value); Place(); }
        }

        static double Clamp(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }

        /// <summary>Slider position for a point x pixels from its left edge (pure maths, tested).</summary>
        public static double ValueAt(double x, double width)
        {
            double usable = width - Thumb;
            if (!(usable > 0)) return 0;
            return Clamp((x - Thumb / 2) / usable);
        }

        void SetFromUser(double x) { SetUser(ValueAt(x, ActualWidth)); }

        void EndDrag()
        {
            dragging = false;
            var h = DragEnded;
            if (h != null) h(value);
        }

        /// <summary>Test hooks: a press and a release as the mouse would make them (x pixels from the left).</summary>
        public void TestPress(double x) { dragging = true; SetFromUser(x); }
        public void TestRelease() { if (dragging) EndDrag(); }

        /// <summary>Change it as if you had (also used by the self-test).</summary>
        public void SetUser(double v)
        {
            v = Math.Round(Clamp(v), 3);
            if (Math.Abs(v - value) < 0.0005) return;
            value = v;
            Place();
            var h = ValueChanged;
            if (h != null) h(v);
        }

        void Place()
        {
            double usable = Math.Max(0, ActualWidth - Thumb);
            fill.Width = Math.Max(0, usable * value);
            thumb.Margin = new Thickness(usable * value, 0, 0, 0);
        }
    }

    /// <summary>Five rounded bars that bounce while a song plays and rest as dots when paused.</summary>
    public class Visualizer : Grid
    {
        const int Bars = 5;
        const double BarWidth = 4, BarGap = 3, LowBar = 5, MaxBarHeight = 20, DotSize = 4;
        static readonly double[] Seconds = { 0.42, 0.31, 0.37, 0.28, 0.40 };
        static readonly double[] Offsets = { 0.00, 0.14, 0.05, 0.21, 0.09 };

        const double PauseSeconds = 0.45, PauseStagger = 0.04, ResumeColorSeconds = 0.25;

        readonly Rectangle[] rects = new Rectangle[Bars];
        readonly SolidColorBrush[] paint = new SolidColorBrush[Bars];   // one per bar so its colour can fade
        bool wantPlaying, barShown = true, animating;

        /// <summary>Test hook: animate even when not inside a real window.</summary>
        public static bool AlwaysAnimate;

        static Color C(Brush b) { return ((SolidColorBrush)b).Color; }

        public Visualizer()
        {
            Width = Bars * BarWidth + (Bars - 1) * BarGap;
            Height = MaxBarHeight;
            VerticalAlignment = VerticalAlignment.Center;
            for (int i = 0; i < Bars; i++)
            {
                paint[i] = new SolidColorBrush(C(Theme.Dim));
                rects[i] = new Rectangle
                {
                    Width = BarWidth, Height = DotSize, RadiusX = BarWidth / 2, RadiusY = BarWidth / 2, Fill = paint[i],
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(i * (BarWidth + BarGap), 0, 0, 0)
                };
                Children.Add(rects[i]);
            }
            IsVisibleChanged += delegate { Apply(); };
        }

        /// <summary>Test hooks: what each bar looks like right now (animations included).</summary>
        public double BarHeight(int i) { return rects[i].Height; }
        public Color BarColor(int i) { return paint[i].Color; }

        public void SetPlaying(bool on) { wantPlaying = on; Apply(); }

        /// <summary>The whole bar faded out / in: no point animating what can't be seen.</summary>
        public void SetBarShown(bool shown) { barShown = shown; Apply(); }

        void Apply()
        {
            bool visible = barShown && (IsVisible || AlwaysAnimate);
            bool run = wantPlaying && visible;
            if (run == animating) return;
            animating = run;
            for (int i = 0; i < Bars; i++)
            {
                double nowHeight = rects[i].Height;   // includes the bounce in progress
                Color nowColor = paint[i].Color;
                if (run)
                {
                    // resume: fade to green and bounce up from wherever the bar is
                    paint[i].Color = nowColor;
                    paint[i].BeginAnimation(SolidColorBrush.ColorProperty,
                        new ColorAnimation(C(Theme.Green), new Duration(TimeSpan.FromSeconds(ResumeColorSeconds))));
                    var anim = new DoubleAnimation(LowBar, MaxBarHeight, new Duration(TimeSpan.FromSeconds(Seconds[i])))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        BeginTime = TimeSpan.FromSeconds(Offsets[i]),
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Timeline.SetDesiredFrameRate(anim, 30);
                    rects[i].Height = Math.Max(DotSize, nowHeight);   // held until this bar's bounce starts
                    rects[i].BeginAnimation(HeightProperty, anim);
                }
                else if (visible)
                {
                    // pause: each bar glides down into its resting dot, one just after another, fading to grey.
                    // The base value is set to the current height first: a staggered animation shows the base
                    // value while it waits, and that must not be a sudden dot.
                    rects[i].Height = Math.Max(DotSize, nowHeight);
                    paint[i].Color = nowColor;
                    var begin = TimeSpan.FromSeconds(i * PauseStagger);
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    rects[i].BeginAnimation(HeightProperty, new DoubleAnimation(DotSize, new Duration(TimeSpan.FromSeconds(PauseSeconds)))
                    {
                        BeginTime = begin, EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd
                    });
                    paint[i].BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(C(Theme.Dim), new Duration(TimeSpan.FromSeconds(PauseSeconds)))
                    {
                        BeginTime = begin, FillBehavior = FillBehavior.HoldEnd
                    });
                }
                else
                {
                    // nobody can see it (taskbar hidden): just rest, no animation
                    rects[i].BeginAnimation(HeightProperty, null);
                    rects[i].Height = DotSize;
                    paint[i].BeginAnimation(SolidColorBrush.ColorProperty, null);
                    paint[i].Color = C(Theme.Dim);
                }
            }
        }
    }
}
