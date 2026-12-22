using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Web.Http;

namespace MetroTunes.Core
{
    /// <summary>
    /// Anonymous YouTube Music InnerTube client (WEB_REMIX). Requests live here; all parsing
    /// is in <see cref="MusicParser"/>.
    /// </summary>
    public static class Music
    {
        private const string BaseUrl = "https://music.youtube.com/youtubei/v1/";
        internal const string ClientVersion = "1.20260707.12.00";
        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/137.0.0.0 Safari/537.36";

        private const int HomeContinuationPages = 3;    // extra home pages after the first
        private const int PlaylistContinuationPages = 9; // ~100 tracks each
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

        // ytmusicapi get_search_params (no scope, spelling correction on).
        private const string ParamsSongs = "EgWKAQIIAWoMEA4QChADEAQQCRAF";
        private const string ParamsAlbums = "EgWKAQIYAWoMEA4QChADEAQQCRAF";
        private const string ParamsArtists = "EgWKAQIgAWoMEA4QChADEAQQCRAF";
        private const string ParamsPlaylists = "Eg-KAQwIABAAGAAgACgBMABqChAEEAMQCRAFEAo%3D";

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>();
        private static string _visitorData;
        private static string _region;

        private sealed class CacheEntry
        {
            public DateTime Expires;
            public JsonObject Reply;
        }

        /// <summary>
        /// responseContext.visitorData from the first reply; sent back as X-Goog-Visitor-Id and
        /// context.client.visitorData. Shared with <see cref="Streams"/>.
        /// </summary>
        internal static string VisitorData
        {
            get { lock (Gate) return _visitorData; }
            set { lock (Gate) _visitorData = value; }
        }

        /// <summary>Two-letter "gl" region from the user's home region, "US" if unknown.</summary>
        internal static string Region
        {
            get
            {
                lock (Gate)
                {
                    if (_region != null) return _region;
                }
                string gl = null;
                try { gl = Windows.System.UserProfile.GlobalizationPreferences.HomeGeographicRegion; }
                catch (Exception) { }
                if (gl == null || gl.Length != 2 || !IsAsciiLetter(gl[0]) || !IsAsciiLetter(gl[1])) gl = "US";
                gl = gl.ToUpperInvariant();
                if (gl == "ZZ") gl = "US";   // Windows "unknown region"
                lock (Gate)
                {
                    if (_region == null) _region = gl;
                    return _region;
                }
            }
        }

        private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        /// <summary>Stores visitorData only if none is set yet (check-and-set under the lock).</summary>
        internal static void TrySetVisitorData(string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            lock (Gate)
            {
                if (string.IsNullOrEmpty(_visitorData)) _visitorData = v;
            }
        }

        // ---------------------------------------------------------------- public API (CONTRACTS.md)

        public static async Task<List<Shelf>> HomeAsync()
        {
            var reply = await PostAsync("browse", Body("browseId", "FEmusic_home"), null, true);
            var shelves = MusicParser.ParseHome(reply, out var token);
            for (int i = 0; i < HomeContinuationPages && !string.IsNullOrEmpty(token); i++)
            {
                try
                {
                    var more = await PostAsync("browse", new JsonObject(), CtokenQuery(token), true);
                    shelves.AddRange(MusicParser.ParseHomeContinuation(more, out token));
                }
                catch (Exception)
                {
                    break;   // keep what we have
                }
            }
            return shelves;
        }

        public static async Task<List<Item>> SearchAsync(string q, SearchFilter f)
        {
            if (string.IsNullOrWhiteSpace(q)) return new List<Item>();
            var body = Body("query", q.Trim());
            var p = FilterParams(f);
            if (p != null) body["params"] = JsonValue.CreateStringValue(p);
            var reply = await PostAsync("search", body, null, true);
            var items = MusicParser.ParseSearch(reply);
            if (f == SearchFilter.All) return items;

            var want = f == SearchFilter.Songs ? ItemKind.Song
                     : f == SearchFilter.Albums ? ItemKind.Album
                     : f == SearchFilter.Artists ? ItemKind.Artist
                     : ItemKind.Playlist;
            return items.FindAll(i => i.Kind == want);
        }

