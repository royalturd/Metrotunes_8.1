using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;

namespace MetroTunes.Audio
{
    /// <summary>
    /// Measures how long a song was really heard, without pauses and skipped parts, for "your year in music".
    /// It counts as played after 30 seconds, or half of a shorter song. Runs in the audio task, which also
    /// plays while the app is closed, and adds a line to a file that the app reads (PlayHistory.cs).
    /// </summary>
    internal sealed class Listen
    {
        internal sealed class Heard
        {
            public string Id, Title, Artist, ArtistId, Thumb;
            public double Length;
        }

        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private readonly object _gate = new object();
        private static readonly SemaphoreSlim File = new SemaphoreSlim(1, 1);
        private Heard _song;            // a new object for each play
        private double _since = -1;     // when it last started playing, or -1
        private double _heard, _savedSeconds;
        private int _savedPlays;
        private long _from = Settings.Long("history_from");

        /// <summary>The player started, stopped or changed songs. Done when the line is written.</summary>
        public Task Update(Heard song, bool playing)
        {
            string line = null;
            lock (_gate)
            {
                Look();
                var now = _watch.Elapsed.TotalSeconds;
                if (_since >= 0) _heard += Math.Max(0, now - _since);
                _since = -1;
                if (song != _song)
                {
                    line = Take();
                    _song = song;
                    _heard = _savedSeconds = 0;
                    _savedPlays = 0;
                }
                else if (!playing) line = Take();
                if (playing && song != null) _since = now;
            }
            return line == null || Settings.Flag("no_history") ? Task.FromResult(0) : SaveAsync(line);
        }

        /// <summary>Forgets what was heard before the history was cleared or its switch turned.</summary>
        public void Look()
        {
            lock (_gate)
            {
                var from = Settings.Long("history_from");
                if (from == _from) return;
                _from = from;
                if (_since >= 0) _since = _watch.Elapsed.TotalSeconds;
                _heard = _savedSeconds = 0;
                _savedPlays = 0;
            }
        }

        private string Take()
        {
            if (_song == null) return null;
            var length = _song.Length;
            if (_heard < (length > 0 ? Math.Min(30, length / 2) : 30)) return null;
            // Started over: every full length counts as another play.
            var plays = length > 0 ? Math.Max(1, (int)Math.Round(_heard / length)) : 1;
            int more = Math.Max(0, plays - _savedPlays);
            var seconds = _heard - _savedSeconds;
            _savedPlays = Math.Max(plays, _savedPlays);
            _savedSeconds = _heard;
            if (more == 0 && seconds < 0.5) return null;
            var o = new JsonObject();
            o["day"] = JsonValue.CreateStringValue(DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            o["v"] = JsonValue.CreateStringValue(_song.Id);
            o["t"] = JsonValue.CreateStringValue(_song.Title ?? "");
            o["a"] = JsonValue.CreateStringValue(_song.Artist ?? "");
            o["c"] = JsonValue.CreateStringValue(_song.ArtistId ?? "");
            o["i"] = JsonValue.CreateStringValue(_song.Thumb ?? "");
            o["d"] = JsonValue.CreateNumberValue(length);
            o["n"] = JsonValue.CreateNumberValue(more);
            o["s"] = JsonValue.CreateNumberValue(seconds);
            return o.Stringify();
        }

        private static async Task SaveAsync(string line)
        {
            await File.WaitAsync();
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        // The app may move the file away at this moment: then a new one is made.
                        var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(Settings.PlaysFile, CreationCollisionOption.OpenIfExists);
                        await FileIO.AppendTextAsync(file, line + "\n");
                        return;
                    }
                    catch (Exception ex) { if (attempt == 4) { Log.Write("play not saved: " + ex.Message); return; } }
                    await Task.Delay(150);
                }
            }
            finally { File.Release(); }
        }
    }
}
