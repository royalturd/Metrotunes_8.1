using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel.Background;
using Windows.Data.Json;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Networking.Connectivity;
using Windows.Storage;
using Windows.System;
using Windows.System.Threading;
using Windows.Web.Http;

namespace MetroTunes.Audio
{
    /// <summary>
    /// The background audio process. It owns the queue position and looks songs up itself, so it goes
    /// on without the app. Windows gives it 25 MB, so replies are kept small.
    /// Talks to the app through LocalSettings:
    ///   app to task: "cmd" = stamp|name|argument|seconds, answered by "ack" = stamp; "repeat"; "low_wifi", "hq_mobile"
    ///   task to app: "index", "state" (loading, playing, paused, ended, failed), "pos", "beat", "cancelled",
    ///     "history" (ids of the songs played, newest first), "stream" (what is playing, for the audio info page),
    ///     "joined" (songs run on in one stream, see Joined.cs), "base" (where this song starts in it), "length"
    ///   also from the app: "no_gapless", "crossfade" (seconds), "in_order" (an album: no crossfade), "sleep_at" (ticks, or -1 for the end of the song)
    /// and the queue itself is queue.json.
    /// </summary>
    public sealed class AudioTask : IBackgroundTask
    {
        private const string Agent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";
        private const string Fields = "playabilityStatus.status,streamingData.adaptiveFormats.itag,streamingData.adaptiveFormats.url";

        private sealed class Song { public string Id, Title, Artist, ArtistId, Thumb, Length; }

        // A cancelled task lives on for a while beside the one started in its place: only the newest one acts.
        private static AudioTask _live;
        private bool Dead { get { return _live != this; } }

        private readonly HttpClient _http = new HttpClient();
        private readonly object _gate = new object();
        private BackgroundTaskDeferral _deferral;
        private SystemMediaTransportControls _controls;
        private ThreadPoolTimer _beat;
        private DateTime _started;
        private List<Song> _queue = new List<Song>();
        private int _index, _turn, _failures, _beats;
        private double _from;      // seconds to start at, after the song has opened
        private string _visitor;
        private string _nextId, _nextUrl;   // the next song, looked up while this one still plays
        private StorageFile _nextFile;       // and downloaded, in low quality
        private bool _preparing;
        private int _files;
        private JoinedStream _joined;
        private JoinedStream.Entry _entry;   // the song heard now, when joined
        private ThreadPoolTimer _follow;
        private readonly Listen _listen = new Listen();
        private Listen.Heard _heard;   // what "your year in music" counts now

