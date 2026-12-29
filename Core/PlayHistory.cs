using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;

namespace MetroTunes.Core
{
    /// <summary>
    /// What was played, for "your year in music". The audio task writes a line for each play (Listen.cs),
    /// also while the app is closed; here those lines are added to one file per year (plays_2026.json) with
    /// plays and seconds per song. It never leaves the phone.
    /// </summary>
    internal static class PlayHistory
    {
        private const string FilePrefix = "plays_", FileSuffix = ".json", TakenPrefix = "plays-taken-";

        /// <summary>One year's songs, and the day counting began.</summary>
        internal sealed class Year
        {
            public int Number;
            public DateTime Since;
            public string Taken = "";   // the last lines added, so a crash can't make them count twice
            public readonly Dictionary<string, SongPlays> Songs = new Dictionary<string, SongPlays>();
        }

        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

        /// <summary>The "save what i play" setting. On by default.</summary>
        public static bool Enabled
        {
            get { return !Settings.Flag("no_history"); }
            set
            {
                Settings.Set("no_history", !value);
                Settings.Set("history_from", DateTime.UtcNow.Ticks);   // only what is heard from now on
            }
        }

        /// <summary>A saved year with the newest plays added, or null when nothing was played.</summary>
        public static async Task<Year> LoadAsync(int year)
        {
            await Gate.WaitAsync();
            try
            {
                await AddNewAsync();
                return await ReadAsync(year);
            }
            finally { Gate.Release(); }
        }

        /// <summary>The years with a history, newest first.</summary>
        public static async Task<List<int>> YearsAsync()
        {
            var years = new List<int>();
            foreach (var f in await ApplicationData.Current.LocalFolder.GetFilesAsync())
            {
                int y;
                if (f.Name.StartsWith(FilePrefix, StringComparison.Ordinal) && f.Name.EndsWith(FileSuffix, StringComparison.Ordinal)
                    && int.TryParse(f.Name.Substring(FilePrefix.Length, f.Name.Length - FilePrefix.Length - FileSuffix.Length), out y)) years.Add(y);
            }
            years.Sort((a, b) => b.CompareTo(a));
            return years;
        }

