using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.IO;
using System.Threading;
using MetroTunes.Core;
using MetroTunes.Services;
using Windows.Graphics.Display;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;

namespace MetroTunes
{
    /// <summary>The settings page, signing in to Google, and thumbs up and down.</summary>
    public sealed partial class App
    {
        private static CancellationTokenSource _signIn;
        private readonly Dictionary<string, string> _ratings = new Dictionary<string, string>();

        /// <summary>The code is on screen: the screensaver must not cover it.</summary>
        internal static bool SigningIn { get { return _signIn != null; } }

        private bool _joinChanged;

        private void WireSettings()
        {
            Get<Button>("LikeButton").Click += (s, e) => Rate("like");
            Get<Button>("DislikeButton").Click += (s, e) => Rate("dislike");
        }

        /// <summary>Opens the settings, at the audio ones if asked. The page is made once and kept.</summary>
        private void OpenSettings(bool audio)
        {
            if (_settingsPage == null) { _settingsPage = NewPage("Settings"); FillSettings(); }
            if (!SigningIn) ShowAccount(null);
            Get<ToggleSwitch>("SaverSwitch").IsOn = Screensaver.Enabled;
            Get<ToggleSwitch>("BlurSwitch").IsOn = !Settings.Flag("no_blur");
            Get<Button>("SaverDelay").Content = "screensaver after: " + Screensaver.DelayText(Screensaver.IdleDelay);
            Open(_settingsPage);
            _settingsPage.UpdateLayout();
            var scroll = Get<ScrollViewer>("SettingsScroll");
            var at = audio ? Get<TextBlock>("AudioSection").TransformToVisual((UIElement)scroll.Content).TransformPoint(new Windows.Foundation.Point()).Y : 0;
            scroll.ChangeView(null, at, null, true);
        }

        private void SettingsClosed()
        {
            CancelSignIn();
            // The song after this one may be blended already, the old way.
            if (_joinChanged && Settings.Text("state") == "playing") Send("queue", "", 0);
            _joinChanged = false;
        }

        private void FillSettings()
        {
            Get<Button>("AccountButton").Click += (s, e) =>
            {
                if (SigningIn) { CancelSignIn(); ShowAccount(null); }
                else if (Google.SignedIn) SignOut();
                else StartSignIn();
            };
            Get<Button>("OwnClient").Click += (s, e) => { ShowAccount("Enter the id and secret of your own Google client (type \"TVs and Limited Input devices\")."); Show("ClientPanel", true); Show("OwnClient", false); };
            Get<Button>("ClientSave").Click += (s, e) =>
            {
                string id = Get<TextBox>("ClientId").Text.Trim(), secret = Get<PasswordBox>("ClientSecret").Password.Trim();
                if (id == "" || secret == "") { ShowAccount("Enter both the client id and the client secret."); Show("ClientPanel", true); Show("OwnClient", false); return; }
                Google.ClientId = id;
                Google.ClientSecret = secret;
                StartSignIn();
            };
            Switch("MusicOnlySwitch", Google.LikedMusicOnly, on => { Google.LikedMusicOnly = on; ReloadLibrary(); });
            Switch("WifiSwitch", !Settings.Flag("low_wifi"), on => Settings.Set("low_wifi", !on));
            Switch("MobileSwitch", Settings.Flag("hq_mobile"), on => Settings.Set("hq_mobile", on));
            Switch("GaplessSwitch", !Settings.Flag("no_gapless"), on => { Settings.Set("no_gapless", !on); _joinChanged = true; });
            var fade = Get<Slider>("FadeSlider");
            fade.Value = Settings.Int("crossfade");
            Action showFade = () => Get<TextBlock>("FadeText").Text = fade.Value < 1 ? "off" : (int)fade.Value == 1 ? "1 second" : (int)fade.Value + " seconds";
            fade.ValueChanged += (s, e) => { Settings.Set("crossfade", (int)Math.Round(fade.Value)); _joinChanged = true; showFade(); };
            showFade();
            Switch("BlurSwitch", !Settings.Flag("no_blur"), on => { Settings.Set("no_blur", !on); ShowSwitches(); ShowBack(); });
            Switch("SaverSwitch", Screensaver.Enabled, on => { Screensaver.Enabled = on; ShowSwitches(); });
            Switch("SaverLyricsSwitch", Screensaver.ShowLyrics, on => Screensaver.ShowLyrics = on);
            Switch("PhoneSwitch", Settings.Flag("phone_music"), on =>
            {
                Settings.Set("phone_music", on);
                if (on) LoadPhoneMusic(); else _phone = new List<Song>();
                ShowPhoneMusic();
            });
            var delay = Get<Button>("SaverDelay");
            delay.Content = "screensaver after: " + Screensaver.DelayText(Screensaver.IdleDelay);
            delay.Click += (s, e) =>
            {
                var at = Array.IndexOf(Screensaver.DelayChoices, (int)Screensaver.IdleDelay.TotalSeconds);
                Screensaver.IdleDelay = TimeSpan.FromSeconds(Screensaver.DelayChoices[(at + 1) % Screensaver.DelayChoices.Length]);
                delay.Content = "screensaver after: " + Screensaver.DelayText(Screensaver.IdleDelay);
            };
            FillHistorySettings();
            Get<Button>("AboutLink").Click += (s, e) => OpenAbout();
        }