        public static async Task<List<string>> SuggestAsync(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return new List<string>();
            var reply = await PostAsync("music/get_search_suggestions", Body("input", q), null, false);
            return MusicParser.ParseSuggestions(reply);
        }

        public static async Task<Collection> AlbumAsync(string browseId)
        {
            if (string.IsNullOrEmpty(browseId)) throw new ArgumentNullException(nameof(browseId));
            var reply = await PostAsync("browse", Body("browseId", browseId), null, true);
            return MusicParser.ParseCollection(reply, browseId, out _);
        }

        public static async Task<Collection> PlaylistAsync(string playlistId)
        {
            if (string.IsNullOrEmpty(playlistId)) throw new ArgumentNullException(nameof(playlistId));
            var id = playlistId.StartsWith("VL", StringComparison.Ordinal) ? playlistId.Substring(2) : playlistId;
            var reply = await PostAsync("browse", Body("browseId", "VL" + id), null, true);
            var col = MusicParser.ParseCollection(reply, id, out var token);
            for (int i = 0; i < PlaylistContinuationPages && !string.IsNullOrEmpty(token); i++)
            {
                try
                {
                    var more = await PostAsync("browse", Body("continuation", token), null, true);
                    var tracks = MusicParser.ParseTrackContinuation(more, out token);
                    if (tracks.Count == 0) break;
                    col.Tracks.AddRange(tracks);
                }
                catch (Exception)
                {
                    break;
                }
            }
            return col;
        }

        public static async Task<ArtistInfo> ArtistAsync(string browseId)
        {
            if (string.IsNullOrEmpty(browseId)) throw new ArgumentNullException(nameof(browseId));
            var id = browseId.StartsWith("MPLA", StringComparison.Ordinal) ? browseId.Substring(4) : browseId;
            var reply = await PostAsync("browse", Body("browseId", id), null, true);
            return MusicParser.ParseArtist(reply, id);
        }

        public static async Task<List<Track>> RadioAsync(string videoId)
        {
            if (!MusicParser.IsVideoId(videoId)) throw new ArgumentException("Invalid video id", nameof(videoId));
            var body = Body("videoId", videoId);
            body["playlistId"] = JsonValue.CreateStringValue("RDAMVM" + videoId);
            body["isAudioOnly"] = JsonValue.CreateBooleanValue(true);
            body["enablePersistentPlaylistPanel"] = JsonValue.CreateBooleanValue(true);
            body["tunerSettingValue"] = JsonValue.CreateStringValue("AUTOMIX_SETTING_NORMAL");
            var reply = await PostAsync("next", body, null, false);
            return MusicParser.ParseWatchPlaylist(reply);
        }

        /// <summary>
        /// Lyrics for a song, or null when YouTube Music has none (as ytmusicapi get_watch_playlist +
        /// get_lyrics: the "next" reply's lyrics tab names an MPLY browseId). Asked as the mobile
        /// client, its browse reply has the lines with their times; for songs without times, or if
        /// that fails, the web reply's musicDescriptionShelfRenderer has the plain text.
        /// </summary>
        public static async Task<Lyrics> LyricsAsync(string videoId)
        {
            if (!MusicParser.IsVideoId(videoId)) throw new ArgumentException("Invalid video id", nameof(videoId));
            var body = Body("videoId", videoId);
            body["isAudioOnly"] = JsonValue.CreateBooleanValue(true);
            var next = await PostAsync("next", body, null, true);

            string browseId = null;
            var tabs = next.Arr("contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer",
                                "watchNextTabbedResultsRenderer", "tabs");
            foreach (var tab in tabs)
            {
                var id = tab.Str("tabRenderer", "endpoint", "browseEndpoint", "browseId");
                if (id != null && id.StartsWith("MPLY", StringComparison.Ordinal)) { browseId = id; break; }
            }
            if (browseId == null) return null;

            try
            {
                var timed = ParseTimedLyrics(await PostAsync("browse", Body("browseId", browseId), null, true, true));
                if (timed != null) return timed;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("timed lyrics: " + ex.Message); }

            var reply = await PostAsync("browse", Body("browseId", browseId), null, true);
            foreach (var section in reply.Arr("contents", "sectionListRenderer", "contents"))
            {
                var shelf = section.Obj("musicDescriptionShelfRenderer");
                if (shelf == null) continue;
                var text = shelf.Runs("description");
                if (string.IsNullOrWhiteSpace(text)) continue;
                return new Lyrics { Text = text.Replace("\r\n", "\n").Trim(), Source = shelf.Runs("footer") };
            }
            return null;
        }

