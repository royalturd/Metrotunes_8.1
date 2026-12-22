using System;
using System.Collections.Generic;
using Windows.Data.Json;

namespace MetroTunes.Core
{
    /// <summary>
    /// Pure functions that turn YouTube Music (WEB_REMIX) InnerTube replies into models.
    /// Paths follow ytmusicapi (MIT) and were checked against saved replies in tests/fixtures
    /// (see tests/check_paths.py). Every function is defensive: a missing key skips the item,
    /// nothing throws on unexpected shapes.
    /// </summary>
    public static class MusicParser
    {
        private const string ThumbSuffix = "=w544-h544-l90-rj";   // "-rj": force JPEG (no WebP on W10M)

        private static readonly string[] TypeWords =
        {
            "Song", "Video", "Album", "Single", "EP", "Playlist", "Artist", "Episode", "Podcast", "Profile", "Station"
        };

        // ---------------------------------------------------------------- small helpers

        /// <summary>True for an 11-character YouTube video id ([A-Za-z0-9_-]).</summary>
        public static bool IsVideoId(string id)
        {
            if (id == null || id.Length != 11) return false;
            foreach (var c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>"3:45" -> 225, "1:02:03" -> 3723; 0 when not a duration.</summary>
        public static int ParseDuration(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            var parts = s.Trim().Split(':');
            if (parts.Length < 2 || parts.Length > 3) return 0;
            int total = 0;
            foreach (var p in parts)
            {
                if (p.Length == 0 || p.Length > 3) return 0;
                int n = 0;
                foreach (var c in p)
                {
                    if (c < '0' || c > '9') return 0;
                    n = n * 10 + (c - '0');
                    if (n > 100000) return 0;
                }
                total = total * 60 + n;
            }
            return total;
        }

        /// <summary>Largest thumbnail of a {url,width,height} array, normalised.</summary>
        public static string BestThumb(JsonArray thumbs)
        {
            if (thumbs == null) return null;
            string best = null;
            double area = -1;
            foreach (var v in thumbs)
            {
                var url = v.Str("url");
                if (string.IsNullOrEmpty(url)) continue;
                double a = Num(v, "width") * Num(v, "height");
                if (a >= area) { area = a; best = url; }
            }
            return NormalizeThumb(best);
        }

        /// <summary>
        /// googleusercontent / ggpht art: replaces a trailing "=w120-h120-..." or "=s192" size
        /// suffix with "=w544-h544-l90-rj". Other hosts (i.ytimg.com) are returned unchanged.
        /// </summary>
        public static string NormalizeThumb(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
            if (url.IndexOf("googleusercontent.com", StringComparison.OrdinalIgnoreCase) < 0 &&
                url.IndexOf("ggpht.com", StringComparison.OrdinalIgnoreCase) < 0) return url;
            if (url.IndexOf('?') >= 0) return url;
            int slash = url.LastIndexOf('/');
            int eq = url.LastIndexOf('=');
            if (eq < slash) return url + ThumbSuffix;
            if (eq + 2 < url.Length && (url[eq + 1] == 'w' || url[eq + 1] == 's' || url[eq + 1] == 'h') && char.IsDigit(url[eq + 2]))
                return url.Substring(0, eq) + ThumbSuffix;
            return url;
        }

        private static double Num(IJsonValue v, string key)
        {
            var x = v.At(key);
            return x != null && x.ValueType == JsonValueType.Number ? x.GetNumber() : 0;
        }

        private static IEnumerable<JsonObject> Objects(JsonArray a)
        {
            if (a == null) yield break;
            foreach (var v in a)
                if (v != null && v.ValueType == JsonValueType.Object) yield return v.GetObject();
        }

        private static string PageType(IJsonValue browseEndpoint) =>
            browseEndpoint.Str("browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig", "pageType");

        private static bool StartsWith(string s, string prefix) =>
            s != null && s.StartsWith(prefix, StringComparison.Ordinal);

        /// <summary>Maps a browseEndpoint to Album/Artist/Playlist. False for podcasts, episodes, etc.</summary>
        private static bool KindFromBrowse(IJsonValue be, out ItemKind kind, out string id)
        {
            kind = ItemKind.Song;
            id = be.Str("browseId");
            if (string.IsNullOrEmpty(id)) return false;
            var pt = PageType(be);
            switch (pt)
            {
                case "MUSIC_PAGE_TYPE_ALBUM":
                case "MUSIC_PAGE_TYPE_AUDIOBOOK":
                    kind = ItemKind.Album; return true;
                case "MUSIC_PAGE_TYPE_ARTIST":
                case "MUSIC_PAGE_TYPE_LIBRARY_ARTIST":
                case "MUSIC_PAGE_TYPE_USER_CHANNEL":
                    kind = ItemKind.Artist; return true;
                case "MUSIC_PAGE_TYPE_PLAYLIST":
                    kind = ItemKind.Playlist;
                    if (StartsWith(id, "VL")) id = id.Substring(2);
                    return true;
                case null:
                    break;
                default:
                    return false;
            }
            if (StartsWith(id, "MPRE")) { kind = ItemKind.Album; return true; }
            if (StartsWith(id, "UC")) { kind = ItemKind.Artist; return true; }
            if (StartsWith(id, "VL")) { kind = ItemKind.Playlist; id = id.Substring(2); return true; }
            return false;
        }

        private static bool IsSeparator(string t) =>
            t.Length == 0 || t == "\u2022" || t == "&" || t == "," || t == "\u00b7" || t == "|";

        private static bool IsYear(string t)
        {
            if (t.Length != 4) return false;
            foreach (var c in t) if (c < '0' || c > '9') return false;
            return true;
        }

        private static bool IsTypeWord(string t)
        {
            foreach (var w in TypeWords) if (w == t) return true;
            return false;
        }

        /// <summary>
        /// Reads "Artist * Album * 3:45"-style runs into a track (port of ytmusicapi
        /// parse_song_runs). Linked runs are artists/albums by page type; unlinked runs are
        /// durations, years, view counts, a leading type word ("Song"), or (if allowed) an
        /// artist without an id.
        /// </summary>
        private static void ReadMeta(JsonArray runs, Track t, List<string> artists, bool allowPlainArtist)
        {
            if (runs == null) return;
            for (int i = 0; i < runs.Count; i++)
            {
                var r = runs[i];
                var text = r.Str("text");
                if (text == null) continue;
                var s = text.Trim();
                var be = r.At("navigationEndpoint", "browseEndpoint");
                if (be != null)
                {
                    var id = be.Str("browseId");
                    var pt = PageType(be) ?? "";
                    if (pt == "MUSIC_PAGE_TYPE_ALBUM" || StartsWith(id, "MPRE"))
                    {
                        if (t.Album == null) { t.Album = s; t.AlbumId = id; }
                    }
                    else if (StartsWith(id, "UC"))   // artist or user channel
                    {
                        if (s.Length > 0) artists.Add(s);
                        if (t.ArtistId == null) t.ArtistId = id;
                    }
                    continue;
                }
                if (IsSeparator(s)) continue;
                int d = ParseDuration(s);
                if (d > 0) { if (t.Duration == 0) t.Duration = d; continue; }
                if (IsYear(s)) continue;
                if (char.IsDigit(s[0]) && s.IndexOf(' ') > 0) continue;          // "307M plays", "13 songs"
                if (i == 0 && runs.Count > 1 && IsTypeWord(s)) continue;         // "Song * ..."
                if (allowPlainArtist) artists.Add(s);
            }
        }

        /// <summary>First argument that is neither null nor empty, else null.</summary>
        private static string FirstNonEmpty(params string[] xs)
        {
            foreach (var x in xs) if (!string.IsNullOrEmpty(x)) return x;
            return null;
        }

        private static string Join(List<string> xs) => xs.Count == 0 ? null : string.Join(", ", xs);

        private static string SongSubtitle(Track t, string fallback)
        {
            if (!string.IsNullOrEmpty(t.Artist))
                return string.IsNullOrEmpty(t.Album) ? t.Artist : t.Artist + " \u2022 " + t.Album;
            return fallback;
        }

        private static Item SongItem(Track t, string fallbackSubtitle) => new Item
        {
            Kind = ItemKind.Song,
            Id = t.VideoId,
            Title = t.Title,
            Subtitle = SongSubtitle(t, fallbackSubtitle),
            ThumbUrl = t.ThumbUrl,
            Track = t
        };

        // ---------------------------------------------------------------- list items

        private static JsonObject FlexText(JsonArray flex, int i) =>
            flex.Obj(i, "musicResponsiveListItemFlexColumnRenderer", "text");

        /// <summary>musicResponsiveListItemRenderer -> Track; null when there is no playable video id.</summary>
        public static Track ParseTrack(JsonObject r)
        {
            if (r == null) return null;
            var flex = r.Arr("flexColumns");
            var first = FlexText(flex, 0);
            var vid = r.Str("playlistItemData", "videoId")
                      ?? first.Str("runs", 0, "navigationEndpoint", "watchEndpoint", "videoId")
                      ?? r.Str("overlay", "musicItemThumbnailOverlayRenderer", "content", "musicPlayButtonRenderer",
                               "playNavigationEndpoint", "watchEndpoint", "videoId");
            if (!IsVideoId(vid)) return null;
            var title = first.Runs();
            if (string.IsNullOrEmpty(title)) return null;

            var t = new Track { VideoId = vid, Title = title };
            var artists = new List<string>();
            for (int i = 1; i < flex.Count; i++)
                ReadMeta(FlexText(flex, i).Arr("runs"), t, artists, i == 1);
            t.Artist = Join(artists);

            var fixedText = r.Runs("fixedColumns", 0, "musicResponsiveListItemFixedColumnRenderer", "text");
            int d = ParseDuration(fixedText);
            if (d > 0) t.Duration = d;
            t.ThumbUrl = BestThumb(r.Arr("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
            return t;
        }

        /// <summary>musicResponsiveListItemRenderer -> Item (song, album, artist, playlist); null otherwise.</summary>
        public static Item ParseListItem(JsonObject r)
        {
            if (r == null) return null;
            var flex = r.Arr("flexColumns");
            var title = FlexText(flex, 0).Runs();
            if (string.IsNullOrEmpty(title)) return null;
            var sub = FlexText(flex, 1).Runs();
            var be = r.At("navigationEndpoint", "browseEndpoint");
            if (be != null)
            {
                if (!KindFromBrowse(be, out var kind, out var id)) return null;
                return new Item
                {
                    Kind = kind,
                    Id = id,
                    Title = title,
                    Subtitle = sub,
                    ThumbUrl = BestThumb(r.Arr("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
                };
            }
            // Podcast episodes link their title to a non-music page; skip them.
            var titleBrowse = FlexText(flex, 0).At("runs", 0, "navigationEndpoint", "browseEndpoint");
            if (titleBrowse != null) return null;
            var t = ParseTrack(r);
            return t == null ? null : SongItem(t, sub);
        }

        /// <summary>musicTwoRowItemRenderer (carousel tile) -> Item; null when unsupported.</summary>
        public static Item ParseTwoRow(JsonObject r)
        {
            if (r == null) return null;
            var title = r.Runs("title");
            if (string.IsNullOrEmpty(title)) return null;
            var sub = r.Runs("subtitle");
            var thumb = BestThumb(r.Arr("thumbnailRenderer", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
            var ne = r.At("navigationEndpoint");
            var be = ne.At("browseEndpoint");
            if (be != null)
            {
                if (!KindFromBrowse(be, out var kind, out var id)) return null;
                return new Item { Kind = kind, Id = id, Title = title, Subtitle = sub, ThumbUrl = thumb };
            }
            var vid = ne.Str("watchEndpoint", "videoId");
            if (IsVideoId(vid))
            {
                var t = new Track { VideoId = vid, Title = title, ThumbUrl = thumb };
                var artists = new List<string>();
                ReadMeta(r.Arr("subtitle", "runs"), t, artists, true);
                t.Artist = Join(artists);
                return SongItem(t, sub);
            }
            var pl = ne.Str("watchPlaylistEndpoint", "playlistId");
            if (!string.IsNullOrEmpty(pl))
                return new Item { Kind = ItemKind.Playlist, Id = pl, Title = title, Subtitle = sub, ThumbUrl = thumb };
            return null;
        }

        /// <summary>musicCardShelfRenderer (search "top result") -> Item.</summary>
        public static Item ParseCard(JsonObject c)
        {
            if (c == null) return null;
            var title = c.Runs("title");
            if (string.IsNullOrEmpty(title)) return null;
            var sub = c.Runs("subtitle");
            var thumb = BestThumb(c.Arr("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
            var tap = c.At("onTap") ?? c.At("title", "runs", 0, "navigationEndpoint");
            var be = tap.At("browseEndpoint") ?? c.At("title", "runs", 0, "navigationEndpoint", "browseEndpoint");
            if (be != null)
            {
                if (!KindFromBrowse(be, out var kind, out var id)) return null;
                return new Item { Kind = kind, Id = id, Title = title, Subtitle = sub, ThumbUrl = thumb };
            }
            var vid = tap.Str("watchEndpoint", "videoId");
            if (!IsVideoId(vid)) return null;
            var t = new Track { VideoId = vid, Title = title, ThumbUrl = thumb };
            var artists = new List<string>();
            ReadMeta(c.Arr("subtitle", "runs"), t, artists, true);
            t.Artist = Join(artists);
            return SongItem(t, sub);
        }

        // ---------------------------------------------------------------- shelves

        /// <summary>musicCarouselShelfRenderer / musicImmersiveCarouselShelfRenderer -> Shelf.</summary>
        public static Shelf ParseCarousel(JsonObject c)
        {
            if (c == null) return null;
            var shelf = new Shelf
            {
                Title = FirstNonEmpty(
                    c.Runs("header", "musicCarouselShelfBasicHeaderRenderer", "title"),
                    c.Runs("header", "musicImmersiveCarouselShelfBasicHeaderRenderer", "title"),
                    c.Runs("header", "musicCarouselShelfBasicHeaderRenderer", "strapline"))
            };
            foreach (var o in Objects(c.Arr("contents")))
            {
                var it = ParseTwoRow(o.Obj("musicTwoRowItemRenderer")) ?? ParseListItem(o.Obj("musicResponsiveListItemRenderer"));
                if (it != null) shelf.Items.Add(it);
            }
            return shelf;
        }

        /// <summary>Carousels, list shelves and grids in a sectionListRenderer.contents array.</summary>
        public static List<Shelf> ParseSections(JsonArray contents) => ParseSections(Objects(contents));

        private static List<Shelf> ParseSections(IEnumerable<JsonObject> sections)
        {
            var list = new List<Shelf>();
            foreach (var s in sections)
            {
                Shelf shelf = null;
                var car = s.Obj("musicCarouselShelfRenderer") ?? s.Obj("musicImmersiveCarouselShelfRenderer");
                if (car != null) shelf = ParseCarousel(car);
                else if (s.Obj("musicShelfRenderer") != null)
                {
                    var ms = s.Obj("musicShelfRenderer");
                    shelf = new Shelf { Title = ms.Runs("title") };
                    foreach (var o in Objects(ms.Arr("contents")))
                    {
                        var it = ParseListItem(o.Obj("musicResponsiveListItemRenderer"));
                        if (it != null) shelf.Items.Add(it);
                    }
                }
                else if (s.Obj("gridRenderer") != null)
                {
                    var g = s.Obj("gridRenderer");
                    shelf = new Shelf { Title = g.Runs("header", "gridHeaderRenderer", "title") };
                    foreach (var o in Objects(g.Arr("items")))
                    {
                        var it = ParseTwoRow(o.Obj("musicTwoRowItemRenderer")) ?? ParseListItem(o.Obj("musicResponsiveListItemRenderer"));
                        if (it != null) shelf.Items.Add(it);
                    }
                }
                if (shelf != null && shelf.Items.Count > 0)
                {
                    if (string.IsNullOrEmpty(shelf.Title)) shelf.Title = "";
                    list.Add(shelf);
                }
            }
            return list;
        }

        private static string NextContinuation(IJsonValue sectionList) =>
            sectionList.Str("continuations", 0, "nextContinuationData", "continuation");

        /// <summary>browse FEmusic_home (or FEmusic_charts) reply -> shelves + next continuation token.</summary>
        public static List<Shelf> ParseHome(JsonObject reply, out string continuation)
        {
            var sl = reply.At("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer");
            continuation = NextContinuation(sl);
            return ParseSections(sl.Arr("contents"));
        }

        /// <summary>browse ?ctoken=..&amp;type=next reply -> more shelves.</summary>
        public static List<Shelf> ParseHomeContinuation(JsonObject reply, out string continuation)
        {
            var sl = reply.At("continuationContents", "sectionListContinuation");
            continuation = NextContinuation(sl);
            return ParseSections(sl.Arr("contents"));
        }

        // ---------------------------------------------------------------- search

        /// <summary>search reply (any filter) -> items in display order, top result first.</summary>
        public static List<Item> ParseSearch(JsonObject reply)
        {
            var items = new List<Item>();
            var seen = new HashSet<string>();
            var sections = reply.Arr("contents", "tabbedSearchResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");
            if (sections.Count == 0) sections = reply.Arr("contents", "sectionListRenderer", "contents");

            Action<Item> add = it =>
            {
                if (it == null || string.IsNullOrEmpty(it.Id)) return;
                if (seen.Add((int)it.Kind + ":" + it.Id)) items.Add(it);
            };

            foreach (var s in Objects(sections))
            {
                var card = s.Obj("musicCardShelfRenderer");
                if (card != null)
                {
                    var top = ParseCard(card);
                    add(top);
                    foreach (var o in Objects(card.Arr("contents")))
                    {
                        var it = ParseListItem(o.Obj("musicResponsiveListItemRenderer"));
                        // Songs under an artist top result omit the artist: take it from the card.
                        if (it != null && it.Track != null && string.IsNullOrEmpty(it.Track.Artist) &&
                            top != null && top.Kind == ItemKind.Artist)
                        {
                            it.Track.Artist = top.Title;
                            it.Track.ArtistId = top.Id;
                            it.Subtitle = SongSubtitle(it.Track, it.Subtitle);
                        }
                        add(it);
                    }
                    continue;
                }
                var shelf = s.Obj("musicShelfRenderer");
                if (shelf != null)
                {
                    foreach (var o in Objects(shelf.Arr("contents")))
                        add(ParseListItem(o.Obj("musicResponsiveListItemRenderer")));
                    continue;
                }
                var sect = s.Obj("itemSectionRenderer");   // 2026 "All" layout: one result per section
                if (sect != null)
                    foreach (var o in Objects(sect.Arr("contents")))
                        add(ParseListItem(o.Obj("musicResponsiveListItemRenderer")));
            }
            return items;
        }

        /// <summary>music/get_search_suggestions reply -> query strings.</summary>
        public static List<string> ParseSuggestions(JsonObject reply)
        {
            var list = new List<string>();
            foreach (var sec in Objects(reply.Arr("contents")))
                foreach (var c in Objects(sec.Arr("searchSuggestionsSectionRenderer", "contents")))
                {
                    var s = c.Obj("searchSuggestionRenderer") ?? c.Obj("historySuggestionRenderer");
                    if (s == null) continue;
                    var q = s.Str("navigationEndpoint", "searchEndpoint", "query") ?? s.Runs("suggestion");
                    if (!string.IsNullOrEmpty(q) && !list.Contains(q)) list.Add(q);
                }
            return list;
        }

        // ---------------------------------------------------------------- album / playlist

        private static string ContinuationToken(JsonObject item)
        {
            var c = item.Obj("continuationItemRenderer");
            if (c == null) return null;
            var tok = c.Str("continuationEndpoint", "continuationCommand", "token");
            if (tok != null) return tok;
            foreach (var cmd in Objects(c.Arr("continuationEndpoint", "commandExecutorCommand", "commands")))
            {
                tok = cmd.Str("continuationCommand", "token");
                if (tok != null) return tok;
            }
            return null;
        }

        private static void AddTracks(JsonArray contents, List<Track> tracks, ref string continuation)
        {
            foreach (var o in Objects(contents))
            {
                var t = ParseTrack(o.Obj("musicResponsiveListItemRenderer"));
                if (t != null) { tracks.Add(t); continue; }
                var tok = ContinuationToken(o);
                if (tok != null) continuation = tok;
            }
        }

        /// <summary>
        /// Album or playlist browse reply -> Collection. continuation is a token for
        /// browse {"continuation": token} (more playlist tracks), or null.
        /// </summary>
        public static Collection ParseCollection(JsonObject reply, string id, out string continuation)
        {
            continuation = null;
            var col = new Collection { Id = id };

            var two = reply.At("contents", "twoColumnBrowseResultsRenderer");
            var tab0 = two != null
                ? two.Arr("tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents")
                : reply.Arr("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");

            var header = tab0.Obj(0, "musicResponsiveHeaderRenderer")
                         ?? reply.Obj("header", "musicResponsiveHeaderRenderer")
                         ?? reply.Obj("header", "musicDetailHeaderRenderer")
                         ?? reply.Obj("header", "musicEditablePlaylistDetailHeaderRenderer", "header", "musicResponsiveHeaderRenderer")
                         ?? reply.Obj("header", "musicEditablePlaylistDetailHeaderRenderer", "header", "musicDetailHeaderRenderer");

            var headerTrack = new Track();
            var headerArtists = new List<string>();
            if (header != null)
            {
                col.Title = header.Runs("title");
                col.ThumbUrl = BestThumb(header.Arr("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
                if (col.ThumbUrl == null)
                    col.ThumbUrl = BestThumb(header.Arr("thumbnail", "croppedSquareThumbnailRenderer", "thumbnail", "thumbnails"));

                // Owner: album artist (strapline), playlist author (facepile), or links in the subtitle.
                ReadMeta(header.Arr("straplineTextOne", "runs"), headerTrack, headerArtists, true);
                string owner = FirstNonEmpty(Join(headerArtists), header.Str("facepile", "avatarStackViewModel", "text", "content"));
                if (headerArtists.Count == 0)
                    ReadMeta(header.Arr("subtitle", "runs"), headerTrack, headerArtists, false);

                var subRuns = header.Arr("subtitle", "runs");
                var sub = header.Runs("subtitle");
                if (!string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(sub) && subRuns.Count > 0 && sub.IndexOf(owner, StringComparison.Ordinal) < 0)
                {
                    var rest = sub.Substring(Math.Min(sub.Length, (subRuns[0].Str("text") ?? "").Length));
                    sub = (subRuns[0].Str("text") ?? "") + " \u2022 " + owner + rest;
                }
                col.Subtitle = FirstNonEmpty(sub, owner);
            }

            // Track shelf: new layout keeps it in secondaryContents; old one in tab 0.
            JsonObject shelf = null;
            foreach (var s in Objects(two.Arr("secondaryContents", "sectionListRenderer", "contents")))
            {
                shelf = s.Obj("musicShelfRenderer") ?? s.Obj("musicPlaylistShelfRenderer");
                if (shelf != null) break;
            }
            if (shelf == null)
                foreach (var s in Objects(tab0))
                {
                    shelf = s.Obj("musicShelfRenderer") ?? s.Obj("musicPlaylistShelfRenderer");
                    if (shelf != null) break;
                }
            if (shelf != null)
            {
                // 2025+ replies end the list with a continuationItemRenderer; the old
                // shelf-level "continuations" (ctoken) style is not followed.
                AddTracks(shelf.Arr("contents"), col.Tracks, ref continuation);
            }

            bool isAlbum = StartsWith(id, "MPRE") || StartsWith(id, "OLAK");
            FillFromHeader(col.Tracks, Join(headerArtists), headerTrack.ArtistId,
                isAlbum ? col.Title : null, isAlbum ? id : null, col.ThumbUrl);
            return col;
        }

        /// <summary>Album tracks often lack per-track artist/art; fill them from the header.</summary>
        public static void FillFromHeader(List<Track> tracks, string artist, string artistId, string album, string albumId, string thumb)
        {
            foreach (var t in tracks)
            {
                if (string.IsNullOrEmpty(t.Artist) && artist != null) { t.Artist = artist; t.ArtistId = t.ArtistId ?? artistId; }
                if (t.Album == null && album != null) { t.Album = album; t.AlbumId = albumId; }
                if (t.ThumbUrl == null) t.ThumbUrl = thumb;
            }
        }

        /// <summary>browse {"continuation": token} reply -> more playlist tracks + next token.</summary>
        public static List<Track> ParseTrackContinuation(JsonObject reply, out string continuation)
        {
            continuation = null;
            var tracks = new List<Track>();
            foreach (var a in Objects(reply.Arr("onResponseReceivedActions")))
                AddTracks(a.Arr("appendContinuationItemsAction", "continuationItems"), tracks, ref continuation);
            AddTracks(reply.Arr("continuationContents", "musicPlaylistShelfContinuation", "contents"), tracks, ref continuation);
            AddTracks(reply.Arr("continuationContents", "musicShelfContinuation", "contents"), tracks, ref continuation);
            return tracks;
        }

        // ---------------------------------------------------------------- artist

        /// <summary>Artist browse reply -> ArtistInfo (top songs + carousels).</summary>
        public static ArtistInfo ParseArtist(JsonObject reply, string id)
        {
            var info = new ArtistInfo { Id = id };
            var h = reply.Obj("header", "musicImmersiveHeaderRenderer")
                    ?? reply.Obj("header", "musicVisualHeaderRenderer")
                    ?? reply.Obj("header", "musicResponsiveHeaderRenderer")
                    ?? reply.Obj("header", "musicHeaderRenderer");
            if (h != null)
            {
                info.Name = h.Runs("title");
                info.ThumbUrl = BestThumb(h.Arr("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
                                ?? BestThumb(h.Arr("foregroundThumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
            }

            var sections = reply.Arr("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");
            bool gotTop = false;
            var rest = new List<JsonObject>();
            foreach (var s in Objects(sections))
            {
                var ms = s.Obj("musicShelfRenderer");
                if (ms != null && !gotTop)
                {
                    gotTop = true;
                    string ignored = null;
                    AddTracks(ms.Arr("contents"), info.TopSongs, ref ignored);
                    continue;
                }
                rest.Add(s);
            }
            FillFromHeader(info.TopSongs, info.Name, id, null, null, info.ThumbUrl);
            info.Shelves.AddRange(ParseSections(rest));
            return info;
        }

        // ---------------------------------------------------------------- radio / watch playlist

        /// <summary>playlistPanelVideoRenderer -> Track.</summary>
        public static Track ParsePanelVideo(JsonObject r)
        {
            if (r == null) return null;
            var vid = r.Str("videoId") ?? r.Str("navigationEndpoint", "watchEndpoint", "videoId");
            if (!IsVideoId(vid)) return null;
            var t = new Track { VideoId = vid, Title = r.Runs("title") };
            if (string.IsNullOrEmpty(t.Title)) return null;
            var artists = new List<string>();
            ReadMeta(r.Arr("longBylineText", "runs"), t, artists, true);
            t.Artist = FirstNonEmpty(Join(artists), r.Runs("shortBylineText"));
            int d = ParseDuration(r.Runs("lengthText"));
            if (d > 0) t.Duration = d;
            t.ThumbUrl = BestThumb(r.Arr("thumbnail", "thumbnails"));
            return t;
        }

        /// <summary>next reply (radio "RDAMVM"+id) -> tracks, deduplicated by video id.</summary>
        public static List<Track> ParseWatchPlaylist(JsonObject reply)
        {
            var items = reply.Arr("contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer",
                "watchNextTabbedResultsRenderer", "tabs", 0, "tabRenderer", "content", "musicQueueRenderer",
                "content", "playlistPanelRenderer", "contents");
            if (items.Count == 0) items = reply.Arr("continuationContents", "playlistPanelContinuation", "contents");
            var list = new List<Track>();
            var seen = new HashSet<string>();
            foreach (var o in Objects(items))
            {
                var r = o.Obj("playlistPanelVideoRenderer")
                        ?? o.Obj("playlistPanelVideoWrapperRenderer", "primaryRenderer", "playlistPanelVideoRenderer");
                var t = ParsePanelVideo(r);
                if (t != null && seen.Add(t.VideoId)) list.Add(t);
            }
            return list;
        }
    }
}
