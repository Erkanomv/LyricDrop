# LyricDrop

A Dynamic Island for your desktop that sings along: synced Spotify lyrics in a small black capsule at the top of your main screen, over any app or game.

## Download

Get `LyricDrop.exe` from the [latest release](../../releases/latest). It's one file with the fonts and icons inside. It needs the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0); if it isn't installed, Windows offers to install it the first time you run LyricDrop.

## Setup

1. Put `LyricDrop.exe` wherever you like (for example a `LyricDrop` folder in Documents), run it, and play something in Spotify.
2. Press **Insert** to open settings. Press it again, or Esc, or click anywhere else to close them.
3. To have it ready every time: turn on **Open at login** in settings. LyricDrop then waits in the tray after you sign in, and the island appears whenever Spotify plays. It adds itself to Windows' startup list (the same list Task Manager's Startup tab shows) and removes itself when you turn it off.

Games: the island shows over games in windowed or borderless full screen. Exclusive full screen draws over everything, overlays included, so pick borderless if you want the island in game.

## What it does

- **Compact:** the artwork on the left, the line being sung in the middle, a small waveform in the artwork's colour on the right. Words light up as they're sung. The island is only as wide as the line needs.
- **Expanded:** when a song starts, the island opens for a few seconds with the artwork, title, artist and progress, then settles back.
- **Paused:** the waveform goes flat and the island shows the song name. After a minute paused, the island closes.
- Clicks always go through to whatever is underneath. It never takes focus.

## How it follows Apple's design

Built from Apple's Human Interface Guidelines for Live Activities and the WWDC23 talk "Design dynamic Live Activities":

- An opaque black capsule, with a hairline key line tinted to the artwork, as Apple does in dark mode.
- Content sits snug inside with even, concentric margins. The expanded artwork's corner radius is the island's radius minus its margin.
- The expanded view is an enlarged version of the compact view: things stay in the same relative places.
- Size changes use Apple's spring, set by duration and bounce (0.5 s with a 0.2 bounce to expand). Content fades and scales in after the shape moves instead of jumping.
- Line changes use a content-replace transition: the old line rises and softens, the new one rises in and sharpens. A new song does the same with its title, and the new artwork and its colour fade in over the old.
- While anything moves, text and artwork are placed at sub-pixel positions so they glide instead of stepping a pixel at a time; once still, they snap back to crisp whole pixels.
- Motion only while something changes: nothing animates while the music is paused.
- Text uses Windows' own UI font (Segoe UI) by default, the way Apple uses its system font. Other fonts are in settings.

Settings are the island itself: Insert makes the island spring open into a panel. Closing hands the shape back to the island, which keeps its size and speed and folds it down, so it reads as one motion. Inside: what's playing, a live preview of the lyric in your font and size, then a plain list of six settings using Apple's own controls: switches with a sliding knob (Show island, Open at login), a segmented control (Position), steppers (Size, Lyrics timing) and a pop-up menu that lists each font in its own typeface (Font). Rows are split by hairlines and grouped by spacing; there are no cards. The one accent colour comes from the artwork. Keys: ↑↓ pick a setting (an accent focus ring shows which), ←→ change it, Space or Enter toggles or opens the menu, Esc closes. Clicking elsewhere also closes it.

## Lyrics and artwork

The lyrics come from [LRCLIB](https://lrclib.net). Many songs there have word-by-word timing: each word lights up within 0.2 s of being sung and the fill glides between words, so it keeps up with the voice. When a song only has line timing, the words are spread over the line and the fill sweeps steadily. If a song has no synced lyrics, the island shows its name.

The artwork is the 600 px cover from Apple's public iTunes search, used only when the title and artist clearly match. Otherwise it's Spotify's own thumbnail with the Spotify logo strip cut off.

Song info comes from Windows' media controls (what the volume pop-up shows). Insert is a normal Windows hotkey (`RegisterHotKey`), so the app in front doesn't receive Insert while LyricDrop runs.

## Light on the PC

- Each line is drawn once into images. Frames only copy them.
- It redraws at your screen's refresh rate only while something moves, and checks 20 times a second otherwise. The window is hidden when there's nothing to show.
- Measured while lyrics play nonstop: about 1.4 % of one CPU core and about 13 MB of private memory.

## Fonts

System (Segoe UI) plus six bundled fonts, each a different feel: Bungee, Comfortaa, Montserrat, Lilita One, Righteous and Caveat. All six are free under the SIL Open Font License 1.1; the licence files are in `fonts\licenses`. Fonts load only when picked. To add one, put a `.ttf` or `.otf` file in `fonts\`.

## Icon

`LyricDrop.ico`, `LyricDrop-white.ico` and `logo.png` are drawn by `tools\make-icon.ps1`: Spotify's mark as one flat black shape, the way Apple's logo is a single silhouette. The arcs come from the [Simple Icons](https://simpleicons.org) Spotify outline (CC0), on a true circle. The tray icon is black on a light taskbar and white on a dark one, and switches when you change the theme. Spotify's logo is their trademark, so this icon is for personal use; a public release would need its own icon.

## Build from source

Needs the .NET 9 SDK. `dotnet publish -c Release -o app` builds the app into `app\`. Releases are built by `.github/workflows/release.yml`: pushing a tag like `v1.0.1` builds `LyricDrop.exe`, runs the self-test and attaches it to a new release.

## Test without Spotify

`LyricDrop.exe --demo` plays a made-up song.
`LyricDrop.exe --selftest` checks the lyric parsers and the spring, and exits with 0 if they pass.
