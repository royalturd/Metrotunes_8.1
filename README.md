# MetroTunes for Windows Phone 8.1

A YouTube Music client for Windows Phone 8.1, in the style of MixRadio. The Windows 10 Mobile version is [MetroTunes](https://github.com/royalturd/Metrotunes).

![Mockup](docs/mockup.png)

- Search for songs; the results become the queue
- Plays in the background and with the screen off
- Shuffle, repeat, and moving through the song
- No sign-in needed

Not here yet: home page, lyrics, sign-in, music stored on the phone.

## Build

Needs the Windows Phone 8.1 SDK and Visual Studio 2022 (only its C# compiler is used, there is no project file).

```powershell
.\build.ps1
```

Then install `MetroTunes81.appx` on a developer-unlocked phone with the SDK's Application Deployment tool.

`.\build.ps1 -Test` makes a build that the PC can drive for testing. It is not for sharing.