        private void Switch(string name, bool on, Action<bool> changed)
        {
            var s = Get<ToggleSwitch>(name);
            s.IsOn = on;
            s.Toggled += (o, e) => changed(s.IsOn);
        }

        // ---- account

        private void ShowAccount(string problem)
        {
            var signedIn = Google.SignedIn;
            Show("CodePanel", false);
            Show("ClientPanel", !signedIn && !SigningIn && !Google.IsConfigured);
            Get<TextBlock>("AccountNote").Text = problem ?? (signedIn ? "You're signed in." : Google.IsConfigured
                ? "Sign in for your liked songs, your playlists and thumbs up. Everything else works without it."
                : "This version has no Google client of its own. To sign in, enter one of yours (Google Cloud, type \"TVs and Limited Input devices\"). Everything else works without it.");
            Get<Button>("AccountButton").Content = SigningIn ? "cancel" : signedIn ? "sign out" : "sign in";
            Show("AccountButton", signedIn || SigningIn || Google.IsConfigured);
            // Google limits how many people can use the built-in client, so anyone can enter their own.
            Show("OwnClient", !signedIn && !SigningIn && Google.IsConfigured);
        }

        private void CancelSignIn()
        {
            var c = _signIn;
            _signIn = null;
            if (c != null) c.Cancel();
        }

        private async void StartSignIn()
        {
            if (SigningIn || Google.SignedIn || !Google.IsConfigured) { ShowAccount(null); return; }
            var mine = _signIn = new CancellationTokenSource();
            ShowAccount("Getting a code...");
            string problem = null;
            try
            {
                var code = await Google.StartSignInAsync();
                if (_signIn != mine) return;
                ShowAccount("Scan this with another phone and allow MetroTunes.");
                Get<TextBlock>("CodeText").Text = code.UserCode;
                Get<TextBlock>("CodeHint").Text = "No camera? Go to " + code.VerificationUrl.Replace("https://", "") + " on any device and enter the code there.";
                ShowQr(code.VerificationUrl);
                Show("CodePanel", true);
                Log.Write("sign-in code shown");
                await Google.FinishSignInAsync(code, mine.Token);
                Log.Write("signed in");
            }
            catch (OperationCanceledException) { problem = "Sign-in timed out. Try again."; }
            catch (Exception ex) { Log.Write("sign-in failed: " + ex.Message); problem = "Sign-in failed. " + ex.Message; }
            if (_signIn != mine) return;   // cancelled by the user
            _signIn = null;
            ShowAccount(problem);
            LoadLibrary();
        }

        private async void SignOut()
        {
            Get<TextBlock>("AccountNote").Text = "Signing out...";
            await Google.SignOutAsync();
            _ratings.Clear();
            ShowRating();
            ShowAccount(null);
            LoadLibrary();
        }

        /// <summary>Whole screen pixels per module, so a camera reads it; four modules of white around it.</summary>
        private void ShowQr(string text)
        {
            var qr = QrCode.EncodeText(text);
            var raw = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
            int modules = qr.Size + 8, px = Math.Max(2, (int)(200 * raw / modules)), side = modules * px;
            var pixels = new byte[side * side * 4];
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                {
                    var i = (y * side + x) * 4;
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = qr[x / px - 4, y / px - 4] ? (byte)0 : (byte)255;
                    pixels[i + 3] = 255;
                }
            var picture = new WriteableBitmap(side, side);
            using (var s = picture.PixelBuffer.AsStream()) s.Write(pixels, 0, pixels.Length);
            picture.Invalidate();
            var image = Get<Image>("QrImage");
            image.Source = picture;
            image.Width = image.Height = side / raw;
        }

        // ---- thumbs

        private void ShowRating()
        {
            string rating;
            if (Playing == null || !_ratings.TryGetValue(Playing.Id, out rating)) rating = "none";
            Get<Button>("LikeButton").Background = rating == "like" ? Accent : Dim;
            Get<Button>("DislikeButton").Background = rating == "dislike" ? Accent : Dim;
        }

        private async void Rate(string rating)
        {
            var song = Playing;
            if (song == null || song.IsLocal) return;
            if (!Google.SignedIn) { OpenSettings(false); StartSignIn(); return; }
            string now;
            if (_ratings.TryGetValue(song.Id, out now) && now == rating) rating = "none";   // tapped again: take it back
            try { await Google.RateAsync(song.Id, rating); }
            catch (Exception ex) { Log.Write("rating failed: " + ex.Message); Get<TextBlock>("Status").Text = "Couldn't save that."; return; }
            _ratings[song.Id] = rating;
            Log.Write("rated " + rating);
            ShowRating();
            if (rating == "dislike" && Playing == song) Send("next", "", 0);
        }
    }
}
