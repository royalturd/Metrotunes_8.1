using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MetroTunes.Core;
using Windows.ApplicationModel.Activation;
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
    /// <summary>The whole app: search and queue in a pivot, with the player sliding over them.</summary>
    public sealed partial class App : Application
    {
        private static readonly Brush Accent = new SolidColorBrush(Color.FromArgb(255, 255, 46, 128)), Dim = new SolidColorBrush(Color.FromArgb(68, 0, 0, 0));

        private FrameworkElement _root;
        private DispatcherTimer _timer;
        private List<Song> _queue = new List<Song>(), _results = new List<Song>();
        private string _shown;          // id of the song the bars show
        private int _searches;
        private long _command, _visibleSince, _cancelSeen = Settings.Long("cancelled");
        private bool _seeking, _sending;
        private double _seekTo;

        public static void Main(string[] args) { Application.Start(p => new App()); }

        public App()
        {
            RequestedTheme = ApplicationTheme.Dark;
            UnhandledException += (s, e) => { Log.Write("CRASH " + e.Message + " " + (e.Exception == null ? "" : e.Exception.ToString())); };
        }

        private T Get<T>(string name) where T : class { return _root.FindName(name) as T; }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            if (Window.Current.Content != null) { Window.Current.Activate(); return; }
            Log.Write("app started");
            Resources["MixAccentBrush"] = Accent;
            foreach (var f in new[] { "Normal:Segoe WP", "Light:Segoe WP Light", "SemiLight:Segoe WP SemiLight", "SemiBold:Segoe WP Semibold", "Bold:Segoe WP Bold", "Black:Segoe WP Black" })
                Resources["Font" + f.Split(':')[0]] = new FontFamily(f.Split(':')[1]);
            using (var reader = new StreamReader(typeof(App).GetTypeInfo().Assembly.GetManifestResourceStream("Main.xaml")))
            {
                // Three tiles across, whatever the phone's width.
                var tile = (int)((Window.Current.Bounds.Width - 36) / 3) - 8;
                var problem = "";
                try { _root = (FrameworkElement)XamlReader.Load(reader.ReadToEnd().Replace("\"TILE\"", "\"" + tile + "\"")); }
                catch (Exception ex) { problem = ex.Message; }
                if (problem != "") { await Log.WriteAsync("Main.xaml: " + problem); Exit(); return; }
            }
            Window.Current.Content = _root;
            Wire();
            ShowRecent();
            var hiding = Windows.UI.ViewManagement.StatusBar.GetForCurrentView().HideAsync();   // clock and signal: more room for the app
            Window.Current.Activate();
            _visibleSince = DateTime.UtcNow.Ticks;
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
#if TEST
            RunScript();
#endif
        }

        private void Wire()
        {
            var query = Get<TextBox>("Query");
            query.InputScope = new InputScope();
            query.InputScope.Names.Add(new InputScopeName { NameValue = InputScopeNameValue.Search });
            query.KeyUp += (s, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; StartSearch(query.Text); } };
            query.TextChanged += (s, e) => { if (query.Text == "") ShowRecent(); };
            Get<Grid>("Go").Tapped += (s, e) => StartSearch(query.Text);
            Get<ListView>("Results").ItemClick += (s, e) => PlayResult((Song)e.ClickedItem);
            Get<ListView>("Queue").ItemClick += (s, e) => PlayAt(_queue.IndexOf((Song)e.ClickedItem), 0);

            Get<Grid>("Bar").Tapped += (s, e) => { if (!e.Handled) ShowPlayer(true); };
            Get<Button>("BarPlay").Tapped += (s, e) => { e.Handled = true; PlayPause(); };
            Get<Button>("BarNext").Tapped += (s, e) => { e.Handled = true; Send("next", "", 0); };
            Get<Button>("Play").Click += (s, e) => PlayPause();
            Get<Button>("Next").Click += (s, e) => Send("next", "", 0);
            Get<Button>("Prev").Click += (s, e) => Send("previous", "", 0);
            Get<Button>("ShowQueue").Click += (s, e) => { Get<Pivot>("Tabs").SelectedIndex = 4; Slide("ListPage", false); ShowPlayer(false); };
            Get<Button>("Shuffle").Click += (s, e) => Shuffle();
            Get<Button>("Repeat").Click += (s, e) => { Settings.Set("repeat", !Settings.Flag("repeat")); ShowSwitches(); };
            ShowSwitches();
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
                foreach (var layer in new[] { "SettingsPage", "Player", "ListPage" })
                    if (IsShown(layer)) { Slide(layer, false); if (layer == "SettingsPage") CancelSignIn(); return; }
                e.Handled = false;
                if (Get<Pivot>("Tabs").SelectedIndex != 3) return;
                if (Get<ListView>("Results").Visibility == Visibility.Visible) { e.Handled = true; query.Text = ""; ShowRecent(); }
            };
            Window.Current.VisibilityChanged += (s, e) =>
            {
                if (_timer == null) return;
                if (e.Visible) { _visibleSince = DateTime.UtcNow.Ticks; _timer.Start(); Refresh(); } else _timer.Stop();
            };
        }

        // ---- search

        private static List<string> RecentSearches() { return Settings.Text("recent").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList(); }

        private void ShowRecent()
        {
            _searches++;   // a search still running must not cover this
            var list = Get<StackPanel>("RecentList");
            list.Children.Clear();
            foreach (var text in RecentSearches())
            {
                var row = new Border { Background = new SolidColorBrush(Colors.Transparent), Padding = new Thickness(0, 9, 0, 9), Child = new TextBlock { Text = text, FontSize = 18, TextTrimming = TextTrimming.CharacterEllipsis } };
                row.Tapped += (s, e) => StartSearch(text);
                list.Children.Add(row);
            }
            Show("RecentTitle", list.Children.Count > 0);
            Show("Recent", true); Show("Results", false); Show("Busy", false); Show("Message", false);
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
            Show("Recent", false); Show("Results", false); Show("Message", false); Show("Busy", true);
            var recent = RecentSearches();
            recent.RemoveAll(r => string.Equals(r, text, StringComparison.OrdinalIgnoreCase));
            recent.Insert(0, text);
            Settings.Set("recent", string.Join("\n", recent.Take(8)));

            List<Song> found = null;
            try { found = (await Music.SearchAsync(text, SearchFilter.Songs)).Where(i => i.Track != null).Select(i => Song.From(i.Track)).ToList(); }
            catch (Exception ex) { Log.Write("search failed: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            if (turn != _searches) return;
            Show("Busy", false);
            if (found == null || found.Count == 0)
            {
                Get<TextBlock>("Message").Text = found == null ? "Can't reach YouTube Music. Check your connection and search again." : "No songs found.";
                Show("Message", true);
                return;
            }
            Log.Write("search: " + found.Count + " songs");
            _results = found;
            Mark();
            Get<ListView>("Results").ItemsSource = found;
            Show("Results", true);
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
            Show("QueueEmpty", _queue.Count == 0);
        }

        private Song Playing { get { var i = Settings.Int("index"); return i >= 0 && i < _queue.Count ? _queue[i] : null; } }

        private void Mark()
        {
            var now = Playing;
            foreach (var s in _queue) s.Current = s == now;
            foreach (var s in _results.Concat(_recent).Concat(_list)) s.Current = now != null && s.Id == now.Id;
        }

        private void PlayResult(Song song) { PlayList(_results, song); }

        /// <summary>Makes a list the queue and plays one of its songs.</summary>
        private async void PlayList(List<Song> songs, Song song)
        {
            var at = songs.IndexOf(song);
            if (at < 0) return;
            _queue = songs.Select((s, i) => s.Copy(i)).ToList();
            if (Settings.Flag("shuffle")) { Mix(at); at = 0; }
            await PlayQueueAsync(at);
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
                if (taken && !cancelled) { if (attempt > 1) Log.Write(name + " taken at attempt " + attempt); break; }
                if (cancelled) await Task.Delay(1500);   // let the cancelled task end first
                Log.Write(name + (cancelled ? ": task cancelled at start" : ": not answered") + ", attempt " + attempt);
                Restart();
                await Task.Delay(700);
                if (mine != _command) return;
            }
            _sending = false;
        }

        private void Refresh()
        {
            var now = Playing;
            if (now == null) return;
            Show("Bar", true);
            if (_shown != now.Id)
            {
                _shown = now.Id;
                Mark();
                Get<TextBlock>("BarTitle").Text = Get<TextBlock>("Title").Text = now.Title;
                Get<TextBlock>("BarArtist").Text = Get<TextBlock>("Artist").Text = now.Artist;
                ShowArt(now);
                Get<StackPanel>("Thumbs").Visibility = now.IsLocal ? Visibility.Collapsed : Visibility.Visible;
                ShowRating();
                LoadLyrics(now);
            }
            var state = Settings.Text("state");
            var icon = state == "playing" || state == "loading" ? Symbol.Pause : Symbol.Play;
            Get<SymbolIcon>("PlayIcon").Symbol = icon;
            Get<SymbolIcon>("BarPlayIcon").Symbol = icon;
            Get<TextBlock>("Status").Text = state == "loading" ? "loading..." : state == "failed" ? "This song can't be played. Check your connection." : "";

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
                        if (p.NaturalDuration > TimeSpan.Zero) { at = p.Position.TotalSeconds; length = p.NaturalDuration.TotalSeconds; }
                    }
                }
                catch (Exception ex) { Log.Write("player gone: 0x" + ex.HResult.ToString("X8")); Restart(); Settings.Set("state", "paused"); }
            }
            Player.Instance.Tell(now, state == "playing", TimeSpan.FromSeconds(at));
            NoteHistory();
            Get<TextBlock>("NowTime").Text = Clock(at);
            Get<ScaleTransform>("BarProgress").ScaleX = length > 0 ? Math.Min(1, at / length) : 0;
            Get<TextBlock>("Length").Text = Clock(length);
            if (_seeking) return;
            Get<ScaleTransform>("SeekFill").ScaleX = length > 0 ? Math.Min(1, at / length) : 0;
            Get<TextBlock>("Elapsed").Text = Clock(at);
        }

        private async void ShowArt(Song song)
        {
            Get<TextBlock>("NowName").Text = song.Title;
            Show("NowShade", true);
            ImageSource small, big;
            if (song.IsLocal) { small = await song.FileArtAsync(120); big = await song.FileArtAsync(400); }
            else { small = Picture(song.Thumb); big = Picture(song.BigThumb); }
            if (_shown != song.Id) return;
            Get<Image>("BarArt").Source = small;
            Get<Image>("Art").Source = Get<Image>("BackArt").Source = Get<Image>("NowArt").Source = big;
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
                p.Position = TimeSpan.FromSeconds(_seekTo * p.NaturalDuration.TotalSeconds);
                Settings.Set("pos", _seekTo * p.NaturalDuration.TotalSeconds);
            }
            catch (Exception ex) { Log.Write("seek: 0x" + ex.HResult.ToString("X8")); }
        }

        private void ShowPlayer(bool show) { Slide("Player", show); }

        private readonly HashSet<string> _open = new HashSet<string>();
        private bool IsShown(string layer) { return _open.Contains(layer); }

        /// <summary>Slides a full page up over the others, or down again.</summary>
        private void Slide(string layer, bool show)
        {
            if (!(show ? _open.Add(layer) : _open.Remove(layer))) return;
            var page = Get<Grid>(layer);
            var height = Window.Current.Bounds.Height;
            var move = new TranslateTransform();
            page.RenderTransform = move;
            page.Visibility = Visibility.Visible;
            var slide = new DoubleAnimation { From = show ? height : 0, To = show ? 0 : height, Duration = TimeSpan.FromMilliseconds(250), EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn } };
            Storyboard.SetTarget(slide, move);
            Storyboard.SetTargetProperty(slide, "Y");
            var story = new Storyboard();
            story.Children.Add(slide);
            if (!show) story.Completed += (s, e) => { if (!IsShown(layer)) page.Visibility = Visibility.Collapsed; };
            story.Begin();
        }
    }
}
