# LiquidShell

[Русский](README.md) · **English**

**A macOS-style desktop for Windows 11: menu bar, Dock, Control Center and search on live glass.**

The glass is not a picture and not a plain blur. A shader refracts whatever is really behind the panel: wallpaper, windows, video.

![Control Center, the Island with music, and the Dock](docs/images/en/control-center.png)

[**Download the latest version**](../../releases/latest) · Windows 11, 64-bit · one file, no .NET install · English and Russian

## Features

| | |
|---|---|
| **Dock** | Bottom, left or right. Pinned apps and folders, minimized windows as pictures, recent files of each app, magnification, window previews, notification badges, `Win` + `1…9`. Windows flow into their icon and back out, and the icon bounces when an app needs you |
| **Menu bar** | Clear, with text that adapts to the wallpaper. Active app, network, sound, keyboard layout, weather, clock and background apps from the tray |
| **Island** | Music with lyrics and bars that follow the sound, timer, downloads, microphone, file shelf, sign-in codes, reminders, event countdown |
| **Control Center** | Wi-Fi, Bluetooth, theme, Do Not Disturb, brightness, volume of each app, device batteries. Every tile is its own piece of glass that you can move or hide |
| **Search** `Win` + `S` | Apps, files, math, timers, sites (`yt cats`, `wiki coffee`), tasks in plain words and your own commands: one word opens everything you need for work |
| **Clipboard** `Win` + `V` | Text, links, colors and pictures by section, full preview, pinning. Drag an item out with the mouse |
| **Tasks** | Type “dentist tomorrow at 3pm” and the reminder arrives on time. Tasks appear in the calendar |
| **Notes** `Win` + `Shift` + `N` | Save themselves and show up in search. Add one from there: “note buy a tree” |
| **Switcher** `Alt` + `Tab` | Live window previews, close a window without opening it, pick by number. Works over games too |
| **Launchpad** | All apps on one screen, folders, hiding what you don't need |
| **Focus** | A timer in the island, silence, and everything but the active window dimmed |
| **Windows** | Overview of all windows, snapping to screen edges, file preview with Space. Window sets put apps and folders back in place with one word |
| **Screenshots and recording** | Thumbnail in the corner, markup, text recognition. `Win` + `Shift` + `R` records the full screen, a window or an area |
| **Wallpaper and holidays** | Wallpaper changes from morning to night. Snow, lights and fireworks for New Year. A big clock appears when you step away |

Every part can be turned off in Settings. The standard Windows one then stays in its place. Ready-made styles and icon styles change the look, and
one file moves all your settings to another computer.

<p>
<img src="docs/images/en/clipboard.png" width="49%" alt="Clipboard: list on the left, the whole item on the right">
<img src="docs/images/en/agenda.png" width="49%" alt="Notifications, calendar and tasks">
</p>

![A task written in plain words right in search](docs/images/en/search.png)

## Install

1. Download `LiquidShell.exe` from [Releases](../../releases/latest).
2. Run it. The setup window shows what will change and offers the main settings. No administrator rights needed.

The file is not signed with a paid certificate, so Windows may show a blue SmartScreen window: “More info” → “Run anyway”.
If you'd rather not trust a ready-made file, you can [build it yourself](#build).

The language follows Windows. You can change it during setup or in Settings → Appearance.

LiquidShell tells you about new versions and installs them only when you press the button in Settings → About. The download is checked
against its checksum, and if the new version doesn't start, the previous one comes back.

## Getting normal Windows back

- **`Ctrl` + `Alt` + `Shift` + `R`** restores the taskbar, windows and pointers at once and closes LiquidShell.
- If LiquidShell crashes or is killed, a separate watchdog process restores the taskbar.
- Uninstall it like any app: Settings → Apps → LiquidShell.

System files are not changed. In full-screen games and videos the panels hide and draw nothing.

## What goes online

No tracking, no ads, no account. LiquidShell contacts only these:

| Where | When |
|---|---|
| open-meteo.com | weather, if you set a city |
| lrclib.net | lyrics: song title, artist, album and length |
| api.github.com | the latest version number once a day (can be turned off) |

Clipboard, notifications, sign-in codes, tasks, notes and recordings stay on your computer.

“Report a problem” only opens a GitHub page in your browser: you decide what to paste there.

## Limitations

- Windows doesn't allow changes to the sign-in screen, administrator prompts or the contents of other apps.
- Panels live on the main monitor.
- After a major Windows update some replacements may stop working. LiquidShell checks them and brings the standard ones back.
- Don't run it together with other apps that replace the taskbar: they will fight over the same keys.

## Build

You need Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet publish src/LiquidShell.App -c Release -o out
```

The result is `out/LiquidShell.exe`. Tests that don't change anything on your screen:

```powershell
dotnet build tests/LiquidShell.Tests -c Release -o out/tests
out/tests/LiquidShell.Tests.exe -class- LiquidShell.Tests.DesktopTests -class- LiquidShell.Tests.WindowStylingTests
```

Code comments are in Russian. Translations live in `src/LiquidShell.Core/Localization/en.txt`.

## Authors

rem458 and Claude, an AI by Anthropic.

## License

[MIT](LICENSE). The glass shader is ported from [@ybouane/liquidglass](https://github.com/ybouane/liquidglass). Other libraries are
listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Not affiliated with Apple or Microsoft. macOS is a trademark of Apple Inc. Windows is a trademark of Microsoft.
