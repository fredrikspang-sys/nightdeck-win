# Nightdeck for Windows

Nightdeck is a small native Windows player for BluOS players on your LAN. It uses the same local HTTP API as [bluplay](https://github.com/fredrikspang-sys/bluplay). Nightdeck plays the local library and the streaming services the player is signed in to (YouTube Music, Qobuz, TIDAL, TuneIn, …).

## Screenshots

![Local Files](docs/now-playing.png)

![Streaming](docs/streaming.png)

## Download and install

Install with winget:

```powershell
winget install FredrikSpang.Nightdeck
```

Or download the installer or the zip from [Releases](https://github.com/fredrikspang-sys/nightdeck-win/releases). The zip needs the [.NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/9.0). The exe is not signed, so Windows SmartScreen may warn the first time. Choose More info, then Run anyway.

There is also a [macOS version](https://github.com/fredrikspang-sys/nightdeck).

## Features

- Library lists load in full; type a letter to jump
- Streaming services with the same sectioned home as the official BluOS app (View all, More)
- Settings → Add service… (or Sign in) opens the player's Music Services page in a browser; the BluOS app is not required
- Settings → Music library: add or remove the player's network shares and reindex. BluOS sends share passwords unencrypted on the local network. Nightdeck does not store them
- Local files play from their own queue under Local Files; add them with Ctrl+O, the Add files button, or by dropping them on the window
- The local queue exists only in Nightdeck, so other BluOS apps only see the song that is playing, and the computer must be awake with Nightdeck open

## Build

Requires the .NET 9 SDK to build and the .NET 9 Desktop Runtime (x64) to run. No extra packages.

```powershell
.\build.ps1
.\out\Nightdeck.exe
```

There is no default player. Set a host in Settings, or open the player list and choose Discover. Settings are stored in `%AppData%\Nightdeck\config`.

## Disclaimer

Nightdeck is not affiliated with BluOS, Lenbrook, or Bluesound.
