using System;
using System.Collections.Generic;
using System.Linq;
using MetroTunes.Core;
using Windows.Media.Playback;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;

namespace MetroTunes
{
    // What the code taken over from the Windows 10 Mobile app (Core, Screensaver.cs) expects around it.

    internal static class ErrorLog
    {
        public static void Append(Exception ex) { Log.Write("ERROR " + ex); }
    }

    /// <summary>What is playing, as App last told it.</summary>
    internal sealed class Player
    {
        public static readonly Player Instance = new Player();

        public Track Current { get; private set; }
        public bool IsPlaying { get; private set; }
        public IEnumerable<Track> Queue { get { return Songs().Take(12).Select(s => s.ToTrack()); } }
        public Func<IEnumerable<Song>> Songs = () => new Song[0];
        public event EventHandler Changed;
        private TimeSpan _at;

        public TimeSpan Position
        {
            get
            {
                if (!IsPlaying) return _at;
                try { return BackgroundMediaPlayer.Current.Position - TimeSpan.FromSeconds(Settings.Number("base")); }
                catch (Exception) { return _at; }   // the audio task went away; App starts it again
            }
        }

        public void Tell(Song song, bool playing, TimeSpan at)
        {
            _at = at;
            var same = Current != null && Current.VideoId == song.Id && IsPlaying == playing;
            if (same) return;
            Current = song.ToTrack();
            IsPlaying = playing;
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    internal static class Recent
    {
        public static IEnumerable<Track> Tracks() { return new Track[0]; }
    }

    internal static class Ui
    {
        public static Uri Img(string url) { Uri u; return Uri.TryCreate(url ?? "", UriKind.Absolute, out u) ? u : null; }
        public static BitmapImage Bitmap(string url, int width)
        {
            var u = Img(url);
            return u == null ? null : new BitmapImage { DecodePixelWidth = Math.Max(1, Math.Min(width, 544)), UriSource = u };
        }
        public static string Upper(string s) { return s == null ? "" : s.ToUpperInvariant(); }
        public static Visibility Show(bool b) { return b ? Visibility.Visible : Visibility.Collapsed; }
        public static string Time(TimeSpan t) { return t.TotalHours >= 1 ? t.ToString("h\\:mm\\:ss") : t.ToString("m\\:ss"); }
    }
}
