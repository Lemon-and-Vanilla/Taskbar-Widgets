# Ponder log

One line per area: when it was last reviewed, by which run, how thoroughly, what is still open.

| Area | Last reviewed | Run | Depth | Open |
|---|---|---|---|---|
| `src/Core.cs` (Config: load, merge, save, backups, profiles; Http) | 2026-12-18 | ponder 3 h | Read in full three times (one reviewer on scenarios); fixed and tested | Hard kill within 0.5 s loses a pending background save |
| `src/Host.cs`, `src/Windows.cs`, `src/Settings.cs`, `src/Program.cs`, `src/Detach.cs` | 2026-12-18 | ponder 3 h | Read in full twice | Pop-up doesn't follow its widget; dialogs open on the main monitor |
| `src/Lumen.cs` | 2026-12-18 | ponder 3 h | Read in full once | Keyboard access, button/input states, contrast (REVIEW-2026-12-18 #1–2) |
| `src/Widgets/Weather.cs`, `WeatherCharts.cs`, `Enso.cs`, `NwsColors.cs` | 2026-12-18 | ponder 3 h | Read in full twice | "Today" label gap, units of pressure/storm movement, Aleutian quakes, radar restarts |
| `src/Widgets/Sports.cs` | 2026-12-18 | ponder 3 h | Read in full twice | "+ Track" on an old Final, per-5 s bar rebuild |
| `src/Widgets/Spotify.cs` | 2026-12-18 | ponder 3 h | Read in full twice | 3 s timeout hides widget; art with real Spotify untested |
| `src/Widgets/CanvasLms.cs` | 2026-12-18 | ponder 3 h | Read in full twice | Untested against a real Canvas |
| `src/Widgets/SystemInfo.cs`, `Network.cs`, `AudioLevels.cs`, `Discord.cs`, `SteelSeries.cs`, `Clipper.cs`, `Custom.cs`, `AppVolume.cs` | 2026-12-18 | ponder 3 h | Read in full twice | Per-second work is cheap now (network measured); Discord polling every 2 s is 0.1% |
| `src/SelfTest.cs` | 2026-12-18 | ponder 3 h | Skimmed by a reviewer for tests that can't fail; parts read | ~90 "didn't crash" checks; no Lumen render test |
| `install.ps1`, `build.cmd`, `README.md` | 2026-12-18 | ponder 3 h | Read; installer parsed but not run | – |