        public void Run(IBackgroundTaskInstance taskInstance)
        {
            _deferral = taskInstance.GetDeferral();
            _live = this;
            _started = DateTime.UtcNow;
            Log.Write("task started");
            taskInstance.Canceled += (s, reason) => Cancelled(reason);

            _controls = SystemMediaTransportControls.GetForCurrentView();
            _controls.IsEnabled = _controls.IsPlayEnabled = _controls.IsPauseEnabled = true;
            _controls.IsNextEnabled = _controls.IsPreviousEnabled = true;
            _controls.ButtonPressed += (s, e) =>
            {
                if (Dead) return;
                if (e.Button == SystemMediaTransportControlsButton.Play) Resume();
                else if (e.Button == SystemMediaTransportControlsButton.Pause) BackgroundMediaPlayer.Current.Pause();
                else if (e.Button == SystemMediaTransportControlsButton.Next) Step(1, false);
                else if (e.Button == SystemMediaTransportControlsButton.Previous) Previous();
            };

            _index = Settings.Int("index");
            var p = BackgroundMediaPlayer.Current;
            p.AutoPlay = true;
            p.MediaOpened += (s, e) =>
            {
                if (Dead) return;
                _failures = 0;
                Remember();
                if (_from > 0 && _from < s.NaturalDuration.TotalSeconds - 2) s.Position = TimeSpan.FromSeconds(_from);
                _from = 0;
                s.Play();   // AutoPlay alone sometimes left a song standing after the pause before it
                Log.Write("opened " + s.NaturalDuration.ToString("mm\\:ss") + Memory());
            };
            p.MediaFailed += (s, e) =>
            {
                if (Dead) return;
                Log.Write("play failed: " + e.Error + " 0x" + (e.ExtendedErrorCode == null ? 0 : e.ExtendedErrorCode.HResult).ToString("X8"));
                Failed(_turn);
            };
            p.MediaEnded += (s, e) =>
            {
                if (Dead) return;
                Log.Write("song ended");
                if (Settings.Long("sleep_at") == -1) { Settings.Set("sleep_at", 0L); Settings.Set("state", "ended"); Settings.Set("pos", 0.0); return; }
                Step(1, true);
            };
            p.CurrentStateChanged += (s, e) =>
            {
                if (Dead) return;
                var playing = s.CurrentState == MediaPlayerState.Playing;
                Log.Write("player " + s.CurrentState);
                var counted = _listen.Update(_heard, playing);
                _controls.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
                if (playing) Settings.Set("state", "playing");
                else if (s.CurrentState == MediaPlayerState.Paused && Settings.Text("state") == "playing") { Settings.Set("state", "paused"); SavePosition(); }
            };
            BackgroundMediaPlayer.MessageReceivedFromForeground += (s, e) => Command();
            _beat = ThreadPoolTimer.CreatePeriodicTimer(t => Beat(), TimeSpan.FromSeconds(5));
            Beat();
            Command();
        }

        private void Cancelled(BackgroundTaskCancellationReason reason)
        {
            Log.Write("cancelled: " + reason + Memory());
            if (!Dead) Settings.Set("beat", 0L);   // gone: the app must not touch the player only to read from it
            var mine = !Dead;
            if (mine) _live = null;
            if (_joined != null) _joined.Stop();
            StopFollowing();
            if (!mine) { if (_beat != null) _beat.Cancel(); _deferral.Complete(); return; }
            if (DateTime.UtcNow - _started < TimeSpan.FromSeconds(4))
            {
                // Windows does this to the first start after an install. The app sees it and starts again.
                Settings.Set("cancelled", DateTime.UtcNow.Ticks);
                _turn++;   // whatever is being looked up is not to be played
                if (_beat != null) _beat.Cancel();
                _deferral.Complete();
                return;
            }
            SavePosition();
            Settings.Set("state", "paused");
            if (_beat != null) _beat.Cancel();
            FinishCounting();
        }

        /// <summary>Saves what was heard of the last song, then lets the task end.</summary>
        private async void FinishCounting()
        {
            try { await _listen.Update(_heard, false); }
            finally { _deferral.Complete(); }
        }

        /// <summary>A new play of a song begins.</summary>
        private void Count(Song song, bool playing)
        {
            double length = 0;
            foreach (var part in (song.Length ?? "").Split(':')) { int n; length = int.TryParse(part, out n) ? length * 60 + n : 0; }
            _heard = new Listen.Heard { Id = song.Id, Title = song.Title, Artist = song.Artist, ArtistId = song.ArtistId, Thumb = song.Thumb, Length = length };
            var counted = _listen.Update(_heard, playing);
        }

        private void Beat()
        {
            if (Dead) { _beat.Cancel(); return; }
            Settings.Set("beat", DateTime.UtcNow.Ticks);
            if (Settings.Text("state") == "playing") SavePosition();
            Sleep();
            Prepare();
            _listen.Look();
            if (_beats++ % 12 == 0) Log.Write("alive, " + BackgroundMediaPlayer.Current.CurrentState + " at " + TimeSpan.FromSeconds(Math.Max(0, Position())).ToString("mm\\:ss") + Memory());
        }

        private const string Local = "local:";

