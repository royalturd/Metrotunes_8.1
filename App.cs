using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MetroTunes.Core;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Background;
using Windows.Data.Json;
using Windows.Foundation.Collections;
using Windows.Media.Playback;
using Windows.Phone.UI.Input;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;

namespace MetroTunes
{
    /// <summary>Start-up, search, the queue, and playing. The pages are in Pages\*.xaml.</summary>
    public sealed partial class App : Application
    {
        private static readonly Brush Accent = new SolidColorBrush(Color.FromArgb(255, 255, 46, 128)), Dim = new SolidColorBrush(Color.FromArgb(68, 0, 0, 0));

        private FrameworkElement _root;
        private DispatcherTimer _timer;
        private List<Song> _queue = new List<Song>();
        private List<Item> _found = new List<Item>();
        private Heads _resultHeads;
        private string _shown;          // id of the song the bars show
        private int _searches;
        private long _command, _visibleSince, _cancelSeen = Settings.Long("cancelled");
        private bool _seeking, _sending, _blocked;
        private double _seekTo;

        public static void Main(string[] args) { Application.Start(p => new App()); }

        public App()
        {
            RequestedTheme = ApplicationTheme.Dark;
            UnhandledException += (s, e) => { Log.Write("CRASH " + e.Message + " " + (e.Exception == null ? "" : e.Exception.ToString())); };
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            if (Window.Current.Content != null) { Window.Current.Activate(); return; }
            Log.Write("app started");
            Resources["MixAccentBrush"] = Accent;
            foreach (var f in new[] { "Normal:Segoe WP", "Light:Segoe WP Light", "SemiLight:Segoe WP SemiLight", "SemiBold:Segoe WP Semibold", "Bold:Segoe WP Bold", "Black:Segoe WP Black" })
                Resources["Font" + f.Split(':')[0]] = new FontFamily(f.Split(':')[1]);
            var problem = "";
            try
            {
                Resources.MergedDictionaries.Add((ResourceDictionary)LoadXaml("Styles"));
                _root = (FrameworkElement)LoadXaml("Main");
            }
            catch (Exception ex) { problem = ex.Message; }
            if (problem != "") { await Log.WriteAsync("page: " + problem); Exit(); return; }
            Window.Current.Content = _root;
            Wire();
            ShowRecent();
            var hiding = Windows.UI.ViewManagement.StatusBar.GetForCurrentView().HideAsync();   // clock and signal: more room for the app
            Window.Current.Activate();
            _visibleSince = DateTime.UtcNow.Ticks;
            await AllowBackgroundAsync();
            await LoadQueueAsync();
            await LoadRecentAsync();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (s, a) => Refresh();
            _timer.Start();
            Refresh();
            Player.Instance.Songs = () => _queue;
            Services.Screensaver.Init(_root);
            LoadMixes();
            LoadPhoneMusic();
            StartTiles();
#if TEST
            RunScript();
#endif
        }

