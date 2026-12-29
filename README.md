# MetroTunes for Windows Phone 8.1

A YouTube Music client for Windows Phone 8.1, in the style of MixRadio. The Windows 10 Mobile version is [MetroTunes](https://github.com/royalturd/Metrotunes).

[![Latest release](https://flat.badgen.net/github/tag/royalturd/Metrotunes_8.1?color=ff2e80&labelColor=1c1c1c&label=release)](https://github.com/royalturd/Metrotunes_8.1/releases/latest)
[![Downloads of the latest release](https://flat.badgen.net/github/assets-dl/royalturd/Metrotunes_8.1?color=ff2e80&labelColor=1c1c1c&label=latest%20downloads)](https://github.com/royalturd/Metrotunes_8.1/releases)
![Windows Phone 8.1](docs/badge-platform.svg)
[![License: GPL-3.0](docs/badge-license.svg)](LICENSE)

![Play, mixes, my music, local music and search](docs/mockup-home.png)

![Now playing, queue, album, audio settings and audio info](docs/mockup-player.png)

![Your year in music, most played songs, a new version, about and error log](docs/mockup-year.png)

These are mockups. The songs, artists and covers in them are made up.

## Finished

- [x] Home page with live tiles, recently played, and mixes from YouTube Music
- [x] A live tile on the start screen with the song that is playing
- [x] Search for songs, albums, artists and mixes, each with its own page
- [x] Gapless playback and crossfade between songs from YouTube Music
- [x] Plays in the background and with the screen off
- [x] Lyrics that follow the song
- [x] Music stored on the phone, by song, artist, album and folder
- [x] Sign in with a QR code for liked songs, playlists and thumbs up/down (optional, everything else works without it)
- [x] Only music in liked songs: normal videos are left out, with a switch in settings
- [x] Blurred player background, sleep timer, audio info page
- [x] Screensaver, and a choice of audio quality for Wi-Fi and mobile data
- [x] Your year in music: minutes, most played artists and songs, counted and kept on the phone
- [x] A note on the home page when a new version is on GitHub
- [x] About page, and an error log you can read, share or report
- [x] The bar on top shows the song and artist name in turn

## To do

- [ ] Test thumbs up/down on a phone
- [ ] Check the live tile on the start screen in all three sizes
- [ ] Find a way around Windows blocking the sound after an update (see [Build](#build))
- [x] Remove the black bars on covers made from YouTube video thumbnails
- [x] First release

## Install

For Windows Phone 8.1 phones that are developer unlocked. Get `MetroTunes81_1.1.0.0.appx` from [Releases](https://github.com/royalturd/Metrotunes_8.1/releases) and install it from a PC with the Application Deployment tool of the Windows Phone 8.1 SDK. The app is signed with `MetroTunes81_1.1.0.0.cer`. If the phone refuses the app, open that file on the phone to install the certificate, then try again.

Signing in is optional and adds your liked songs, playlists and thumbs up. In settings, tap sign in, scan the QR code with another device and enter the code shown.

> **Google's "unverified app" warning.** Google has not verified MetroTunes, so while signing in you will see a page saying **Google hasn't verified this app**. Check that it names MetroTunes, then choose **Advanced** (or **Continue**) to go on. Until Google verifies it, only 100 people can sign in this way. If Google refuses, use your own client.

To use your own Google client, enable YouTube Data API v3 in Google Cloud Console and create an OAuth client of type "TVs and Limited Input devices". Then tap "use your own client" in settings and enter its ID and secret.

## Build

Needs the Windows Phone 8.1 SDK and Visual Studio 2022 (only its C# compiler is used, there is no project file).

```powershell
.\build.ps1
```

Then install `MetroTunes81.appx` on a developer-unlocked phone with the SDK's Application Deployment tool.

If songs don't start after an update, play something in another music app for a moment; restarting the phone doesn't help. Windows Phone can block the sound of an app that was replaced while it was the last one to play. The first song after an install can take about ten seconds to start.

`.\build.ps1 -Test` makes a build that the PC can drive for testing. It is not for sharing. `-Public` makes the release, with the version of the manifest. Both include the Google client in `Core\GoogleClient.local.cs`, if you have that file.

## License

MetroTunes is free software under the [GNU General Public License v3.0](LICENSE):
you may use, change and share it, and if you publish a changed version you publish its source under the same license.
It comes with no warranty.

Not affiliated with Google, YouTube, Nokia or MixRadio.