        private void Remember()
        {
            if (_index >= _queue.Count) return;
            var ids = new List<string>(Settings.Text("history").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
            var id = _queue[_index].Id;
            ids.Remove(id);
            ids.Insert(0, id);
            // A setting holds 4000 characters; paths of phone songs are long.
            while (ids.Count > 20 || (ids.Count > 1 && string.Join("\n", ids).Length > 3500)) ids.RemoveAt(ids.Count - 1);
            Settings.Set("history", string.Join("\n", ids));
        }

        /// <summary>Looks the next song up shortly before this one ends, so it follows sooner.</summary>
        private async void Prepare()
        {
            if (_preparing || Settings.Text("state") != "playing") return;
            var p = BackgroundMediaPlayer.Current;
            if (p.NaturalDuration <= TimeSpan.Zero || Settings.Long("sleep_at") == -1) return;
            var joined = _joined;
            var left = (joined != null ? _entry.Source.Seconds : p.NaturalDuration.TotalSeconds) - Position();
            if (left > (joined != null ? 60 : 40) || (joined != null && joined.Last != _entry)) return;
            var next = _index + 1;
            if (next >= _queue.Count) { if (!Settings.Flag("repeat")) return; next = 0; }
            if (next >= _queue.Count) return;
            var id = _queue[next].Id;
            if (id == _nextId || id.StartsWith(Local, StringComparison.Ordinal)) return;
            _preparing = true;
            try
            {
                var url = await LinkAsync(id);
                if (url != null)
                {
                    var source = joined != null && !IsLow(url) ? await FrameSource.OpenAsync(_http, url, () => LinkAsync(id)) : null;
                    if (source != null)
                    {
                        var started = DateTime.UtcNow;
                        var fade = Settings.Flag("in_order") && !Settings.Flag("shuffle") ? 0 : Settings.Int("crossfade");
                        if (_joined == joined && next < _queue.Count && _queue[next].Id == id && await joined.AddAsync(next, id, source, JoinedStream.ToFrame(fade)))
                        {
                            Log.Write("song " + next + " joined on, crossfade " + fade + " s, made in " + (DateTime.UtcNow - started).TotalSeconds.ToString("0.0") + " s" + Memory());
                            if (_follow == null) _follow = ThreadPoolTimer.CreatePeriodicTimer(t => Follow(), TimeSpan.FromMilliseconds(400));
                        }
                        // A queue changed meanwhile may want another song here.
                        if (next < _queue.Count && _queue[next].Id != id) joined.DropNext(_entry);
                    }
                    _nextFile = IsLow(url) ? await DownloadAsync(url) : null;
                    _nextUrl = url;
                    _nextId = id;
                }
            }
            catch (Exception ex) { Log.Write("next song not prepared: " + ex.Message); }
            _preparing = false;
        }

        private static void SavePosition() { Settings.Set("pos", Math.Max(0, Position())); }

        /// <summary>Seconds into the song.</summary>
        private static double Position() { return BackgroundMediaPlayer.Current.Position.TotalSeconds - Settings.Number("base"); }

        private static bool Joins { get { return !Settings.Flag("no_gapless") || Settings.Int("crossfade") > 0; } }

        /// <summary>Tells the app when a joined stream has gone on to its next song.</summary>
        private void Follow()
        {
            var joined = _joined;
            if (joined == null || Dead) { StopFollowing(); return; }
            var entry = joined.At(BackgroundMediaPlayer.Current.Position);
            if (entry == _entry) return;
            entry.Shown = 0;   // seeking back in this song must not name the one before
            _entry = entry;
            var at = entry.Index < _queue.Count && _queue[entry.Index].Id == entry.Id ? entry.Index : _queue.FindIndex(q => q.Id == entry.Id);
            _failures = 0;
            Settings.Set("base", JoinedStream.ToTime(entry.Base).TotalSeconds);
            Settings.Set("length", entry.Source.Seconds);
            Settings.Set("pos", Math.Max(0, Position()));
            if (at >= 0) { _index = at; Settings.Set("index", at); Announce(_queue[at]); Remember(); Count(_queue[at], BackgroundMediaPlayer.Current.CurrentState == MediaPlayerState.Playing); }
            Log.Write("went on to song " + at + " without a stop" + Memory());
            if (Settings.Long("sleep_at") == -1) { Settings.Set("sleep_at", 0L); BackgroundMediaPlayer.Current.Pause(); }   // it was too late to take this song out
            StopFollowing();
        }

        private void StopFollowing()
        {
            var t = _follow;
            _follow = null;
            if (t != null) t.Cancel();
        }

        /// <summary>The sleep timer: turns the sound down over a few seconds and pauses.</summary>
        private async void Sleep()
        {
            var at = Settings.Long("sleep_at");
            if (at <= 0 || DateTime.UtcNow.Ticks < at) return;
            Settings.Set("sleep_at", 0L);
            Log.Write("sleep timer");
            var p = BackgroundMediaPlayer.Current;
            var volume = p.Volume;
            for (var i = 9; i >= 0; i--) { p.Volume = volume * i / 10; await Task.Delay(400); }
            p.Pause();
            await Task.Delay(500);
            p.Volume = volume;
        }

        private void Announce(Song song)
        {
            _controls.DisplayUpdater.Type = MediaPlaybackType.Music;
            _controls.DisplayUpdater.MusicProperties.Title = song.Title;
            _controls.DisplayUpdater.MusicProperties.Artist = song.Artist;
            _controls.DisplayUpdater.Update();
            try { ShowOnStart(song); }
            catch (Exception ex) { Log.Write("start tile: " + ex.Message); }
        }

        /// <summary>The song on the start screen's tile, in each of its three sizes: the cover, turning over to the names.</summary>
        private static void ShowOnStart(Song song)
        {
            string art = null;
            if (!string.IsNullOrEmpty(song.Thumb)) art = System.Text.RegularExpressions.Regex.Replace(song.Thumb, "=w[0-9]+-h[0-9]+.*$", "=w336-h336-l90-rj");
            var words = "<text id=\"1\">" + Escape(song.Title) + "</text><text id=\"2\">" + Escape(song.Artist) + "</text>";
            var image = "<image id=\"1\" src=\"" + Escape(art) + "\"/>";
            var xml = new Windows.Data.Xml.Dom.XmlDocument();
            xml.LoadXml("<tile><visual version=\"2\">" + (art == null
                ? "<binding template=\"TileSquare150x150Text02\">" + words + "</binding><binding template=\"TileWide310x150Text09\">" + words + "</binding>"
                : "<binding template=\"TileSquare71x71Image\">" + image + "</binding><binding template=\"TileSquare150x150PeekImageAndText02\">" + image + words
                    + "</binding><binding template=\"TileWide310x150PeekImage01\">" + image + words + "</binding>") + "</visual></tile>");
            Windows.UI.Notifications.TileUpdateManager.CreateTileUpdaterForApplication("App").Update(new Windows.UI.Notifications.TileNotification(xml));
            Log.Write("start tile: " + (art == null ? "names" : "cover and names"));
        }

        private static string Escape(string s) { return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"); }

        /// <summary>Runs the app's latest command, once. Old ones are left alone.</summary>
        private async void Command()
        {
            if (Dead) return;
            string[] c;
            lock (_gate)
            {
                c = Settings.Text("cmd").Split('|');
                if (c.Length < 4 || c[0] == Settings.Text("ack")) return;
                if (DateTime.UtcNow.Ticks - long.Parse(c[0]) > TimeSpan.FromSeconds(20).Ticks) return;
                Settings.Set("ack", c[0]);
            }
            Log.Write("command " + c[1] + " " + c[2]);
            try
            {
                if (c[1] == "play")
                {
                    await LoadQueueAsync();
                    _failures = 0;
                    Play(int.Parse(c[2]), double.Parse(c[3], System.Globalization.CultureInfo.InvariantCulture));
                }
                else if (c[1] == "queue")
                {
                    // Same songs in another order: stay on the one that is playing.
                    var id = _index < _queue.Count ? _queue[_index].Id : null;
                    await LoadQueueAsync();
                    var at = _queue.FindIndex(q => q.Id == id);
                    if (at >= 0) { _index = at; Settings.Set("index", at); }
                    if (_joined != null && _entry != null) { _entry.Index = _index; _joined.DropNext(_entry); }
                    _nextId = null;
                }
                else if (c[1] == "next") { if (_queue.Count == 0) await LoadQueueAsync(); Step(1, false); }
                else if (c[1] == "previous") { if (_queue.Count == 0) await LoadQueueAsync(); Previous(); }
            }
            catch (Exception ex) { Log.Write("command failed: " + ex.Message); }
        }

        private async Task LoadQueueAsync()
        {
            var file = await ApplicationData.Current.LocalFolder.GetFileAsync("queue.json");
            var list = new List<Song>();
            foreach (var v in JsonArray.Parse(await FileIO.ReadTextAsync(file)))
            {
                var o = v.GetObject();
                list.Add(new Song { Id = o.GetNamedString("id"), Title = o.GetNamedString("title"), Artist = o.GetNamedString("artist"), ArtistId = o.GetNamedString("artistId", ""), Length = o.GetNamedString("length", ""), Thumb = VideoThumb.WithoutBars(o.GetNamedString("thumb")) });
            }
            _queue = list;
        }

        private async void Resume()
        {
            var p = BackgroundMediaPlayer.Current;
            if (p.CurrentState == MediaPlayerState.Paused && p.NaturalDuration > TimeSpan.Zero) { p.Play(); return; }
            try { if (_queue.Count == 0) await LoadQueueAsync(); }
            catch (Exception) { return; }
            Play(_index, Settings.Number("pos"));
        }

        private void Previous()
        {
            var p = BackgroundMediaPlayer.Current;
            if (_index == 0 || Position() > 3) p.Position = TimeSpan.FromSeconds(Settings.Number("base"));
            else Play(_index - 1, 0);
        }

        private void Step(int by, bool ended)
        {
            var to = _index + by;
            if (to >= _queue.Count)
            {
                if (!Settings.Flag("repeat")) { if (ended) { Settings.Set("state", "ended"); Settings.Set("pos", 0.0); Log.Write("end of the queue"); } return; }
                to = 0;
            }
            Play(to, 0);
        }

        private async void Play(int index, double from)
        {
            if (Dead || index < 0 || index >= _queue.Count) return;
            var turn = ++_turn;   // a newer choice makes this one give up
            var song = _queue[index];
            _index = index;
            _from = from;
            Settings.Set("index", index);
            Settings.Set("state", "loading");
            Settings.Set("pos", from);
            _controls.PlaybackStatus = MediaPlaybackStatus.Changing;
            Announce(song);
            if (_failures == 0 || _heard == null || _heard.Id != song.Id) Count(song, false);   // else another try of the same play
            BackgroundMediaPlayer.Current.Pause();
            if (_joined != null) _joined.Stop();
            _joined = null;
            Settings.Set("joined", false);
            Settings.Set("base", 0.0);
            var failed = false;
            try
            {
                if (song.Id.StartsWith(Local, StringComparison.Ordinal))
                {
                    var file = await StorageFile.GetFileFromPathAsync(song.Id.Substring(Local.Length));
                    if (turn != _turn) return;
                    BackgroundMediaPlayer.Current.SetFileSource(file);
                    Settings.Set("stream", "a file on this phone");
                    Log.Write("song " + index + ", phone file to the player" + Memory());
                    return;
                }
                var prepared = _nextId == song.Id;
                var url = prepared ? _nextUrl : await LinkAsync(song.Id);
                var saved = prepared ? _nextFile : null;
                _nextId = _nextUrl = null;
                _nextFile = null;
                if (turn != _turn) return;
                if (url != null && IsLow(url) && saved == null) { saved = await DownloadAsync(url); if (turn != _turn) return; }
                if (url == null) failed = true;
                else
                {
                    if (Joins && !IsLow(url))
                    {
                        var source = await FrameSource.OpenAsync(_http, url, () => LinkAsync(song.Id));
                        if (turn != _turn) return;
                        if (source != null) { Join(index, song, source, from, turn); return; }
                        Log.Write("song " + index + " can't be joined");
                    }
                    if (saved != null) BackgroundMediaPlayer.Current.SetFileSource(saved);
                    else BackgroundMediaPlayer.Current.SetUriSource(new Uri(url));
                    Log.Write("song " + index + " " + song.Id + (prepared ? " (prepared)" : "") + " to the player" + Memory());
                    Settings.Set("stream", IsLow(url) ? "aac, 48 kbps" : "aac, 128 kbps");
                }
            }
            catch (Exception ex) { failed = true; Log.Write("lookup failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            if (failed) Failed(turn);
        }

        private void Join(int index, Song song, FrameSource source, double from, int turn)
        {
            var joined = new JoinedStream(index, song.Id, source, from);
            joined.Waiting = async () => { for (var i = 0; i < 100 && _preparing; i++) await Task.Delay(100); };
            joined.Broken += (s, e) => { if (turn == _turn) { _from = Math.Max(0, Position()); Failed(turn); } };
            _entry = joined.Last;
            _joined = joined;
            _from = 0;
            Settings.Set("length", source.Seconds);
            Settings.Set("joined", true);
            Settings.Set("stream", "aac, 128 kbps");
            BackgroundMediaPlayer.Current.SetMediaSource(joined.Media);
            Log.Write("song " + index + " " + song.Id + " to the player as a stream" + Memory());
        }

        /// <summary>One more try as a new visitor, then the next song; gives up after three songs.</summary>
        private void Failed(int turn)
        {
            if (turn != _turn) return;
            _visitor = null;
            _failures++;
            if (_failures >= 6) { Settings.Set("state", "failed"); return; }
            if (_failures % 2 == 1) Play(_index, _from);
            else if (_index + 1 < _queue.Count) Play(_index + 1, 0);
            else Settings.Set("state", "failed");
        }

        /// <summary>A link that serves the whole song, or null.</summary>
        private async Task<string> LinkAsync(string id)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (_visitor == null)
                {
                    var v = await PostAsync("https://music.youtube.com/youtubei/v1/visitor_id?prettyPrint=false",
                        "{\"context\":{\"client\":{\"clientName\":\"WEB_REMIX\",\"clientVersion\":\"1.20260707.12.00\",\"hl\":\"en\",\"gl\":\"US\"}}}", false);
                    _visitor = v.GetNamedObject("responseContext").GetNamedString("visitorData");
                }
                var reply = await PostAsync("https://www.youtube.com/youtubei/v1/player?prettyPrint=false",
                    "{\"context\":{\"client\":{\"clientName\":\"VISIONOS\",\"clientVersion\":\"1.02\",\"deviceMake\":\"Apple\",\"deviceModel\":\"RealityDevice17,1\",\"osName\":\"visionOS\",\"osVersion\":\"26.5.23O471\",\"hl\":\"en\",\"gl\":\"US\",\"visitorData\":\""
                    + _visitor + "\"}},\"videoId\":\"" + id + "\",\"contentCheckOk\":true,\"racyCheckOk\":true}", true);
                var status = reply.GetNamedObject("playabilityStatus").GetNamedString("status");
                string url = null, low = null;
                if (reply.ContainsKey("streamingData"))
                    foreach (var v in reply.GetNamedObject("streamingData").GetNamedArray("adaptiveFormats"))
                    {
                        var f = v.GetObject();
                        if (!f.ContainsKey("url")) continue;
                        var itag = (int)f.GetNamedNumber("itag");
                        if (itag == 140) url = f.GetNamedString("url");
                        else if (itag == 139) low = f.GetNamedString("url");
                    }
                if (url == null || (low != null && LowQuality())) url = low ?? url;
                if (url == null)
                {
                    Log.Write("no link for " + id + ": " + status);
                    if (status != "LOGIN_REQUIRED") return null;
                    _visitor = null;
                    continue;
                }
                // Some links are refused at random, or stop part-way: ask for the last bytes first.
                var length = Regex.Match(url, "[?&]clen=([0-9]+)");
                if (!length.Success) return url;
                var last = long.Parse(length.Groups[1].Value) - 1;
                using (var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url)))
                {
                    req.Headers.TryAppendWithoutValidation("Range", "bytes=" + (last - 1) + "-" + last);
                    using (var res = await _http.SendRequestAsync(req, HttpCompletionOption.ResponseHeadersRead))
                        if (res.IsSuccessStatusCode) return url;
                        else Log.Write("link refused: HTTP " + (int)res.StatusCode);
                }
                _visitor = null;
            }
            return null;
        }