        /// <summary>Windows Phone wants its permission for background work renewed after each update of the app.</summary>
        private static async Task AllowBackgroundAsync()
        {
            try
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                var version = v.Major + "." + v.Minor + "." + v.Build + "." + v.Revision;
                var before = BackgroundExecutionManager.GetAccessStatus();
                if (Settings.Text("allowed") != version) BackgroundExecutionManager.RemoveAccess();
                var now = await BackgroundExecutionManager.RequestAccessAsync();
                Settings.Set("allowed", version);
                Log.Write("version " + version + ", background " + before + " > " + now + ", battery " + Windows.Phone.Devices.Power.Battery.GetDefault().RemainingChargePercent + "%, saver "
                    + Windows.Phone.System.Power.PowerManager.PowerSavingMode + (Windows.Phone.System.Power.PowerManager.PowerSavingModeEnabled ? " enabled" : ""));
            }
            catch (Exception ex) { Log.Write("background access: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
        }

        private void Wire()
        {
            var query = Get<TextBox>("Query");
            query.InputScope = new InputScope();
            query.InputScope.Names.Add(new InputScopeName { NameValue = InputScopeNameValue.Search });
            query.KeyUp += (s, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; StartSearch(query.Text); } };
            query.TextChanged += (s, e) => { if (query.Text == "") ShowRecent(); else if (query.FocusState != FocusState.Unfocused) Suggest(query.Text); };
            Get<Grid>("Go").Tapped += (s, e) => StartSearch(query.Text);
            foreach (var list in new[] { "MusicResults", "MixResults" }) Get<ListView>(list).ItemClick += (s, e) => OpenItem(((Row)e.ClickedItem).Item);
            _resultHeads = MakeHeads("ResultHeads", new[] { "music", "mixes" }, new[] { "MusicResults", "MixResults" });
            Show("MusicResults", false);
            Get<ListView>("Queue").ItemClick += (s, e) => PlayAt(_queue.IndexOf((Song)e.ClickedItem), 0);

            WireTop(_root);
            Get<Grid>("TopHome").Opacity = 0.35;   // already there
            Get<Grid>("Menu").Tapped += (s, e) => HideMenu();
            Get<Grid>("HomeMenu").Tapped += (s, e) => ShowMenu(new Choice("sleep timer", ChooseSleep), new Choice("audio settings", () => OpenSettings(true)), new Choice("audio info", OpenInfo));
            Get<Grid>("PlayerMenu").Tapped += (s, e) => ShowPlayerMenu();
            Get<Button>("SettingsButton").Click += (s, e) => OpenSettings(false);
            Get<Button>("HelpButton").Click += async (s, e) => { await Launcher.LaunchUriAsync(new Uri("https://github.com/royalturd/Metrotunes_8.1")); };
            Get<Button>("Blur").Click += (s, e) => { Settings.Set("no_blur", !Settings.Flag("no_blur")); ShowSwitches(); ShowBack(); };
            Get<Button>("Saver").Click += (s, e) => { Services.Screensaver.Enabled = !Services.Screensaver.Enabled; ShowSwitches(); };
            Get<Button>("MoreFromArtist").Click += (s, e) => OpenArtistOf(Playing);
            Get<Button>("AboutAlbum").Click += (s, e) => { var song = Playing; if (song != null) OpenAlbumOf(song); };
            Get<Button>("Play").Click += (s, e) => PlayPause();
            Get<Button>("Next").Click += (s, e) => Send("next", "", 0);
            Get<Button>("Prev").Click += (s, e) => Send("previous", "", 0);
            Get<Button>("Shuffle").Click += (s, e) => Shuffle();
            Get<Button>("Repeat").Click += (s, e) => { Settings.Set("repeat", !Settings.Flag("repeat")); ShowSwitches(); };
            ShowSwitches();
            var pages = Get<FlipView>("PlayerPages");
            pages.SelectionChanged += (s, e) => { if (pages.SelectedIndex == 2 && Playing != null) Get<ListView>("Queue").ScrollIntoView(Playing, ScrollIntoViewAlignment.Leading); };
            WireHome();
            WireLyrics();
            WireSettings();

            var seek = Get<Grid>("Seek");
            seek.Tapped += (s, e) => { SeekTo(e.GetPosition(seek).X / seek.ActualWidth); };
            seek.ManipulationStarted += (s, e) => { _seeking = true; };
            seek.ManipulationDelta += (s, e) => { ShowSeek(e.Position.X / seek.ActualWidth); };
            seek.ManipulationCompleted += (s, e) => { _seeking = false; SeekTo(_seekTo); };

            HardwareButtons.BackPressed += (s, e) =>
            {
                e.Handled = true;
                if (Services.Screensaver.Dismiss()) return;
                if (GoBack()) return;
                e.Handled = false;
                if (Get<Pivot>("Tabs").SelectedIndex != 4) return;
                if (query.Text != "") { e.Handled = true; query.Text = ""; ShowRecent(); }
            };
            Window.Current.VisibilityChanged += (s, e) =>
            {
                if (_timer == null) return;
                if (e.Visible) { _visibleSince = DateTime.UtcNow.Ticks; _timer.Start(); _tileTimer.Start(); Refresh(); } else { _timer.Stop(); _tileTimer.Stop(); }
            };
        }

        // ---- search

        private static List<string> RecentSearches() { return Settings.Text("recent").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList(); }

