# MetroTunes for Windows Phone 8.1

A YouTube Music client for Windows Phone 8.1, in the style of MixRadio. The Windows 10 Mobile version is [MetroTunes](https://github.com/royalturd/Metrotunes).

![Play, mixes, my music, local music and search](docs/mockup-home.png)

![Now playing, queue, album, audio settings and audio info](docs/mockup-player.png)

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
- [x] Blurred player background, sleep timer, audio info page
- [x] Screensaver, and a choice of audio quality for Wi-Fi and mobile data

## To do

- [ ] Test sign-in, liked songs, playlists and thumbs up/down on a phone
- [ ] Check the live tile on the start screen in all three sizes
- [ ] Find a way around Windows blocking the sound after an update (see [Build](#build))
- [ ] First release

Not here, unlike the Windows 10 Mobile version: choosing the audio output, cover art on the lock screen, and pinning to start. Music files on the phone and low quality streams change songs without gapless or crossfade.

## Build

Needs the Windows Phone 8.1 SDK and Visual Studio 2022 (only its C# compiler is used, there is no project file).

```powershell
.\build.ps1
```

Then install `MetroTunes81.appx` on a developer-unlocked phone with the SDK's Application Deployment tool.

If songs don't start after an update, play something in another music app for a moment; restarting the phone doesn't help. Windows Phone can block the sound of an app that was replaced while it was the last one to play. The first song after an install can take about ten seconds to start.

`.\build.ps1 -Test` makes a build that the PC can drive for testing. It is not for sharing.