        /// <summary>Lyrics for a track. Phone songs get those of the first song found with their name; else null.</summary>
        public static async Task<Lyrics> LyricsForAsync(Track t)
        {
            if (!t.VideoId.StartsWith("local:", StringComparison.Ordinal)) return await LyricsAsync(t.VideoId);
            var found = await SearchAsync(t.Title + " " + t.Artist, SearchFilter.Songs);
            if (found.Count == 0 || found[0].Track == null) return null;
            // Another song altogether would show the wrong words.
            if (t.Duration > 0 && found[0].Track.Duration > 0 && Math.Abs(t.Duration - found[0].Track.Duration) > 15) return null;
            return await LyricsAsync(found[0].Track.VideoId);
        }

        private static Lyrics ParseTimedLyrics(JsonObject reply)
        {
            var data = reply.Obj("contents", "elementRenderer", "newElement", "type", "componentType", "model",
                                 "timedLyricsModel", "lyricsData");
            if (data == null) return null;
            var lines = new List<LyricLine>();
            foreach (var l in data.Arr("timedLyricsData"))
            {
                var ms = l.Num(-1, "cueRange", "startTimeMilliseconds");
                if (ms < 0) continue;
                var text = (l.Str("lyricLine") ?? "").Trim();
                lines.Add(new LyricLine { Start = TimeSpan.FromMilliseconds(ms), Text = text.Length == 0 ? "\u266A" : text });
            }
            if (lines.Count < 2) return null;
            lines.Sort((a, b) => a.Start.CompareTo(b.Start));
            var all = new System.Text.StringBuilder();
            foreach (var l in lines) all.Append(l.Text).Append('\n');
            return new Lyrics { Text = all.ToString().Trim(), Lines = lines, Source = data.Str("sourceMessage") };
        }

        /// <summary>Optional: charts for the user's region (browse FEmusic_charts).</summary>
        public static async Task<List<Shelf>> ChartsAsync()
        {
            var body = Body("browseId", "FEmusic_charts");
            var sel = new JsonArray();
            sel.Add(JsonValue.CreateStringValue(Region));
            var form = new JsonObject();
            form["selectedValues"] = sel;
            body["formData"] = form;
            var reply = await PostAsync("browse", body, null, true);
            return MusicParser.ParseHome(reply, out _);
        }

        // ---------------------------------------------------------------- internals

        private static DateTime _visitorRenewed;

        /// <summary>
        /// Replaces a visitor id YouTube no longer accepts. False if refused is not worth replacing
        /// again yet (at most once a minute); true if there is another one to try now.
        /// </summary>
        internal static async Task<bool> RenewVisitorAsync(string refused)
        {
            lock (Gate)
            {
                if (_visitorData != refused && !string.IsNullOrEmpty(_visitorData)) return true;   // another song did it
                if (DateTime.UtcNow - _visitorRenewed < TimeSpan.FromMinutes(1)) return false;
                _visitorRenewed = DateTime.UtcNow;
                _visitorData = null;
            }
            await PostAsync("browse", Body("browseId", "FEmusic_home"), null, false);
            return !string.IsNullOrEmpty(VisitorData);
        }

