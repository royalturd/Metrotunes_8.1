using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Security.Credentials;
using Windows.Storage;
using Windows.Web.Http;

namespace MetroTunes.Core
{
    /// <summary>
    /// Google sign-in (OAuth 2.0 device flow for a "TVs and Limited Input devices" client)
    /// and the signed-in user's library through YouTube Data API v3.
    /// </summary>
    public static class Google
    {
        private const string Scope = "https://www.googleapis.com/auth/youtube";
        private const string DeviceUrl = "https://oauth2.googleapis.com/device/code";
        private const string TokenUrl = "https://oauth2.googleapis.com/token";
        private const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
        private const string Api = "https://www.googleapis.com/youtube/v3/";

        private const string VaultResource = "MetroTunes.Google";
        private const string VaultUser = "refresh";
        private const string IdKey = "g_client_id";
        private const string SecretKey = "g_client_secret";

        // Access token lives only in memory; the refresh token is in the vault.
        private static string _accessToken;
        private static DateTimeOffset _accessExpiry = DateTimeOffset.MinValue;
        private static readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

        // ---------------------------------------------------------------- settings

        /// <summary>The client typed in by the user if there is one, else the built-in client.</summary>
        public static string ClientId
        {
            get { return HasCustomClient ? GetSetting(IdKey) : GoogleClient.Id; }
            set { SetSetting(IdKey, value); }
        }

        public static string ClientSecret
        {
            get { return HasCustomClient ? GetSetting(SecretKey) : GoogleClient.Secret; }
            set { SetSetting(SecretKey, value); }
        }

        /// <summary>True when this build ships with its own OAuth client.</summary>
        public static bool HasBuiltInClient => GoogleClient.Exists;

        /// <summary>True when the user typed in a client; id and secret only count as a pair.</summary>
        public static bool HasCustomClient =>
            !string.IsNullOrEmpty(GetSetting(IdKey)) && !string.IsNullOrEmpty(GetSetting(SecretKey));

        public static bool IsConfigured =>
            !string.IsNullOrEmpty(ClientId) && !string.IsNullOrEmpty(ClientSecret);

        public static bool SignedIn => !string.IsNullOrEmpty(ReadRefreshToken());

        private static string GetSetting(string key)
        {
            object v;
            if (ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out v))
                return (v as string)?.Trim();
            return null;
        }

