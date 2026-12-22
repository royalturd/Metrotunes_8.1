using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MetroTunes.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace MetroTunes
{
    /// <summary>The pages of an album, a playlist, an artist, and songs of the phone that belong together.</summary>
    public sealed partial class App
    {
        // The songs shown are kept in the page's Tag, so that the one playing can be marked in them.

        private async void OpenCollection(string title, string note, string thumb, Func<Task<Collection>> load, bool album)
        {
            var page = NewCollection(title, note);
            ((Image)page.FindName("Cover")).Source = Picture(Song.Sized(thumb, 400));
            Open(page);
            Collection c = null;
            string problem = null;
            try { c = await load(); }
            catch (Exception ex) { Log.Write("page failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); problem = "couldn't load this. " + ex.Message; }
            ((ProgressBar)page.FindName("Busy")).Visibility = Visibility.Collapsed;
            if (c == null || c.Tracks == null || c.Tracks.Count == 0) { ((TextBlock)page.FindName("Note")).Text = problem ?? "there are no songs here."; return; }
            var art = !string.IsNullOrEmpty(c.ThumbUrl) ? c.ThumbUrl : !string.IsNullOrEmpty(thumb) ? thumb : c.Tracks[0].ThumbUrl;
            foreach (var t in c.Tracks)
            {
                if (string.IsNullOrEmpty(t.ThumbUrl)) t.ThumbUrl = art;   // album songs often come without
                if (album && string.IsNullOrEmpty(t.Album)) t.Album = title;
            }
            if (string.IsNullOrEmpty(thumb)) ((Image)page.FindName("Cover")).Source = Picture(Song.Sized(art, 400));
            if (string.IsNullOrEmpty(note)) ((TextBlock)page.FindName("Note")).Text = c.Subtitle ?? "";
            Fill(page, c.Tracks.Select(Song.From).ToList(), album);
            var artists = (ListView)page.FindName("Artists");
            artists.ItemsSource = c.Tracks.Where(t => !string.IsNullOrEmpty(t.ArtistId)).GroupBy(t => t.ArtistId).Select(g => g.First())
                .Select(t => new Row(new Item { Kind = ItemKind.Artist, Id = t.ArtistId, Title = t.Artist }, t.Artist, "")).ToList();
            artists.ItemClick += (s, e) => OpenArtist(((Row)e.ClickedItem).Item);
        }

        /// <summary>Songs that are here already: an artist, album or folder on the phone.</summary>
        private async void OpenSongs(string title, string note, List<Song> songs, bool album)
        {
            var page = NewCollection(title, note);
            ((ProgressBar)page.FindName("Busy")).Visibility = Visibility.Collapsed;
            var tabs = (Pivot)page.FindName("Tabs");
            tabs.Items.RemoveAt(1);
            Fill(page, songs, album);
            Open(page);
            if (songs.Count > 0) ((Image)page.FindName("Cover")).Source = await songs[0].FileArtAsync(400);
        }

        private FrameworkElement NewCollection(string title, string note)
        {
            var page = NewPage("Collection");
            ((TextBlock)page.FindName("TopTitle")).Text = (title ?? "").ToUpperInvariant();
            ((TextBlock)page.FindName("Name")).Text = title ?? "";
            ((TextBlock)page.FindName("Note")).Text = note ?? "";
            ((Button)page.FindName("PlayAll")).IsEnabled = ((Button)page.FindName("ShuffleAll")).IsEnabled = false;
            return page;
        }

        private void Fill(FrameworkElement page, List<Song> songs, bool album)
        {
            Log.Write("page: " + songs.Count + " songs");
            page.Tag = songs;
            var now = Playing;
            foreach (var s in songs) s.Current = now != null && s.Id == now.Id;
            var list = (ListView)page.FindName("Songs");
            list.ItemsSource = songs;
            list.ItemClick += (s, e) => PlayList(songs, (Song)e.ClickedItem, album);
            Button all = (Button)page.FindName("PlayAll"), mix = (Button)page.FindName("ShuffleAll");
            all.IsEnabled = mix.IsEnabled = songs.Count > 0;
            all.Click += (s, e) =>
            {
                if (Settings.Flag("shuffle")) { Settings.Set("shuffle", false); ShowSwitches(); }
                PlayList(songs, songs[0], album);
            };
            mix.Click += (s, e) => PlayShuffled(songs);
        }

        private async void OpenArtist(Item item)
        {
            var page = NewPage("Artist");
            ((TextBlock)page.FindName("TopTitle")).Text = (item.Title ?? "").ToUpperInvariant();
            Button radio = (Button)page.FindName("Radio"), mix = (Button)page.FindName("ShuffleTop");
            radio.IsEnabled = mix.IsEnabled = false;
            Open(page);
            ArtistInfo info = null;
            try { info = await Music.ArtistAsync(item.Id); }
            catch (Exception ex) { Log.Write("artist failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            ((ProgressBar)page.FindName("Busy")).Visibility = Visibility.Collapsed;
            if (info == null) { ((TextBlock)page.FindName("Note")).Text = "couldn't load this artist. check your connection."; return; }
            if (!string.IsNullOrEmpty(info.Name)) ((TextBlock)page.FindName("TopTitle")).Text = info.Name.ToUpperInvariant();
            var thumb = string.IsNullOrEmpty(info.ThumbUrl) ? item.ThumbUrl : info.ThumbUrl;
            ((Image)page.FindName("Cover")).Source = ((Image)page.FindName("Back")).Source = Picture(Song.Sized(thumb, 544));

            var songs = info.TopSongs.Select(Song.From).ToList();
            Log.Write("artist: " + songs.Count + " songs, " + string.Join(", ", info.Shelves.Select(s => s.Title + " " + s.Items.Count)));
            page.Tag = songs;
            Mark();
            var top = (ListView)page.FindName("TopSongs");
            top.ItemsSource = songs;
            top.ItemClick += (s, e) => PlayList(songs, (Song)e.ClickedItem);
            radio.IsEnabled = mix.IsEnabled = songs.Count > 0;
            radio.Click += (s, e) => PlayRadio(songs[0]);
            mix.Click += (s, e) => PlayShuffled(songs);

            var tabs = (Pivot)page.FindName("Tabs");
            if (songs.Count == 0) tabs.Items.RemoveAt(1);
            foreach (var shelf in info.Shelves.Where(s => s.Items.Count > 0))
            {
                var list = new ListView
                {
                    Style = (Style)Resources["Rows"], ItemTemplate = (DataTemplate)Resources["Row100"],
                    ItemsSource = shelf.Items.Select(i => new Row(i, i.Title, i.Subtitle)).ToList()
                };
                list.ItemClick += (s, e) => OpenItem(((Row)e.ClickedItem).Item);
                tabs.Items.Add(new PivotItem { Header = (shelf.Title ?? "").ToLower(), Content = list, Margin = new Thickness(19, 0, 19, 0) });
            }
        }

        /// <summary>The artist of a song; looked up by name when the song doesn't say which one it is.</summary>
        private async void OpenArtistOf(Song song)
        {
            if (song == null) return;
            var item = new Item { Kind = ItemKind.Artist, Id = song.ArtistId, Title = song.Artist };
            if (string.IsNullOrEmpty(item.Id))
            {
                var status = Get<TextBlock>("Status");
                try { item = (await Music.SearchAsync(song.Artist, SearchFilter.Artists)).FirstOrDefault(i => i.Kind == ItemKind.Artist); }
                catch (Exception ex) { Log.Write("artist not found: " + ex.Message); item = null; }
                if (item == null) { status.Text = "couldn't find this artist."; return; }
            }
            OpenArtist(item);
        }

        private void OpenAlbumOf(Song song)
        {
            if (song.IsLocal) { var songs = _phone.Where(s => s.Album == song.Album).ToList(); if (songs.Count > 0) OpenSongs(song.Album, song.Artist, songs, true); }
            else OpenItem(new Item { Kind = ItemKind.Album, Id = song.AlbumId, Title = song.Album, Subtitle = song.Artist, ThumbUrl = song.BigThumb });
        }
    }
}
