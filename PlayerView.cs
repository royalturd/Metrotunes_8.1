using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using MetroTunes.Services;
using Windows.Graphics.Imaging;
using Windows.Networking.Connectivity;
using Windows.Phone.Media.Devices;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;

namespace MetroTunes
{
    /// <summary>The player's menu, its blurred background, the sleep timer, and the audio info page.</summary>
    public sealed partial class App
    {
        private void ShowPlayerMenu()
        {
            var song = Playing;
            var all = new List<Choice> { new Choice(LyricsInView ? "hide lyrics" : "show lyrics", ToggleLyrics) };
            if (song != null && !song.IsLocal) all.Add(new Choice("refresh mix", () => PlayRadio(song)));
            if (song != null) all.Add(new Choice("more from this artist", () => OpenArtistOf(song)));
            all.Add(new Choice("sleep timer" + (Settings.Long("sleep_at") != 0 ? ": on" : ""), ChooseSleep));
            all.Add(new Choice("screensaver after: " + Screensaver.DelayText(Screensaver.IdleDelay), ChooseDelay));
            all.Add(new Choice("audio settings", () => OpenSettings(true)));
            all.Add(new Choice("audio info", OpenInfo));
            ShowMenu(all.ToArray());
        }

        // ---- the screensaver button: a tap turns it on or off, holding it shows it at once

        private bool _heldSaver;   // a hold can end in a click too; that one must not switch
        private int _saverNote;

        private void WireSaver()
        {
            var button = Get<Button>("Saver");
            button.AddHandler(UIElement.PointerPressedEvent, new Windows.UI.Xaml.Input.PointerEventHandler((s, e) => _heldSaver = false), true);
            button.Click += (s, e) => { if (!_heldSaver) SwitchSaver(); };
            button.Holding += (s, e) => { if (e.HoldingState == Windows.UI.Input.HoldingState.Started) { _heldSaver = true; PreviewSaver(); } };
        }

        private void SwitchSaver()
        {
            Screensaver.Enabled = !Screensaver.Enabled;
            ShowSwitches();
            NoteSaver(Screensaver.Enabled ? "screensaver on, after " + Screensaver.DelayText(Screensaver.IdleDelay) + ". hold to see it now." : "screensaver off");
        }

        private void PreviewSaver()
        {
            if (!Screensaver.Enabled) { Screensaver.Enabled = true; ShowSwitches(); }
            if (Player.Instance.IsPlaying) Screensaver.Show(); else NoteSaver("the screensaver shows while a song plays.");
        }

        /// <summary>Says for a few seconds, under the song's name, what the button did.</summary>
        private async void NoteSaver(string text)
        {
            var mine = ++_saverNote;
            Get<TextBlock>("SaverNote").Text = text;
            Show("SaverNote", true);
            await Task.Delay(4000);
            if (mine == _saverNote) Show("SaverNote", false);
        }

        private void ChooseDelay()
        {
            ShowMenu(Screensaver.DelayChoices.Select(d => TimeSpan.FromSeconds(d)).Select(d => new Choice(Screensaver.DelayText(d), () => Screensaver.IdleDelay = d, d == Screensaver.IdleDelay)).ToArray());
        }

        // ---- sleep timer; the audio task does the stopping, so it works with the app closed

        private void ChooseSleep()
        {
            var at = Settings.Long("sleep_at");
            var all = new List<Choice> { new Choice("off", () => SetSleep(0), at == 0) };
            foreach (var m in new[] { 15, 30, 45, 60 }) all.Add(new Choice(m == 60 ? "1 hour" : m + " minutes", () => SetSleep(DateTime.UtcNow.AddMinutes(m).Ticks), at > 0 && Settings.Int("sleep_choice") == m));
            all.Add(new Choice("end of this song", () => SetSleep(-1), at == -1));
            ShowMenu(all.ToArray());
        }

        private void SetSleep(long at)
        {
            Settings.Set("sleep_at", at);
            Settings.Set("sleep_choice", at > 0 ? (int)Math.Round((new DateTime(at) - DateTime.UtcNow).TotalMinutes) : 0);
            Log.Write("sleep timer: " + (at == 0 ? "off" : at < 0 ? "end of song" : Settings.Int("sleep_choice") + " min"));
            if (Settings.Text("state") == "playing") Send("queue", "", 0);   // takes a song already joined on out again, or lets it be added
            ShowSleep();
        }

