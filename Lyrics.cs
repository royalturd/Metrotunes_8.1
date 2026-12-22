using System;
using System.Collections.Generic;
using MetroTunes.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace MetroTunes
{
    /// <summary>Lyrics over the player's art: the line being sung is big and bold when there are times.</summary>
    public sealed partial class App
    {
        private readonly DispatcherTimer _lyricTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private List<LyricLine> _lines;
        private int _line = -1;
        private string _lyricsFor;   // id of the song whose lyrics are up or being loaded

        private void WireLyrics()
        {
            _lyricTimer.Tick += (s, e) => MarkLyric();
            Get<Button>("LyricsButton").Click += (s, e) => ToggleLyrics();
            ShowLyricsPanel();
        }

        /// <summary>The lyrics are on the player's first page; asked for on another page, they are shown there.</summary>
        private bool LyricsInView { get { return Settings.Flag("lyrics") && Get<FlipView>("PlayerPages").SelectedIndex == 0; } }

        private void ToggleLyrics()
        {
            Settings.Set("lyrics", !LyricsInView);
            Get<FlipView>("PlayerPages").SelectedIndex = 0;
            ShowSwitches();
            ShowLyricsPanel();
            if (Playing != null) LoadLyrics(Playing);
        }

        private void ShowLyricsPanel()
        {
            Show("LyricsPanel", Settings.Flag("lyrics"));
            Get<Image>("BackArt").Opacity = Settings.Flag("lyrics") ? 0.4 : 0.6;   // readable over light covers
            if (!Settings.Flag("lyrics")) _lyricTimer.Stop(); else if (_lines != null) _lyricTimer.Start();
        }

        private async void LoadLyrics(Song song)
        {
            if (!Settings.Flag("lyrics") || _lyricsFor == song.Id) return;
            _lyricsFor = song.Id;
            _lyricTimer.Stop();
            _lines = null;
            _line = -1;
            var panel = Get<StackPanel>("LyricsLines");
            var note = Get<TextBlock>("LyricsNote");
            panel.Children.Clear();
            note.Text = "loading lyrics...";
            Lyrics lyrics = null;
            var failed = false;
            try { lyrics = await Music.LyricsForAsync(song.ToTrack()); }
            catch (Exception ex) { failed = true; Log.Write("lyrics failed: " + ex.Message); }
            if (_lyricsFor != song.Id) return;   // the song changed meanwhile
            if (failed) _lyricsFor = null;       // turning them off and on tries again
            note.Text = lyrics != null ? "" : failed ? "Couldn't load the lyrics." : "No lyrics for this song.";
            if (lyrics == null) return;
            Log.Write("lyrics: " + (lyrics.Lines == null ? "plain" : lyrics.Lines.Count + " timed lines"));
            _lines = lyrics.Lines;
            if (_lines == null) panel.Children.Add(Line(lyrics.Text));
            else foreach (var l in _lines) panel.Children.Add(Line(l.Text));
            if (!string.IsNullOrEmpty(lyrics.Source)) panel.Children.Add(new TextBlock { Text = lyrics.Source, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) });
            Get<ScrollViewer>("LyricsScroll").ChangeView(null, 0, null, true);
            if (_lines != null) { MarkLyric(); _lyricTimer.Start(); }
        }

        private static TextBlock Line(string text) { return new TextBlock { Text = text, FontSize = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) }; }

        private void MarkLyric()
        {
            if (_lines == null || !PlayerShown) return;
            var at = Core.Lyrics.LineAt(_lines, Player.Instance.Position);
            if (at == _line) return;
            var panel = Get<StackPanel>("LyricsLines");
            if (_line >= 0) { var old = (TextBlock)panel.Children[_line]; old.FontSize = 18; old.FontWeight = FontWeights.Normal; old.Foreground = new SolidColorBrush(Windows.UI.Colors.White); }
            _line = at;
            var scroll = Get<ScrollViewer>("LyricsScroll");
            if (at < 0) { scroll.ChangeView(null, 0, null); return; }
            var now = (TextBlock)panel.Children[at];
            now.FontSize = 26; now.FontWeight = FontWeights.Bold; now.Foreground = Accent;
            panel.UpdateLayout();
            var top = now.TransformToVisual(panel).TransformPoint(new Windows.Foundation.Point()).Y;
            scroll.ChangeView(null, Math.Max(0, top - scroll.ActualHeight / 3), null);
        }
    }
}