        private void ShowRecent()
        {
            _searches++;   // a search still running must not cover this
            FillWords(RecentSearches());
            var list = Get<StackPanel>("RecentList");
            Show("RecentTitle", list.Children.Count > 0);
            Get<TextBlock>("RecentTitle").Text = "recent searches";
            Show("Recent", true); Show("ResultHeads", false); Show("MusicResults", false); Show("MixResults", false); Show("Busy", false); Show("Message", false);
        }

        /// <summary>What YouTube Music would complete the words to, once the typing pauses.</summary>
        private async void Suggest(string text)
        {
            var turn = ++_searches;
            if (text.Trim().Length < 2) return;
            await Task.Delay(300);
            if (turn != _searches) return;
            List<string> found;
            try { found = await Music.SuggestAsync(text); }
            catch (Exception) { return; }   // the search itself still works
            if (turn != _searches || found == null || found.Count == 0) return;
            FillWords(found);
            Show("RecentTitle", false);
            Show("Recent", true); Show("ResultHeads", false); Show("MusicResults", false); Show("MixResults", false); Show("Message", false);
        }

        private void FillWords(IEnumerable<string> words)
        {
            var list = Get<StackPanel>("RecentList");
            list.Children.Clear();
            foreach (var text in words)
            {
                var row = new Border { Background = new SolidColorBrush(Colors.Transparent), Padding = new Thickness(0, 4, 0, 10), Child = new TextBlock { Text = text, Style = (Style)Resources["L"] } };
                row.Tapped += (s, e) => StartSearch(text);
                list.Children.Add(row);
            }
        }

        private void Show(string name, bool visible) { Get<FrameworkElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }

