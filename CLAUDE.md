# Taskbar Widgets

C# 5 / WPF on .NET Framework, compiled by the csc that ships with Windows.
Open problems are in `KNOWN-ISSUES.md`; keep it current.

- **This folder is the source of truth.** The owner's running copy (its exe and
  `config.json`) lives in another folder, named in `CLAUDE.local.md`. Change the
  code here; install a finished build there only when the owner says so.
- **Install:** `install.ps1` builds, runs the self-test, stops on any failure,
  then asks, quits the running widgets, keeps the old exe as
  `TaskbarWidgets.prev.exe`, copies the new one in and starts it. It never
  touches `config.json`. The target folder is read from the git-ignored
  `install-target.txt` (one line). `-TestOnly` stops after the test; `-Yes`
  skips its question, for when the owner has already said yes in chat (Claude's
  shell can't answer it). Use this, not plain `build.cmd`, for the running copy.
- **Build:** `build.cmd nostart` writes `TaskbarWidgets.new.exe` and leaves the
  running app alone. Plain `build.cmd` force-closes the running widgets and swaps
  in the new build: only when the owner says so.
- **Test:** `TaskbarWidgets.new.exe --selftest` (about 30 s) writes
  `selftest-results.txt`; the first line should read "passed N, failed 0".
  Every fix gets a check. Before an install, also run it under other number
  formats: `TaskbarWidgets.new.exe --selftest --culture de-DE` and `--culture tr-TR`
  (this caught three real bugs).
- **Fixes to saving or merging settings get an independent review** (a `reviewer`
  agent) before they are committed, and their test is proven by undoing the fix in a
  scratch copy and seeing the test fail. Four regressions in one ponder came from
  such fixes and were found only this way.
- **Tests never contact real servers that belong to someone.** Use a stand-in on
  localhost (see `CanvasStandIn` in `src/SelfTest.cs`). The three
  "real server" checks (radar, ESPN, NOAA) run only with `TASKBARWIDGETS_LIVE=1`.
- **The app has no window to close:** quit from its ⋯ menu, or
  `taskkill /PID <id> /F`.
- **`config.json` holds the owner's settings** (location, Canvas link, keybinds)
  and is never committed. Both PCs share it through OneDrive, so both should run
  the same build.

## Look and feel

- **Every pop-up uses Lumen**, the owner's own design system (`src/Lumen.cs`):
  pop-ups, menus, dialogs, Settings and tooltips. Build new pop-up UI with
  `Lumen.*`, not `Theme.*` (`Theme` is only for the strip on the taskbar).
- **Data keeps its colours.** Graphs, meters, channel sliders and their headings,
  weather symbols and the green football field stay coloured; panels, text,
  buttons and menus stay plain Lumen. (The owner tried all-Lumen blue and
  preferred the colour.)

## Widgets that depend on other apps

- **Clipper** reads the hidden `ClipperAgent` window that the owner's own clipping
  app makes. Its title is light, word, detail and problem, tab separated; the
  word "Buffering" means recording. "Clipper" is a working title: if the app is
  renamed, or its window or words change, this widget stops working. Check those
  first when it disappears or never says "recording".