        private void ShowSleep()
        {
            var at = Settings.Long("sleep_at");
            var left = at > 0 ? new DateTime(at) - DateTime.UtcNow : TimeSpan.Zero;
            if (at > 0 && left < TimeSpan.Zero) left = TimeSpan.Zero;
            Show("SleepNote", at != 0);
            Get<TextBlock>("SleepNote").Text = at < 0 ? "sleep after this song" : "sleep in " + Clock(left.TotalSeconds);
        }

        // ---- the background

        private string _backFor;

        private async void ShowBack()
        {
            var song = Playing;
            var image = Get<Image>("BackArt");
            var blur = !Settings.Flag("no_blur");
            var wanted = _backFor = song == null ? "" : song.Id + blur;
            if (!blur || song == null) { image.Source = Get<Image>("Art").Source; return; }
            ImageSource picture = null;
            try { picture = await BlurredAsync(song); }
            catch (Exception ex) { Log.Write("blur: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            if (_backFor == wanted) image.Source = picture ?? Get<Image>("Art").Source;
        }

        /// <summary>There is no blur effect on 8.1: the cover is read very small, smoothed, and stretched.</summary>
        private static async Task<ImageSource> BlurredAsync(Song song)
        {
            const uint side = 60;
            byte[] pixels;
            IRandomAccessStream stream = null;
            try
            {
                if (song.IsLocal)
                {
                    var cover = await song.CoverBytesAsync();
                    if (cover == null) return null;
                    stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(cover.AsBuffer());
                    stream.Seek(0);
                }
                else if (string.IsNullOrEmpty(song.Thumb)) return null;
                else stream = await RandomAccessStreamReference.CreateFromUri(new Uri(song.Thumb)).OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var shape = new BitmapTransform { ScaledWidth = side, ScaledHeight = side, InterpolationMode = BitmapInterpolationMode.Fant };
                pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, shape, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            }
            finally { if (stream != null) stream.Dispose(); }
            await Task.Run(() => { for (var i = 0; i < 3; i++) { Smooth(pixels, (int)side, 4, (int)side * 4); Smooth(pixels, (int)side, (int)side * 4, 4); } });
            var picture = new WriteableBitmap((int)side, (int)side);
            using (var to = picture.PixelBuffer.AsStream()) to.Write(pixels, 0, pixels.Length);
            picture.Invalidate();
            return picture;
        }

        /// <summary>Each pixel becomes the mean of those around it in a line; three times over is close to a real blur.</summary>
        private static void Smooth(byte[] p, int side, int step, int nextLine)
        {
            const int reach = 3;
            var line = new int[side];
            for (var y = 0; y < side; y++)
                for (var c = 0; c < 4; c++)
                {
                    var start = y * nextLine + c;
                    for (var x = 0; x < side; x++) line[x] = p[start + x * step];
                    for (var x = 0; x < side; x++)
                    {
                        var sum = 0;
                        for (var d = -reach; d <= reach; d++) sum += line[Math.Max(0, Math.Min(side - 1, x + d))];
                        p[start + x * step] = (byte)(sum / (reach * 2 + 1));
                    }
                }
        }

        // ---- audio info

        private void OpenInfo()
        {
            if (_infoPage == null) _infoPage = NewPage("AudioInfo");
            _infoFor = null;
            ShowInfo();
            Open(_infoPage);
        }

        private string _infoFor;

        private void ShowInfo()
        {
            if (_infoPage == null) return;
            var song = Playing;
            string stream = Settings.Text("stream"), device = Device();
            bool joined = Settings.Flag("joined"), some = song != null && stream != "" && Settings.Text("state") != "loading";
            var key = (song == null ? "" : song.Id) + stream + device + joined + some + Network() + Settings.Int("crossfade");
            if (key == _infoFor) return;
            _infoFor = key;
            Get<TextBlock>("InfoDevice").Text = device;
            Get<TextBlock>("InfoSong").Text = song == null ? "nothing playing" : song.Title + " \u00B7 " + song.Artist;

            var path = Get<StackPanel>("InfoPath");
            path.Children.Clear();
            var source = !some ? "starts with the next song" : song.IsLocal ? System.IO.Path.GetExtension(song.Path).TrimStart('.').ToLower() + " file" : stream.Replace(", ", " \u00B7 ") + (joined ? " \u00B7 44.1 khz" : "");
            AddStep(path, "SOURCE", source, some, some);
            AddStep(path, "DECODER", "windows media \u00B7 pcm", some, false);
            AddStep(path, "MIXER", "windows phone", false, false);
            AddStep(path, "DEVICE", device, false, null);

            var rows = Get<StackPanel>("InfoStream");
            rows.Children.Clear();
            if (!some) AddLine(rows, "stream", song == null ? "nothing playing" : "not opened yet");
            else if (song.IsLocal) { AddLine(rows, "format", System.IO.Path.GetExtension(song.Path).TrimStart('.').ToLower()); AddLine(rows, "from", "this phone"); }
            else
            {
                AddLine(rows, "format", "aac, m4a");
                AddLine(rows, "bitrate", stream.Replace("aac, ", ""));
                if (joined) AddLine(rows, "sample rate", "44.1 khz");
            }
            if (some)
            {
                var fade = Settings.Int("crossfade");
                AddLine(rows, "length", Get<TextBlock>("Length").Text);
                AddLine(rows, "next song", !joined ? "after a short gap" : fade > 0 && (!Settings.Flag("in_order") || Settings.Flag("shuffle")) ? "crossfade, " + fade + " s" : "gapless");
            }
            var net = Get<StackPanel>("InfoNetwork");
            net.Children.Clear();
            AddLine(net, "network", Network());
        }

        private static string Device()
        {
            try
            {
                switch (AudioRoutingManager.GetDefault().GetAudioEndpoint())
                {
                    case AudioRoutingEndpoint.Speakerphone: return "phone speaker";
                    case AudioRoutingEndpoint.Earpiece: return "earpiece";
                    case AudioRoutingEndpoint.WiredHeadset: case AudioRoutingEndpoint.WiredHeadsetSpeakerOnly: return "headphones";
                    case AudioRoutingEndpoint.Bluetooth: case AudioRoutingEndpoint.BluetoothWithNoiseAndEchoCancellation: case AudioRoutingEndpoint.BluetoothPreferred: return "bluetooth";
                }
            }
            catch (Exception ex) { if (!_deviceFailed) Log.Write("audio device: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); _deviceFailed = true; }
            return "phone's default output";
        }

        private static bool _deviceFailed;

        private static string Network()
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                return p == null ? "none" : p.IsWlanConnectionProfile ? "wi-fi" : p.IsWwanConnectionProfile ? "mobile data" : "connected";
            }
            catch (Exception) { return "unknown"; }
        }

        /// <summary>One stop on the sound's way: a dot, lit when it is known, and a line on to the next one.</summary>
        private static void AddStep(Panel panel, string name, string value, bool known, bool? line)
        {
            Brush grey = new SolidColorBrush(Color.FromArgb(255, 0x66, 0x66, 0x66)), dark = new SolidColorBrush(Color.FromArgb(255, 0x3A, 0x3A, 0x3A));
            var row = new Grid { Height = 56 };
            if (line.HasValue) row.Children.Add(new Rectangle { Width = 2, Fill = line.Value ? Accent : dark, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(5, 16, 0, -6) });
            row.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = known ? Accent : new SolidColorBrush(Colors.Black), Stroke = known ? Accent : grey, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) });
            var text = new StackPanel { Margin = new Thickness(30, 0, 0, 0) };
            text.Children.Add(new TextBlock { Text = name, FontSize = 12, CharacterSpacing = 110, Foreground = new SolidColorBrush(Color.FromArgb(255, 0x99, 0x99, 0x99)) });
            text.Children.Add(new TextBlock { Text = value, FontSize = 20, FontFamily = new FontFamily("Segoe WP SemiLight"), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(text);
            panel.Children.Add(row);
        }

        private static void AddLine(Panel panel, string name, string value)
        {
            var row = new Grid { Height = 28 };
            row.Children.Add(new TextBlock { Text = name, FontSize = 16, Opacity = 0.6 });
            row.Children.Add(new TextBlock { Text = value, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Right });
            panel.Children.Add(row);
        }
    }
}
