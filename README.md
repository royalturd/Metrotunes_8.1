# MetroTunes for Windows Phone 8.1

A YouTube Music client for Windows Phone 8.1, in the style of MixRadio. The Windows 10 Mobile version is [MetroTunes](https://github.com/royalturd/Metrotunes).

![Mockup](docs/mockup.png)

- Home page with tiles, recently played, and mixes from YouTube Music
- Search for songs; the results become the queue
- Plays in the background and with the screen off
- Lyrics that follow the song
- Music stored on the phone, with its covers
- Sign in with a QR code for liked songs, playlists and thumbs up/down (optional, everything else works without it)
- Screensaver, and a choice of audio quality for Wi-Fi and mobile data

Not here, unlike the Windows 10 Mobile version: crossfade, and the audio output page.

## Build

Needs the Windows Phone 8.1 SDK and Visual Studio 2022 (only its C# compiler is used, there is no project file).

```powershell
.\build.ps1
```

Then install `MetroTunes81.appx` on a developer-unlocked phone with the SDK's Application Deployment tool.

`.\build.ps1 -Test` makes a build that the PC can drive for testing. It is not for sharing.
