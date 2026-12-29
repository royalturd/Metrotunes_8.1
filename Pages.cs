using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace MetroTunes
{
    /// <summary>Loads the pages, stacks them on one another, and the menu that comes up from the bottom.</summary>
    public sealed partial class App
    {
        // Own drawings on a 24 x 24 field: filled part, drawn part.
        private static readonly Dictionary<string, string[]> Icons = new Dictionary<string, string[]>
        {
            { "gear", new[] { "", "M 6,12 A 6,6 0 1 1 18,12 A 6,6 0 1 1 6,12 Z M 12,2 L 12,6 M 12,18 L 12,22 M 2,12 L 6,12 M 18,12 L 22,12 M 5,5 L 8,8 M 16,16 L 19,19 M 19,5 L 16,8 M 8,16 L 5,19" } },
            { "help", new[] { "", "M 8,9 A 4,4 0 1 1 13.5,12.7 Q 12,13.5 12,15.5 M 12,18 L 12,20.2" } },
            { "play", new[] { "M 8,5 L 8,19 L 19,12 Z", "" } },
            { "pause", new[] { "M 7,5 L 10.5,5 L 10.5,19 L 7,19 Z M 13.5,5 L 17,5 L 17,19 L 13.5,19 Z", "" } },
            { "next", new[] { "M 6,6 L 6,18 L 15,12 Z M 16,6 L 18.5,6 L 18.5,18 L 16,18 Z", "" } },
            { "prev", new[] { "M 18,6 L 18,18 L 9,12 Z M 5.5,6 L 8,6 L 8,18 L 5.5,18 Z", "" } },
            { "shuffle", new[] { "", "M 3,7 L 7,7 L 16,17 L 20,17 M 3,17 L 7,17 L 10,13.7 M 13,10.3 L 16,7 L 20,7 M 18,4 L 21,7 L 18,10 M 18,14 L 21,17 L 18,20" } },
            { "repeat", new[] { "", "M 5,12 L 5,8 L 18,8 M 15,5 L 18,8 L 15,11 M 19,12 L 19,16 L 6,16 M 9,13 L 6,16 L 9,19" } },
            { "blur", new[] { "M 4,12 A 5,5 0 1 1 14,12 A 5,5 0 1 1 4,12 Z", "M 16,7 A 5,5 0 0 1 16,17" } },
            { "screen", new[] { "", "M 3,5 L 21,5 L 21,16 L 3,16 Z M 8,20 L 16,20" } },
            { "lyrics", new[] { "", "M 3,4 L 21,4 L 21,16 L 12,16 L 8,20 L 8,16 L 3,16 Z M 7,8.5 L 17,8.5 M 7,12 L 14,12" } },
            { "up", new[] { "M 4,11 L 7,11 L 7,19 L 4,19 Z M 8.5,11 L 12,4 C 14,4 14.5,5.5 14,7 L 13.5,9.5 L 19,9.5 L 17.5,19 L 8.5,19 Z", "" } },
            { "down", new[] { "M 20,13 L 17,13 L 17,5 L 20,5 Z M 15.5,13 L 12,20 C 10,20 9.5,18.5 10,17 L 10.5,14.5 L 5,14.5 L 6.5,5 L 15.5,5 Z", "" } },
            { "find", new[] { "", "M 14,14 L 20,20 M 3.5,9.5 A 6,6 0 1 1 15.5,9.5 A 6,6 0 1 1 3.5,9.5 Z" } },
            { "tiles", new[] { "M 3,3 L 21,3 L 21,11 L 3,11 Z M 3,13 L 11,13 L 11,21 L 3,21 Z M 13,13 L 21,13 L 21,21 L 13,21 Z", "" } },
            { "bars", new[] { "M 4,14 L 7,14 L 7,20 L 4,20 Z M 9,9 L 12,9 L 12,20 L 9,20 Z M 14,4 L 17,4 L 17,20 L 14,20 Z M 19,11 L 22,11 L 22,20 L 19,20 Z", "" } },
            { "shelf", new[] { "M 4,4 L 8,4 L 8,20 L 4,20 Z M 9.5,4 L 13.5,4 L 13.5,20 L 9.5,20 Z M 15,5 L 18.5,4 L 22.5,19.5 L 19,20.5 Z", "" } },
            { "speaker", new[] { "M 4,9 L 8,9 L 13,5 L 13,19 L 8,15 L 4,15 Z", "M 16,8.5 Q 19,12 16,15.5 M 18.5,6 Q 23.5,12 18.5,18" } },
            { "close", new[] { "", "M 5,5 L 19,19 M 19,5 L 5,19" } },
            { "dots", new[] { "M 3,12 A 2,2 0 1 1 7,12 A 2,2 0 1 1 3,12 Z M 10,12 A 2,2 0 1 1 14,12 A 2,2 0 1 1 10,12 Z M 17,12 A 2,2 0 1 1 21,12 A 2,2 0 1 1 17,12 Z", "" } }
        };

        private static string Icon(string name, string size)
        {
            var i = Icons[name];
            return "<Viewbox Width=\"" + size + "\" Height=\"" + size + "\"><Grid Width=\"24\" Height=\"24\">"
                + (i[0] == "" ? "" : "<Path Fill=\"White\" Data=\"" + i[0] + "\" />")
                + (i[1] == "" ? "" : "<Path Stroke=\"White\" StrokeThickness=\"2\" Data=\"" + i[1] + "\" />") + "</Grid></Viewbox>";
        }

        /// <summary>The bar on top: home, a title, and how far the song is, which opens the player.</summary>
        private static string Top(string title)
        {
            return "<Grid x:Name=\"TopBar\" Canvas.ZIndex=\"1\" Height=\"50\" VerticalAlignment=\"Top\" Background=\"#B3303030\"><Grid.Clip><RectangleGeometry Rect=\"0,0,2000,50\" /></Grid.Clip><Grid.ColumnDefinitions><ColumnDefinition /><ColumnDefinition Width=\"Auto\" /></Grid.ColumnDefinitions>"
                + "<Grid x:Name=\"TopHome\" Width=\"49\" HorizontalAlignment=\"Left\" Background=\"Transparent\">" + Icon("tiles", "21") + "</Grid>"
                + "<Rectangle Width=\"1\" Height=\"37\" Fill=\"#4DFFFFFF\" HorizontalAlignment=\"Left\" Margin=\"49,0,0,0\" />"
                + "<TextBlock x:Name=\"TopTime\" Grid.Column=\"1\" FontFamily=\"Segoe WP\" FontWeight=\"Black\" FontSize=\"76\" CharacterSpacing=\"-15\" Opacity=\"0.7\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" Margin=\"0,-27,0,-80\" />"
                + "<TextBlock x:Name=\"TopTitle\" Text=\"" + title + "\" FontFamily=\"Segoe WP SemiLight\" FontSize=\"16\" Margin=\"60,0,8,0\" VerticalAlignment=\"Center\" TextTrimming=\"CharacterEllipsis\"><TextBlock.RenderTransform><TranslateTransform /></TextBlock.RenderTransform></TextBlock>"
                // The name that slides out while the next one slides in.
                + "<TextBlock x:Name=\"TopOld\" Opacity=\"0\" FontFamily=\"Segoe WP SemiLight\" FontSize=\"16\" Margin=\"60,0,8,0\" VerticalAlignment=\"Center\" TextTrimming=\"CharacterEllipsis\"><TextBlock.RenderTransform><TranslateTransform /></TextBlock.RenderTransform></TextBlock></Grid>";
        }

        private static object LoadXaml(string name)
        {
            using (var reader = new StreamReader(typeof(App).GetTypeInfo().Assembly.GetManifestResourceStream(name + ".xaml")))
            {
                var tile = (int)((Window.Current.Bounds.Width - 48) / 2);   // two across, whatever the phone's width
                var text = reader.ReadToEnd().Replace("\"TILE\"", "\"" + tile + "\"");
                text = Regex.Replace(text, @"\[top ([^\]]*)\]", m => Top(m.Groups[1].Value));
                text = Regex.Replace(text, @"\[icon (\w+) (\d+)\]", m => Icon(m.Groups[1].Value, m.Groups[2].Value));
                return XamlReader.Load(text);
            }
        }

        private readonly List<FrameworkElement> _pages = new List<FrameworkElement>();   // over home, the last one on top
        private FrameworkElement _settingsPage, _infoPage;

        /// <summary>The main page's elements, then those of the pages there is only one of.</summary>
        private T Get<T>(string name) where T : class
        {
            return (_root.FindName(name) ?? (_settingsPage == null ? null : _settingsPage.FindName(name)) ?? (_infoPage == null ? null : _infoPage.FindName(name))) as T;
        }

        private bool PlayerShown { get { return _pages.Contains(Get<Grid>("Player")); } }

        /// <summary>Loads a page's file and wires its top bar.</summary>
        private FrameworkElement NewPage(string file)
        {
            var page = (FrameworkElement)LoadXaml(file);
            WireTop(page);
            return page;
        }

        private void WireTop(FrameworkElement page)
        {
            var title = (TextBlock)page.FindName("TopTitle");
            title.Tag = title.Text;
            ((Grid)page.FindName("TopHome")).Tapped += (s, e) => { e.Handled = true; while (_pages.Count > 0) Close(_pages[_pages.Count - 1], _pages.Count > 1); };
            ((Grid)page.FindName("TopBar")).Tapped += (s, e) => { if (Playing != null) ShowPlayer(true); };
        }

        /// <summary>Puts a page on top: the player comes up from below, the others turn in.</summary>
        private void Open(FrameworkElement page)
        {
            var root = (Grid)_root;
            if (_pages.Count > 0 && _pages[_pages.Count - 1] == page) return;
            _pages.Remove(page);
            _pages.Add(page);
            root.Children.Remove(page);
            root.Children.Add(page);
            page.Visibility = Visibility.Visible;
            page.IsHitTestVisible = true;
            ShowTime();
            FirstName();
            Move(page, true, null);
        }

        private void Close(FrameworkElement page) { Close(page, false); }

        private void Close(FrameworkElement page, bool atOnce)
        {
            if (!_pages.Remove(page)) return;
            if (page == _settingsPage) SettingsClosed();
            page.IsHitTestVisible = false;
            Action gone = () => { if (_pages.Contains(page)) return; page.Visibility = Visibility.Collapsed; if (page.Name != "Player") ((Grid)_root).Children.Remove(page); };
            if (atOnce) gone(); else Move(page, false, gone);
            FirstName();
        }

        private void Move(FrameworkElement page, bool show, Action done)
        {
            var story = new Storyboard();
            var ease = new ExponentialEase { Exponent = 5, EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
            DoubleAnimation move;
            if (page.Name == "Player")
            {
                page.RenderTransform = new TranslateTransform();
                var height = Window.Current.Bounds.Height;
                move = new DoubleAnimation { From = show ? height : 0, To = show ? 0 : height, Duration = TimeSpan.FromMilliseconds(show ? 350 : 220), EasingFunction = ease };
                Storyboard.SetTarget(move, page.RenderTransform);
                Storyboard.SetTargetProperty(move, "Y");
            }
            else
            {
                page.Projection = new PlaneProjection { CenterOfRotationX = 0 };
                move = new DoubleAnimation { From = show ? -80 : 0, To = show ? 0 : -80, Duration = TimeSpan.FromMilliseconds(show ? 350 : 180), EasingFunction = ease };
                Storyboard.SetTarget(move, page.Projection);
                Storyboard.SetTargetProperty(move, "RotationY");
            }
            story.Children.Add(move);
            story.Completed += (s, e) => { if (show && page.Name != "Player" && _pages.Contains(page)) page.Projection = null; if (done != null) done(); };
            story.Begin();
        }

        // ---- the bar on top: the page's name takes turns with the song and the artist

        private const string AppName = "metrotunes";
        private const int TurnTicks = 8;   // of half a second
        private int _name, _nameTicks;     // which of Names() shows, and for how long
        private string _nameSong;
        private Storyboard _slide;

        private void NameTop(FrameworkElement page, string name)
        {
            var title = (TextBlock)page.FindName("TopTitle");
            title.Tag = title.Text = (name ?? "").ToUpperInvariant();
        }

        /// <summary>The page whose bar can be seen; null under the player.</summary>
        private FrameworkElement TopPage { get { return _pages.Count == 0 ? _root : PlayerShown && _pages[_pages.Count - 1] == Get<Grid>("Player") ? null : _pages[_pages.Count - 1]; } }

        /// <summary>Page, song, artist. "metrotunes" is left out while there is a song, and so is a name that is there already.</summary>
        private List<string> Names(string page)
        {
            var names = new List<string>();
            var song = Playing;
            Action<string> add = name => { if (!string.IsNullOrWhiteSpace(name) && !names.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) names.Add(name); };
            if (song == null || page != AppName) add(page);
            if (song != null) { add(song.Title); add(song.Artist); }
            if (names.Count == 0) names.Add(page);
            return names;
        }

        private void FirstName() { _name = _nameTicks = 0; ShowName(false); }

        /// <summary>Every half second. A new song shows its name at once.</summary>
        private void TurnName()
        {
            var song = Playing;
            var key = song == null ? null : song.Id;
            var page = TopPage;
            if (key != _nameSong)
            {
                _nameSong = key;
                _nameTicks = 0;
                _name = song == null || page == null ? 0 : Math.Max(0, Names((string)((TextBlock)page.FindName("TopTitle")).Tag).IndexOf(song.Title));
                ShowName(song != null);
            }
            else if (++_nameTicks >= TurnTicks) { _nameTicks = 0; _name++; ShowName(true); }
        }

        private void ShowName(bool slide)
        {
            var page = TopPage;
            if (page == null) return;
            TextBlock title = (TextBlock)page.FindName("TopTitle"), old = (TextBlock)page.FindName("TopOld");
            var names = Names((string)title.Tag);
            if (_name >= names.Count) _name = 0;
            if (title.Text == names[_name]) return;
            if (_slide != null) _slide.Stop();
            old.Text = title.Text;
            title.Text = names[_name];
            if (!slide) return;
            _slide = new Storyboard();
            Slide(title, 20, 0, 0, 1);
            Slide(old, 0, -20, 1, 0);
            _slide.Begin();
        }

        private void Slide(TextBlock text, double fromY, double toY, double from, double to)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(350);
            var y = new DoubleAnimation { From = fromY, To = toY, Duration = time, EasingFunction = ease };
            Storyboard.SetTarget(y, text.RenderTransform);
            Storyboard.SetTargetProperty(y, "Y");
            var o = new DoubleAnimation { From = from, To = to, Duration = time, EasingFunction = ease };
            Storyboard.SetTarget(o, text);
            Storyboard.SetTargetProperty(o, "Opacity");
            _slide.Children.Add(y);
            _slide.Children.Add(o);
        }

        private void ShowPlayer(bool show)
        {
            var player = Get<Grid>("Player");
            if (show) { if (!PlayerShown) Get<FlipView>("PlayerPages").SelectedIndex = 0; Open(player); } else Close(player);
        }

        /// <summary>Back: the menu, then the page on top. False when only home is left.</summary>
        private bool GoBack()
        {
            if (Get<Grid>("Menu").Visibility == Visibility.Visible) { HideMenu(); return true; }
            if (_pages.Count == 0) return false;
            Close(_pages[_pages.Count - 1]);
            return true;
        }

        // ---- sub headers: tapped, since a swipe already changes the big ones

        private sealed class Heads
        {
            public Action<int> Select;
            public int Selected;
        }

        private Heads MakeHeads(string panel, string[] names, string[] views)
        {
            var host = Get<StackPanel>(panel);
            host.Margin = new Thickness(0, 0, 0, 10);
            var heads = new Heads();
            heads.Select = at =>
            {
                heads.Selected = at;
                for (var i = 0; i < names.Length; i++) { host.Children[i].Opacity = i == at ? 1 : 0.4; Show(views[i], i == at); }
            };
            for (var i = 0; i < names.Length; i++)
            {
                var n = i;
                var head = new Border { Background = new SolidColorBrush(Colors.Transparent), Padding = new Thickness(0, 0, 18, 2), Child = new TextBlock { Text = names[i], Style = (Style)Resources["L"] } };
                head.Tapped += (s, e) => heads.Select(n);
                host.Children.Add(head);
            }
            heads.Select(0);
            return heads;
        }

        // ---- menu

        private sealed class Choice
        {
            public string Text; public Action Do; public bool On;
            public Choice(string text, Action act, bool on = false) { Text = text; Do = act; On = on; }
        }

        private void ShowMenu(params Choice[] choices)
        {
            var menu = Get<Grid>("Menu");
            var list = Get<StackPanel>("MenuItems");
            list.Children.Clear();
            foreach (var choice in choices)
            {
                var c = choice;
                var row = new Border
                {
                    Background = new SolidColorBrush(Colors.Transparent), Padding = new Thickness(19, 11, 19, 13),
                    Child = new TextBlock { Text = c.Text, FontSize = 20, FontFamily = new FontFamily("Segoe WP"), Foreground = c.On ? Accent : new SolidColorBrush(Colors.White) }
                };
                row.Tapped += (s, e) => { e.Handled = true; HideMenu(); c.Do(); };
                list.Children.Add(row);
            }
            list.Children.Insert(0, new Border { Height = 10 });
            list.Children.Add(new Border { Height = 14 });
            var root = (Grid)_root;
            root.Children.Remove(menu);
            root.Children.Add(menu);
            menu.Visibility = Visibility.Visible;
            list.RenderTransform = new TranslateTransform();
            var up = new DoubleAnimation { From = choices.Length * 48, To = 0, Duration = TimeSpan.FromMilliseconds(300), EasingFunction = new ExponentialEase { Exponent = 5 } };
            Storyboard.SetTarget(up, list.RenderTransform);
            Storyboard.SetTargetProperty(up, "Y");
            var story = new Storyboard();
            story.Children.Add(up);
            story.Begin();
        }

        private void HideMenu() { Show("Menu", false); }
    }
}
