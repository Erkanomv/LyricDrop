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
  <br>
  <img src="docs/player.gif" width="420" alt="Hovering: the artwork grows as the island opens into a player, then folds back">
  <br>
  <img src="docs/update.gif" width="420" alt="A new version: the island opens with an Update button, which becomes a progress ring and then a check mark">
</p>

## What it does

- A small black island at the top of your screen shows the line being sung and lights up each word as you hear it.
- When a song starts, the island opens for a moment to show the artwork, title and progress.
- It sits over any app or borderless game. Clicks go straight through, and it never takes focus.
- Rest your mouse on it and it opens down into a player with previous, play/pause and next. It won't open while a game hides or locks your cursor, and clicking it never takes focus from the window in front.
- Put it in the centre, on the left, or hanging from the top edge like a MacBook notch.
- It springs to the width of each line, and hides a minute after you pause.
- When there's a new version, the island shows it for a few seconds after LyricDrop starts. Click **Update** there or in settings, and LyricDrop updates and restarts itself without leaving the screen.

## Get started

1. Download `LyricDrop.exe` and run it. The first time, Windows may offer to install the .NET 9 Desktop Runtime.
2. Play a song in Spotify, and the island appears.
3. Press **Insert** to open settings, or click the tray icon.

The app isn't signed, so Windows may say it protected your PC. Click **More info**, then **Run anyway**.

<img src="docs/settings.gif" width="300" align="right" alt="Insert opens the island into settings and folds it back">

### Settings

Settings open out of the island and fold back into it when you close them.

| Setting | What it does |
|---|---|
| Show island | Turns the island on or off |
| Position | Centre, Left or Notch |
| Size | 60 to 180 % |
| Font | System, Bungee, Caveat, Comfortaa, Lilita One, Montserrat or Righteous. Bungee, Lilita One and Righteous have no Cyrillic letters, so Russian text uses Montserrat with them |
| Lyrics timing | Moves the lyrics earlier or later, in 0.05 s steps |
| Open at login | Starts LyricDrop with Windows. It's the same switch as Task Manager's Startup tab. |
| Software Update | Shows a new version with an Update button. Click the row to check now. |

↑↓ choose a setting, ←→ change it, Space toggles, and Insert or Esc closes.

<br clear="right">

<p align="center"><img src="docs/notch.gif" width="420" alt="Notch mode: the island hangs from the top edge of the screen"></p>

## Good to know

**Games.** LyricDrop is an ordinary see-through window. It doesn't touch game files or memory, and it doesn't inject into anything. Exclusive full screen hides every overlay, so set games to borderless or windowed full screen.

**No lyrics for a song?** Lyrics come from [LRCLIB](https://lrclib.net), a free community database. If a song isn't there, the island shows its title, and you can add the lyrics on LRCLIB yourself.

**Insert does nothing?** Another app has the Insert key. Open settings from the tray icon instead.

**More lyric sources (experimental).** Tick it in the tray menu. When LRCLIB only has line timing for a song, or nothing, LyricDrop also asks NetEase Cloud Music for word-timed lyrics, where every line and every word has a start and an end. In a test of five popular songs that only had line timing on LRCLIB, it found word timing for two.

**Credits and watermarks are left out.** Lines that aren't sung, like "Lyrics by …", "作词 : …", "Artist - Title", "Synced by …" or a website's address, are dropped from every source.

**Privacy.** LyricDrop sends the song's title, artist, album and length to LRCLIB to find lyrics, the title and artist to Apple's iTunes Search to find artwork, and, with More lyric sources on, the title and artist to NetEase. It asks this GitHub page for new versions when it starts and every half hour. Nothing else leaves your PC, and there's no account. Settings and a log are kept in `%APPDATA%\LyricDrop`.

**Updates.** Nothing is downloaded until you click Update. LyricDrop then checks that the file matches the SHA-256 its release lists before replacing `LyricDrop.exe`. Your settings stay as they are.

**Performance.** Under 1 % CPU in Task Manager while lyrics play, nothing while idle, and about 20 MB of memory.

**Uninstall.** Switch off Open at login and quit, then delete `LyricDrop.exe` and the `%APPDATA%\LyricDrop` folder.

## Build

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
dotnet publish -c Release -o app
```

`LyricDrop.exe --demo` plays a made-up song, `--demo --update` also shows a made-up update, and `--selftest` runs the checks. To release, set the version in `LyricDrop.csproj` and push the same number as a tag, like `v1.0.15`.

## Credits

Lyrics come from [LRCLIB](https://lrclib.net) and artwork from Apple's iTunes Search. The fonts are under the SIL Open Font License (see `fonts/licenses`). The icon uses the [Simple Icons](https://simpleicons.org) Spotify outline. Spotify's logo is their trademark, and LyricDrop isn't affiliated with Spotify.

LyricDrop itself is under the [MIT License](LICENSE).
