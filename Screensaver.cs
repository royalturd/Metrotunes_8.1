using System;
using System.Collections.Generic;
using System.Diagnostics;
using MetroTunes.Core;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.System.Display;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Shapes;

namespace MetroTunes.Services
{
    /// <summary>
    /// Zune HD style now-playing screensaver. After IdleDelay without input while music plays and
    /// the app is in front, a full-screen black page cycles scenes of scrolling song, artist and
    /// album type and slivers of album art (see ZuneScreen).
    ///
    /// The phone must not lock while the screensaver waits or runs, so a DisplayRequest is held
    /// whenever the feature is on, the window is visible and music plays (or the screensaver is
    /// up). It is released when playback stops (after PausedGrace with the screensaver up), when
    /// the app goes to the background or when the setting is turned off, so the normal screen
    /// timeout and lock come back. UI thread only.
    /// </summary>
    public static class Screensaver
    {
        private const string Key = "screensaver";
        private const string DelayKey = "screensaver_delay";
        /// <summary>The choices for "screensaver after", in seconds.</summary>
        public static readonly int[] DelayChoices = { 15, 30, 60, 120, 300 };
        internal static readonly TimeSpan PausedGrace = TimeSpan.FromMinutes(2);

        private static DisplayRequest _request;
        private static bool _held;
        private static bool _armed;
        private static DispatcherTimer _idle;
        private static CoreDispatcher _dispatcher;
        private static ZuneScreen _screen;

        /// <summary>The "screensaver" setting, on by default.</summary>
        public static bool Enabled
        {
            get { return ApplicationData.Current.LocalSettings.Values[Key] as bool? ?? true; }
            set
            {
                ApplicationData.Current.LocalSettings.Values[Key] = value;
                if (_idle != null) Refresh();
            }
        }

        private const string LyricsKey = "screensaver_lyrics";

        /// <summary>The "synced lyrics on the screensaver" setting, off by default.</summary>
        public static bool ShowLyrics
        {
            get { return ApplicationData.Current.LocalSettings.Values[LyricsKey] as bool? ?? false; }
            set { ApplicationData.Current.LocalSettings.Values[LyricsKey] = value; }
        }

        /// <summary>The "screensaver after" setting: idle time before it shows, 30 seconds by default.</summary>
        public static TimeSpan IdleDelay
        {
            get
            {
                var s = ApplicationData.Current.LocalSettings.Values[DelayKey] as int?;
                return TimeSpan.FromSeconds(s.HasValue && s.Value > 0 ? s.Value : 30);
            }
            set
            {
                ApplicationData.Current.LocalSettings.Values[DelayKey] = (int)value.TotalSeconds;
                if (_idle == null) return;
                _idle.Interval = value;
                if (_idle.IsEnabled) { _idle.Stop(); _idle.Start(); }
            }
        }

        /// <summary>"30 sec", "1 min", "5 min".</summary>
        public static string DelayText(TimeSpan d) =>
            d.TotalSeconds < 60 ? (int)d.TotalSeconds + " sec" : (int)d.TotalMinutes + " min";

        public static bool IsShowing => _screen != null;

