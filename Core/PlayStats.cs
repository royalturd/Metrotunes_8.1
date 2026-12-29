using System;
using System.Collections.Generic;

namespace MetroTunes.Core
{
    /// <summary>How often and how long a song was played in a year.</summary>
    public sealed class SongPlays
    {
        public Track Track;
        public int Plays;
        public double Seconds;
    }

    /// <summary>An artist, with the plays of all their songs.</summary>
    public sealed class ArtistPlays
    {
        public string Name;
        public string Id;           // page id, may be null
        public Track Cover;         // their most played song, for its cover
        public int Plays;
        public double Seconds;
    }

    /// <summary>The numbers of a year, from its songs.</summary>
    public sealed class YearStats
    {
        public int Plays { get; private set; }
        public double Seconds { get; private set; }
        /// <summary>Most plays first.</summary>
        public List<SongPlays> Songs { get; private set; }
        /// <summary>Longest heard first.</summary>
        public List<ArtistPlays> Artists { get; private set; }

        public YearStats(IEnumerable<SongPlays> songs)
        {
            Songs = new List<SongPlays>(songs);
            Songs.Sort((a, b) => a.Plays != b.Plays ? b.Plays.CompareTo(a.Plays)
                : a.Seconds != b.Seconds ? b.Seconds.CompareTo(a.Seconds)
                : string.CompareOrdinal(a.Track.VideoId, b.Track.VideoId));

            var byId = new Dictionary<string, ArtistPlays>();
            var byName = new Dictionary<string, ArtistPlays>(StringComparer.OrdinalIgnoreCase);
            Artists = new List<ArtistPlays>();
            foreach (var s in Songs)
            {
                Plays += s.Plays;
                Seconds += s.Seconds;
                var id = s.Track.ArtistId;
                var name = (s.Track.Artist ?? "").Trim();
                if (string.IsNullOrEmpty(id) || name.Length == 0) continue;
                ArtistPlays a;
                if (!byId.TryGetValue(id, out a)) Artists.Add(byId[id] = a = new ArtistPlays { Id = id, Name = name });
                // The name can list several artists. The shortest one is closest to this artist alone.
                else if (name.Length < a.Name.Length) a.Name = name;
                Add(a, s);
            }
            foreach (var a in Artists) byName[a.Name] = a;
            // Songs without an artist id go with the artist of the same name.
            foreach (var s in Songs)
            {
                var name = (s.Track.Artist ?? "").Trim();
                if (!string.IsNullOrEmpty(s.Track.ArtistId) || name.Length == 0) continue;
                ArtistPlays a;
                int cut = name.IndexOf(", ", StringComparison.Ordinal);
                if (!byName.TryGetValue(name, out a) && !(cut > 0 && byName.TryGetValue(name.Substring(0, cut), out a)))
                    Artists.Add(byName[name] = a = new ArtistPlays { Name = name });
                Add(a, s);
            }
            Artists.Sort((x, y) => x.Seconds != y.Seconds ? y.Seconds.CompareTo(x.Seconds) : string.CompareOrdinal(x.Name, y.Name));
        }

        // Most played songs come first, so use the first one.
        private static void Add(ArtistPlays a, SongPlays s)
        {
            a.Plays += s.Plays;
            a.Seconds += s.Seconds;
            if (a.Cover == null) a.Cover = s.Track;
        }
    }
}
