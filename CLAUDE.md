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
- **Release:** only when the owner says "release". Raise `Version` in
  `src/Update.cs` by one, commit, push, then `release.ps1 -Notes "..."` (needs
  `gh`, signed in by the owner). It signs the release with the owner's private
  key, locked to the owner's Windows account by `signing-key.ps1 -Lock` (path
  in `CLAUDE.local.md`; `-Restore <backup>` on a new PC; never copy the key or its
  backup into the repo or a commit), and
  the app refuses an update without that signature. Every installed copy, the owner's PCs and
  friends', then offers it as an update; friends install from the release's
  `TaskbarWidgets-Setup.exe` (the same exe: that name makes it install itself).
  Tests use a stand-in GitHub on localhost (`TestUpdates` in `src/SelfTest.cs`).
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
  word "Buffering" means recording. Its pop-up copies Clipper's tray pop-up, and
  its buttons post that window Clipper's own messages (save hotkey id 1,
  WM_CLOSE) and start `library.exe` (`--settings`); the RECORD choice is only
  shown (the owner's choice: Clipper can't be switched from outside). If
  Clipper's `windowProc` or `menu()` change, change the widget to match.
  "Clipper" is a working title: if the app is
  renamed, or its window or words change, this widget stops working. Check those
  first when it disappears or never says "recording".

## Working with the owner

This repo is **public**: anyone can read the code and its whole history.

- The owner is not a programmer. Claude writes all the code. Explain in plain
  language, and ask product questions, not implementation questions.
- Commit and push finished work without asking. Commit messages explain the why.
- Never put personal details in shared files: no Windows username, home paths,
  email addresses, device or home-server names, and no hints of where the owner
  lives or studies (city, school, school web addresses, favourite teams), in
  tests and examples too. Those go in `CLAUDE.local.md` (git-ignored) or
  Claude's own memory. Commits use the GitHub no-reply email address.

## How work gets done

- The repo is used from two PCs and several sessions. Run `git pull` before
  starting work, and again before pushing.
- The main session plans, does the building, and checks results. Code changes
  are made one at a time in the main session, not by parallel workers.
- Use agents for reading, not writing: `finder` for "where is X / what calls Y",
  `reviewer` for an independent read of a change. Give it the code, not your
  conclusion. (Both live in the user-level `~/.claude/agents`.)
- Every task has a **Done when:** check that can be run or seen.
- Never pass on an agent's findings unchecked.
- At the end of a session with real work in it, run the `reflect` skill.
