using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.UI;
using Windows.UI.Xaml.Media;
using Windows.Web.Http;

namespace MetroTunes
{
    public sealed class Song : INotifyPropertyChanged
    {
        private static readonly Brush White = new SolidColorBrush(Colors.White), Accent = new SolidColorBrush(Color.FromArgb(255, 255, 46, 128));
        private bool _current;

        public string Id { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Length { get; set; }
        public string Thumb { get; set; }
        /// <summary>Place in the queue before shuffling.</summary>
        public int Order { get; set; }

        public string Detail { get { return string.IsNullOrEmpty(Length) ? Artist : Artist + " \u00B7 " + Length; } }
        public string BigThumb { get { return Search.Sized(Thumb, 544); } }
        public Brush TitleBrush { get { return _current ? Accent : White; } }
        public double Marker { get { return _current ? 1 : 0; } }

        public bool Current
        {
            get { return _current; }
            set
            {
                if (_current == value) return;
                _current = value;
                if (PropertyChanged == null) return;
                PropertyChanged(this, new PropertyChangedEventArgs("TitleBrush"));
                PropertyChanged(this, new PropertyChangedEventArgs("Marker"));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id);
            o["title"] = JsonValue.CreateStringValue(Title);
            o["artist"] = JsonValue.CreateStringValue(Artist ?? "");
            o["length"] = JsonValue.CreateStringValue(Length ?? "");
            o["thumb"] = JsonValue.CreateStringValue(Thumb ?? "");
            o["order"] = JsonValue.CreateNumberValue(Order);
            return o;
        }

        public static Song FromJson(JsonObject o)
        {
            return new Song
            {
                Id = o.GetNamedString("id"), Title = o.GetNamedString("title"), Artist = o.GetNamedString("artist"),
                Length = o.GetNamedString("length"), Thumb = o.GetNamedString("thumb"), Order = (int)o.GetNamedNumber("order")
            };
        }

        public Song Copy(int order) { return new Song { Id = Id, Title = Title, Artist = Artist, Length = Length, Thumb = Thumb, Order = order }; }
    }

    /// <summary>YouTube Music's song search.</summary>
    internal static class Search
    {
        private static readonly HttpClient Http = new HttpClient();

        public static async Task<List<Song>> SongsAsync(string query)
        {
            var body = "{\"context\":{\"client\":{\"clientName\":\"WEB_REMIX\",\"clientVersion\":\"1.20260707.12.00\",\"hl\":\"en\",\"gl\":\"US\"}},\"params\":\"EgWKAQIIAWoMEA4QChADEAQQCRAF\",\"query\":"
                + JsonValue.CreateStringValue(query).Stringify() + "}";
            using (var req = new HttpRequestMessage(HttpMethod.Post, new Uri("https://music.youtube.com/youtubei/v1/search?prettyPrint=false")))
            {
                req.Content = new HttpStringContent(body, Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                req.Headers.TryAppendWithoutValidation("Origin", "https://music.youtube.com");
                req.Headers.TryAppendWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:140.0) Gecko/20100101 Firefox/140.0");
                using (var res = await Http.SendRequestAsync(req))
                {
                    if (!res.IsSuccessStatusCode) throw new Exception("HTTP " + (int)res.StatusCode);
                    var text = await res.Content.ReadAsStringAsync();
                    return await Task.Run(() => Parse(JsonObject.Parse(text)));
                }
            }
        }

        private static List<Song> Parse(JsonObject reply)
        {
            var songs = new List<Song>();
            Find(reply, songs);
            return songs;
        }

        /// <summary>Song rows wherever they are in the reply, so a moved shelf does not break the search.</summary>
        private static void Find(IJsonValue v, List<Song> songs)
        {
            if (v.ValueType == JsonValueType.Array) { foreach (var x in v.GetArray()) Find(x, songs); return; }
            if (v.ValueType != JsonValueType.Object) return;
            foreach (var pair in v.GetObject())
            {
                if (pair.Key != "musicResponsiveListItemRenderer") { Find(pair.Value, songs); continue; }
                try
                {
                    var s = Row(pair.Value.GetObject());
                    if (s != null && songs.All(o => o.Id != s.Id)) songs.Add(s);
                }
                catch (Exception) { }   // a row of another kind
            }
        }

        private static Song Row(JsonObject r)
        {
            if (!r.ContainsKey("playlistItemData")) return null;
            var flex = r.GetNamedArray("flexColumns");
            var meta = Runs(flex, 1);   // artist (& artist) · album · 3:47
            var artist = "";
            foreach (var t in meta) { if (t.Trim() == "\u2022" || t.Trim() == "\u00B7") break; artist += t; }
            var thumbs = r.GetNamedObject("thumbnail").GetNamedObject("musicThumbnailRenderer").GetNamedObject("thumbnail").GetNamedArray("thumbnails");
            return new Song
            {
                Id = r.GetNamedObject("playlistItemData").GetNamedString("videoId"),
                Title = string.Concat(Runs(flex, 0)),
                Artist = artist,
                Length = meta.LastOrDefault(t => Regex.IsMatch(t, "^[0-9:]*:[0-9]{2}$")) ?? "",
                Thumb = Sized(thumbs.GetObjectAt((uint)thumbs.Count - 1).GetNamedString("url"), 120)
            };
        }

        private static List<string> Runs(JsonArray flex, int column)
        {
            return flex.GetObjectAt((uint)column).GetNamedObject("musicResponsiveListItemFlexColumnRenderer").GetNamedObject("text")
                .GetNamedArray("runs").Select(x => x.GetObject().GetNamedString("text")).ToList();
        }

        public static string Sized(string url, int size)
        {
            return url == null ? null : Regex.Replace(url, "=w[0-9]+-h[0-9]+.*$", "=w" + size + "-h" + size + "-l90-rj");
        }
    }
}
