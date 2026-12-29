using System;
using System.Collections.Generic;
using System.Globalization;
using MetroTunes.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace MetroTunes
{
    /// <summary>What's new in an update, and the note on home.</summary>
    public sealed partial class App
    {
        private const string Repo = "https://github.com/royalturd/Metrotunes_8.1";
        private Release _update;

        // ---- the note on home

        private void WireUpdateNote()
        {
            Get<Button>("UpdateOpen").Click += (s, e) => { if (_update != null) OpenUpdate(_update); };
            Get<Button>("UpdateHide").Click += (s, e) => { Updates.Hide(); Show("UpdateNote", false); };
        }

        private async void ShowUpdateNote()
        {
            _update = await Updates.PendingAsync();
            if (_update != null) Get<TextBlock>("UpdateText").Text = "metrotunes " + _update.Name + " is out";
            Show("UpdateNote", _update != null);
        }

        private void OpenUpdate(Release release)
        {
            var page = NewPage("Update");
            ((TextBlock)page.FindName("VersionText")).Text = release.Name;
            ((TextBlock)page.FindName("DateText")).Text = (release.Date.HasValue ? release.Date.Value.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + ". " : "")
                + "you have " + Updates.Installed.ToString(3);
            var list = (StackPanel)page.FindName("Changes");
            foreach (var change in release.Changes)
                list.Children.Add(new TextBlock { Text = change, Style = (Style)Resources["N"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
            ((FrameworkElement)page.FindName("NewHead")).Visibility = Ui.Show(release.Changes.Count > 0);
            ((Button)page.FindName("GetButton")).Click += async (s, e) =>
            {
                var url = release.PageUrl != null && release.PageUrl.StartsWith(Repo + "/", StringComparison.OrdinalIgnoreCase) ? release.PageUrl : Repo + "/releases";
                await Launcher.LaunchUriAsync(new Uri(url));
            };
            ((Button)page.FindName("SkipButton")).Click += (s, e) => { Updates.Skip(release); Show("UpdateNote", false); Close(page); };
            Open(page);
        }
    }
}