        private static bool IsLow(string url) { return url.Contains("itag=139"); }

        /// <summary>
        /// YouTube sends a song at about the speed it plays, which for the low quality one is too slow for
        /// the player to start; asked for in pieces it comes at full speed. So: fetch it (about 2 MB), then play it.
        /// </summary>
        private async Task<StorageFile> DownloadAsync(string url)
        {
            const long piece = 256 * 1024;
            var length = long.Parse(Regex.Match(url, "[?&]clen=([0-9]+)").Groups[1].Value);
            var file = await ApplicationData.Current.TemporaryFolder.CreateFileAsync("low" + _files++ % 3 + ".m4a", CreationCollisionOption.ReplaceExisting);
            var started = DateTime.UtcNow;
            using (var to = await file.OpenAsync(FileAccessMode.ReadWrite))
                for (long at = 0; at < length; at += piece)
                    using (var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url)))
                    {
                        req.Headers.TryAppendWithoutValidation("Range", "bytes=" + at + "-" + (Math.Min(at + piece, length) - 1));
                        using (var res = await _http.SendRequestAsync(req, HttpCompletionOption.ResponseHeadersRead))
                        {
                            res.EnsureSuccessStatusCode();
                            await res.Content.WriteToStreamAsync(to);
                        }
                    }
            Log.Write("downloaded " + length / 1024 + " KB in " + (DateTime.UtcNow - started).TotalSeconds.ToString("0.0") + " s" + Memory());
            return file;
        }

        private static bool LowQuality()
        {
            var net = NetworkInformation.GetInternetConnectionProfile();
            return net != null && net.IsWwanConnectionProfile ? !Settings.Flag("hq_mobile") : Settings.Flag("low_wifi");
        }

        private async Task<JsonObject> PostAsync(string url, string body, bool player)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, new Uri(url)))
            {
                req.Content = new HttpStringContent(body, Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                req.Headers.TryAppendWithoutValidation("Origin", player ? "https://www.youtube.com" : "https://music.youtube.com");
                req.Headers.TryAppendWithoutValidation("User-Agent", Agent);
                if (player)
                {
                    req.Headers.TryAppendWithoutValidation("X-YouTube-Client-Name", "101");
                    req.Headers.TryAppendWithoutValidation("X-YouTube-Client-Version", "1.02");
                    req.Headers.TryAppendWithoutValidation("X-Goog-FieldMask", Fields);
                    req.Headers.TryAppendWithoutValidation("X-Goog-Visitor-Id", _visitor);
                }
                using (var res = await _http.SendRequestAsync(req))
                {
                    if (!res.IsSuccessStatusCode) throw new Exception("HTTP " + (int)res.StatusCode + " from " + new Uri(url).Host);
                    return JsonObject.Parse(await res.Content.ReadAsStringAsync());
                }
            }
        }

        /// <summary>For the log. MemoryManager can't be reached from every thread; that must not stop a song.</summary>
        private static string Memory()
        {
            try { return ", " + MemoryManager.AppMemoryUsage / 1048576 + " of " + MemoryManager.AppMemoryUsageLimit / 1048576 + " MB"; }
            catch (Exception) { return ""; }
        }
    }
}
