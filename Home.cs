using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MetroTunes.Core;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;

namespace MetroTunes
{
    /// <summary>Home tiles, recently played, mixes, my music, music on the phone, and the page that lists songs.</summary>
    public sealed partial class App
    {
        private List<Song> _recent = new List<Song>(), _list = new List<Song>(), _phone = new List<Song>();
        private List<Shelf> _shelves = new List<Shelf>();
        private string _history = "";
        private int _lists;

        private void WireHome()
        {
            Get<Button>("NowTile").Click += (s, e) => { if (Playing != null) ShowPlayer(true); else PlayMe(); };
            Get<Button>("PlayMe").Click += (s, e) => PlayMe();
            Get<Button>("MixesTile").Click += (s, e) => { Get<Pivot>("Tabs").SelectedIndex = 1; };
            Get<Button>("MusicTile").Click += (s, e) => { Get<Pivot>("Tabs").SelectedIndex = 2; };
            for (var i = 0; i < 3; i++)
            {
                var n = i + 1;   // the first one is on the big tile
                Get<Button>("Recent" + i).Click += (s, e) => { if (n < _recent.Count) PlayList(_recent, _recent[n]); };
            }
            Get<ListView>("RecentSongs").ItemClick += (s, e) => PlayList(_recent, (Song)e.ClickedItem);
            Get<ListView>("ListSongs").ItemClick += (s, e) => PlayList(_list, (Song)e.ClickedItem);
            Get<GridView>("Mixes").ItemClick += (s, e) => OpenItem((Item)e.ClickedItem);
            Get<Button>("MixesRetry").Click += (s, e) => LoadMixes();
            Get<Button>("LikedLink").Click += (s, e) => OpenLiked();
            Get<Button>("PhoneLink").Click += (s, e) => OpenPhone();
            Get<Button>("SignInLink").Click += (s, e) => { Slide("SettingsPage", true); StartSignIn(); };
            Get<Pivot>("Tabs").SelectionChanged += (s, e) => { if (Get<Pivot>("Tabs").SelectedIndex == 2) LoadPlaylists(); };
        }

        // ---- recently played

        private async Task LoadRecentAsync()
        {
            _recent = await ReadSongsAsync("recent.json");
            ShowRecentSongs();
        }

        /// <summary>The audio task lists the songs it played, also while the app was closed.</summary>
        private void NoteHistory()
        {
            var text = Settings.Text("history");
            if (text == _history) return;
            _history = text;
            var known = _queue.Concat(_recent).GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
            var fresh = text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(known.ContainsKey).Select(id => known[id]).ToList();
            var all = fresh.Concat(_recent.Where(r => fresh.All(f => f.Id != r.Id))).Take(20).ToList();
            if (all.Select(s => s.Id).SequenceEqual(_recent.Select(s => s.Id))) return;
            _recent = all.Select((s, i) => s.Copy(i)).ToList();
            ShowRecentSongs();
            var ignored = WriteSongsAsync("recent.json", _recent);
        }

        private void ShowRecentSongs()
        {
            Mark();
            Get<ListView>("RecentSongs").ItemsSource = _recent;
            Show("RecentEmpty", _recent.Count == 0);
            for (var i = 0; i < 3; i++)
            {
                var song = i + 1 < _recent.Count ? _recent[i + 1] : null;
                ShowTile(Get<Image>("Recent" + i + "Art"), song);
            }
        }

        private static async void ShowTile(Image image, Song song)
        {
            image.Tag = song;
            var picture = song == null ? null : song.IsLocal ? await song.FileArtAsync(120) : Picture(song.Thumb);
            if (image.Tag == song) image.Source = picture;
        }

        private static async Task<List<Song>> ReadSongsAsync(string name)
        {
            try
            {
                var text = await FileIO.ReadTextAsync(await ApplicationData.Current.LocalFolder.GetFileAsync(name));
                return JsonArray.Parse(text).Select(v => Song.FromJson(v.GetObject())).ToList();
            }
            catch (Exception) { return new List<Song>(); }   // not there yet
        }