        /// <summary>Deletes the history of every year.</summary>
        public static async Task ClearAsync()
        {
            Settings.Set("history_from", DateTime.UtcNow.Ticks);
            await Gate.WaitAsync();
            try
            {
                foreach (var f in await ApplicationData.Current.LocalFolder.GetFilesAsync())
                    if (f.Name.StartsWith(FilePrefix, StringComparison.Ordinal) || f.Name.StartsWith(TakenPrefix, StringComparison.Ordinal) || f.Name == Settings.PlaysFile)
                        await f.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            finally { Gate.Release(); }
        }

        // ---------------------------------------------------------------- the task's lines

        /// <summary>Moves the task's lines aside, so it starts a new file, and adds them to their years.</summary>
        private static async Task AddNewAsync()
        {
            var files = await ApplicationData.Current.LocalFolder.GetFilesAsync();
            var taken = files.Where(f => f.Name.StartsWith(TakenPrefix, StringComparison.Ordinal)).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
            var fresh = files.FirstOrDefault(f => f.Name == Settings.PlaysFile);
            if (fresh != null)
            {
                try { await fresh.RenameAsync(TakenPrefix + DateTime.UtcNow.Ticks.ToString("D19"), NameCollisionOption.GenerateUniqueName); taken.Add(fresh); }
                catch (Exception ex) { Log.Write("play history: the task is writing, later: " + ex.Message); }
            }
            foreach (var file in taken)
            {
                var plays = new List<JsonObject>();
                foreach (var line in await FileIO.ReadLinesAsync(file))
                {
                    JsonObject o;
                    if (JsonObject.TryParse(line, out o) && !string.IsNullOrEmpty(o.Str("v"))) plays.Add(o);
                }
                foreach (var group in plays.GroupBy(p => Day(p.Str("day")).Year))
                {
                    var year = await ReadAsync(group.Key) ?? new Year { Number = group.Key, Since = group.Min(p => Day(p.Str("day"))) };
                    if (year.Taken == file.Name) continue;
                    foreach (var p in group) Add(year, p);
                    year.Taken = file.Name;
                    await WriteAsync(year);
                }
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
        }

        private static DateTime Day(string text)
        {
            DateTime day;
            return DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) ? day : DateTime.Now.Date;
        }

        private static void Add(Year year, JsonObject o)
        {
            var id = o.Str("v");
            var track = ToTrack(id, o);
            SongPlays s;
            if (!year.Songs.TryGetValue(id, out s)) year.Songs[id] = s = new SongPlays { Track = track };
            else
            {
                // Keep details from earlier plays that this one doesn't have.
                if (string.IsNullOrEmpty(s.Track.ArtistId)) s.Track.ArtistId = track.ArtistId;
                if (string.IsNullOrEmpty(s.Track.ThumbUrl)) s.Track.ThumbUrl = track.ThumbUrl;
            }
            s.Plays += (int)o.Num(0, "n");
            s.Seconds += o.Num(0, "s");
        }

        private static Track ToTrack(string id, JsonObject o)
        {
            return new Track { VideoId = id, Title = o.Str("t"), Artist = o.Str("a"), ArtistId = o.Str("c"), ThumbUrl = o.Str("i"), Duration = (int)o.Num(0, "d") };
        }

        // ---------------------------------------------------------------- file

        private static async Task<Year> ReadAsync(int year)
        {
            var name = FilePrefix + year + FileSuffix;
            var file = (await ApplicationData.Current.LocalFolder.GetFilesAsync()).FirstOrDefault(f => f.Name == name);
            if (file == null) return null;
            JsonObject o;
            if (!JsonObject.TryParse(await FileIO.ReadTextAsync(file), out o))
            {
                // Broken file: move it aside, don't overwrite the only copy.
                await file.RenameAsync(FilePrefix + year + ".broken", NameCollisionOption.GenerateUniqueName);
                Log.Write("ERROR play history: the file of " + year + " can't be read, starting a new one");
                return null;
            }
            var y = new Year { Number = year, Taken = o.Str("taken") ?? "" };
            DateTime since;
            y.Since = DateTime.TryParseExact(o.Str("since"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out since)
                ? since : new DateTime(year, 1, 1);
            foreach (var s in o.Arr("songs"))
            {
                var id = s.Str("v");
                if (string.IsNullOrEmpty(id)) continue;
                y.Songs[id] = new SongPlays { Track = ToTrack(id, s.GetObject()), Plays = (int)s.Num(0, "n"), Seconds = s.Num(0, "s") };
            }
            return y;
        }

        /// <summary>Writes a new file, then swaps it in, so a crash can't leave half a file.</summary>
        private static async Task WriteAsync(Year y)
        {
            var songs = new JsonArray();
            foreach (var p in y.Songs.Values)
            {
                var t = p.Track;
                var s = new JsonObject();
                s["v"] = JsonValue.CreateStringValue(t.VideoId);
                s["t"] = JsonValue.CreateStringValue(t.Title ?? "");
                s["a"] = JsonValue.CreateStringValue(t.Artist ?? "");
                if (!string.IsNullOrEmpty(t.ArtistId)) s["c"] = JsonValue.CreateStringValue(t.ArtistId);
                if (!string.IsNullOrEmpty(t.ThumbUrl)) s["i"] = JsonValue.CreateStringValue(t.ThumbUrl);
                if (t.Duration > 0) s["d"] = JsonValue.CreateNumberValue(t.Duration);
                s["n"] = JsonValue.CreateNumberValue(p.Plays);
                s["s"] = JsonValue.CreateNumberValue(Math.Round(p.Seconds));
                songs.Add(s);
            }
            var o = new JsonObject();
            o["since"] = JsonValue.CreateStringValue(y.Since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            o["taken"] = JsonValue.CreateStringValue(y.Taken);
            o["songs"] = songs;
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("plays.new", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, o.Stringify());
            await file.RenameAsync(FilePrefix + y.Number + FileSuffix, NameCollisionOption.ReplaceExisting);
        }
    }
}
