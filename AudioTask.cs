using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel.Background;
using Windows.Data.Json;
using Windows.Media;
using Windows.Media.Playback;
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
    ///   app to task: "cmd" = stamp|name|argument|seconds, answered by "ack" = stamp; "repeat"
    ///   task to app: "index", "state" (loading, playing, paused, ended, failed), "pos", "beat", "cancelled"
    /// and the queue itself is queue.json.
    /// </summary>
    public sealed class AudioTask : IBackgroundTask
    {
        private const string Agent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";
        private const string Fields = "playabilityStatus.status,streamingData.adaptiveFormats.itag,streamingData.adaptiveFormats.url";

        private sealed class Song { public string Id, Title, Artist; }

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

        public void Run(IBackgroundTaskInstance taskInstance)
        {
            _deferral = taskInstance.GetDeferral();
            _started = DateTime.UtcNow;
            Log.Write("task started");
            taskInstance.Canceled += (s, reason) => Cancelled(reason);

            _controls = SystemMediaTransportControls.GetForCurrentView();
            _controls.IsEnabled = _controls.IsPlayEnabled = _controls.IsPauseEnabled = true;
            _controls.IsNextEnabled = _controls.IsPreviousEnabled = true;
            _controls.ButtonPressed += (s, e) =>
            {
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
                _failures = 0;
                if (_from > 0 && _from < s.NaturalDuration.TotalSeconds - 2) s.Position = TimeSpan.FromSeconds(_from);
                _from = 0;
                Log.Write("opened " + s.NaturalDuration.ToString("mm\\:ss") + Memory());
            };
            p.MediaFailed += (s, e) =>
            {
                Log.Write("play failed: " + e.Error + " 0x" + (e.ExtendedErrorCode == null ? 0 : e.ExtendedErrorCode.HResult).ToString("X8"));
                Failed(_turn);
            };
            p.MediaEnded += (s, e) => { Log.Write("song ended"); Step(1, true); };
            p.CurrentStateChanged += (s, e) =>
            {
                var playing = s.CurrentState == MediaPlayerState.Playing;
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
            if (DateTime.UtcNow - _started < TimeSpan.FromSeconds(4))
            {
                // Windows does this to the first start after an install. The app sees it and starts again.
                Settings.Set("cancelled", DateTime.UtcNow.Ticks);
                return;
            }
            SavePosition();
            Settings.Set("state", "paused");
            if (_beat != null) _beat.Cancel();
            _deferral.Complete();
        }

        private void Beat()
        {
            Settings.Set("beat", DateTime.UtcNow.Ticks);
            if (Settings.Text("state") == "playing") SavePosition();
            if (_beats++ % 12 == 0) Log.Write("alive, " + BackgroundMediaPlayer.Current.CurrentState + " at " + BackgroundMediaPlayer.Current.Position.ToString("mm\\:ss") + Memory());
        }

        private static void SavePosition() { Settings.Set("pos", BackgroundMediaPlayer.Current.Position.TotalSeconds); }

        /// <summary>Runs the app's latest command, once. Old ones are left alone.</summary>
        private async void Command()
        {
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
                list.Add(new Song { Id = o.GetNamedString("id"), Title = o.GetNamedString("title"), Artist = o.GetNamedString("artist") });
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
            if (_index == 0 || p.Position > TimeSpan.FromSeconds(3)) p.Position = TimeSpan.Zero;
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
            if (index < 0 || index >= _queue.Count) return;
            var turn = ++_turn;   // a newer choice makes this one give up
            var song = _queue[index];
            _index = index;
            _from = from;
            Settings.Set("index", index);
            Settings.Set("state", "loading");
            Settings.Set("pos", from);
            _controls.PlaybackStatus = MediaPlaybackStatus.Changing;
            _controls.DisplayUpdater.Type = MediaPlaybackType.Music;
            _controls.DisplayUpdater.MusicProperties.Title = song.Title;
            _controls.DisplayUpdater.MusicProperties.Artist = song.Artist;
            _controls.DisplayUpdater.Update();
            BackgroundMediaPlayer.Current.Pause();
            var failed = false;
            try
            {
                var url = await LinkAsync(song.Id);
                if (turn != _turn) return;
                if (url == null) failed = true;
                else
                {
                    BackgroundMediaPlayer.Current.SetUriSource(new Uri(url));
                    Log.Write("song " + index + " " + song.Id + " to the player" + Memory());
                }
            }
            catch (Exception ex) { failed = true; Log.Write("lookup failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            if (failed) Failed(turn);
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
                string url = null;
                if (reply.ContainsKey("streamingData"))
                    foreach (var v in reply.GetNamedObject("streamingData").GetNamedArray("adaptiveFormats"))
                    {
                        var f = v.GetObject();
                        if (f.ContainsKey("url") && (int)f.GetNamedNumber("itag") == 140) { url = f.GetNamedString("url"); break; }
                    }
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

        private static string Memory() { return ", " + MemoryManager.AppMemoryUsage / 1048576 + " of " + MemoryManager.AppMemoryUsageLimit / 1048576 + " MB"; }
    }
}