        private static async Task WriteSongsAsync(string name, List<Song> songs)
        {
            try
            {
                var a = new JsonArray();
                foreach (var s in songs) a.Add(s.ToJson());
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, a.Stringify());
            }
            catch (Exception ex) { Log.Write(name + " not saved: " + ex.Message); }
        }

        // ---- mixes

        private async void LoadMixes()
        {
            Show("MixesError", false);
            if (_shelves.Count == 0)
            {
                Show("MixesBusy", true);
                var saved = await ShelfCache.LoadAsync();   // the last ones, until the new ones are here
                if (saved != null) ShowShelves(saved.Home);
            }
            try
            {
                var fresh = (await Music.HomeAsync()).Where(s => s.Items.Count > 0).ToList();
                Log.Write("mixes: " + fresh.Count + " shelves: " + string.Join(", ", fresh.Select(s => s.Title)));
                if (fresh.Count > 0) { ShowShelves(fresh); await ShelfCache.SaveAsync(fresh, null); }
            }
            catch (Exception ex) { Log.Write("mixes failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            Show("MixesBusy", false);
            Show("MixesError", _shelves.Count == 0);
        }

        private void ShowShelves(List<Shelf> shelves)
        {
            _shelves = shelves;
            var groups = new CollectionViewSource { IsSourceGrouped = true, ItemsPath = new PropertyPath("Items"), Source = shelves };
            Get<GridView>("Mixes").ItemsSource = groups.View;
        }

        /// <summary>A song plays with a mix behind it; anything else opens as a list.</summary>
        private void OpenItem(Item item)
        {
            if (item.Kind == ItemKind.Song) { PlayRadio(Song.From(item.Track ?? new Track { VideoId = item.Id, Title = item.Title, Artist = item.Subtitle, ThumbUrl = item.ThumbUrl })); return; }
            OpenList(item.Title, item.Subtitle, async () =>
            {
                if (item.Kind == ItemKind.Album) return (await Music.AlbumAsync(item.Id)).Tracks.Select(Song.From).ToList();
                if (item.Kind == ItemKind.Artist) return (await Music.ArtistAsync(item.Id)).TopSongs.Select(Song.From).ToList();
                return (await Music.PlaylistAsync(item.Id)).Tracks.Select(Song.From).ToList();
            });
        }

        /// <summary>A mix from the last song played, or the first of the home mixes when there is none.</summary>
        private void PlayMe()
        {
            var seed = _recent.FirstOrDefault(s => !s.IsLocal);
            if (seed != null) { PlayRadio(seed); return; }
            var item = _shelves.SelectMany(s => s.Items).FirstOrDefault();
            if (item != null) OpenItem(item); else Get<Pivot>("Tabs").SelectedIndex = 3;
        }

        private async void PlayRadio(Song seed)
        {
            ShowPlayer(true);
            var songs = new List<Song>();
            try { songs = (await Music.RadioAsync(seed.Id)).Select(Song.From).ToList(); }
            catch (Exception ex) { Log.Write("mix failed: " + ex.Message); }
            if (songs.All(s => s.Id != seed.Id)) songs.Insert(0, seed);
            PlayList(songs, songs.First(s => s.Id == seed.Id));
        }

        // ---- the list page

        private async void OpenList(string title, string note, Func<Task<List<Song>>> load)
        {
            var turn = ++_lists;
            Get<TextBlock>("ListTitle").Text = title ?? "";
            Get<TextBlock>("ListNote").Text = note ?? "";
            Get<ListView>("ListSongs").ItemsSource = null;
            Show("ListBusy", true);
            Slide("ListPage", true);
            List<Song> songs = null;
            string problem = null;
            try { songs = await load(); }
            catch (Exception ex) { Log.Write("list failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); problem = "Couldn't load this. " + ex.Message; }
            if (turn != _lists) return;
            Show("ListBusy", false);
            if (songs == null || songs.Count == 0) { _list = new List<Song>(); Get<TextBlock>("ListNote").Text = problem ?? "No songs here."; return; }
            Log.Write("list: " + songs.Count + " songs");
            _list = songs;
            Mark();
            Get<ListView>("ListSongs").ItemsSource = songs;
        }

        // ---- my music

        private void OpenLiked()
        {
            if (!Google.SignedIn) { Slide("SettingsPage", true); StartSignIn(); return; }
            OpenList("liked songs", "", async () => (await Google.LikedSongsAsync()).Select(Song.From).ToList());
        }

        private async void LoadPlaylists()
        {
            var signedIn = Google.SignedIn;
            Show("SignInLink", !signedIn);
            var panel = Get<StackPanel>("Playlists");
            var note = Get<TextBlock>("PlaylistsNote");
            if (!signedIn) { panel.Children.Clear(); note.Text = "Sign in to see your playlists and liked songs."; return; }
            if (panel.Children.Count > 0) return;
            note.Text = "loading...";
            try
            {
                var lists = await Google.MyPlaylistsAsync();
                panel.Children.Clear();
                note.Text = lists.Count == 0 ? "You have no playlists yet." : "";
                foreach (var item in lists)
                {
                    var button = new Button { Content = item.Title, Style = (Style)_root.Resources["Link"] };
                    button.Click += (s, e) => OpenList(item.Title, item.Subtitle, async () => (await Google.PlaylistAsync(item.Id)).Tracks.Select(Song.From).ToList());
                    panel.Children.Add(button);
                }
            }
            catch (Exception ex) { note.Text = "Couldn't load your playlists. " + ex.Message; }
        }

        // ---- music on the phone

        private static readonly string[] MusicTypes = { ".mp3", ".m4a", ".aac", ".wma", ".wav" };
        private bool _scanning;

        private void OpenPhone()
        {
            if (!Settings.Flag("phone_music")) { Settings.Set("phone_music", true); LoadPhoneMusic(); }
            OpenList("on this phone", _scanning ? "looking for music..." : "", async () =>
            {
                while (_scanning && _phone.Count == 0) await Task.Delay(300);
                Get<TextBlock>("ListNote").Text = _phone.Count == 1 ? "1 song" : _phone.Count + " songs";
                return _phone;
            });
        }

        /// <summary>The songs found last time at once, then a new look through the music library and SD card.</summary>
        private async void LoadPhoneMusic()
        {
            if (!Settings.Flag("phone_music") || _scanning) return;
            _scanning = true;
            try
            {
                if (_phone.Count == 0) _phone = await ReadSongsAsync("phone.json");
                var found = new List<Song>();
                await ScanAsync(KnownFolders.MusicLibrary, found, _phone.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First()));
                _phone = found.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                Log.Write("phone music: " + _phone.Count + " songs");
                await WriteSongsAsync("phone.json", _phone);
            }
            catch (Exception ex) { Log.Write("phone music failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            _scanning = false;
        }

        private static async Task ScanAsync(StorageFolder folder, List<Song> found, Dictionary<string, Song> known)
        {
            foreach (var item in await folder.GetItemsAsync())
            {
                var sub = item as StorageFolder;
                if (sub != null) { await ScanAsync(sub, found, known); continue; }
                var file = item as StorageFile;
                if (file == null || !MusicTypes.Contains(file.FileType.ToLowerInvariant())) continue;
                var id = Song.LocalPrefix + file.Path;
                Song song;
                if (!known.TryGetValue(id, out song))
                {
                    MusicProperties tags = null;
                    try { tags = await file.Properties.GetMusicPropertiesAsync(); }
                    catch (Exception) { }   // a damaged file still gets its name
                    song = new Song
                    {
                        Id = id,
                        Title = tags == null || string.IsNullOrWhiteSpace(tags.Title) ? file.DisplayName : tags.Title,
                        Artist = tags == null || string.IsNullOrWhiteSpace(tags.Artist) ? "unknown artist" : tags.Artist,
                        Length = tags == null || tags.Duration <= TimeSpan.Zero ? "" : Clock(tags.Duration.TotalSeconds),
                        Thumb = ""
                    };
                }
                found.Add(song);
            }
        }
    }
}
