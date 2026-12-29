#if TEST
using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;

namespace MetroTunes
{
    /// <summary>Test builds only: runs the steps in LocalFolder\script.txt, so the PC can test the app.</summary>
    public sealed partial class App
    {
        private async void RunScript()
        {
            new Windows.System.Display.DisplayRequest().RequestActive();   // the PC cannot reach a locked phone
            // The PC cannot close the app, so look for new steps all the time.
            while (true) { await RunStepsAsync(); await Task.Delay(1000); }
        }

        private async Task RunStepsAsync()
        {
            string[] steps;
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync("script.txt");
                steps = (await FileIO.ReadTextAsync(file)).Split('\n').Select(l => l.Trim()).Where(l => l != "").ToArray();
                await file.DeleteAsync();
            }
            catch (Exception) { return; }
            foreach (var step in steps)
            {
                var at = step.IndexOf(' ');
                string what = at < 0 ? step : step.Substring(0, at), arg = at < 0 ? "" : step.Substring(at + 1);
                Log.Write("test: " + step);
                try
                {
                    if (what == "wait") await Task.Delay((int)(double.Parse(arg) * 1000));
                    else if (what == "search") StartSearch(arg);
                    else if (what == "result") OpenItem(_found[int.Parse(arg)]);
                    else if (what == "heads") TapHead(arg);
                    else if (what == "menu") { if (PlayerShown) ShowPlayerMenu(); else ShowMenu(new Choice("sleep timer", ChooseSleep)); }
                    else if (what == "back") GoBack();
                    else if (what == "page") Get<FlipView>("PlayerPages").SelectedIndex = int.Parse(arg);
                    else if (what == "ptab") ((Pivot)_pages.Last().FindName("Tabs")).SelectedIndex = int.Parse(arg);
                    else if (what == "scrollto") Get<ScrollViewer>("SettingsScroll").ChangeView(null, double.Parse(arg), null, true);
                    else if (what == "artist") OpenArtistOf(Playing);
                    else if (what == "album") OpenAlbumOf(Playing);
                    else if (what == "local") { var r = (Row)Get<ListView>(arg.Split(' ')[0]).Items[int.Parse(arg.Split(' ')[1])]; OpenSongs(r.Title, r.Detail, r.Songs, false); }
                    else if (what == "sleep") SetSleep(arg == "end" ? -1 : arg == "off" ? 0 : DateTime.UtcNow.AddSeconds(int.Parse(arg)).Ticks);
                    else if (what == "touch") { var p = BackgroundMediaPlayer.Current; Log.Write("touched, " + p.CurrentState); }   // what the app must never do
                    else if (what == "sleepmenu") ChooseSleep();
                    else if (what == "queue") PlayAt(int.Parse(arg), 0);
                    else if (what == "tab") Get<Pivot>("Tabs").SelectedIndex = int.Parse(arg);
                    else if (what == "scroll") Get<GridView>("Featured").ScrollIntoView(Get<GridView>("Featured").Items[int.Parse(arg)]);
                    else if (what == "player") ShowPlayer(arg == "1");
                    else if (what == "pause") PlayPause();
                    else if (what == "next") Send("next", "", 0);
                    else if (what == "previous") Send("previous", "", 0);
                    else if (what == "shuffle") Shuffle();
                    else if (what == "seek") SeekTo(double.Parse(arg));
                    else if (what == "volume") { if (Settings.Text("state") == "playing") BackgroundMediaPlayer.Current.Volume = double.Parse(arg); }
                    else if (what == "shot") await ShotAsync(arg);
                    else if (what == "settings") OpenSettings(arg == "audio");
                    else if (what == "info") OpenInfo();
                    else if (what == "year") OpenYear(arg == "" ? DateTime.Now.Year : int.Parse(arg));
                    else if (what == "about") OpenAbout();
                    else if (what == "check") { var r = await Core.Updates.CheckAsync(); Log.Write("  release " + r.Name + ", " + r.Changes.Count + " changes"); OpenUpdate(r); }
                    else if (what == "note") { _update = new Core.Release { Version = new Version(1, 1, 0) }; Get<TextBlock>("UpdateText").Text = "metrotunes 1.1.0 is out"; Show("UpdateNote", true); }
                    else if (what == "errors") OpenErrorLog();
                    else if (what == "click") new Windows.UI.Xaml.Automation.Peers.ButtonAutomationPeer((Button)(_pages.Count == 0 ? null : _pages.Last().FindName(arg)) ?? Get<Button>(arg)).Invoke();
                    else if (what == "mix") OpenItem(_shelves[0].Items[int.Parse(arg)]);
                    else if (what == "list") { var l = (System.Collections.Generic.List<Song>)_pages.Last().Tag; PlayList(l, l[int.Parse(arg)], true); }
                    else if (what == "radio") PlayMe();
                    else if (what == "phone") PlayList(_phone, _phone[int.Parse(arg)]);
                    else if (what == "lyrics") ToggleLyrics();
                    else if (what == "signin") { OpenSettings(false); StartSignIn(); }
                    else if (what == "like") Rate(arg);
                    else if (what == "toggle") { var t = Get<ToggleSwitch>(arg); t.IsOn = !t.IsOn; }
                    else if (what == "libartist") { var i = ((Row)Get<ListView>("LibArtists").Items[int.Parse(arg)]).Item; if (string.IsNullOrEmpty(i.Id)) OpenArtistOf(new Song { Artist = i.Title }); else OpenItem(i); }
                    else if (what == "saver") PreviewSaver();
                    else if (what == "saverswitch") SwitchSaver();
                    else if (what == "set") Settings.Set(arg.Split('=')[0], bool.Parse(arg.Split('=')[1]));
                    else if (what == "number") Settings.Set(arg.Split('=')[0], int.Parse(arg.Split('=')[1]));
                    else if (what == "exit") { await Task.Delay(500); Exit(); }
                    else if (what == "state")
                        Log.Write("  now " + Settings.Text("state") + ", index " + Settings.Int("index") + " of " + _queue.Count + ", " + (Playing == null ? "-" : Playing.Title) + ", "
                            + Get<TextBlock>("Elapsed").Text + "/" + Get<TextBlock>("Length").Text + ", player " + BackgroundMediaPlayer.Current.CurrentState);
                }
                catch (Exception ex) { Log.Write("test step failed: " + ex.Message); }
            }
            Log.Write("test: done");
        }

        /// <summary>"MixesHeads 1"</summary>
        private void TapHead(string arg)
        {
            var p = arg.Split(' ');
            var views = p[0] == "MixesHeads" ? new[] { "Featured", "Categories" } : p[0] == "LibraryHeads" ? new[] { "LibArtists", "LibAlbums", "LibSongs", "LibLists" } : p[0] == "LocalHeads" ? new[] { "LocalSongs", "LocalArtists", "LocalAlbums", "LocalFolders" } : new[] { "MusicResults", "MixResults" };
            for (var i = 0; i < views.Length; i++) { Show(views[i], i == int.Parse(p[1])); Get<StackPanel>(p[0]).Children[i].Opacity = i == int.Parse(p[1]) ? 1 : 0.4; }
        }

        private async Task ShotAsync(string name)
        {
            var picture = new RenderTargetBitmap();
            await picture.RenderAsync(_root);
            var pixels = await picture.GetPixelsAsync();
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name + ".png", CreationCollisionOption.ReplaceExisting);
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)picture.PixelWidth, (uint)picture.PixelHeight, 96, 96, pixels.ToArray());
                await encoder.FlushAsync();
            }
        }
    }
}
#endif