        /// <summary>Starts watching input and playback. Call once, with the window's root element.</summary>
        public static void Init(UIElement root)
        {
            if (_idle != null || root == null) return;
            _dispatcher = Window.Current.Dispatcher;
            _idle = new DispatcherTimer { Interval = IdleDelay };
            _idle.Tick += (s, e) => { _idle.Stop(); TryShow(); };

            // handledEventsToo: buttons, lists and pivots mark their input handled.
            root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointer), true);
            root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointer), true);
            root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointer), true);
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKey), true);

            Window.Current.VisibilityChanged += (s, e) => Refresh();
            Player.Instance.Changed += (s, e) =>
            {
                var ignored = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, Refresh);
            };
            Refresh();
        }

        /// <summary>Shows the screensaver now (if music plays), without waiting for the idle delay.</summary>
        public static void Show()
        {
            if (_screen != null || _idle == null || !Enabled || !Player.Instance.IsPlaying) return;
            _idle.Stop();
            Hold();
            try
            {
                _screen = new ZuneScreen();
                _screen.Open();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Screensaver failed to open: " + ex);
                ErrorLog.Append(ex);
                _screen = null;
                Refresh();
            }
        }

        /// <summary>Closes the screensaver and starts the idle wait again. False if it was not up.</summary>
        public static bool Dismiss()
        {
            if (!Close()) return false;
            Refresh();
            return true;
        }

        private static void OnPointer(object sender, PointerRoutedEventArgs e) => Activity();

        private static void OnKey(object sender, KeyRoutedEventArgs e) => Activity();

        /// <summary>User input on the page: push the screensaver back by IdleDelay.</summary>
        private static void Activity()
        {
            if (!_armed || _screen != null) return;
            _idle.Stop();
            _idle.Start();
        }

        private static void TryShow()
        {
            if (!Window.Current.Visible) return;
            // Never cover the sign-in code the user is copying to another device.
            if (App.SigningIn) { _idle.Start(); return; }
            Show();
        }

        /// <summary>Re-reads setting, window and playback state; holds or releases the display.</summary>
        private static void Refresh()
        {
            if (_idle == null) return;
            bool on = Enabled && Window.Current.Visible;
            if (!on)
            {
                Close();
                _armed = false;
                _idle.Stop();
                Release();
                return;
            }
            if (_screen != null)
            {
                _screen.Update();
                Hold();
                return;
            }
            _armed = Player.Instance.IsPlaying;
            if (_armed)
            {
                Hold();
                if (!_idle.IsEnabled) _idle.Start();
            }
            else
            {
                _idle.Stop();
                Release();
            }
        }

        /// <summary>Called by the screen once playback has stayed stopped for PausedGrace.</summary>
        internal static void Expire()
        {
            Close();
            Refresh();
        }

        private static bool Close()
        {
            var s = _screen;
            if (s == null) return false;
            _screen = null;
            s.Close();
            return true;
        }

        private static void Hold()
        {
            if (_held) return;
            try
            {
                if (_request == null) _request = new DisplayRequest();
                _request.RequestActive();
                _held = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DisplayRequest.RequestActive failed: " + ex.Message);
            }
        }

        private static void Release()
        {
            if (!_held) return;
            _held = false;
            try { _request.RequestRelease(); }
            catch (Exception ex) { Debug.WriteLine("DisplayRequest.RequestRelease failed: " + ex.Message); }
        }
    }

    /// <summary>
    /// The screensaver itself, after the Zune HD's: three scenes on pure black (AMOLED: unlit
    /// pixels), crossfading every SceneTime.
    ///   1. Lines tilted -28 degrees scrolling both ways: artist light, title bold, album, over the
    ///      title in giant light type, with the play time top left.
    ///   2. Slanted slivers cut from the album art sliding diagonally across.
    ///   3. Big horizontal lines, light and bold, scrolling in alternate directions; one carries the time.
    /// With the lyrics setting on and a song that has timed lyrics, the scenes keep to the top of the
    /// screen and the line being sung stands on plain black below them, with the next one.
    /// Everything moves all the time (burn-in). Built in code; owned by Screensaver.
    /// </summary>
    internal sealed class ZuneScreen
    {
        private static readonly TimeSpan SceneTime = TimeSpan.FromSeconds(8);
        private const double Tilt = -28;
        private const int PoolMax = 12;

        private readonly Random _rnd = new Random();
        private readonly Grid _root = new Grid { Background = new SolidColorBrush(Colors.Black) };
        private readonly Grid _stage = new Grid { IsHitTestVisible = false };   // holds the scenes, to size them together
        private readonly Rectangle _edge = new Rectangle { VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
        private readonly Grid[] _scenes = { new Grid(), new Grid(), new Grid() };
        private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _sceneTimer = new DispatcherTimer { Interval = SceneTime };
        private readonly List<Storyboard> _motion = new List<Storyboard>();
        private readonly List<TextBlock> _times = new List<TextBlock>();
        private readonly List<Run> _timeRuns = new List<Run>();
        private readonly List<string> _pool = new List<string>();
        private readonly Brush _ink = new SolidColorBrush(Color.FromArgb(0xFF, 0xED, 0xEB, 0xF7));

        private double _w, _h, _scale;
        private double _stageH;             // height of the scenes: all of it, or StageShare with lyrics
        private const double StageShare = 0.7;
        private int _scene;
        private string _shownId;
        private string _timeText = "";
        private int _stoppedSeconds;

        public void Open()
        {
            // Full screen (the app hides the phone's status bar itself).
            try
            {
                var view = ApplicationView.GetForCurrentView();
                view.SetDesiredBoundsMode(ApplicationViewBoundsMode.UseCoreWindow);
            }
            catch (Exception ex) { Debug.WriteLine("full screen: " + ex.Message); }

            var b = Window.Current.Bounds;
            _w = b.Width;
            _h = b.Height;
            try { _scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel; }
            catch { _scale = 2; }
            if (_scale <= 0) _scale = 1;

            _root.Width = _w;
            _root.Height = _h;
            _root.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, _w, _h) };
            _root.Opacity = 0;
            foreach (var s in _scenes)
            {
                s.IsHitTestVisible = false;
                s.Opacity = 0;
                s.Visibility = Visibility.Collapsed;
                _stage.Children.Add(s);
            }
            // Where the scenes end above the lyrics they fade into the black.
            _edge.Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Colors.Black, Offset = 1 },
                },
            };
            _stage.Children.Add(_edge);
            _stage.VerticalAlignment = VerticalAlignment.Top;
            _root.Children.Add(_stage);
            BuildLyrics();
            SizeStage();
            _scenes[0].Opacity = 1;
            _scenes[0].Visibility = Visibility.Visible;
            _root.PointerPressed += (s, e) => { e.Handled = true; Screensaver.Dismiss(); };
            _root.KeyDown += (s, e) => { e.Handled = true; Screensaver.Dismiss(); };

            Update();

            Grid.SetRowSpan(_root, 9);
            _host.Children.Add(_root);
            Window.Current.SizeChanged += OnSizeChanged;
            Fade(_root, 0, 1, 800);

            _clock.Tick += (s, e) => OnClock();
            _sceneTimer.Tick += (s, e) => NextScene();
            _lyricTimer.Tick += (s, e) => MarkLyric();
            _clock.Start();
            _sceneTimer.Start();
        }

        public void Close()
        {
            Window.Current.SizeChanged -= OnSizeChanged;
            _clock.Stop();
            _sceneTimer.Stop();
            _closed = true;
            _lyricTimer.Stop();
            _drift?.Stop();
            StopMotion();
            _host.Children.Remove(_root);
            _root.Children.Clear();
            _stage.Children.Clear();
            try
            {
                var view = ApplicationView.GetForCurrentView();
                view.SetDesiredBoundsMode(ApplicationViewBoundsMode.UseVisible);
            }
            catch (Exception ex) { Debug.WriteLine("full screen: " + ex.Message); }
        }

        /// <summary>Going full screen (or rotating) resizes the window: lay the scenes out again.</summary>
        private void OnSizeChanged(object sender, WindowSizeChangedEventArgs e)
        {
            _w = e.Size.Width;
            _h = e.Size.Height;
            _root.Width = _w;
            _root.Height = _h;
            _root.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, _w, _h) };
            SizeLyrics();
            SizeStage();
            var t = Player.Instance.Current;
            if (t != null) Build(t);
        }

        /// <summary>New track (or playback state): rebuild the scenes for it.</summary>
        public void Update()
        {
            var t = Player.Instance.Current;
            UpdateTime();
            if (t == null || t.VideoId == _shownId) return;
            _shownId = t.VideoId;
            FillPool(t);
            Build(t);
            LoadLyrics(t);
        }

        // ---------------------------------------------------------------- lyrics

        private readonly DispatcherTimer _lyricTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private readonly StackPanel _lyrics = new StackPanel { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
        private readonly TextBlock _lineNow = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.WordEllipsis };
        private readonly TextBlock _lineNext = new TextBlock { TextTrimming = TextTrimming.WordEllipsis, Opacity = 0.6 };
        private Storyboard _drift;
        private List<LyricLine> _lines;     // the song's timed lyrics, or null
        private int _line = -2;             // the one shown; -1 is before the first
        private bool _closed;
        private readonly Grid _host = (Grid)Window.Current.Content;   // on top of the pages

        private void BuildLyrics()
        {
            _lineNow.FontFamily = _lineNext.FontFamily = Font("FontNormal");
            _lineNow.FontWeight = Windows.UI.Text.FontWeights.Bold;
            _lineNow.Foreground = (Brush)Application.Current.Resources["MixAccentBrush"];
            _lineNext.Foreground = _ink;
            _lyrics.Children.Add(_lineNow);
            _lyrics.Children.Add(_lineNext);
            var move = new TranslateTransform();
            _lyrics.RenderTransform = move;
            _root.Children.Add(_lyrics);
            SizeLyrics();
        }

        private void SizeLyrics()
        {
            _lyrics.Margin = new Thickness(18, Math.Round(_h * (StageShare + 0.03)), 18, 0);
            _lineNow.FontSize = Math.Round(_h * 0.045);
            _lineNext.FontSize = Math.Round(_h * 0.03);
            _lineNext.Margin = new Thickness(0, Math.Round(_h * 0.015), 0, 0);
            // Slowly up and down, so the text never rests on the same pixels.
            _drift?.Stop();
            var a = Anim(_lyrics.RenderTransform, "Y", 0, _h * 0.025, 45);
            a.AutoReverse = true;
            _drift = new Storyboard();
            _drift.Children.Add(a);
            _drift.Begin();
        }

        /// <summary>Gives the scenes the whole screen, or the top of it when there are lyrics. True if that changed.</summary>
        private bool SizeStage()
        {
            double h = _lines != null ? Math.Round(_h * StageShare) : _h;
            _edge.Height = Math.Round(_h * 0.08);
            _edge.Visibility = Ui.Show(_lines != null);
            if (h == _stageH && _stage.Width == _w) return false;
            _stageH = h;
            _stage.Width = _w;
            _stage.Height = h;
            _stage.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, _w, h) };
            return true;
        }

        private async void LoadLyrics(Track t)
        {
            _lyricTimer.Stop();
            _lines = null;
            _line = -2;
            _lineNow.Text = _lineNext.Text = "";
            if (!Screensaver.ShowLyrics) return;

            List<LyricLine> lines = null;
            try { lines = (await Music.LyricsForAsync(t))?.Lines; }
            catch (Exception ex) { Debug.WriteLine("screensaver lyrics: " + ex.Message); }
            if (_closed || _shownId != t.VideoId) return;   // closed, or the song changed while loading

            _lines = lines;
            if (SizeStage())
            {
                Build(t);
                Fade(_stage, 0, 1, 800);
            }
            if (lines == null) return;
            MarkLyric();
            _lyricTimer.Start();
        }

        private void MarkLyric()
        {
            if (_lines == null) return;
            int i = Lyrics.LineAt(_lines, Player.Instance.Position);
            if (i == _line) return;
            _line = i;
            _lineNow.Text = i >= 0 ? _lines[i].Text : "";
            _lineNext.Text = i + 1 < _lines.Count ? _lines[i + 1].Text : "";
            Fade(_lineNow, 0.3, 1, 250);
        }

        // ---------------------------------------------------------------- scenes

        private void Build(Track t)
        {
            StopMotion();
            _times.Clear();
            _timeRuns.Clear();
            foreach (var s in _scenes) s.Children.Clear();

            var title = Ui.Upper(string.IsNullOrEmpty(t.Title) ? "music" : t.Title);
            var artist = Ui.Upper(t.Artist);
            var album = Ui.Upper(t.Album);
            BuildDiagonal(title, artist, album);
            BuildSlivers();
            BuildLines(title, artist, album);
        }

        /// <summary>Scene 1: tilted lines over giant type, the time top left.</summary>
        private void BuildDiagonal(string title, string artist, string album)
        {
            // An oversized canvas turned about its centre, so the tilted rows reach every edge.
            double cw = _w * 2.2, ch = _stageH * 1.4;
            var tilted = new Canvas
            {
                Width = cw,
                Height = ch,
                Margin = new Thickness(-_w * 0.6, -_stageH * 0.2, -_w * 0.6, -_stageH * 0.2),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = Tilt },
            };
            _scenes[0].Children.Add(tilted);

            double giant = Math.Round(_stageH * 0.42);
            double mid = Math.Round(_stageH * 0.05);
            if (!string.IsNullOrEmpty(album))
                Marquee(tilted, cw, ch * 0.30, 0.8, true, 28,
                    R(album + "   ", "FontBold", mid * 1.25));
            Marquee(tilted, cw, ch * 0.37, 0.95, false, 40,
                R(string.IsNullOrEmpty(artist) ? "" : artist + " ", "FontLight", mid),
                R(title + (string.IsNullOrEmpty(album) ? "" : " (" + album + ")") + "   ", "FontBold", mid));
            Marquee(tilted, cw, ch * 0.40, 0.9, true, 22,
                R(title + "  ", "FontLight", giant)).LineHeight = giant;

            var time = new TextBlock
            {
                FontFamily = Font("FontLight"),
                FontSize = Math.Round(_stageH * 0.072),
                Foreground = _ink,
                Opacity = 0.9,
                Margin = new Thickness(14, 36, 0, 0),   // clear of the status bar if it shows
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            _times.Add(time);
            _scenes[0].Children.Add(time);
        }

        /// <summary>Scene 2: slanted slivers of album art sliding up across the screen.</summary>
        private void BuildSlivers()
        {
            var host = new Canvas();
            _scenes[1].Children.Add(host);
            double len = _w * 1.45;
            double[] heights = { 0.23, 0.14, 0.09, 0.17, 0.11 };
            double[] secs = { 9, 11, 7, 13, 10 };
            for (int i = 0; i < heights.Length; i++)
            {
                var url = _pool.Count > 0 ? _pool[i % _pool.Count] : null;
                var sliver = new Border
                {
                    Width = len,
                    Height = Math.Round(_stageH * heights[i]),
                    Background = ArtBrush(url, len),
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                };
                var move = new CompositeTransform { Rotation = Tilt };
                sliver.RenderTransform = move;
                Canvas.SetLeft(sliver, (_w - len) / 2);
                Canvas.SetTop(sliver, _stageH * (0.1 + 0.18 * i));
                host.Children.Add(sliver);

                // Bottom left to top right along the tilt, each at its own pace and phase.
                var sb = new Storyboard();
                sb.Children.Add(Anim(move, "TranslateX", -_w * 1.2, _w * 1.2, secs[i]));
                sb.Children.Add(Anim(move, "TranslateY", _stageH * 0.64, -_stageH * 0.64, secs[i]));
                sb.Begin();
                sb.Seek(TimeSpan.FromSeconds(secs[i] * _rnd.NextDouble()));
                _motion.Add(sb);
            }
        }

        /// <summary>Scene 3: four big lines scrolling in alternate directions, one with the time.</summary>
        private void BuildLines(string title, string artist, string album)
        {
            var host = new Canvas();
            _scenes[2].Children.Add(host);
            double size = Math.Round(_stageH * 0.1);
            double top = _stageH * 0.3, step = size * 1.03;
            var who = string.IsNullOrEmpty(artist) ? title : artist;
            Marquee(host, _w, top, 0.9, true, 30, R(title + "  ", "FontLight", size));
            Marquee(host, _w, top + step, 1, false, 36,
                R((string.IsNullOrEmpty(album) ? title : album) + "  ", "FontBold", size));
            var timeRun = R(_timeText, "FontLight", size);
            _timeRuns.Add(timeRun);
            Marquee(host, _w, top + step * 2, 0.9, true, 26, timeRun, R("  " + who + "  ", "FontLight", size));
            Marquee(host, _w, top + step * 3, 0.85, false, 22, R(who + "  " + title + "  ", "FontLight", size));
        }

        // ---------------------------------------------------------------- helpers

        private Run R(string text, string font, double size) => new Run
        {
            Text = text ?? "",
            FontFamily = Font(font),
            FontWeight = font == "FontBold" ? Windows.UI.Text.FontWeights.Bold : Windows.UI.Text.FontWeights.Normal,
            FontSize = size,
        };

        /// <summary>
        /// One endless scrolling line at y on host: the runs repeated until they cover the width
        /// plus one repeat, slid by exactly one repeat and started over (seamless).
        /// </summary>
        private TextBlock Marquee(Panel host, double width, double y, double opacity, bool leftward,
                                  double pxPerSec, params Run[] unit)
        {
            var probe = new TextBlock { TextWrapping = TextWrapping.NoWrap };
            foreach (var r in unit) probe.Inlines.Add(Copy(r));
            probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            double period = Math.Max(1, probe.DesiredSize.Width);

            var line = new TextBlock
            {
                TextWrapping = TextWrapping.NoWrap,
                Foreground = _ink,
                Opacity = opacity,
                IsHitTestVisible = false,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            };
            int repeats = Math.Max(2, (int)Math.Ceiling(width / period) + 1);
            for (int i = 0; i < repeats; i++)
                foreach (var r in unit)
                {
                    // The live time run is updated in place: keep it, copy the rest.
                    var piece = i == 0 ? r : Copy(r);
                    if (i > 0 && _timeRuns.Contains(r)) _timeRuns.Add(piece);
                    line.Inlines.Add(piece);
                }
            line.LineHeight = unit[0].FontSize * 1.05;
            Canvas.SetTop(line, y);
            host.Children.Add(line);

            var tt = new TranslateTransform();
            line.RenderTransform = tt;
            var secs = period / pxPerSec;
            var sb = new Storyboard();
            sb.Children.Add(Anim(tt, "X", leftward ? 0 : -period, leftward ? -period : 0, secs));
            sb.Begin();
            sb.Seek(TimeSpan.FromSeconds(secs * _rnd.NextDouble()));
            _motion.Add(sb);
            return line;
        }

        private static Run Copy(Run r) => new Run
        {
            Text = r.Text,
            FontFamily = r.FontFamily,
            FontWeight = r.FontWeight,
            FontSize = r.FontSize,
        };

        private static DoubleAnimation Anim(DependencyObject target, string prop, double from, double to, double secs)
        {
            var a = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromSeconds(Math.Max(1, secs))),
                RepeatBehavior = RepeatBehavior.Forever,
            };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, prop);
            return a;
        }

        /// <summary>A crop of the art: fills the sliver, anchored at a random edge.</summary>
        private Brush ArtBrush(string url, double width)
        {
            if (Ui.Img(url) == null) return _ink;
            return new ImageBrush
            {
                ImageSource = Ui.Bitmap(url, (int)Math.Ceiling(width * _scale)),
                Stretch = Stretch.UniformToFill,
                AlignmentX = (AlignmentX)_rnd.Next(3),
                AlignmentY = (AlignmentY)_rnd.Next(3),
            };
        }

        private void StopMotion()
        {
            foreach (var sb in _motion) sb.Stop();
            _motion.Clear();
        }

        // ---------------------------------------------------------------- time and scene changes

        private void OnClock()
        {
            UpdateTime();
            if (Player.Instance.IsPlaying) _stoppedSeconds = 0;
            else if (++_stoppedSeconds >= (int)Screensaver.PausedGrace.TotalSeconds)
            {
                // Stopped for a while: let the phone time out and lock as usual.
                Screensaver.Expire();
            }
        }

        private void UpdateTime()
        {
            var text = Ui.Time(Player.Instance.Position);
            if (text == _timeText) return;
            bool widthChange = text.Length != _timeText.Length;
            _timeText = text;
            foreach (var t in _times) t.Text = text;
            foreach (var r in _timeRuns) r.Text = text;
            // 9:59 -> 10:00 changes the line's width: rebuild so the loop stays seamless.
            var cur = Player.Instance.Current;
            if (widthChange && _timeRuns.Count > 0 && cur != null) Build(cur);
        }

        private void NextScene()
        {
            var from = _scenes[_scene];
            _scene = (_scene + 1) % _scenes.Length;
            var to = _scenes[_scene];
            to.Visibility = Visibility.Visible;
            Fade(to, 0, 1, 1400);
            Fade(from, 1, 0, 1400).Completed += (s, e) =>
            {
                if (_scenes[_scene] != from) from.Visibility = Visibility.Collapsed;
            };
        }

        private static Storyboard Fade(UIElement el, double from, double to, int ms)
        {
            var a = new DoubleAnimation { From = from, To = to, Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
            Storyboard.SetTarget(a, el);
            Storyboard.SetTargetProperty(a, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(a);
            sb.Begin();
            return sb;
        }

        // ---------------------------------------------------------------- art

        /// <summary>Art for the slivers: the current song first, then the queue, then recently played.</summary>
        private void FillPool(Track current)
        {
            _pool.Clear();
            AddToPool(current.ThumbUrl);
            foreach (var t in Player.Instance.Queue)
            {
                if (_pool.Count >= PoolMax) break;
                AddToPool(t.ThumbUrl);
            }
            foreach (var t in Recent.Tracks()) AddToPool(t.ThumbUrl);
        }

        private void AddToPool(string url)
        {
            if (_pool.Count < PoolMax && Ui.Img(url) != null && !_pool.Contains(url)) _pool.Add(url);
        }

        private static FontFamily Font(string key) => (FontFamily)Application.Current.Resources[key];
    }
}