        private async void StartSearch(string text)
        {
            text = (text ?? "").Replace("\n", " ").Trim();
            if (text == "") return;
            var turn = ++_searches;
            var box = Get<TextBox>("Query");
            if (box.Text != text) box.Text = text;
            Get<Pivot>("Tabs").Focus(FocusState.Programmatic);   // closes the keyboard
            Show("Recent", false); Show("ResultHeads", false); Show("MusicResults", false); Show("MixResults", false); Show("Message", false); Show("Busy", true);
            var recent = RecentSearches();
            recent.RemoveAll(r => string.Equals(r, text, StringComparison.OrdinalIgnoreCase));
            recent.Insert(0, text);
            Settings.Set("recent", string.Join("\n", recent.Take(8)));

            List<Item> found = null, lists = null;
            try
            {
                var mixes = Music.SearchAsync(text, SearchFilter.Playlists);
                found = await Music.SearchAsync(text, SearchFilter.All);
                try { lists = await mixes; } catch (Exception ex) { Log.Write("mixes not found: " + ex.Message); }
            }
            catch (Exception ex) { Log.Write("search failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            if (turn != _searches) return;
            Show("Busy", false);
            if (found == null || found.Count == 0)
            {
                Get<TextBlock>("Message").Text = found == null ? "can't reach youtube music. check your connection and search again." : "nothing found.";
                Show("Message", true);
                return;
            }
            if (lists == null || lists.Count == 0) lists = found.Where(i => i.Kind == ItemKind.Playlist).ToList();
            found = found.Where(i => i.Kind != ItemKind.Playlist).ToList();
            Log.Write("search: " + found.Count + " results, " + lists.Count + " mixes");
            _found = found;
            Get<ListView>("MusicResults").ItemsSource = found.Select(i => new Row(i, i.Title, KindOf(i))).ToList();
            Get<ListView>("MixResults").ItemsSource = lists.Select(i => new Row(i, i.Title, i.Subtitle)).ToList();
            Show("ResultHeads", true);
            _resultHeads.Select(0);
        }

        private static string KindOf(Item item)
        {
            var kind = item.Kind == ItemKind.Song ? "Song" : item.Kind == ItemKind.Album ? "Album" : item.Kind == ItemKind.Artist ? "Artist" : "Playlist";
            var more = item.Kind == ItemKind.Artist ? "" : item.Kind == ItemKind.Song && item.Track != null ? item.Track.Artist : item.Subtitle;
            return string.IsNullOrEmpty(more) || more.StartsWith(kind) ? (string.IsNullOrEmpty(more) ? kind : more) : kind + " \u00B7 " + more;
        }

        // ---- queue

        private async Task LoadQueueAsync()
        {
            try
            {
                var text = await FileIO.ReadTextAsync(await ApplicationData.Current.LocalFolder.GetFileAsync("queue.json"));
                _queue = JsonArray.Parse(text).Select(v => Song.FromJson(v.GetObject())).ToList();
            }
            catch (Exception) { _queue = new List<Song>(); }   // nothing played yet
            ShowQueue();
        }

        private async Task SaveQueueAsync()
        {
            var a = new JsonArray();
            foreach (var s in _queue) a.Add(s.ToJson());
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("queue.tmp", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, a.Stringify());
            await file.RenameAsync("queue.json", NameCollisionOption.ReplaceExisting);
        }

        private void ShowQueue()
        {
            Mark();
            Get<ListView>("Queue").ItemsSource = _queue;
        }

        private Song Playing { get { var i = Settings.Int("index"); return i >= 0 && i < _queue.Count ? _queue[i] : null; } }

        private void Mark()
        {
            var now = Playing;
            foreach (var s in _queue) s.Current = s == now;
            foreach (var s in _recent.Concat(_phone).Concat(_liked).Concat(_pages.Select(p => p.Tag as List<Song>).Where(l => l != null).SelectMany(l => l))) s.Current = now != null && s.Id == now.Id;
        }

        /// <summary>Makes a list the queue and plays one of its songs. An album in order gets no crossfade.</summary>
        private async void PlayList(List<Song> songs, Song song, bool inOrder = false)
        {
            var at = songs.IndexOf(song);
            if (at < 0) return;
            Settings.Set("in_order", inOrder);
            _queue = songs.Select((s, i) => s.Copy(i)).ToList();
            if (Settings.Flag("shuffle")) { Mix(at); at = 0; }
            await PlayQueueAsync(at);
        }

        private void PlayShuffled(List<Song> songs)
        {
            if (songs.Count == 0) return;
            Settings.Set("shuffle", true);
            ShowSwitches();
            PlayList(songs, songs[new Random().Next(songs.Count)]);
        }

        private async Task PlayQueueAsync(int at)
        {
            try { await SaveQueueAsync(); }
            catch (Exception ex) { Log.Write("queue not saved: " + ex.Message); return; }
            PlayAt(at, 0);
            ShowQueue();
        }

        /// <summary>The given song first, the others after it in random order.</summary>
        private void Mix(int first)
        {
            var random = new Random();
            var top = _queue[first];
            _queue = new[] { top }.Concat(_queue.Where(s => s != top).OrderBy(s => random.Next())).ToList();
        }

        private async void Shuffle()
        {
            var on = !Settings.Flag("shuffle");
            Settings.Set("shuffle", on);
            ShowSwitches();
            var now = Playing;
            if (now == null) return;
            if (on) Mix(_queue.IndexOf(now)); else _queue = _queue.OrderBy(s => s.Order).ToList();
            try { await SaveQueueAsync(); }
            catch (Exception ex) { Log.Write("queue not saved: " + ex.Message); return; }
            Settings.Set("index", _queue.IndexOf(now));
            ShowQueue();
            Send("queue", "", 0);
        }

        private void ShowSwitches()
        {
            Get<Button>("Shuffle").Background = Settings.Flag("shuffle") ? Accent : Dim;
            Get<Button>("Repeat").Background = Settings.Flag("repeat") ? Accent : Dim;
            Get<Button>("Blur").Background = Settings.Flag("no_blur") ? Dim : Accent;
            Get<Button>("Saver").Background = Services.Screensaver.Enabled ? Accent : Dim;
        }

        // ---- playing

        private void PlayAt(int index, double from)
        {
            if (index < 0 || index >= _queue.Count) return;
            Settings.Set("index", index);
            Settings.Set("state", "loading");
            Settings.Set("pos", from);
            Send("play", index.ToString(), from);
            Refresh();
        }

        private void PlayPause()
        {
            if (Playing == null) return;
            var state = Settings.Text("state");
            try
            {
                var p = BackgroundMediaPlayer.Current;
                if (p.CurrentState == MediaPlayerState.Playing) { p.Pause(); return; }
                if (p.CurrentState == MediaPlayerState.Paused && p.NaturalDuration > TimeSpan.Zero && state == "paused") { p.Play(); return; }
            }
            catch (Exception ex) { Log.Write("player gone: 0x" + ex.HResult.ToString("X8")); Restart(); }
            if (state != "loading" || !_sending) PlayAt(Settings.Int("index"), state == "ended" ? 0 : Settings.Number("pos"));
        }

        private static void Restart()
        {
            try { BackgroundMediaPlayer.Shutdown(); }
            catch (Exception ex) { Log.Write("shutdown: 0x" + ex.HResult.ToString("X8")); }
        }

        /// <summary>
        /// Gives the audio task a command and makes sure it is taken. The task may not be running, and Windows
        /// cancels its first start after an install, so an unanswered or cancelled one is started again.
        /// </summary>
        private async void Send(string name, string argument, double from)
        {
            var mine = _command = Math.Max(DateTime.UtcNow.Ticks, _command + 1);
            _sending = true;
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                var stamp = Math.Max(DateTime.UtcNow.Ticks, _command);
                Settings.Set("cmd", stamp + "|" + name + "|" + argument + "|" + from.ToString(System.Globalization.CultureInfo.InvariantCulture));
                try
                {
                    var player = BackgroundMediaPlayer.Current;   // starts the task when it is not running
                    BackgroundMediaPlayer.SendMessageToBackground(new ValueSet { { "cmd", "" } });
                }
                catch (Exception ex) { Log.Write("no audio task: 0x" + ex.HResult.ToString("X8")); }
                Log.Write(name + " sent");
                var taken = false;
                for (var i = 0; i < 40 && !taken; i++)
                {
                    await Task.Delay(100);
                    if (mine != _command) return;   // a newer command took over
                    taken = Settings.Text("ack") == stamp.ToString();
                }
                if (taken) await Task.Delay(400);
                if (mine != _command) return;
                // Any cancel not seen before counts: the task may have been started ahead of this command.
                var cancelled = Settings.Long("cancelled") != _cancelSeen;
                _cancelSeen = Settings.Long("cancelled");
                if (taken && !cancelled) { if (attempt > 1) Log.Write(name + " taken at attempt " + attempt); _blocked = false; break; }
                if (cancelled) await Task.Delay(1500);   // let the cancelled task end first
                Log.Write(name + (cancelled ? ": task cancelled at start" : ": not answered") + ", attempt " + attempt);
                Restart();
                await Task.Delay(700);
                if (mine != _command) return;
                if (attempt < 4) continue;
                // Seen on a Lumia 930 with the battery under 20 %: Windows cancelled every start, whatever the app did.
                Settings.Set("state", "failed");
                _blocked = cancelled;
                Refresh();
            }
            _sending = false;
        }

        private void Refresh()
        {
            var now = Playing;
            ShowTime();
            if (now == null) return;
            if (_shown != now.Id)
            {
                _shown = now.Id;
                Mark();
                Get<TextBlock>("Title").Text = now.Title;
                Get<TextBlock>("Artist").Text = now.Artist;
                Get<TextBlock>("AboutArtist").Text = now.Artist.ToUpperInvariant();
                Get<TextBlock>("AboutAlbumName").Text = now.Album ?? "";
                Show("AboutAlbum", !string.IsNullOrEmpty(now.Album) && (now.IsLocal || !string.IsNullOrEmpty(now.AlbumId)));
                ShowArt(now);
                Get<StackPanel>("Thumbs").Visibility = now.IsLocal ? Visibility.Collapsed : Visibility.Visible;
                ShowRating();
                LoadLyrics(now);
            }
            var state = Settings.Text("state");
            var running = state == "playing" || state == "loading";
            Show("PlayIcon", !running);
            Show("PauseIcon", running);
            Get<TextBlock>("Status").Text = state == "loading" ? "loading..." : state == "failed" && _blocked ? "windows is blocking background sound. check battery saver, or restart the phone." : state == "failed" ? "This song can't be played. Check your connection." : "";

            double at = Settings.Number("pos"), length = Seconds(now.Length);
            if (state == "playing" || state == "paused")
            {
                var beat = Settings.Long("beat");
                if (state == "playing" && !_sending && beat > _visibleSince && DateTime.UtcNow.Ticks - beat > TimeSpan.FromSeconds(15).Ticks)
                {
                    Log.Write("audio task stopped answering, starting it again");
                    Restart();
                    PlayAt(Settings.Int("index"), at);
                    return;
                }
                try
                {
                    // Only while the task is known to live: touching the player starts it.
                    if (DateTime.UtcNow.Ticks - beat < TimeSpan.FromSeconds(15).Ticks)
                    {
                        var p = BackgroundMediaPlayer.Current;
                        if (p.NaturalDuration > TimeSpan.Zero) { at = Math.Max(0, p.Position.TotalSeconds - Settings.Number("base")); length = Length(p); }
                    }
                }
                catch (Exception ex) { Log.Write("player gone: 0x" + ex.HResult.ToString("X8")); Restart(); Settings.Set("state", "paused"); }
            }
            Player.Instance.Tell(now, state == "playing", TimeSpan.FromSeconds(at));
            NoteHistory();
            _clock = Clock(at);
            ShowTime();
            ShowSleep();
            if (_infoPage != null && _pages.Contains(_infoPage)) ShowInfo();
            Get<TextBlock>("Length").Text = Clock(length);
            if (_seeking) return;
            Get<ScaleTransform>("SeekFill").ScaleX = length > 0 ? Math.Min(1, at / length) : 0;
            Get<TextBlock>("Elapsed").Text = Clock(at);
        }

        private async void ShowArt(Song song)
        {
            var picture = song.IsLocal ? await song.FileArtAsync(400) : Picture(song.BigThumb);
            if (_shown != song.Id) return;
            Get<Image>("Art").Source = Get<Image>("NowArt").Source = Get<Image>("HomeArt").Source = picture;
            ShowBack();
        }

        private string _clock = "";

        /// <summary>The time on the home tile and in the bar on top of each page; the big title when nothing is playing.</summary>
        private void ShowTime()
        {
            var some = Playing != null;
            Show("BigTitle", !some); Show("TopBar", some); Show("FindTile", !some); Show("NowShade", some);
            Get<TextBlock>("NowTime").Text = some ? _clock : "";
            Get<TextBlock>("TopTime").Text = some ? _clock : "";
            for (var i = _pages.Count - 1; i >= 0; i--)
            {
                var time = _pages[i].FindName("TopTime") as TextBlock;
                if (time != null) time.Text = some ? _clock : "";
            }
        }

        private static ImageSource Picture(string url) { return string.IsNullOrEmpty(url) ? null : new BitmapImage(new Uri(url)); }

        internal static double Seconds(string clock)
        {
            double all = 0;
            foreach (var part in (clock ?? "").Split(':')) { int n; if (int.TryParse(part, out n)) all = all * 60 + n; }
            return all;
        }

        private static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1 ? t.ToString("h\\:mm\\:ss") : t.ToString("m\\:ss");
        }

        private void ShowSeek(double part)
        {
            _seekTo = Math.Max(0, Math.Min(1, part));
            Get<ScaleTransform>("SeekFill").ScaleX = _seekTo;
            Get<TextBlock>("Elapsed").Text = Clock(_seekTo * Seconds(Get<TextBlock>("Length").Text));
        }

        private void SeekTo(double part)
        {
            var state = Settings.Text("state");
            if (state != "playing" && state != "paused") return;
            ShowSeek(part);
            try
            {
                var p = BackgroundMediaPlayer.Current;
                if (p.NaturalDuration <= TimeSpan.Zero) return;
                var to = _seekTo * Length(p);
                p.Position = TimeSpan.FromSeconds(Settings.Number("base") + to);
                Settings.Set("pos", to);
            }
            catch (Exception ex) { Log.Write("seek: 0x" + ex.HResult.ToString("X8")); }
        }

        /// <summary>Joined songs are one long stream for the player: the task says how long this song is.</summary>
        private static double Length(MediaPlayer p) { return Settings.Flag("joined") ? Settings.Number("length") : p.NaturalDuration.TotalSeconds; }

    }
}
