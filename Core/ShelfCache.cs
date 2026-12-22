using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;

namespace MetroTunes.Core
{
    /// <summary>
    /// The last home and chart shelves, kept in LocalFolder\shelves.json, so the mixes hub can show
    /// them at once on start-up and refresh from the network behind them.
    /// </summary>
    public static class ShelfCache
    {
        private const string FileName = "shelves.json";

        public sealed class Saved
        {
            public List<Shelf> Home = new List<Shelf>();
            public List<Shelf> Charts = new List<Shelf>();
        }

        public static async Task<Saved> LoadAsync()
        {
            try
            {
                var item = (await ApplicationData.Current.LocalFolder.GetFilesAsync()).FirstOrDefault(f => f.Name == FileName);
                if (item == null) return null;
                JsonObject o;
                if (!JsonObject.TryParse(await FileIO.ReadTextAsync(item), out o)) return null;
                var s = new Saved { Home = Shelves(o, "home"), Charts = Shelves(o, "charts") };
                return s.Home.Count == 0 && s.Charts.Count == 0 ? null : s;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("shelf cache load: " + ex.Message);
                return null;
            }
        }

        public static async Task SaveAsync(List<Shelf> home, List<Shelf> charts)
        {
            try
            {
                var o = new JsonObject();
                o["home"] = ToJson(home);
                o["charts"] = ToJson(charts);
                var f = await ApplicationData.Current.LocalFolder.CreateFileAsync(FileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(f, o.Stringify());
            }
            catch (Exception ex) { Debug.WriteLine("shelf cache save: " + ex.Message); }
        }

        private static JsonArray ToJson(List<Shelf> shelves)
        {
            var arr = new JsonArray();
            if (shelves == null) return arr;
            foreach (var s in shelves)
            {
                if (s == null || s.Items == null || s.Items.Count == 0) continue;
                var so = new JsonObject();
                so["t"] = Str(s.Title);
                var items = new JsonArray();
                foreach (var it in s.Items)
                {
                    if (it == null) continue;
                    var io = new JsonObject();
                    io["k"] = JsonValue.CreateNumberValue((int)it.Kind);
                    io["id"] = Str(it.Id);
                    io["t"] = Str(it.Title);
                    io["s"] = Str(it.Subtitle);
                    io["i"] = Str(it.ThumbUrl);
                    if (it.Track != null) io["tr"] = TrackJson(it.Track);
                    items.Add(io);
                }
                so["items"] = items;
                arr.Add(so);
            }
            return arr;
        }

        private static List<Shelf> Shelves(JsonObject o, string key)
        {
            var list = new List<Shelf>();
            IJsonValue v;
            if (!o.TryGetValue(key, out v) || v.ValueType != JsonValueType.Array) return list;
            foreach (var sv in v.GetArray())
            {
                if (sv.ValueType != JsonValueType.Object) continue;
                var so = sv.GetObject();
                var shelf = new Shelf { Title = so.Str("t") };
                IJsonValue iv;
                if (so.TryGetValue("items", out iv) && iv.ValueType == JsonValueType.Array)
                    foreach (var x in iv.GetArray())
                    {
                        if (x.ValueType != JsonValueType.Object) continue;
                        var io = x.GetObject();
                        var it = new Item
                        {
                            Kind = (ItemKind)(int)io.GetNamedNumber("k", 0),
                            Id = io.Str("id"),
                            Title = io.Str("t"),
                            Subtitle = io.Str("s"),
                            ThumbUrl = io.Str("i"),
                        };
                        IJsonValue tv;
                        if (io.TryGetValue("tr", out tv) && tv.ValueType == JsonValueType.Object) it.Track = ReadTrack(tv.GetObject());
                        if (!string.IsNullOrEmpty(it.Id)) shelf.Items.Add(it);
                    }
                if (shelf.Items.Count > 0) list.Add(shelf);
            }
            return list;
        }

        private static JsonObject TrackJson(Track t)
        {
            var o = new JsonObject();
            o["v"] = Str(t.VideoId);
            o["t"] = Str(t.Title);
            o["a"] = Str(t.Artist);
            o["ai"] = Str(t.ArtistId);
            o["al"] = Str(t.Album);
            o["ali"] = Str(t.AlbumId);
            o["i"] = Str(t.ThumbUrl);
            o["d"] = JsonValue.CreateNumberValue(t.Duration);
            return o;
        }

        private static Track ReadTrack(JsonObject o) => new Track
        {
            VideoId = o.Str("v"),
            Title = o.Str("t"),
            Artist = o.Str("a"),
            ArtistId = NullIfEmpty(o.Str("ai")),
            Album = o.Str("al"),
            AlbumId = NullIfEmpty(o.Str("ali")),
            ThumbUrl = o.Str("i"),
            Duration = (int)o.GetNamedNumber("d", 0),
        };

        private static IJsonValue Str(string s) => JsonValue.CreateStringValue(s ?? "");
        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;
    }
}