        private static void SetSetting(string key, string value)
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            value = value?.Trim();
            if (string.IsNullOrEmpty(value)) values.Remove(key);
            else values[key] = value;
        }

        // ---------------------------------------------------------------- vault

        private static string ReadRefreshToken()
        {
            try
            {
                // FindAllByResource throws (Element not found) when nothing is stored.
                var vault = new PasswordVault();
                foreach (var c in vault.FindAllByResource(VaultResource))
                {
                    if (c.UserName != VaultUser) continue;
                    c.RetrievePassword();
                    return c.Password;
                }
            }
            catch (Exception) { }
            return null;
        }

        private static void SaveRefreshToken(string token)
        {
            ClearVault();
            try
            {
                new PasswordVault().Add(new PasswordCredential(VaultResource, VaultUser, token));
            }
            catch (Exception)
            {
                // A leftover entry that ClearVault could not remove makes Add fail: retry once.
                ClearVault();
                new PasswordVault().Add(new PasswordCredential(VaultResource, VaultUser, token));
            }
        }

        private static void ClearVault()
        {
            try
            {
                var vault = new PasswordVault();
                foreach (var c in vault.FindAllByResource(VaultResource)) vault.Remove(c);
            }
            catch (Exception) { }
        }

        private static void ClearAll()
        {
            ClearVault();
            _accessToken = null;
            _accessExpiry = DateTimeOffset.MinValue;
        }

        // ---------------------------------------------------------------- device flow

        public static async Task<DeviceCode> StartSignInAsync()
        {
            if (!IsConfigured) throw new Exception("Enter the client ID and secret first.");
            var j = await Http.SendAsync(HttpMethod.Post, DeviceUrl,
                Http.Form("client_id", ClientId, "scope", Scope));
            ThrowIfOAuthError(j, "Could not start sign-in.");

            var dc = new DeviceCode
            {
                UserCode = j.Str("user_code"),
                DeviceCodeValue = j.Str("device_code"),
                // Google returns "verification_url"; the RFC name is "verification_uri".
                VerificationUrl = j.Str("verification_url") ?? j.Str("verification_uri")
                                  ?? "https://www.google.com/device",
                Interval = Num(j, "interval", 5),
                ExpiresIn = Num(j, "expires_in", 1800),
            };
            if (string.IsNullOrEmpty(dc.UserCode) || string.IsNullOrEmpty(dc.DeviceCodeValue))
                throw new Exception("Could not start sign-in.");
            return dc;
        }

        /// <summary>Polls the token endpoint until the user approves, declines or the code expires.</summary>
        public static async Task FinishSignInAsync(DeviceCode dc, CancellationToken ct)
        {
            if (dc == null) throw new ArgumentNullException(nameof(dc));
            int interval = Math.Max(dc.Interval, 1);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(dc.ExpiresIn > 0 ? dc.ExpiresIn : 1800);

            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), ct);
                if (DateTimeOffset.UtcNow > deadline) throw new Exception("The code expired. Try again.");
                ct.ThrowIfCancellationRequested();

                var j = await Http.SendAsync(HttpMethod.Post, TokenUrl, Http.Form(
                    "client_id", ClientId,
                    "client_secret", ClientSecret,
                    "device_code", dc.DeviceCodeValue,
                    "grant_type", "urn:ietf:params:oauth:grant-type:device_code"), null, ct);

                switch (OAuthError(j))
                {
                    case null:
                        await StoreTokensAsync(j);
                        return;
                    case "authorization_pending":
                        continue;
                    case "slow_down":
                        interval += 5;
                        continue;
                    case "access_denied":
                        throw new Exception("Sign-in was declined.");
                    case "expired_token":
                        throw new Exception("The code expired. Try again.");
                    default:
                        ThrowIfOAuthError(j, "Sign-in failed.");
                        return; // not reached
                }
            }
        }

        private static async Task StoreTokensAsync(JsonObject j)
        {
            var access = j.Str("access_token");
            var refresh = j.Str("refresh_token");
            if (string.IsNullOrEmpty(access)) throw new Exception("Sign-in failed.");
            if (string.IsNullOrEmpty(refresh))
                // Google omits it when an older grant for this client is still active.
                throw new Exception("Google did not allow offline access. Remove this app at " +
                                    "myaccount.google.com/permissions, then sign in again.");
            await _lock.WaitAsync();
            try
            {
                SaveRefreshToken(refresh);
                _accessToken = access;
                _accessExpiry = DateTimeOffset.UtcNow.AddSeconds(Num(j, "expires_in", 3600));
            }
            finally { _lock.Release(); }
        }

        /// <summary>Best-effort revoke, then forget all tokens. Never throws.</summary>
        public static async Task SignOutAsync()
        {
            var refresh = ReadRefreshToken();
            if (!string.IsNullOrEmpty(refresh))
            {
                try
                {
                    // Token goes in the POST body, never the URL.
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                        await Http.SendAsync(HttpMethod.Post, RevokeUrl, Http.Form("token", refresh), null, cts.Token);
                }
                catch (Exception) { }
            }
            await _lock.WaitAsync();
            try { ClearAll(); }
            finally { _lock.Release(); }
        }

        /// <summary>Returns a valid access token, refreshing when less than 5 minutes remain.</summary>
        public static async Task<string> AccessTokenAsync()
        {
            await _lock.WaitAsync();
            try
            {
                if (_accessToken != null && _accessExpiry > DateTimeOffset.UtcNow.AddMinutes(5))
                    return _accessToken;

                var refresh = ReadRefreshToken();
                if (string.IsNullOrEmpty(refresh)) throw new Exception("Not signed in.");
                if (!IsConfigured) throw new Exception("Enter the client ID and secret first.");

                JsonObject j;
                // Bounded, because _lock is held: a hung request must not block every API call.
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    try
                    {
                        j = await Http.SendAsync(HttpMethod.Post, TokenUrl, Http.Form(
                            "client_id", ClientId,
                            "client_secret", ClientSecret,
                            "refresh_token", refresh,
                            "grant_type", "refresh_token"), null, cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw new Exception("Google sign-in timed out. Check your connection.");
                    }
                }

                var err = OAuthError(j);
                if (err == "invalid_grant")
                {
                    // Revoked or expired refresh token: drop it so SignedIn turns false.
                    ClearAll();
                    throw new Exception("Signed out. Sign in again.");
                }
                ThrowIfOAuthError(j, "Could not refresh sign-in.");

                var access = j.Str("access_token");
                if (string.IsNullOrEmpty(access)) throw new Exception("Could not refresh sign-in.");
                // Google may rotate the refresh token; store it before committing the new
                // access token, so a vault failure leaves the old state intact.
                var newRefresh = j.Str("refresh_token");
                if (!string.IsNullOrEmpty(newRefresh) && newRefresh != refresh) SaveRefreshToken(newRefresh);
                _accessToken = access;
                _accessExpiry = DateTimeOffset.UtcNow.AddSeconds(Num(j, "expires_in", 3600));
                return _accessToken;
            }
            finally { _lock.Release(); }
        }

        // ---------------------------------------------------------------- library

        private const string MusicOnlyKey = "liked_music_only";
        private const string MusicCategory = "10";   // YouTube's id for the Music category
        private const int MaxLikedPages = 20;        // 1000 likes, for lists that are mostly videos

        /// <summary>Leave likes that are not music out of the liked songs. On by default.</summary>
        public static bool LikedMusicOnly
        {
            get { return !(ApplicationData.Current.LocalSettings.Values[MusicOnlyKey] is bool b) || b; }
            set { ApplicationData.Current.LocalSettings.Values[MusicOnlyKey] = value; }
        }

        /// <summary>The newest likes. The category is picked by the uploader, so the odd one is wrong.</summary>
        public static async Task<List<Track>> LikedSongsAsync(int max = 200)
        {
            var list = new List<Track>();
            bool musicOnly = LikedMusicOnly;
            string page = null;
            int pages = 0;
            do
            {
                // Some of a page is dropped when filtering, so ask for full pages then.
                var url = Api + "videos?part=snippet,contentDetails&myRating=like&maxResults="
                          + PageSize(musicOnly ? 50 : max - list.Count) + PageParam(page);
                var j = await ApiAsync(HttpMethod.Get, url);
                foreach (var v in j.Arr("items"))
                {
                    if (list.Count >= max) break;
                    var id = v.Str("id");
                    if (string.IsNullOrEmpty(id)) continue;
                    if (musicOnly && v.Str("snippet", "categoryId") != MusicCategory) continue;
                    list.Add(new Track
                    {
                        VideoId = id,
                        Title = v.Str("snippet", "title"),
                        Artist = StripTopic(v.Str("snippet", "channelTitle")),
                        ThumbUrl = Thumb(v.At("snippet")),
                        Duration = ParseDuration(v.Str("contentDetails", "duration")),
                    });
                }
                page = j.Str("nextPageToken");
            } while (page != null && list.Count < max && ++pages < MaxLikedPages);
            return list;
        }

        public static async Task<List<Item>> MyPlaylistsAsync()
        {
            var list = new List<Item>();
            string page = null;
            do
            {
                var url = Api + "playlists?part=snippet,contentDetails&mine=true&maxResults=50" + PageParam(page);
                var j = await ApiAsync(HttpMethod.Get, url);
                foreach (var p in j.Arr("items"))
                {
                    var id = p.Str("id");
                    if (string.IsNullOrEmpty(id)) continue;
                    int count = Num(p.Obj("contentDetails"), "itemCount", 0);
                    list.Add(new Item
                    {
                        Kind = ItemKind.Playlist,
                        Id = id,
                        Title = p.Str("snippet", "title"),
                        Subtitle = count == 1 ? "1 song" : count + " songs",
                        ThumbUrl = Thumb(p.At("snippet")),
                    });
                }
                page = j.Str("nextPageToken");
            } while (page != null && list.Count < 1000); // hard stop against runaway paging
            return list;
        }

        public static async Task<Collection> PlaylistAsync(string playlistId, int max = 200)
        {
            if (string.IsNullOrEmpty(playlistId)) throw new ArgumentNullException(nameof(playlistId));
            var col = new Collection { Id = playlistId };

            var head = await ApiAsync(HttpMethod.Get,
                Api + "playlists?part=snippet&id=" + Uri.EscapeDataString(playlistId));
            var hs = head.At("items", 0, "snippet");
            if (hs != null)
            {
                col.Title = hs.Str("title");
                col.Subtitle = hs.Str("channelTitle");
                col.ThumbUrl = Thumb(hs);
            }

            string page = null;
            do
            {
                var url = Api + "playlistItems?part=snippet,contentDetails&playlistId="
                          + Uri.EscapeDataString(playlistId)
                          + "&maxResults=" + PageSize(max - col.Tracks.Count) + PageParam(page);
                var j = await ApiAsync(HttpMethod.Get, url);
                foreach (var it in j.Arr("items"))
                {
                    if (col.Tracks.Count >= max) break;
                    var title = it.Str("snippet", "title");
                    if (title == "Deleted video" || title == "Private video") continue;
                    var vid = it.Str("contentDetails", "videoId") ?? it.Str("snippet", "resourceId", "videoId");
                    if (string.IsNullOrEmpty(vid)) continue;
                    col.Tracks.Add(new Track
                    {
                        VideoId = vid,
                        Title = title,
                        Artist = StripTopic(it.Str("snippet", "videoOwnerChannelTitle")),
                        ThumbUrl = Thumb(it.At("snippet")),
                        Duration = 0, // playlistItems carries no duration
                    });
                }
                page = j.Str("nextPageToken");
            } while (page != null && col.Tracks.Count < max);

            if (col.Title == null) col.Title = "Playlist";
            if (col.ThumbUrl == null && col.Tracks.Count > 0) col.ThumbUrl = col.Tracks[0].ThumbUrl;
            return col;
        }

        /// <summary>rating: "like", "dislike" or "none". Success is HTTP 204 with an empty body.</summary>
        public static async Task RateAsync(string videoId, string rating)
        {
            if (string.IsNullOrEmpty(videoId)) throw new ArgumentNullException(nameof(videoId));
            if (rating != "like" && rating != "dislike" && rating != "none")
                throw new ArgumentException("Rating must be like, dislike or none.", nameof(rating));
            await ApiAsync(HttpMethod.Post, Api + "videos/rate?id=" + Uri.EscapeDataString(videoId)
                                           + "&rating=" + Uri.EscapeDataString(rating),
                () => new HttpStringContent(""));
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>
        /// Data API call with a bearer token. On HTTP 401 the cached access token is dropped
        /// and the call is retried once with a fresh one. bodyFactory makes a new body per
        /// attempt (HTTP content can't be sent twice).
        /// </summary>
        private static async Task<JsonObject> ApiAsync(HttpMethod method, string url, Func<IHttpContent> bodyFactory = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                var token = await AccessTokenAsync();
                var headers = new Dictionary<string, string> { { "Authorization", "Bearer " + token } };
                int status;
                JsonObject j;
                try
                {
                    var r = await Http.SendWithStatusAsync(method, url, bodyFactory?.Invoke(), headers);
                    status = r.Item1;
                    j = r.Item2;
                }
                catch (HttpStatusException e) when (e.StatusCode == 401 && attempt == 0)
                {
                    await DropAccessTokenAsync(token);
                    continue;
                }
                var err = j.At("error");
                if (err == null) return j;
                if (status == 401 && attempt == 0)
                {
                    // Token rejected (e.g. revoked elsewhere): refresh and retry once.
                    await DropAccessTokenAsync(token);
                    continue;
                }
                // Data API errors are {"error": {"code": 403, "message": "..."}}.
                var msg = err.ValueType == JsonValueType.Object ? err.Str("message") : j.Str("error_description");
                throw new Exception(string.IsNullOrEmpty(msg) ? "YouTube request failed." : msg);
            }
        }

        /// <summary>Forgets the access token, unless another call already replaced it.</summary>
        private static async Task DropAccessTokenAsync(string rejected)
        {
            await _lock.WaitAsync();
            try { if (_accessToken == rejected) _accessToken = null; }
            finally { _lock.Release(); }
        }

        /// <summary>OAuth endpoints return {"error": "code", "error_description": "..."}.</summary>
        private static string OAuthError(JsonObject j)
        {
            var e = j.At("error");
            if (e == null) return null;
            if (e.ValueType == JsonValueType.String) return e.GetString();
            return e.Str("status") ?? "error";
        }

        private static void ThrowIfOAuthError(JsonObject j, string fallback)
        {
            var code = OAuthError(j);
            if (code == null) return;
            if (code == "invalid_client") throw new Exception("The client ID or secret is wrong.");
            var desc = j.Str("error_description") ?? j.Str("error", "message");
            throw new Exception(string.IsNullOrEmpty(desc) ? fallback : desc);
        }

        /// <summary>Reads an integer field directly (avoids culture issues of ToString/Parse).</summary>
        private static int Num(JsonObject o, string key, int fallback)
        {
            var v = o?.At(key);
            if (v == null) return fallback;
            if (v.ValueType == JsonValueType.Number) return (int)v.GetNumber();
            int n;
            if (v.ValueType == JsonValueType.String &&
                int.TryParse(v.GetString(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out n))
                return n;
            return fallback;
        }

        private static string PageSize(int remaining) => Math.Max(1, Math.Min(50, remaining)).ToString();

        private static string PageParam(string page) =>
            page == null ? "" : "&pageToken=" + Uri.EscapeDataString(page);

        private static string StripTopic(string s)
        {
            const string suffix = " - Topic";
            if (s != null && s.EndsWith(suffix, StringComparison.Ordinal)) return s.Substring(0, s.Length - suffix.Length);
            return s;
        }

        /// <summary>Best thumbnail from snippet.thumbnails: high, then medium, then default.</summary>
        private static string Thumb(IJsonValue snippet)
        {
            if (snippet == null) return null;
            return snippet.Str("thumbnails", "high", "url")
                   ?? snippet.Str("thumbnails", "medium", "url")
                   ?? snippet.Str("thumbnails", "default", "url");
        }

        /// <summary>Parses ISO-8601 durations such as "PT1H2M3S" or "P1DT5M" into seconds; 0 if invalid.</summary>
        internal static int ParseDuration(string s)
        {
            if (string.IsNullOrEmpty(s) || s[0] != 'P') return 0;
            long total = 0, n = 0;
            bool inTime = false, haveDigits = false;
            for (int i = 1; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '0' && c <= '9') { n = n * 10 + (c - '0'); haveDigits = true; continue; }
                if (c == '.' || c == ',')
                {
                    // Fractional seconds: skip the digits, keep the whole part.
                    while (i + 1 < s.Length && char.IsDigit(s[i + 1])) i++;
                    continue;
                }
                if (c == 'T') { inTime = true; continue; }
                if (!haveDigits) return 0;
                switch (c)
                {
                    case 'W': total += n * 604800; break;
                    case 'D': total += n * 86400; break;
                    case 'H': total += n * 3600; break;
                    case 'M': total += inTime ? n * 60 : n * 2592000; break; // month if before T (rare)
                    case 'S': total += n; break;
                    default: return 0;
                }
                n = 0; haveDigits = false;
            }
            return total > int.MaxValue ? int.MaxValue : (int)total;
        }
    }
}
