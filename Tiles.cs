using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace MetroTunes
{
    /// <summary>The home tiles turn over now and then, like those on the start screen. (That one is done by the audio task.)</summary>
    public sealed partial class App
    {
        private sealed class LiveTile
        {
            public Grid Faces;
            /// <summary>Gets the other side ready and says what to do at the moment the tile stands on edge; null to stay as it is.</summary>
            public Func<Task<Action>> Turn;
        }

        private readonly DispatcherTimer _tileTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private readonly List<LiveTile> _live = new List<LiveTile>();
        private readonly Random _random = new Random();
        private int _lastTile = -1;
        private bool _turning;

        private void StartTiles()
        {
            var text = new StackPanel { Margin = new Thickness(10, 4, 8, 0) };
            TextBlock title = new TextBlock { Style = (Style)Resources["B"], TextWrapping = TextWrapping.Wrap, LineHeight = 30, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 90 },
                artist = new TextBlock { Style = (Style)Resources["N"], TextWrapping = TextWrapping.Wrap, MaxHeight = 44, Margin = new Thickness(0, 4, 0, 0) };
            text.Children.Add(title);
            text.Children.Add(artist);
            var words = new Grid { Background = Accent };
            words.Children.Add(text);
            AddTile("NowTile", words, back =>
            {
                var song = Playing;
                if (song == null) return Task.FromResult<Action>(back.Visibility == Visibility.Visible ? () => back.Visibility = Visibility.Collapsed : (Action)null);
                return Task.FromResult<Action>(() => { title.Text = song.Title; artist.Text = song.Artist; Swap(back); });
            });
            AddCovers("PlayMe", "play me", () => (_liked.Count > 0 ? _liked : _recent).Where(s => !s.IsLocal && s.Thumb != "").Select(s => (Func<Task<ImageSource>>)(() => Remote(s.Thumb))).ToList());
            AddCovers("MixesTile", "mixes", () => _shelves.SelectMany(s => s.Items).Where(i => !string.IsNullOrEmpty(i.ThumbUrl)).Select(i => (Func<Task<ImageSource>>)(() => Remote(i.ThumbUrl))).ToList());
            AddCovers("MusicTile", "my music", () => _liked.Count > 0 ? _liked.Where(s => s.Thumb != "").Select(s => (Func<Task<ImageSource>>)(() => Remote(s.Thumb))).ToList()
                : _phone.Select(s => (Func<Task<ImageSource>>)(() => s.FileArtAsync(200))).ToList());
            for (var i = 0; i < 3; i++)
            {
                var image = Get<Image>("Recent" + i + "Art");
                AddTile("Recent" + i, null, back =>
                {
                    var shown = Enumerable.Range(0, 3).Select(n => Get<Image>("Recent" + n + "Art").Tag as Song).ToList();
                    var others = _recent.Skip(1).Where(s => shown.All(o => o == null || o.Id != s.Id)).ToList();
                    if (others.Count == 0) return Task.FromResult<Action>(null);
                    var next = others[_random.Next(others.Count)];
                    return Task.FromResult<Action>(() => ShowTile(image, next));
                });
            }
            _tileTimer.Tick += (s, e) => TurnOne();
            _tileTimer.Start();
        }

        private static Task<ImageSource> Remote(string url) { return Task.FromResult(Picture(Song.Sized(url, 226), 226)); }

        /// <summary>A tile whose other side is one of many covers, with its name on it.</summary>
        private void AddCovers(string button, string name, Func<List<Func<Task<ImageSource>>>> covers)
        {
            var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var strip = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0x2E, 0x80)), Height = 34, VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = name, FontFamily = new FontFamily("Segoe WP Semibold"), FontSize = 18.14, Margin = new Thickness(10, 0, 0, 8), VerticalAlignment = VerticalAlignment.Bottom }
            };
            var side = new Grid { Background = Accent };
            side.Children.Add(image);
            side.Children.Add(strip);
            AddTile(button, side, async back =>
            {
                if (back.Visibility == Visibility.Visible) return () => Swap(back);   // the plain side again
                var all = covers();
                if (all.Count == 0) return null;
                var picture = await all[_random.Next(all.Count)]();
                if (picture == null) return null;
                image.Source = picture;
                return () => Swap(back);
            });
        }

        private static void Swap(UIElement back) { back.Visibility = back.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; }

        private void AddTile(string button, Grid back, Func<Grid, Task<Action>> turn)
        {
            var tile = Get<Button>(button);
            var front = (UIElement)tile.Content;
            tile.Content = null;
            var faces = new Grid();
            faces.Children.Add(front);
            if (back != null) { back.Visibility = Visibility.Collapsed; faces.Children.Add(back); }
            tile.Content = faces;
            _live.Add(new LiveTile { Faces = faces, Turn = () => turn(back) });
        }

        /// <summary>One tile at a time, and only while they can be seen.</summary>
        private async void TurnOne()
        {
            if (_turning || _pages.Count > 0 || Get<Pivot>("Tabs").SelectedIndex != 0) return;
            _turning = true;
            try
            {
                int at;
                do at = _random.Next(_live.Count); while (at == _lastTile);
                _lastTile = at;
                var tile = _live[at];
                var swap = await tile.Turn();
                if (swap == null) return;
                var edge = new PlaneProjection();
                tile.Faces.Projection = edge;
                await Rotate(edge, 0, 90, EasingMode.EaseIn);
                swap();
                await Rotate(edge, -90, 0, EasingMode.EaseOut);
                tile.Faces.Projection = null;
            }
            catch (Exception ex) { Log.Write("tile: " + ex.Message); }
            finally { _turning = false; }
        }

        private static Task Rotate(PlaneProjection what, double from, double to, EasingMode mode)
        {
            var done = new TaskCompletionSource<bool>();
            var turn = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(250), EasingFunction = new QuadraticEase { EasingMode = mode } };
            Storyboard.SetTarget(turn, what);
            Storyboard.SetTargetProperty(turn, "RotationX");
            var story = new Storyboard();
            story.Children.Add(turn);
            story.Completed += (s, e) => done.TrySetResult(true);
            story.Begin();
            return done.Task;
        }
    }
}
