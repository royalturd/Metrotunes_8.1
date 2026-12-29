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
    /// <summary>The about page, what's new in an update, and the error log.</summary>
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

        // ---- about

        private void OpenAbout()
        {
            var page = NewPage("About");
            ((TextBlock)page.FindName("VersionText")).Text = "metrotunes " + Updates.Installed.ToString(3);
            var updates = (ToggleSwitch)page.FindName("UpdatesSwitch");
            updates.IsOn = Updates.Enabled;
            updates.Toggled += (s, e) => { Updates.Enabled = updates.IsOn; ShowUpdateNote(); };
            var check = (Button)page.FindName("CheckButton");
            var note = (TextBlock)page.FindName("CheckText");
            check.Click += async (s, e) =>
            {
                check.IsEnabled = false;
                note.Text = "checking...";
                try
                {
                    var release = await Updates.CheckAsync();
                    note.Text = release.IsNewer ? release.Name + " is out." : "up to date.";
                    if (release.IsNewer && _pages.Count > 0 && _pages[_pages.Count - 1] == page) OpenUpdate(release);
                    ShowUpdateNote();
                }
                catch (Exception ex) { ErrorLog.Append(ex); note.Text = "couldn't check. look at your connection, then try again."; }
                check.IsEnabled = true;
            };
            ((Button)page.FindName("LogButton")).Click += (s, e) => OpenErrorLog();
            Open(page);
        }

        // ---- error log

        private string _report;     // set while the page is open
        private bool _sharing;

        private async void OpenErrorLog()
        {
            var page = NewPage("ErrorLog");
            var phone = Phone();
            ((TextBlock)page.FindName("PhoneText")).Text = phone;
            Open(page);
            var entries = LogReport.Entries(await Log.ReadAsync("app.txt"), await Log.ReadAsync("task.txt"), 20000);
            ((ListView)page.FindName("Entries")).ItemsSource = entries;
            ((FrameworkElement)page.FindName("EmptyText")).Visibility = Ui.Show(entries.Count == 0);
            var status = (TextBlock)page.FindName("StatusText");
            Button share = (Button)page.FindName("ShareButton"), report = (Button)page.FindName("ReportButton");
            share.IsEnabled = report.IsEnabled = true;
            share.Click += (s, e) =>
            {
                _report = LogReport.Compose(phone, entries);
                try
                {
                    if (!_sharing) { DataTransferManager.GetForCurrentView().DataRequested += OnShare; _sharing = true; }
                    DataTransferManager.ShowShareUI();
                }
                catch (Exception ex) { ErrorLog.Append(ex); status.Text = "couldn't open the share screen."; }
            };
            report.Click += async (s, e) =>
            {
                // 8.1 apps can't use the clipboard, so the errors go in the link, which can't be long.
                var some = new List<LogEntry>();
                var link = "";
                foreach (var entry in entries)
                {
                    some.Add(entry);
                    var longer = IssueLink(phone, some);
                    if (longer.Length > 6000) { some.RemoveAt(some.Count - 1); break; }
                    link = longer;
                }
                if (link == "") link = IssueLink(phone, some);
                if (!await Launcher.LaunchUriAsync(new Uri(link))) status.Text = "the browser didn't open.";
            };
        }

        private static string IssueLink(string phone, List<LogEntry> entries)
        {
            return Repo + "/issues/new?body=" + Uri.EscapeDataString("**What went wrong?**\n\n\n**Error log**\n\n```\n" + LogReport.Compose(phone, entries).Replace("\r", "") + "```\n");
        }

        private void OnShare(DataTransferManager sender, DataRequestedEventArgs e)
        {
            if (_report == null) return;
            e.Request.Data.Properties.Title = "metrotunes error log";
            e.Request.Data.SetText(_report);
        }

        // Not the phone's own name (FriendlyName): it may hold the user's name.
        private static string Phone()
        {
            var d = new EasClientDeviceInformation();
            return "metrotunes " + Updates.Installed.ToString(3) + ", " + d.SystemManufacturer + " " + d.SystemProductName + ", windows phone 8.1";
        }
    }
}
