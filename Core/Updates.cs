using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Web.Http;

namespace MetroTunes.Core
{
    /// <summary>A MetroTunes release on GitHub.</summary>
    public sealed class Release
    {
        public Version Version;
        public string PageUrl;
        public DateTimeOffset? Date;
        /// <summary>The "What's new" list as plain text.</summary>
        public readonly List<string> Changes = new List<string>();

        public string Name => Version.ToString(3);
        public bool IsNewer => Version > Updates.Installed;
    }

    /// <summary>
    /// Looks for a new version on GitHub, at most once a day. The user installs it: Windows Phone 8.1 doesn't
    /// let an app do that, or save files where another app finds them.
    /// </summary>
    public static class Updates
    {
        private const string LatestUrl = "https://api.github.com/repos/royalturd/Metrotunes_8.1/releases/latest";
        private const string EnabledKey = "updates_on", CheckedKey = "updates_checked", SkipKey = "updates_skip",
                             HiddenKey = "updates_hidden";
        private const string CacheFile = "release.json";
        private static readonly TimeSpan Every = TimeSpan.FromDays(1), RetryAfter = TimeSpan.FromHours(1);
        private static DateTimeOffset _tried;

        private static IDictionary<string, object> Values => ApplicationData.Current.LocalSettings.Values;

        /// <summary>This app's version, without the last number (only test builds use it).</summary>
        public static Version Installed
        {
            get
            {
                var v = Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build);
            }
        }

        /// <summary>Look for updates and show a note on home. On by default.</summary>
        public static bool Enabled
        {
            get { return !(Read(EnabledKey) is bool b) || b; }
            set { Values[EnabledKey] = value; }
        }

        /// <summary>Hide notes about this version. A newer one shows again.</summary>
        public static void Skip(Release r) => Values[SkipKey] = r.Name;

        /// <summary>No note until the next daily check.</summary>
        public static void Hide() => Values[HiddenKey] = true;

        /// <summary>
        /// The release to show on home, or null. Asks GitHub once a day and says nothing if it can't be
        /// reached.
        /// </summary>
        public static async Task<Release> PendingAsync()
        {
            if (!Enabled) return null;
            Release r = null;
            var now = DateTimeOffset.UtcNow;
            // Abs: still works if the clock was set back.
            bool due = !(Read(CheckedKey) is DateTimeOffset at) || (now - at).Duration() >= Every;
            if (due && (now - _tried).Duration() >= RetryAfter)
            {
                _tried = now;
                try { r = await CheckAsync(); }
                catch (Exception e) { Log.Write("updates failed: " + e.Message); }
            }
            if (r == null) r = await CachedAsync();
            if (r == null || !r.IsNewer || Read(HiddenKey) != null || r.Name == Read(SkipKey) as string) return null;
            return r;
        }

        /// <summary>Asks GitHub now. Throws when it can't be reached.</summary>
        public static async Task<Release> CheckAsync()
        {
            JsonObject j;
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                j = await Http.SendAsync(HttpMethod.Get, LatestUrl, null,
                    new Dictionary<string, string> { { "User-Agent", "MetroTunes/" + Installed.ToString(3) } }, cts.Token);
            var r = Parse(j);
            if (r == null) throw new FormatException("the latest release has no version number");
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(CacheFile, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, j.Stringify());
            Values[CheckedKey] = DateTimeOffset.UtcNow;
            Values.Remove(HiddenKey);
            return r;
        }

        private static async Task<Release> CachedAsync()
        {
            try
            {
                if (Read(CheckedKey) == null) return null;
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync(CacheFile);
                return JsonObject.TryParse(await FileIO.ReadTextAsync(file), out var j) ? Parse(j) : null;
            }
            catch (Exception e) { Log.Write("updates failed: " + e.Message); return null; }
        }

        private static object Read(string key) => Values.TryGetValue(key, out var v) ? v : null;

        private static Release Parse(JsonObject j)
        {
            if (!Version.TryParse((j.Str("tag_name") ?? "").TrimStart('v', 'V'), out var v)) return null;
            var r = new Release
            {
                Version = new Version(v.Major, v.Minor, Math.Max(0, v.Build)),
                PageUrl = j.Str("html_url"),
            };
            if (DateTimeOffset.TryParse(j.Str("published_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) r.Date = d;
            r.Changes.AddRange(ChangesIn(j.Str("body")));
            return r;
        }

        /// <summary>The list under "What's new", without Markdown marks.</summary>
        private static List<string> ChangesIn(string body)
        {
            var list = new List<string>();
            bool inside = false, open = false;
            foreach (var raw in (body ?? "").Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("## "))
                {
                    if (inside) break;
                    inside = line.Replace('\u2019', '\'').IndexOf("what's new", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                else if (!inside) continue;
                else if (line.StartsWith("- ") || line.StartsWith("* "))
                {
                    list.Add(Plain(line.Substring(2)));
                    open = true;
                }
                else if (line.Length == 0 || line.StartsWith("#")) open = false;
                else if (open) list[list.Count - 1] += " " + Plain(line);   // a wrapped item
            }
            return list;
        }

        private static string Plain(string s) =>
            Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1").Replace("**", "").Replace("`", "").Trim();
    }
}
