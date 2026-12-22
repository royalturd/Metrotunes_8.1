using System;
using System.Collections.Generic;

namespace MetroTunes.Core
{
    /// <summary>A playable song. VideoId is the 11-character YouTube id.</summary>
    public sealed class Track
    {
        public string VideoId { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }      // display text, "A, B" for several
        public string ArtistId { get; set; }    // browseId (UC...) of the first artist, may be null
        public string Album { get; set; }
        public string AlbumId { get; set; }     // browseId (MPRE...), may be null
        public string ThumbUrl { get; set; }    // square art, ~226px or larger, may be null
        public int Duration { get; set; }       // seconds, 0 if unknown
        /// <summary>Phone songs (VideoId "local:path"): the YouTube Music song they matched, for lyrics and radio.</summary>
        public string MatchId { get; set; }

        public string DurationText =>
            Duration <= 0 ? "" : (Duration / 60) + ":" + (Duration % 60).ToString("00");
    }

    public enum ItemKind { Song, Album, Artist, Playlist }

    /// <summary>A tile in a shelf or a search result.</summary>
    public sealed class Item
    {
        public ItemKind Kind { get; set; }
        /// <summary>Song: videoId. Album/Artist: browseId. Playlist: playlistId without "VL".</summary>
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string ThumbUrl { get; set; }
        /// <summary>Set when Kind == Song, so it can be played without another request.</summary>
        public Track Track { get; set; }
    }

    /// <summary>A titled row of items (home page, artist page sections).</summary>
    public sealed class Shelf
    {
        public string Title { get; set; }
        public List<Item> Items { get; set; } = new List<Item>();
    }

    /// <summary>An album or playlist with its tracks.</summary>
    public sealed class Collection
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }    // "Album • Artist • 2013" or owner
        public string ThumbUrl { get; set; }
        public List<Track> Tracks { get; set; } = new List<Track>();
    }

    public sealed class ArtistInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ThumbUrl { get; set; }
        public List<Track> TopSongs { get; set; } = new List<Track>();
        /// <summary>Albums, Singles, Fans might also like, etc.</summary>
        public List<Shelf> Shelves { get; set; } = new List<Shelf>();
    }

    public enum SearchFilter { All, Songs, Albums, Artists, Playlists }

    /// <summary>One line of timed lyrics.</summary>
    public sealed class LyricLine
    {
        public TimeSpan Start { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Lyrics and their credit line, e.g. "Source: LyricFind".</summary>
    public sealed class Lyrics
    {
        public string Text { get; set; }
        /// <summary>The same lyrics line by line with their start times, in order; null when there are none.</summary>
        public List<LyricLine> Lines { get; set; }

        /// <summary>The line being sung at pos, or -1 before the first.</summary>
        public static int LineAt(List<LyricLine> lines, TimeSpan pos)
        {
            pos += TimeSpan.FromMilliseconds(150);   // about half a tick of the callers' timers, plus drawing
            int i = -1;
            while (i + 1 < lines.Count && lines[i + 1].Start <= pos) i++;
            return i;
        }
        public string Source { get; set; }
    }

    /// <summary>Google OAuth device-code ("enter this code on a TV") sign-in.</summary>
    public sealed class DeviceCode
    {
        public string UserCode { get; set; }
        public string DeviceCodeValue { get; set; }
        public string VerificationUrl { get; set; }
        public int Interval { get; set; }
        public int ExpiresIn { get; set; }
    }
}
