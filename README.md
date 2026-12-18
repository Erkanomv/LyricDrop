<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/logo-white.png">
    <img src="logo.png" width="88" alt="LyricDrop">
  </picture>
</p>

<h1 align="center">LyricDrop</h1>

<p align="center">Synced Spotify lyrics in a Dynamic Island, for Windows.</p>

<p align="center">
  <a href="../../releases/latest"><b>Download LyricDrop.exe</b></a>
  &nbsp;·&nbsp; Windows 10 or 11 &nbsp;·&nbsp; <a href="https://dotnet.microsoft.com/download/dotnet/9.0">.NET 9 Desktop Runtime</a>
</p>

<p align="center">
  <img src="docs/lyrics.gif" width="420" alt="The island lighting up each word as it's sung">
  <br>
  <img src="docs/song-start.gif" width="420" alt="A new song: the island springs open to show it, then settles back">
</p>

## What it does

- Shows the line being sung in a small black island at the top of your screen, and lights up each word as it's sung.
- Opens for a moment when a song starts, with the artwork, title and progress.
- Works over any app or borderless game. Clicks go straight through it, and it never takes focus.
- Sits in the centre, on the left, or hangs from the top edge like a MacBook notch.
- Resizes to fit each line with a smooth spring, and hides a minute after you pause.

## Get started

1. Download `LyricDrop.exe` and run it. The first time, Windows may offer to install the .NET 9 Desktop Runtime.
2. Play a song in Spotify. The island appears and follows along.
3. Press **Insert** to open settings, or click the tray icon.

Windows may say it protected your PC, because the app isn't signed. Click **More info**, then **Run anyway**.

<img src="docs/settings.gif" width="300" align="right" alt="Insert opens the island into settings and folds it back">

### Settings

Settings open out of the island itself and fold back into it when you close them.

| Setting | What it does |
|---|---|
| Show island | Turns the island on or off |
| Position | Centre, Left or Notch |
| Size | 60 to 180 % |
| Font | System, Bungee, Caveat, Comfortaa, Lilita One, Montserrat or Righteous |
| Lyrics timing | Moves the lyrics earlier or later, in 0.05 s steps |
| Open at login | Starts LyricDrop with Windows. It's the same switch as Task Manager's Startup tab. |

↑↓ choose a setting, ←→ change it, Space toggles, and Insert or Esc closes.

<br clear="right">

<p align="center"><img src="docs/notch.gif" width="420" alt="Notch mode: the island hangs from the top edge of the screen"></p>

## Good to know

**Games.** LyricDrop is an ordinary see-through window. It never touches game files or memory and doesn't inject into anything. Exclusive full screen hides every overlay, so set games to borderless or windowed full screen.

**No lyrics for a song?** Lyrics come from [LRCLIB](https://lrclib.net), a free community database. When a song isn't there, the island shows its title instead. Anyone can add lyrics on LRCLIB.

**Insert does nothing?** Another app has the Insert key. Open settings from the tray icon instead.

**Privacy.** To find lyrics, LyricDrop sends the song's title, artist, album and length to LRCLIB. To find artwork, it sends the title and artist to Apple's iTunes Search. Nothing else leaves your PC, and there's no account. Settings and a log live in `%APPDATA%\LyricDrop`.

**Performance.** No CPU at all while idle. While lyrics play it uses about 3 to 4 % of one CPU core and around 20 MB of memory.

**Uninstall.** Switch off Open at login and quit, then delete `LyricDrop.exe` and the `%APPDATA%\LyricDrop` folder.

## Build

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
dotnet publish -c Release -o app
```

`LyricDrop.exe --demo` plays a made-up song, and `--selftest` runs the checks. Pushing a tag like `v1.0.7` builds a new release.

## Credits

Lyrics come from [LRCLIB](https://lrclib.net) and artwork from Apple's iTunes Search. The fonts are under the SIL Open Font License (see `fonts/licenses`). The icon uses the [Simple Icons](https://simpleicons.org) Spotify outline. Spotify's logo is their trademark, and LyricDrop isn't affiliated with Spotify.

LyricDrop itself is under the [MIT License](LICENSE).