        /// <summary>Makes sure VisitorData is set (one cached home request). Used by Streams.</summary>
        internal static async Task EnsureVisitorAsync()
        {
            if (!string.IsNullOrEmpty(VisitorData)) return;
            await PostAsync("browse", Body("browseId", "FEmusic_home"), null, true);
        }

        private static string FilterParams(SearchFilter f)
        {
            switch (f)
            {
                case SearchFilter.Songs: return ParamsSongs;
                case SearchFilter.Albums: return ParamsAlbums;
                case SearchFilter.Artists: return ParamsArtists;
                case SearchFilter.Playlists: return ParamsPlaylists;
                default: return null;
            }
        }

        // Tokens come URL-safe from the server and are passed through as-is (as ytmusicapi does).
        private static string CtokenQuery(string token) =>
            "&ctoken=" + token + "&continuation=" + token + "&type=next";

        private static JsonObject Body(string key, string value)
        {
            var o = new JsonObject();
            o[key] = JsonValue.CreateStringValue(value);
            return o;
        }

        private static JsonObject Context(bool mobile)
        {
            var client = new JsonObject();
            client["clientName"] = JsonValue.CreateStringValue(mobile ? "ANDROID_MUSIC" : "WEB_REMIX");
            client["clientVersion"] = JsonValue.CreateStringValue(mobile ? "7.21.50" : ClientVersion);
            client["hl"] = JsonValue.CreateStringValue("en");
            client["gl"] = JsonValue.CreateStringValue(Region);
            var v = VisitorData;
            if (!string.IsNullOrEmpty(v)) client["visitorData"] = JsonValue.CreateStringValue(v);
            var ctx = new JsonObject();
            ctx["client"] = client;
            return ctx;
        }

        private static async Task<JsonObject> PostAsync(string endpoint, JsonObject body, string query, bool cache, bool mobile = false)
        {
            string key = null;
            if (cache)
            {
                key = (mobile ? "m|" : "") + endpoint + "|" + query + "|" + body.Stringify();
                lock (Gate)
                {
                    if (Cache.TryGetValue(key, out var e) && e.Expires > DateTime.UtcNow) return e.Reply;
                }
            }

            body["context"] = Context(mobile);
            var headers = new Dictionary<string, string>
            {
                { "Origin", "https://music.youtube.com" },
                { "Referer", "https://music.youtube.com/" },
                { "User-Agent", UserAgent },
            };
            if (!mobile)
            {
                headers["X-YouTube-Client-Name"] = "67";
                headers["X-YouTube-Client-Version"] = ClientVersion;
            }
            var vd = VisitorData;
            if (!string.IsNullOrEmpty(vd)) headers["X-Goog-Visitor-Id"] = vd;

            var url = BaseUrl + endpoint + "?prettyPrint=false" + (query ?? "");
            var reply = await Http.SendAsync(HttpMethod.Post, url, Http.Json(body), headers);

            var err = reply.Obj("error");
            if (err != null)
                throw new Exception("YouTube Music: " + (err.Str("message") ?? err.Str("status") ?? err.Str("code") ?? "error"));

            TrySetVisitorData(reply.Str("responseContext", "visitorData"));

            if (cache)
            {
                lock (Gate)
                {
                    var now = DateTime.UtcNow;
                    if (Cache.Count > 64)
                    {
                        var dead = new List<string>();
                        foreach (var kv in Cache) if (kv.Value.Expires <= now) dead.Add(kv.Key);
                        foreach (var k in dead) Cache.Remove(k);
                        if (Cache.Count > 64) Cache.Clear();
                    }
                    Cache[key] = new CacheEntry { Expires = now + CacheTtl, Reply = reply };
                }
            }
            return reply;
        }
    }
}
