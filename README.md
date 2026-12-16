# LyricDrop

A Dynamic Island for Windows that shows synced Spotify lyrics. It sits as a small black capsule at the top of your main screen, over any app or game, and lights up each word as it's sung.

## Download

Get `LyricDrop.exe` from the [latest release](../../releases/latest). It's a single file with the fonts and icons built in. It needs the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0). If you don't have it, Windows offers to install it the first time you run LyricDrop.

## Setup

1. Put `LyricDrop.exe` wherever you like (a `LyricDrop` folder in Documents works), run it, and play something in Spotify.
2. Press **Insert** to open settings. Press it again, press Esc or click anywhere else to close them.
3. To have it ready every time, turn on **Open at login** in settings. LyricDrop then waits in the tray after you sign in and shows the island whenever Spotify plays. It adds itself to Windows' startup list (the one in Task Manager's Startup tab) and removes itself when you turn the setting off.

In games, the island shows in windowed and borderless full screen. Exclusive full screen draws over every overlay, so switch to borderless if you want the island in game.

## What it does

- **Compact:** artwork on the left, the line being sung in the middle and a small waveform in the artwork's colour on the right. The island is only as wide as the line needs.
- **Expanded:** when a song starts, the island opens for a few seconds to show the artwork, title, artist and progress, then shrinks back.
- **Paused:** the waveform goes flat and the island shows the song name. After a minute paused, it closes.

Clicks go through to whatever is underneath, and the island never takes focus.

## Design

The island follows Apple's Human Interface Guidelines for Live Activities and the WWDC23 talk "Design dynamic Live Activities".

- It's an opaque black capsule with a hairline edge tinted to the artwork, as Apple does in dark mode.
- Margins are even and concentric: the expanded artwork's corner radius is the island's radius minus the margin.
- The expanded view is a bigger version of the compact one, with everything in the same relative place.
- Size changes use Apple's spring model, set by duration and bounce (0.5 s with a 0.2 bounce when it expands). The shape moves first, then the content fades and scales in.
- When the line changes, the old line rises and blurs out while the new one rises in and sharpens. A new song does the same with its title, and the new artwork and its colour fade in over the old.
- While something moves, text and artwork are placed at sub-pixel positions so they glide. Once they stop, they snap back to whole pixels and stay sharp.
- Nothing animates unless something changes, so a paused song is still.
- Text uses Windows' UI font (Segoe UI) by default, the way Apple uses its system font. Other fonts are in settings.

The settings panel is the island itself. Insert springs it open, and when you close it the island takes the shape back at the same size and speed and folds it down in one motion.

The panel shows what's playing and a live preview of the lyric in your chosen font and size. Below that are six settings using Apple's standard controls:

- switches with a sliding knob for Show island and Open at login
- a segmented control for Position
- steppers for Size and Lyrics timing
- a pop-up menu for Font, which shows each font in its own typeface

Hairlines separate the rows and spacing groups them, with no cards. The only accent colour comes from the artwork.

Keys: ↑↓ pick a setting (an accent-coloured focus ring shows which), ←→ change it, Space or Enter toggles a switch or opens the menu, and Esc closes the panel. Clicking outside also closes it.

## Lyrics and artwork

Lyrics come from [LRCLIB](https://lrclib.net). Many songs there have word-by-word timing. For those, each word lights up within 0.2 s of being sung and the fill glides from word to word, so it keeps up with the voice. Songs with only line timing get the words spread evenly over the line, and the fill sweeps across at a steady pace. If a song has no synced lyrics, the island shows its name.

Artwork is the 600 px cover from Apple's public iTunes search, used only when the title and artist clearly match. Otherwise LyricDrop uses Spotify's own thumbnail with the Spotify logo strip cut off.

Song info comes from Windows' media controls, the same source as the volume pop-up. Insert is a normal Windows hotkey (`RegisterHotKey`), so while LyricDrop runs, the app in front doesn't get Insert key presses.

## Performance

- Each line is drawn into an image once, and every frame after that just copies it.
- It redraws at your screen's refresh rate only while something moves. Otherwise it checks 20 times a second, and the window hides when there's nothing to show.
- With lyrics playing nonstop, it uses about 1.4 % of one CPU core and about 13 MB of private memory.

## Fonts

Besides System (Segoe UI), six fonts are bundled: Bungee, Comfortaa, Montserrat, Lilita One, Righteous and Caveat. All six are free under the SIL Open Font License 1.1, and their licence files are in `fonts\licenses`. A font loads only when you pick it. To add your own, put a `.ttf` or `.otf` file in `fonts\`.

## Icon

`tools\make-icon.ps1` draws `LyricDrop.ico`, `LyricDrop-white.ico` and `logo.png`. Each is Spotify's mark as one flat black shape, the way Apple's logo is a single silhouette. The arcs come from the [Simple Icons](https://simpleicons.org) Spotify outline (CC0), set on a true circle. The tray icon is black on a light taskbar and white on a dark one, and switches when you change the theme.

Spotify's logo is their trademark, so the icon is for personal use. A wider release would need its own icon.

## Build from source

You need the .NET 9 SDK. `dotnet publish -c Release -o app` builds the app into `app\`.

`.github/workflows/release.yml` builds the releases. Pushing a tag like `v1.0.1` builds `LyricDrop.exe`, runs the self-test and attaches the exe to a new release.

## Test without Spotify

`LyricDrop.exe --demo` plays a made-up song.
`LyricDrop.exe --selftest` checks the lyric parsers and the spring, and exits with 0 if they pass.
