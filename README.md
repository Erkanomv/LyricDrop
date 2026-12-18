<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/logo-white.png">
    <img src="logo.png" width="88" alt="LyricDrop">
  </picture>
</p>

<h1 align="center">LyricDrop</h1>

<p align="center">Synced Spotify lyrics in a Dynamic Island for Windows.</p>

<p align="center">
  <a href="../../releases/latest"><b>Download LyricDrop.exe</b></a>
  &nbsp;·&nbsp; Windows 10 or 11 &nbsp;·&nbsp; <a href="https://dotnet.microsoft.com/download/dotnet/9.0">.NET 9 Desktop Runtime</a>
</p>

<p align="center">
  <img src="docs/lyrics.gif" width="420" alt="The island lighting up each word as it's sung">
  <br>
  <img src="docs/song-start.gif" width="420" alt="A new song: the island springs open to show it, then settles back">
</p>

## Features

- Lights up each word as it's sung, with word- or line-timed lyrics from [LRCLIB](https://lrclib.net)
- Opens up to show the song, artwork and progress when a track starts
- Sits over any app or borderless game, and clicks go straight through it
- Floats below the top of the screen, or hangs from it like a MacBook notch
- Smooth, Apple-style springs and transitions
- Light: about 1.4 % of one CPU core and 13 MB of memory

## Get started

1. Download `LyricDrop.exe` and run it.
2. Play something in Spotify.
3. Press **Insert** for settings.

<img src="docs/settings.gif" width="300" align="right" alt="Insert opens the island into settings and folds it back">

Settings open out of the island. You can put it in the centre, on the left or in notch mode, resize it, choose from 7 fonts, nudge the lyrics timing and have it start when you sign in.

Use ↑↓ and ←→ to change settings, and Insert or Esc to close the panel.

Games in exclusive full screen hide every overlay, so use borderless full screen to see the island in game.

<br clear="right">

<p align="center"><img src="docs/notch.gif" width="420" alt="Notch mode: the island hangs from the top edge of the screen"></p>

## Build

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
dotnet publish -c Release -o app
```

`LyricDrop.exe --demo` plays a sample song, and `--selftest` runs the checks. Pushing a tag like `v1.0.1` builds a new release.

## Credits

Lyrics come from [LRCLIB](https://lrclib.net) and artwork from Apple's iTunes search. The fonts are under the SIL Open Font License (see `fonts/licenses`). The icon uses the [Simple Icons](https://simpleicons.org) Spotify outline. Spotify's logo is their trademark, and LyricDrop isn't affiliated with Spotify.

LyricDrop itself is under the [MIT License](LICENSE).
