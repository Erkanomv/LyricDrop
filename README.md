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
  <img src="docs/compact.png" width="420" alt="The island showing a lyric, sung words lit up">
  <br>
  <img src="docs/expanded.png" width="420" alt="The island opened to show the song">
</p>

## Features

- Lights up each word as it's sung, with word- or line-timed lyrics from [LRCLIB](https://lrclib.net)
- Opens up to show the song, artwork and progress when a track starts
- Sits over any app or borderless game, and clicks go straight through it
- Smooth, Apple-style springs and transitions
- Light: about 1.4 % of one CPU core and 13 MB of memory

## Get started

1. Download `LyricDrop.exe` and run it.
2. Play something in Spotify.
3. Press **Insert** for settings.

<img src="docs/settings.png" width="300" align="right" alt="The settings panel">

Settings open out of the island. You can move it, resize it, choose from 7 fonts, nudge the lyrics timing and have it start when you sign in.

Use ↑↓ and ←→ to change settings, and Insert or Esc to close the panel.

Games in exclusive full screen hide every overlay, so use borderless full screen to see the island in game.

<br clear="right">

## Build

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
dotnet publish -c Release -o app
```

`LyricDrop.exe --demo` plays a sample song, and `--selftest` runs the checks. Pushing a tag like `v1.0.1` builds a new release.

## Credits

Lyrics come from [LRCLIB](https://lrclib.net) and artwork from Apple's iTunes search. The fonts are under the SIL Open Font License (see `fonts/licenses`). The icon uses the [Simple Icons](https://simpleicons.org) Spotify outline. Spotify's logo is their trademark, and LyricDrop isn't affiliated with Spotify.

LyricDrop itself is under the [MIT License](LICENSE).
