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
    /// <summary>Home tiles, recently played, mixes, my music and local music.</summary>
    public sealed partial class App
    {
        private List<Song> _recent = new List<Song>(), _phone = new List<Song>(), _liked = new List<Song>();
        private List<Shelf> _shelves = new List<Shelf>();
        private string _history = "";

        private void WireHome()
        {
            var tabs = Get<Pivot>("Tabs");
            Get<Button>("NowTile").Click += (s, e) => { if (Playing != null) ShowPlayer(true); else tabs.SelectedIndex = 4; };
            Get<Button>("PlayMe").Click += (s, e) => PlayMe();
            Get<Button>("MixesTile").Click += (s, e) => tabs.SelectedIndex = 1;
            Get<Button>("MusicTile").Click += (s, e) => tabs.SelectedIndex = 2;
            for (var i = 0; i < 3; i++)
            {
                var art = Get<Image>("Recent" + i + "Art");   // its Tag is the song it shows
                Get<Button>("Recent" + i).Click += (s, e) => { var song = art.Tag as Song; if (song != null) PlayRadio(song); };
            }
            Get<ListView>("RecentSongs").ItemClick += (s, e) => PlayRadio((Song)e.ClickedItem);

            MakeHeads("MixesHeads", new[] { "featured", "categories" }, new[] { "Featured", "Categories" });
            foreach (var grid in new[] { "Featured", "Categories" }) Get<GridView>(grid).ItemClick += (s, e) => OpenItem(((Row)e.ClickedItem).Item);
            Get<Button>("MixesRetry").Click += (s, e) => LoadMixes();

            MakeHeads("LibraryHeads", new[] { "artists", "albums", "songs", "playlists" }, new[] { "LibArtists", "LibAlbums", "LibSongs", "LibLists" });
            Get<ListView>("LibArtists").ItemClick += (s, e) => { var i = ((Row)e.ClickedItem).Item; if (string.IsNullOrEmpty(i.Id)) OpenArtistOf(new Song { Artist = i.Title }); else OpenItem(i); };
            Get<ListView>("LibAlbums").ItemClick += (s, e) => OpenItem(((Row)e.ClickedItem).Item);
            Get<ListView>("LibSongs").ItemClick += (s, e) => PlayList(_liked, (Song)e.ClickedItem);
            Get<ListView>("LibPlaylists").ItemClick += (s, e) => { var item = ((Row)e.ClickedItem).Item; OpenCollection(item.Title, item.Subtitle, item.ThumbUrl, () => Google.PlaylistAsync(item.Id), false); };
            Get<Button>("LikedLink").Click += (s, e) => OpenCollection("liked songs", "", null, async () => new Collection { Tracks = await Google.LikedSongsAsync() }, false);
            Get<Button>("LibraryRetry").Click += (s, e) => LoadLibrary();
            Get<Button>("SignInLink").Click += (s, e) => { OpenSettings(false); StartSignIn(); };
            tabs.SelectionChanged += (s, e) => { if (tabs.SelectedIndex == 2) LoadLibrary(); };

            MakeHeads("LocalHeads", new[] { "songs", "artists", "albums", "folders" }, new[] { "LocalSongs", "LocalArtists", "LocalAlbums", "LocalFolders" });
            Get<ListView>("LocalSongs").ItemClick += (s, e) => PlayList(_phone, (Song)e.ClickedItem);
            foreach (var list in new[] { "LocalArtists", "LocalAlbums", "LocalFolders" })
            {
                var album = list == "LocalAlbums";
                Get<ListView>(list).ItemClick += (s, e) => { var row = (Row)e.ClickedItem; OpenSongs(row.Title, row.Detail, row.Songs, album); };
            }
            Get<Button>("LocalShuffle").Click += (s, e) => PlayShuffled(_phone);
            Get<Button>("LocalScan").Click += (s, e) => { Settings.Set("phone_music", true); LoadPhoneMusic(); };
            ShowPhoneMusic();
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
                var song = i + 1 < _recent.Count ? _recent[i + 1] : null;   // the first one is on the big tile
                ShowTile(Get<Image>("Recent" + i + "Art"), song);
            }
        }

        private static async void ShowTile(Image image, Song song)
        {
            image.Tag = song;
            var picture = song == null ? null : song.IsLocal ? await song.FileArtAsync(120) : Picture(song.Thumb, 180);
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
            Show("MixesBusy", true);
            if (_shelves.Count == 0)
            {
                var saved = await ShelfCache.LoadAsync();   // the last ones, until the new ones are here
                if (saved != null) { ShowShelves(saved.Home); Get<GridView>("Categories").ItemsSource = Grouped(saved.Charts); }
            }
            try
            {
                var fresh = (await Music.HomeAsync()).Where(s => s.Items.Count > 0).ToList();
                Log.Write("mixes: " + fresh.Count + " shelves: " + string.Join(", ", fresh.Select(s => s.Title)));
                var charts = new List<Shelf>();
                try { charts = (await Music.ChartsAsync()).Where(s => s.Items.Count > 0).ToList(); }
                catch (Exception ex) { Log.Write("categories failed: " + ex.Message); }
                Log.Write("categories: " + charts.Count + " shelves: " + string.Join(", ", charts.Select(s => s.Title)));
                if (charts.Count > 0) Get<GridView>("Categories").ItemsSource = Grouped(charts);
                if (fresh.Count > 0) { ShowShelves(fresh); await ShelfCache.SaveAsync(fresh, charts); }
            }
            catch (Exception ex) { Log.Write("mixes failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            Show("MixesBusy", false);
            Show("MixesError", _shelves.Count == 0);
        }

        private void ShowShelves(List<Shelf> shelves)
        {
            _shelves = shelves;
            Get<GridView>("Featured").ItemsSource = Grouped(shelves);
        }

        private static object Grouped(List<Shelf> shelves)
        {
            var groups = (shelves ?? new List<Shelf>()).Select(s => new Group { Title = (s.Title ?? "").ToLower(), Items = s.Items.Select(i => new Row(i, (i.Title ?? "").ToLower(), i.Subtitle)).ToList() }).ToList();
            return new CollectionViewSource { IsSourceGrouped = true, ItemsPath = new PropertyPath("Items"), Source = groups }.View;
        }

        /// <summary>A song plays with a mix behind it; anything else opens its page.</summary>
        private void OpenItem(Item item)
        {
            if (item.Kind == ItemKind.Song) PlayRadio(Song.From(item.Track ?? new Track { VideoId = item.Id, Title = item.Title, Artist = item.Subtitle, ThumbUrl = item.ThumbUrl }));
            else if (item.Kind == ItemKind.Artist) OpenArtist(item);
            else OpenCollection(item.Title, item.Subtitle, item.ThumbUrl, () => item.Kind == ItemKind.Album ? Music.AlbumAsync(item.Id) : Music.PlaylistAsync(item.Id), item.Kind == ItemKind.Album);
        }

        /// <summary>A mix from a liked song, or the last song played, or the first of the home mixes.</summary>
        private void PlayMe()
        {
            var seed = _liked.Count > 0 ? _liked[new Random().Next(_liked.Count)] : _recent.FirstOrDefault(s => !s.IsLocal);
            if (seed != null) { PlayRadio(seed); return; }
            var item = _shelves.SelectMany(s => s.Items).FirstOrDefault(i => i.Kind == ItemKind.Song);
            if (item != null) OpenItem(item); else Get<Pivot>("Tabs").SelectedIndex = 1;
        }

        private async void PlayRadio(Song seed)
        {
            ShowPlayer(true);
            if (seed.IsLocal)
            {
                var own = _phone.FirstOrDefault(s => s.Id == seed.Id);
                if (own != null) PlayList(_phone, own); else PlayList(new List<Song> { seed }, seed);
                return;
            }
            var songs = new List<Song>();
            try { songs = (await Music.RadioAsync(seed.Id)).Select(Song.From).ToList(); }
            catch (Exception ex) { Log.Write("mix failed: " + ex.Message); }
            if (songs.All(s => s.Id != seed.Id)) songs.Insert(0, seed);
            PlayList(songs, songs.First(s => s.Id == seed.Id));
        }

        // ---- my music

        private bool _libraryLoading, _libraryShown;

        private void ReloadLibrary() { _libraryShown = false; LoadLibrary(); }

        /// <summary>The account's liked songs and playlists; artists and albums are those of the liked songs.</summary>
        private async void LoadLibrary()
        {
            var signedIn = Google.SignedIn;
            Show("SignedOut", !signedIn);
            Show("Library", signedIn);
            if (!signedIn) { _libraryShown = false; _liked = new List<Song>(); return; }
            if (_libraryShown || _libraryLoading) return;
            _libraryLoading = true;
            var musicOnly = Google.LikedMusicOnly;
            Show("LibraryBusy", true); Show("LibraryError", false);
            try
            {
                var lists = Google.MyPlaylistsAsync();
                var liked = await Google.LikedSongsAsync();
                _liked = liked.Select(Song.From).ToList();
                Mark();
                Get<ListView>("LibSongs").ItemsSource = _liked;
                Get<ListView>("LibArtists").ItemsSource = liked.Where(t => !string.IsNullOrWhiteSpace(t.Artist)).GroupBy(t => t.ArtistId ?? t.Artist, StringComparer.OrdinalIgnoreCase).Select(g => g.First())   // YouTube gives likes no artist id
                    .OrderBy(t => t.Artist, StringComparer.CurrentCultureIgnoreCase).Select(t => new Row(new Item { Kind = ItemKind.Artist, Id = t.ArtistId, Title = t.Artist }, t.Artist, "")).ToList();
                Get<ListView>("LibAlbums").ItemsSource = liked.Where(t => !string.IsNullOrEmpty(t.AlbumId)).GroupBy(t => t.AlbumId).Select(g => g.First())
                    .OrderBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase).Select(t => new Row(new Item { Kind = ItemKind.Album, Id = t.AlbumId, Title = t.Album, Subtitle = t.Artist, ThumbUrl = t.ThumbUrl }, t.Album, t.Artist)).ToList();
                Get<ListView>("LibPlaylists").ItemsSource = (await lists).Select(i => new Row(i, i.Title, i.Subtitle)).ToList();
                _libraryShown = true;
                Log.Write("my music: " + _liked.Count + " liked songs" + (musicOnly ? ", music only" : ""));
            }
            catch (Exception ex)
            {
                Log.Write("my music failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message);
                Get<TextBlock>("LibraryNote").Text = "couldn't load your music. " + ex.Message;
                Show("LibraryError", true);
            }
            Show("LibraryBusy", false);
            _libraryLoading = false;
            if (musicOnly != Google.LikedMusicOnly) ReloadLibrary();   // switched while it was loading
        }

        // ---- music on the phone

        private static readonly string[] MusicTypes = { ".mp3", ".m4a", ".aac", ".wma", ".wav" };
        private bool _scanning;

        private void ShowPhoneMusic()
        {
            var on = Settings.Flag("phone_music");
            Mark();
            var artists = Rows(_phone.GroupBy(s => s.Artist), "");
            var albums = Rows(_phone.Where(s => !string.IsNullOrEmpty(s.Album)).GroupBy(s => s.Album), null);
            Get<ListView>("LocalSongs").ItemsSource = _phone;
            Get<ListView>("LocalArtists").ItemsSource = artists;
            Get<ListView>("LocalAlbums").ItemsSource = albums;
            Get<ListView>("LocalFolders").ItemsSource = Rows(_phone.GroupBy(s => System.IO.Path.GetDirectoryName(s.Path)), "");
            Get<TextBlock>("LocalNote").Text = !on ? "play the music files on this phone and its sd card." : _phone.Count > 0 ? Count(_phone.Count, "song") + ", " + Count(artists.Count, "artist") + ", " + Count(albums.Count, "album")
                : _scanning ? "looking for music..." : "no music files found on this phone.";
            Get<Button>("LocalScan").Content = on ? "rescan" : "look for music";
            Show("LocalShuffle", _phone.Count > 0);
            Show("LocalHeads", _phone.Count > 0);
        }

        /// <summary>One row for each group; the line under it is the number of songs, or the artist when note is null.</summary>
        private static List<Row> Rows(IEnumerable<IGrouping<string, Song>> groups, string note)
        {
            return groups.OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g =>
            {
                var songs = g.ToList();
                var name = g.Key.IndexOf('\\') >= 0 ? System.IO.Path.GetFileName(g.Key) : g.Key;
                return new Row(name == "" ? g.Key : name, note ?? songs[0].Artist, songs);
            }).Select(r => note == null ? r : new Row(r.Title, Count(r.Songs.Count, "song"), r.Songs)).ToList();
        }

        private static string Count(int n, string what) { return n + " " + what + (n == 1 ? "" : "s"); }

        /// <summary>The songs found last time at once, then a new look through the music library and SD card.</summary>
        private async void LoadPhoneMusic()
        {
            if (!Settings.Flag("phone_music") || _scanning) return;
            _scanning = true;
            try
            {
                if (_phone.Count == 0) { _phone = await ReadSongsAsync("phone-music.json"); ShowPhoneMusic(); }
                var found = new List<Song>();
                await ScanAsync(KnownFolders.MusicLibrary, found, _phone.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First()));
                found = found.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                Log.Write("phone music: " + found.Count + " songs");
                if (!Settings.Flag("phone_music")) found.Clear();   // turned off meanwhile
                if (!found.Select(s => s.Id).SequenceEqual(_phone.Select(s => s.Id))) { _phone = found; await WriteSongsAsync("phone-music.json", _phone); }
            }
            catch (Exception ex) { Log.Write("phone music failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            _scanning = false;
            ShowPhoneMusic();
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
                        Album = tags == null ? "" : tags.Album,
                        Thumb = ""
                    };
                }
                found.Add(song);
            }
        }
    }
}
