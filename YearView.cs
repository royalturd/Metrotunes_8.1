using System;
using System.Collections.Generic;
using System.ComponentModel;
using MetroTunes.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace MetroTunes
{
    /// <summary>One line of the artists or songs of a year.</summary>
    public sealed class YearRow : INotifyPropertyChanged
    {
        private readonly Song _cover;

        public string Rank { get; private set; }
        public string Title { get; private set; }
        public string Detail { get; private set; }
        public string Count { get; private set; }
        public object Picture { get { return _cover.Picture; } }
        internal int Index { get; private set; }
        public event PropertyChangedEventHandler PropertyChanged;

        internal YearRow(int index, string title, string detail, string count, Song cover)
        {
            Index = index; Rank = (index + 1).ToString(); Title = title ?? ""; Detail = detail ?? ""; Count = count; _cover = cover;
            if (cover.IsLocal) cover.PropertyChanged += (s, e) => { if (e.PropertyName == "Picture" && PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Picture")); };
        }
    }

    /// <summary>Your year in music.</summary>
    public sealed partial class App
    {
        private const int YearRows = 100;

        private async void OpenYear(int year)
        {
            var page = NewPage("Year");
            ((TextBlock)page.FindName("YearTitle")).Text = "your " + year;
            Open(page);
            PlayHistory.Year data = null;
            var years = new List<int>();
            try
            {
                data = await PlayHistory.LoadAsync(year);
                years = await PlayHistory.YearsAsync();
            }
            catch (Exception ex) { ErrorLog.Append(ex); }
            FillYear(page, year, data, years);
        }

        private void FillYear(FrameworkElement page, int year, PlayHistory.Year data, List<int> years)
        {
            Func<string, TextBlock> text = name => (TextBlock)page.FindName(name);
            Action<string, bool> show = (name, on) => ((FrameworkElement)page.FindName(name)).Visibility = Ui.Show(on);
            Action<string, double, string> number = (name, n, what) => { text(name + "Text").Text = n.ToString("N0"); text(name + "Label").Text = n == 1 ? what : what + "s"; };
            var stats = new YearStats(data == null ? new List<SongPlays>() : new List<SongPlays>(data.Songs.Values));
            var any = stats.Songs.Count > 0;
            show("Numbers", true); show("Highlights", any); show("PlayAll", any);
            show("EmptyText", !any); show("ArtistsEmpty", !any); show("SongsEmpty", !any);
            text("EmptyText").Text = PlayHistory.Enabled
                ? "play some music and it adds up here. a song counts after 30 seconds, and is saved when it stops or changes."
                : "saving what you play is turned off in settings.";

            var minutes = Math.Floor(stats.Seconds / 60);
            text("MinutesText").Text = minutes.ToString("N0");
            text("MinutesLabel").Text = minutes == 1 ? "minute of music" : "minutes of music";
            number("Songs", stats.Songs.Count, "song");
            number("Artists", stats.Artists.Count, "artist");
            number("Plays", stats.Plays, "play");

            var songs = new List<Song>();
            List<YearRow> songRows = new List<YearRow>(), artistRows = new List<YearRow>();
            for (var i = 0; i < stats.Songs.Count && i < YearRows; i++)
            {
                var s = stats.Songs[i];
                songs.Add(Song.From(s.Track));
                songRows.Add(new YearRow(i, s.Track.Title, s.Track.Artist, Many(s.Plays, "play"), songs[i]));
            }
            for (var i = 0; i < stats.Artists.Count && i < YearRows; i++)
            {
                var a = stats.Artists[i];
                artistRows.Add(new YearRow(i, a.Name, Many(a.Plays, "play"), Math.Floor(a.Seconds / 60).ToString("N0") + " min", Song.From(a.Cover)));
            }
            var songList = (ListView)page.FindName("SongList");
            songList.ItemsSource = songRows;
            songList.ItemClick += (s, e) => PlayList(songs, songs[((YearRow)e.ClickedItem).Index]);
            ((Button)page.FindName("PlayAll")).Click += (s, e) => PlayList(songs, songs[0]);
            Action<int> artist = i => OpenArtistOf(new Song { Artist = stats.Artists[i].Name, ArtistId = stats.Artists[i].Id });
            var artistList = (ListView)page.FindName("ArtistList");
            artistList.ItemsSource = artistRows;
            artistList.ItemClick += (s, e) => artist(((YearRow)e.ClickedItem).Index);

            if (any)
            {
                show("TopArtist", stats.Artists.Count > 0);
                if (stats.Artists.Count > 0)
                {
                    var a = stats.Artists[0];
                    text("ArtistName").Text = a.Name.ToLowerInvariant();
                    text("ArtistInfo").Text = Many(Math.Floor(a.Seconds / 60), "minute");
                    ShowTile((Image)page.FindName("ArtistArt"), Song.From(a.Cover));
                    ((Button)page.FindName("ArtistButton")).Click += (s, e) => artist(0);
                }
                var top = stats.Songs[0];
                text("SongName").Text = (top.Track.Title ?? "").ToLowerInvariant();
                text("SongInfo").Text = (string.IsNullOrEmpty(top.Track.Artist) ? "" : top.Track.Artist.ToLowerInvariant() + " \u00B7 ") + Many(top.Plays, "play");
                ShowTile((Image)page.FindName("SongArt"), songs[0]);
                ((Button)page.FindName("SongButton")).Click += (s, e) => PlayList(songs, songs[0]);
                var months = new[] { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december" };
                text("SinceText").Text = "counting since " + data.Since.Day + " " + months[data.Since.Month - 1] + ". kept on this phone only.";
            }

            var others = (StackPanel)page.FindName("OtherYears");
            foreach (var y in years)
            {
                if (y == year) continue;
                var other = y;
                var link = new Button { Style = (Style)Resources["Link"], Content = "see your " + y };
                link.Click += (s, e) => OpenYear(other);
                others.Children.Add(link);
            }
        }

        private static string Many(double n, string what) { return n.ToString("N0") + " " + what + (n == 1 ? "" : "s"); }

        // ---- settings

        private void FillHistorySettings()
        {
            Switch("HistorySwitch", PlayHistory.Enabled, on => PlayHistory.Enabled = on);
            var clear = Get<Button>("ClearHistory");
            clear.Click += async (s, e) =>
            {
                clear.IsEnabled = false;
                var note = Get<TextBlock>("HistoryNote");
                try
                {
                    var ask = new Windows.UI.Popups.MessageDialog("this deletes the plays saved for your year in music, for every year. it can't be undone.", "clear history?");
                    var yes = new Windows.UI.Popups.UICommand("clear");
                    ask.Commands.Add(yes);
                    ask.Commands.Add(new Windows.UI.Popups.UICommand("cancel"));
                    ask.DefaultCommandIndex = ask.CancelCommandIndex = 1;
                    if (await ask.ShowAsync() == yes) { await PlayHistory.ClearAsync(); note.Text = "play history cleared."; }
                }
                catch (Exception ex) { ErrorLog.Append(ex); note.Text = "couldn't clear the history."; }
                clear.IsEnabled = true;
            };
        }
    }
}
