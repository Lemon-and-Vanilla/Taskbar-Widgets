# Taskbar Widgets

A transparent layer over the Windows taskbar that shows widgets (weather, system, network,
Spotify, Canvas, sports, SteelSeries Sonar, Discord, Clipper, an audio visualizer, and ones you make
yourself), separated by thin gray lines. It works on every monitor's taskbar, including
taskbars docked to the side.

## Installing

Download **[TaskbarWidgets-Setup.exe](https://github.com/Lemon-and-Vanilla/Taskbar-Widgets/releases/latest/download/TaskbarWidgets-Setup.exe)**
and open it, then click Install. It installs for you only (no admin needed), into
`%LOCALAPPDATA%\Programs\Taskbar Widgets`, starts with Windows, and starts with weather, system, network and
Spotify switched on (right-click a widget → Settings for the rest).

The app isn't signed, so Windows may say "Windows protected your PC" the first time: click **More info** →
**Run anyway**. To remove it: right-click a widget, untick Start with Windows, then Quit, and delete that folder
and the "Taskbar Widgets" shortcut in the Start menu.

**Updates:** a few times a day the app asks GitHub whether there is a newer version. When there is, a small dot
appears beside a **⋯** on the taskbar, and the right-click menu offers **Update to version N**. One click downloads
it, keeps the old one as `TaskbarWidgets.prev.exe` and restarts. Nothing changes until you click. An update is only
installed if it is signed with the owner's private release key, which never leaves the owner's PC, so a release
uploaded by anyone else is refused.

## Using it

- **Start it:** double-click `TaskbarWidgets.exe`, or type "Taskbar Widgets" in Start (the installed
  copy adds that Start menu shortcut itself). Only one copy runs at a time.
- **Click** a widget for its pop-up. Click it again, press ✕, or click anywhere else to close.
- **Drag** a widget along the taskbar to move it, or onto another monitor's taskbar. It
  remembers the spot. Widgets joined by a separator stay joined when one changes size.
- **Right-click** a widget for its options, Move left / Move right (to reorder the items
  inside it), show or hide individual items, Settings, Reset layout, Restart and Quit.
- **Settings** (right-click → Settings…) has three pages:
  - *General*: Start with Windows, profiles, Reset layout, Restart, Quit.
  - *Widgets*: switch items on or off, reorder them, and change each widget's options.
  - *My widgets*: make your own (see below).
- The bar fades out with an auto-hide taskbar and while a full-screen app covers the taskbar.
- If nothing is left on the bar, a small **⋯** appears at the left so the menu stays reachable.

## Profiles (one folder, several PCs)

If this folder is shared between PCs (OneDrive, for example), each PC gets its own **profile**
the first time it runs the app, named after the PC. It starts with the same widgets switched on as
the first PC, placed afresh around this PC's own app icons. A profile remembers which widgets are on,
where they sit, which monitor they are on, and the order of the items inside them. So a desktop
and a laptop can look different.

- Settings → General → Profiles: rename a profile, make a new one (a copy of the current one),
  switch this PC to another one, or delete one that no PC uses.
- Widget options (weather location, sports teams, your own widgets) are shared by every profile.
- The Canvas link is kept per PC, because Windows encrypts it for the PC it was entered on.
  Set up Canvas once on each PC.
- Discord's mute and deafen keybinds are kept per PC too, since each PC's Discord has its own.
- **Both PCs should run the same build.** An older build on one PC writes the old one-layout format
  into the shared file, which removes every PC's profile, and the next PC to start would make itself a
  fresh, empty layout.
- **Backups** (next to `config.json`, never committed): each PC keeps its last good copy as
  `config.json.<PC>.bak` plus one per day for the last 3 days, and a `config.json.before-<date>.bak`
  is kept before the app converts an old-format file or drops another PC's layout (the last 5).
  To undo a mix-up, quit the widgets, copy the backup over `config.json`, and start them again.
- Both PCs can run at the same time: saving on one keeps what the other saved. A widget added
  under My widgets on one PC shows up on the other the next time the app starts there.

## Making your own widgets

Settings → My widgets. Each one gets its own spot on the taskbar. Types:

| Type | Shows |
|---|---|
| Text | A label, note or symbol |
| Clock | Time or date in any format and time zone |
| Countdown | Time left until a date |
| Web value | A number or text from a web address (picked out of JSON with a path like `bitcoin.usd`) |
| Command | The first line a command prints (runs hidden, as you: only use commands you trust) |

Every type can have an icon, a small caption, a colour, a size, and something to open when clicked.

## Look

Everything that opens on screen (pop-ups, menus, dialogs, Settings, tooltips) follows the Lumen
design system; its colours, type sizes and controls are in `src\Lumen.cs`. The strip on the
taskbar has its own colours (`Theme` in `src\Core.cs`).

## Files

| File | What it is |
|---|---|
| `TaskbarWidgets.exe` | The app. |
| `config.json` | Your profiles and settings, for every PC that uses this folder. Delete it to start fresh. |
| `widget.log` | Errors and self-repairs. Look here first if something misbehaves. |
| `detach.stamp` | A small marker the app uses when it restarts itself. Leave it. |
| `fonts\` | Montserrat, the font the pop-ups use (free licence in `OFL.txt`). Without it they fall back to Segoe UI. |
| `build.cmd` | Rebuilds the exe from `src\` and restarts it. |
| `install.ps1` | Builds, runs the self-test, and only if it all passes (and you say yes) installs the new build where the widgets run, keeping the old one as `TaskbarWidgets.prev.exe`. |
| `release.ps1` | Tests a build and publishes it on GitHub as a new version (the update every installed copy offers). |
| `src\` | The source code. `src\Widgets\` holds one file per widget. |

Running the checks below creates `selftest-results.txt`, `selftest.log` and a snapshot folder.
They are safe to delete at any time.

## Adding a widget in code

1. Copy `src\Widgets\_Template.cs.txt` to a new file ending in `.cs` (for example `Memory.cs`).
2. Edit it. The template is a working RAM-usage widget with comments on every part.
3. Run `build.cmd`. It rebuilds and restarts the app; the new widget appears after the others.

Nothing needs installing: `build.cmd` uses the C# compiler that ships with Windows. That
compiler understands C# 5, so newer shortcuts (`$"..."`, `?.`, `=>` members) won't compile.

## Checking it

- `TaskbarWidgets.exe --selftest` runs about 1,250 checks and writes `selftest-results.txt`.
  It opens no windows.
- `TaskbarWidgets.exe --snapshot <folder>` draws the bar, pop-ups, menu and Settings pages with
  test data to PNG files. Add `--live` to use real data instead.
- `TaskbarWidgets.exe --verbose` logs every show/hide, pop-up and focus change to `widget.log`.

## Where the data comes from

- **Weather:** Open-Meteo (forecast, ocean, place search), the US National Weather Service
  (alerts), the National Hurricane Center (storms), the US Geological Survey (earthquakes),
  NOAA's Climate Prediction Center (El Niño), RainViewer and Esri (radar and its map).
  Automatic location uses ip-api.com. No accounts or keys.
- **Sports:** ESPN's public scoreboards.
- **Network:** this PC's own counters; the speed test uses Cloudflare.
- **Canvas:** your school's Canvas, using the calendar link or token you enter. It is stored
  encrypted for your Windows account and only ever sent to that Canvas address.
- **Spotify, System, Audio, SteelSeries Sonar, Discord:** read from this PC. Nothing is sent anywhere.
- **Your own Web value widgets:** only the addresses you type in.
- **Updates:** GitHub's list of this app's releases, read at start and every 6 hours; the request carries no personal details.
