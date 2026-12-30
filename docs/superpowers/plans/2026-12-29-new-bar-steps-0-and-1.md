# The new bar, steps 0 and 1: Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans, in the main
> session. This project's rules fix the method: the main session writes the code, one task
> at a time; agents only read (`finder`, `reviewer`). Steps use checkbox (`- [ ]`) syntax
> for tracking.

**Goal:** Settle what the design left open with one watched try-out, then build the bar
itself: a per-PC switch that hides Windows' taskbar, shows today's widgets as glass tiles
that can be moved anywhere on every screen, and always gives the taskbar back.

**Architecture:** A second mode inside today's app, chosen at start from a per-PC switch;
flipping the switch restarts the program. `Host` keeps its widgets, sections, pop-ups,
menus and updates. In bar mode it lays tiles out by anchors (left, centre, right) and
shows each section in a small glass window of its own. Hiding the taskbar and giving it
back live in one static class that the program, a guard process and `--restore` all call.

**Tech Stack:** C# 5 and WPF on .NET Framework, compiled by `build.cmd` with the csc that
ships with Windows; Win32 through P/Invoke (`user32`, `shell32`, `dwmapi`); no packages.

**Spec:** `docs/superpowers/specs/2026-12-28-new-bar-design.md` ("the design"). This plan
covers its Step 0 and Step 1. Steps 2 to 5 each get a plan of their own when the step
before has landed (last section).

**Progress (2026-12-29):** Tasks 1, 2, 5, 6 and 9 are built and reviewed on the branch
`new-bar`. Task 0's try-out program is built and rehearsed on stand-in windows (outside the
repo), not run: it waits for a time the owner picks. Tasks 3, 4, 7, 8, 10, 11 and 12 come
after it. Written down by the reviews, for those tasks:

- Tasks 3 and 4: the taskbar state reads 0 both for "auto-hide is off" and for "nobody
  answered". Believe it only when Windows' own taskbar is first in line and
  `ABM_GETTASKBARPOS` got an answer; else keep the note and try again, for about a minute.
- Task 7: a real second screen's bar must be made with `Tiles = true`
  (`Host.RefreshBars`); only the test's bars are so far.
- Task 7: "Move to" a screen Windows gives no name puts the tile on the main screen
  (never seen).
- Task 10: a copy added while running is updated by the schedule and by `UpdateNow` at the
  same time; check that Start and the clock can take that.
- Any: in the centre a place is only an order number, and dropping in front takes the
  neighbour's minus 1. After very many such drops it reaches 0, and the starting order
  decides. Next to a tile visiting from a screen that is away, the order in the centre can
  be off by one until it leaves.
- Not proven by a check: that nothing is saved when nothing changed (`SyncCopies`, every
  2 s), and that a per-screen tile cannot be dropped on another real screen.

## Global Constraints

- C# 5 only: no `?.`, `$"…"`, `nameof`, `out var`, expression-bodied members or
  auto-property initialisers.
- The switch is off by default and per PC. With it off the app behaves as today: no
  existing self-test check is edited or removed unless a task says so.
- `class Config` (`src/Core.cs`) is not changed: not its loading, saving, merging or
  `PerPc` list. New values go through `Config.Get`, `Set`, `GetNum`, `GetBool`, `GetStr`.
  If a task finds it cannot do without a change there, stop: that change first gets a
  `reviewer` agent and the proof the project asks for (undo it in a scratch copy and see
  its check fail).
- The bar is on the bottom edge and 48 px high at 100 % scaling. Windows 11 only (build
  22000 or later): on anything older the switch is not shown.
- Looking for Windows' taskbar always means the window that belongs to Windows' shell.
- Automatic tests never make a window with the class name `Shell_TrayWnd` or
  `Shell_SecondaryTrayWnd`, never call `ABM_SETSTATE`, never click a real app's icon,
  never send a broadcast, never change this PC's start-up entry, and never read or write
  the real per-PC folder (`BarSwitch.Dir` points at a temp folder for the whole run). The
  watched try-out of Task 0 is the one place the real class name is used.
- Pop-ups, menus, dialogs, Settings and tooltips are built with `Lumen.*` and stay flat.
  Glass is for the tiles and the strip only. Data keeps its colours.
- Fades take about 200 ms. Nothing moves unless the owner did something or a window did.
- The stand-in window, the Tray tile and "Peek" are Step 3. Outside Task 0's try-out,
  nothing in this plan builds them.
- The repo is public: no personal details, no names of apps seen on the owner's PC, no
  try-out source, result file or screenshot of the owner's screen in any commit.
- Install on the owner's PC only when the owner says so (`install.ps1 -Yes` after a yes in
  chat). Never plain `build.cmd`. Release only when the owner says "release".
- `git pull --ff-only` before starting a task and again before pushing. Commit messages
  say why, start with "Taskbar Widgets: " and end with the session's attribution line.

**The check every task ends with** (run from the repo root; N grows by the checks the task
adds):

```
build.cmd nostart                                    no errors, no warnings
TaskbarWidgets.new.exe --selftest                    selftest-results.txt line 1: "passed N, failed 0"
TaskbarWidgets.new.exe --selftest --culture de-DE    the same
TaskbarWidgets.new.exe --selftest --culture tr-TR    the same
```

In this project a check that names a method which does not exist yet stops the build, so
"see it fail" means: `build.cmd nostart` stops at that name.

## What this plan decides

The design left these to the builder. They are Claude's calls. The first three and the
sixth are things the owner will notice, so they are also in the design's list of defaults
(19 to 22).

1. **Flipping the switch restarts the program.** Settings closes, and about a second later
   the other mode is up. No code has to turn one mode into the other while running.
2. **The switch is a file in a folder of this PC's own**, `%LOCALAPPDATA%\Taskbar Widgets`,
   not a value in `config.json`. The owner's two PCs share `config.json` through a synced
   folder, so a value in it could turn the bar on on the other PC. The note that we hid
   the taskbar and the guard's copy of the program live in the same folder, for the same
   reason and because a synced folder can be busy at sign-in.
3. **`--restore` also switches the new bar off on that PC**, so the taskbar stays back.
4. The guard is the program's own file copied as `TaskbarWidgetsGuard.exe` into that
   folder. It is given the id of the process to watch. When that process has ended, it
   gives the taskbar back if the note is still there. The program deletes the note only
   after it has given the taskbar back itself. The guard that waits is not a child of the
   program: it starts itself a second time and the first one ends, so ending the program
   "with everything it started" leaves it alive.
5. Every way out gives the taskbar back, a restart too. So Menu → Restart and an update
   show Windows' taskbar for about a second before the new copy hides it again. Signing
   out is the one exception (Task 11 says why).
6. When the bar cannot come up, or has to stop, it switches itself off on this PC (the
   design: "it turns itself off, gives the taskbar back and says why"). The next thing
   the owner sees is Settings open on General with the reason, because today's strip may
   be out of sight just then.
7. If Task 0 confirms it, tiles take the mouse themselves and the global click hook is not
   started in bar mode.
8. The new bar's places are ordinary layout entries named `section:bar:<plugin>` with the
   values `x`, `anchor` and `monitor`. They are kept exactly as today's places are: in
   this PC's profile. A profile started as a copy of another PC's loses `x` and `monitor`
   (`Config.WithoutPlaces` already removes them from any entry whose name starts with
   `section:`), and `anchor` alone places nothing. Two PCs the owner puts on one profile
   share them, as they share today's places.
9. A tile remembers a place once the owner has dropped it, or dropped another tile in its
   group: a drop gives every tile of that group on that bar a place, where it stands. One
   that already has a place keeps it unless the dropped tile pushes it. Until then nothing
   is written for it and it sits in the starting order.
10. When a bar has no room, tiles are left out from the end of the list that Settings →
    Widgets shows. Start and the clock never are.
11. A per-screen tile's copies are named `<kind>#<n>` (`clock#2`). How many there are is
    kept under the kind (`copies`), and on or off is kept under the kind too.
12. Windows are watched from the existing 40 ms tick: the strip every 5th tick, a
    full-screen window every 10th.
13. `--bar-try` runs bar mode directly above Windows' taskbar and changes nothing about
    Windows or the installed copy. It exists so the tiles can be looked at during the
    build without touching the owner's taskbar.

## Answers from Task 0

Filled in at Task 0's gate. A task marked "after Task 0" waits for its row.

| | Question | Decides | Answer |
|---|---|---|---|
| a | Is hiding the taskbar's windows enough, without auto-hide? | Task 3: which way `Takeover` works | |
| b1 | Which tint strength did the owner pick? | Task 7: `Glass.TintAlpha` | |
| b2 | On the strip: glass tiles, or clear tiles? | Task 8: tile backing | |
| b3 | Can the strip fade in by its tint, or does it just appear? | Task 8: the fade | |
| c | Start from a tile on the second screen: opens there by the key, by the message, or only on the main screen? | Task 10: `WinPanels.Start`, kind "start" | |
| d | Does a tile get left, middle and right clicks, hover and a drag itself, without taking focus? | Task 7: the mouse | |
| e | Where do the notification centre and quick settings open when asked from the second screen? | The design's wording only | |
| f | How is "Peek" done? | Step 3's plan | |
| g | Does progress on a taskbar icon survive the stand-in? | Step 3's plan | |
| h | Do a real tray icon's clicks and menu work, in which format? | Step 3's plan | |

## Files

New:

- `src/Bar/BarRules.cs`: the pure rules (what to do at start, Windows 11, when a window
  touches the bar, where a tile starts).
- `src/Bar/BarLayout.cs`: where tiles go on one bar (pure).
- `src/Bar/Takeover.cs`: `BarSwitch`, `Takeover` (hide, note, give back), `Guard`.
- `src/Bar/Glass.cs`: the glass call, the rounded corners, `TileWindow`.
- `src/Bar/HostBar.cs`: `partial class Host`, everything the host does only in bar mode.
- `src/Bar/PerScreen.cs`: tiles that every screen has a copy of.
- `src/Bar/WinPanels.cs`: opening Windows' own Start, notification centre, quick settings
  and desktop.
- `src/Widgets/BarTiles.cs`: the Start, Clock, Quick settings and Show desktop tiles.
- `src/SelfTestBar.cs`: `partial class SelfTest`, the new bar's check groups and their
  small helpers.

Changed: `src/Host.cs` (becomes `partial`; one-line branches into `HostBar.cs`),
`src/Windows.cs` (`SectionView`), `src/Widget.cs` (`BarOnly`, one pure rule),
`src/Native.cs` (the shell's own taskbar; app windows), `src/Detach.cs` (`StartFree`),
`src/Program.cs` (arguments, mode, giving back on every way out), `src/Settings.cs` (the
switch), `src/SelfTest.cs` (becomes `partial`; calls the new groups; `--snapshot`
pictures), `KNOWN-ISSUES.md`, `CLAUDE.md`, the design.

`build.cmd` compiles `src` recursively, so new folders need no build change.

Helpers the new check groups share, all in `src/SelfTestBar.cs`:

```csharp
static RECT Rc(int l, int t, int r, int b);          // a rectangle
static Host NewBarHost(params Widget[] ws);          // NewHost, with barMode: true (from Task 6)
static IntPtr TestWindow();                          // an HwndSource pop-up of WPF's own class: 10 by 10, far off screen, visible, never activating
static void ShowW(IntPtr hwnd, bool show);           // SetWindowPos with SWP_SHOWWINDOW or SWP_HIDEWINDOW, and no size, move, z-order or activation
static bool WaitUntil(Func<bool> done, int ms);      // Pump(50) until done() or the time is up
static bool SameFile(Process p, string path);        // the process runs from that file; false when its file cannot be read
static int ParentPid(Process p);                     // the process that started it (NtQueryInformationProcess)
static string TextOf(FrameworkElement root);         // the RunText of every TextBlock under it, joined with spaces
```

## Review Focus

The conditions most likely to bite a person, most likely first, and the task whose check
pins each:

1. **The program is force-closed, or crashes while starting, with the bar on.** Windows'
   taskbar is back within seconds, with nobody doing anything. Task 4 ends a stand-in
   process for real and sees the guard show the hidden windows.
2. **A start that finds things half done:** before Windows' shell has made its taskbar
   (sign-in), after a crash or power cut that left the note behind, or with a folder that
   cannot be written. It never hides anything it has not written down, never writes down
   an already changed taskbar as "how it was", and gives back whenever the bar does not
   come up. Tasks 2 and 3.
3. **A settings file shared with another PC or copied to one.** The other PC gets no bar
   from this one, and a profile copied for it carries no places. Tasks 2 and 6.
4. **Another taskbar program is running** and its window is first in line. Today's strip
   and the new bar both look only at Windows' own; the bar switches itself off and says
   why, and writes nothing down. Tasks 1, 2, 3 and 11.
5. **A bar with no room, a tile nudged against its neighbours, or a screen that goes away
   and comes back.** Nothing overlaps, swaps or runs off the edge, Start and the clock
   stay, every screen has exactly one of each, and places are still there afterwards.
   Tasks 5, 6 and 9.

---

### Task 0: The try-out (design Step 0)

A throwaway program with the owner watching, about 15 minutes of their time. It is a run
sheet, not test-first work.

**Files:** none in the repo. The program is built in the private try-outs folder named in
`CLAUDE.local.md`, from the sources of the 2026-12-27 and 2026-12-28 tests kept there.
Its result file stays there. Only what the design needs (yes or no, which way, counts) is
copied out, with no app's name.

**Before anything is hidden**

- [ ] The owner has said go for this run, is at the PC, and has quit Taskbar Widgets from
      its menu. (The installed build still attaches to the first taskbar window it finds,
      which would be the stand-in.)
- [ ] The owner has been told the ways out, in this order: the End button on the try-out's
      own panel; ending the try-out in Task Manager (Ctrl+Shift+Esc), after which the
      guard gives the taskbar back; if the taskbar is still missing then, restarting
      "Windows Explorer" there; and, only if the auto-hide way was in use, the
      "Automatically hide the taskbar" switch in Windows' Settings.
- [ ] A look that changes nothing: the taskbar's state, each taskbar window's rectangle and
      topmost flag, each screen's work area, the hash of `config.json`. The try-out stops
      here if the taskbar is already hidden or set to auto-hide, if another program's
      taskbar window is first in line, or if Windows' "Transparency effects" is off (then
      the owner is asked to turn it on).
- [ ] The guard is running and has been seen to answer. It is started through Windows'
      file manager (`explorer.exe "<the guard's file>"`, as `src/Detach.cs` does it), so it
      is outside the app Claude runs in and closing that app cannot take it along. It
      gives the taskbar back when the try-out's process ends, or after 25 minutes.

**Rules while it runs.** Each point has a time limit; a point that runs out is written
down as "not answered" and stays open. Any failure gives the taskbar back at once and ends
the run. The stand-in only ever raises itself, passes every message on unchanged with a
3 second limit, and passes no other program's broadcast on. The one broadcast of our own
is sent last. The try-out's panel shows one instruction at a time, with Yes, No, Skip and
End.

**The points.** Tiles and strip are made exactly as Task 7 will make them: windows that
never take focus, per-pixel see-through, glass by `SetWindowCompositionAttribute` (accent
state 4, flags 2), corners rounded by Windows, a fill of `#01000000` across the whole tile
so every pixel takes the mouse, and each tile owned by its screen's strip window. The
taskbar's windows are hidden and shown exactly as Task 3 will do it, with
`SWP_ASYNCWINDOWPOS` added to the call the 2026-12-27 test used. If hiding does not hold
that way, the run goes back to the tested call and row a says so.

- [ ] **0.1 Hiding without auto-hide** (design bullet 2; the pointer half of bullet 5).
      *Runs:* the shell's taskbar windows are hidden on every screen, auto-hide untouched,
      no docked space of our own; a check every 100 ms hides them again, for 30 seconds.
      A window of our own is made full-size on each screen. *Seen:* in the log, each
      screen's work area, where the full-size window's bottom edge ends, and how often
      Windows showed a taskbar again; by the owner, whether Windows' taskbar flickers and
      whether anything appears when the pointer rests on the bottom edge of each screen
      for three seconds. *Answer:* "hide only" if the work areas never change, the
      full-size windows end at the bar's top, and the owner saw no flicker and nothing at
      the edge. Otherwise the tested way (auto-hide, and our own docked space of 48 px per
      screen) is switched on for the rest of the run, and that is the answer. *Goes to:*
      row a; the design's "Taking over and giving back", its power-cut bullet, and
      "Hiding" in "Facts for the builder".
- [ ] **0.2 Everything together** (bullet 1). *Runs:* glass tiles on both screens (a
      Start tile, a clock tile, three plain ones), a glass strip per screen, the stand-in
      first in line carrying the "TaskbandHWND" property, the taskbar hidden, until the
      end of the run. *Seen:* in the log, that the stand-in stays the window apps find,
      how often it had to raise itself, and that the hiding check keeps holding.
      *Answer:* all of it holds for the whole run, or what broke. *Goes to:* "What was
      tested on the owner's PC".
- [ ] **0.3 The look** (bullets 4 and 5). *Runs:* three tiles side by side over the
      wallpaper, tinted with Lumen's darkest surface colour at 50 %, 70 % and 85 %, each
      with white and muted sample text; then the strip behind them, first under glass
      tiles, then under clear tiles (no glass of their own); then the strip turned on and
      off five times, once by stepping its tint from almost nothing to full in 200 ms and
      once at a stroke; the strip turned off, and a click between the tiles. *Seen by the
      owner:* which tint reads best; glass tiles or clear tiles on the strip; whether the
      stepped fade looks smooth; whether the blur follows the moving wallpaper without
      tearing; whether the click between tiles reached the desktop. *Answer:* the three
      picks, and yes or no for the last two. *Goes to:* rows b1, b2, b3; "Glass and
      looks".
- [ ] **0.4 The mouse on a tile** (the design's first "Left to the builder" point).
      *Runs:* the tiles count left, middle and right clicks, the pointer coming and going,
      and a drag, and write down which window had focus before and after each. *The owner
      does:* each click once on a tile on each screen, and drags one tile. *Answer:* yes
      if every one arrives and focus never moves. *Goes to:* row d; "Left to the builder".
- [ ] **0.5 Start and Windows' panels** (bullet 6). *Runs, from the Start tile on the
      main screen:* the Windows key. *From the Start tile on the second screen:* the
      Windows key while the pointer is on that tile; then `WM_SYSCOMMAND` with
      `SC_TASKLIST` posted to that screen's hidden taskbar window. *From the clock tile on
      each screen:* Win+N, then Win+A, then Win+D twice. Esc closes each. *Seen:* by the
      owner, whether it was the real Start menu and on which screen each thing opened; in
      the log, the rectangle of Windows' own panel each time. *Answer:* for Start, "on the
      clicked screen by the key", "by the message" or "main screen only"; for the other
      two panels, the screen they opened on; whether show desktop brought the windows
      back. *Goes to:* rows c and e; the paragraph under "New tiles", default 18, and the
      last point of "Facts for the builder".
- [ ] **0.6 Peek** (bullet 3). *Runs:* our tiles and strip on one screen are hidden, the
      hiding check pauses, Windows' taskbar is shown for five seconds, then hidden again
      and ours come back. If the auto-hide way is in use and the taskbar slides away by
      itself, a second go clears auto-hide for the five seconds. *The owner does:* opens
      the tray's overflow arrow during the five seconds. *Seen:* whether it was usable,
      whether it went away cleanly, the work area during and after, and that the stand-in
      is still first afterwards. *Answer:* the calls that worked, or "not this way".
      *Goes to:* row f; "Peek at Windows' taskbar".
- [ ] **0.7 Progress on a taskbar icon** (bullet 7). *Runs:* a window of our own sets
      progress on its taskbar icon through `ITaskbarList3`, with the stand-in first. *The
      owner does:* starts a large file copy in Windows' file manager. *Seen:* in the log,
      that the call succeeded, that no progress message arrived at the stand-in, and that
      the shell's process is still the same one; by the owner, that the copy ran as usual.
      *Answer:* yes, or what happened. *Goes to:* row g; the third point of "Tray".
- [ ] **0.8 One real tray icon** (bullet 8), last because of the broadcast. *Runs:* the
      one "the taskbar was created" broadcast; the icons that arrive are drawn on a tile
      as pictures only. *The owner does:* picks one, and it is left-clicked and then
      right-clicked in the format that icon asked for; if an icon with the other format
      arrived, one of those too. *Seen by the owner:* whether the app did what it does
      from Windows' tray, and where its menu opened. *Answer:* per format, clicks yes or
      no, menu place right or wrong. *Goes to:* row h; the click points of "Tray", and
      "Click" in "Facts for the builder".
- [ ] **0.9 Giving back.** The stand-in steps behind Windows' taskbar window and waits
      until no other program's window hangs on it (at least 2 seconds; its own process's
      windows do not count), then goes. Any docked space is let go, the state is put back,
      the windows are shown. The look from the start is taken again and must match in
      every value, and so must the hash of `config.json`. The owner confirms the taskbar
      and its tray look as before, and starts Taskbar Widgets again.

**The gate**

- [ ] Every answer is written into the paragraph named above and into the table in this
      plan. A point that was not answered is written as open, with the step that will try
      it again.
- [ ] The design's "Not tested yet" list loses what Step 0 answered.
- [ ] Commit the design and this plan (docs only) and push.

**Done when:** the owner has seen it and says go, and each of the eight points has an
answer or the word "open" in the design.

Tasks 1, 2, 5, 6 and 9 use none of these answers. They may be built while waiting for a
time the owner can watch, if the owner says so. Nothing that hides a taskbar is built
before the gate.

---

### Task 1: Windows' own taskbar, never just the first one

It also narrows known issue 17 in today's strip.

**Files:**
- Modify: `src/Native.cs` (`Taskbar`, `SecondaryTaskbars`; six new members)
- Modify: `src/Widget.cs` (`LayoutMath.TaskbarUsable`), `src/Host.cs` (`Follow` uses it)
- Modify: `src/SelfTest.cs` (the class becomes `partial`; `RunTests` calls
  `TestShellTaskbar()`)
- Create: `src/SelfTestBar.cs` (`public static partial class SelfTest`; `Rc`)
- Modify: `KNOWN-ISSUES.md` (row 17)

**Interfaces:**
- Produces:

```csharp
// Native
public static uint ShellPid();              // the process of GetShellWindow(); 0 when there is no shell right now
public static uint PidOf(IntPtr hwnd);      // 0 for no window
public static List<KeyValuePair<IntPtr, uint>> TaskbarWindows();   // every top-level Shell_TrayWnd with its process, top of the stack first
public static IntPtr PickTaskbar(IList<KeyValuePair<IntPtr, uint>> inStackOrder, uint shellPid);   // pure
public static bool FirstIsForeign(IList<KeyValuePair<IntPtr, uint>> inStackOrder, uint shellPid);  // pure; false while there is no shell
public static IntPtr Taskbar();             // PickTaskbar(TaskbarWindows(), ShellPid())
public static List<IntPtr> SecondaryTaskbars();   // only the shell's own
public static bool TaskbarIsForeign();      // FirstIsForeign(TaskbarWindows(), ShellPid())
// LayoutMath
public static bool TaskbarUsable(bool exists, bool visible, RECT r);   // pure: today's test in Host.Follow, plus "visible"
```

Why `TaskbarUsable`: once the strip follows Windows' own taskbar, a taskbar that another
program has hidden still has its rectangle, and the strip would be drawn over that
program's bar. With "visible" in the test it stays out of sight, as it does today.

Why `FirstIsForeign` is false while there is no shell: at sign-in and while Windows'
shell restarts, a taskbar window can exist a moment before the shell has a window to be
known by. Calling that "another program's" would switch the bar off for nothing.

- [ ] **Step 1: Write the check** (`TestShellTaskbar` in `src/SelfTestBar.cs`)

```csharp
Group("Windows' own taskbar, never just the first one");
Func<int, uint, KeyValuePair<IntPtr, uint>> P = (h, pid) => new KeyValuePair<IntPtr, uint>(new IntPtr(h), pid);
var stack = new List<KeyValuePair<IntPtr, uint>> { P(11, 700), P(22, 500), P(33, 500) };
var none = new List<KeyValuePair<IntPtr, uint>>();
Check(Native.PickTaskbar(stack, 500) == new IntPtr(22), "another program's taskbar window is first in line: the shell's own is picked");
Check(Native.PickTaskbar(stack, 900) == IntPtr.Zero, "none of them is the shell's: none is picked, never someone else's");
Check(Native.PickTaskbar(none, 500) == IntPtr.Zero && Native.PickTaskbar(stack, 0) == IntPtr.Zero, "no taskbar window, or no shell right now: none");
Check(Native.FirstIsForeign(stack, 500), "first in line is another program's: foreign");
Check(!Native.FirstIsForeign(new List<KeyValuePair<IntPtr, uint>> { P(22, 500), P(11, 700) }, 500) && !Native.FirstIsForeign(none, 500), "the shell's own first, or none at all: not foreign");
Check(!Native.FirstIsForeign(stack, 0), "no shell right now (sign-in, the shell restarting): nothing is called foreign");
var real = Native.TaskbarWindows();   // reads this PC's real taskbar; changes nothing
IntPtr tb = Native.Taskbar();
Check(real.Count == 0 || Native.ShellPid() == 0 || tb != IntPtr.Zero, "on this PC there are taskbar windows and a shell: one of them is the shell's own");
Check(tb == IntPtr.Zero || (Native.ClassName(tb) == "Shell_TrayWnd" && Native.PidOf(tb) == Native.ShellPid()), "…and that is the one found");
Check(Native.SecondaryTaskbars().All(h => Native.PidOf(h) == Native.ShellPid()), "…and so is every other screen's");
RECT bar = Rc(0, 1032, 1920, 1080);
Check(LayoutMath.TaskbarUsable(true, true, bar), "a taskbar that is there and showing: the strip can sit on it");
Check(!LayoutMath.TaskbarUsable(true, false, bar) && !LayoutMath.TaskbarUsable(false, true, bar) && !LayoutMath.TaskbarUsable(true, true, Rc(0, 0, 0, 0)) && !LayoutMath.TaskbarUsable(true, true, Rc(0, 0, 100, 100)),
      "hidden by another program, gone, empty, or not the shape of a taskbar: the strip stays out of sight");
```

- [ ] **Step 2: Build, see it stop at `PickTaskbar`.**
- [ ] **Step 3: Write the members.** `TaskbarWindows()` walks `Shell_TrayWnd` with
      `FindWindowEx`, as `SecondaryTaskbars` already walks its class. In `Host.Follow`
      the line that computes `ok` becomes a call to `TaskbarUsable` with
      `Native.IsWindowVisible(tray)`.
- [ ] **Step 4: Run the check every task ends with.** If "one of them is the shell's own"
      fails on this PC, the shell keeps its taskbar in another process than its desktop
      window, and today's strip would never show: stop and say so, do not weaken the
      check.
- [ ] **Step 5: `KNOWN-ISSUES.md` row 17.** The app now follows only Windows' own taskbar
      and never another program's window; while such a program hides Windows' taskbar,
      the widgets stay hidden with it. Narrowed, not closed.
- [ ] **Step 6: Commit** `Taskbar Widgets: the strip looks for Windows' own taskbar, not the first window with its name`

**Done when:** the self-test passes in all three number formats, and with the widgets
running nothing looks different on the owner's PC (they say so after the next install).

---

### Task 2: The per-PC switch, and the rule for every start

**Files:**
- Create: `src/Bar/BarRules.cs`, `src/Bar/Takeover.cs` (only `BarSwitch` for now)
- Modify: `src/SelfTestBar.cs` (`TestBarSwitch`), `src/SelfTest.cs` (`RunTests` sets
  `BarSwitch.Dir` to a new temp folder before the first group and deletes it at the end)

**Interfaces:**
- Produces:

```csharp
public static class BarSwitch            // in src/Bar/Takeover.cs
{
    public static readonly string DefaultDir;   // %LOCALAPPDATA%\Taskbar Widgets
    public static string Dir;            // DefaultDir unless the self-test or the guard sets it
    public static bool IsOn { get; }     // Dir\newbar.on exists
    public static bool Set(bool on);     // makes Dir; false if the file could not be written or removed
    public static bool Supported { get; }   // BarRules.IsWindows11(Environment.OSVersion.Version)
    public static void LeaveNotice(string why);   // Dir\notice.txt: why the bar turned itself off, for the next start to show
    public static string TakeNotice();   // reads it and deletes it; null when there is none
}
public enum BarStart { Strip, GiveBackThenStrip, TakeOver, RefuseForeign }
public static class BarRules
{
    public static bool IsWindows11(Version v);   // build 22000 or later
    public static BarStart AtStart(bool switchOn, bool windows11, bool weHidIt, bool foreignFirst);
}
```

`AtStart`: with the switch off, or not on Windows 11, the answer is `GiveBackThenStrip`
when the note says we hid the taskbar and `Strip` when it does not, whoever is first in
line. With the switch on, on Windows 11: `RefuseForeign` when another program's taskbar
is first, else `TakeOver`. Task 11 says what each one does; the rule there is that
whenever the bar does not come up, the taskbar is given back.

- [ ] **Step 1: Write the check**

```csharp
Group("the new bar's switch: per PC, off by default");
string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
Check(BarSwitch.DefaultDir.StartsWith(local, StringComparison.OrdinalIgnoreCase) && !BarSwitch.DefaultDir.StartsWith(Host.AppDir, StringComparison.OrdinalIgnoreCase),
      "its folder is this PC's own, not the app's folder (which two PCs may share)");
Check(BarSwitch.Dir != BarSwitch.DefaultDir, "the self-test never uses the real folder");
Check(!BarSwitch.IsOn, "a PC that never turned it on: off");
Check(BarSwitch.Set(true) && BarSwitch.IsOn && File.Exists(Path.Combine(BarSwitch.Dir, "newbar.on")), "on: one small file in that folder");
Check(BarSwitch.Set(true) && BarSwitch.IsOn, "on twice is still on");
Check(BarSwitch.Set(false) && !BarSwitch.IsOn && BarSwitch.Set(false), "off, and off twice");
Check(BarSwitch.TakeNotice() == null, "no reason waiting");
BarSwitch.LeaveNotice("why it stopped");
Check(BarSwitch.TakeNotice() == "why it stopped" && BarSwitch.TakeNotice() == null, "a reason left for the next start is read once");
string realDir = BarSwitch.Dir;
string blocker = Path.Combine(realDir, "a-file"); File.WriteAllText(blocker, "");
BarSwitch.Dir = Path.Combine(blocker, "under-a-file");
Check(!BarSwitch.Set(true) && !BarSwitch.IsOn, "the folder cannot be made: it says so and stays off");
BarSwitch.LeaveNotice("x");
Check(BarSwitch.TakeNotice() == null, "…and a reason that cannot be written is simply lost, nothing throws");
BarSwitch.Dir = realDir; File.Delete(blocker);
Check(!BarRules.IsWindows11(new Version(10, 0, 19045)) && BarRules.IsWindows11(new Version(10, 0, 22000)) && BarRules.IsWindows11(new Version(10, 0, 26300)), "Windows 11 starts at build 22000");

Group("what a start does about the taskbar");
Check(BarRules.AtStart(false, true, false, false) == BarStart.Strip && BarRules.AtStart(false, true, false, true) == BarStart.Strip, "off, nothing hidden: today's strip");
Check(BarRules.AtStart(false, true, true, false) == BarStart.GiveBackThenStrip, "off, but the note says we hid the taskbar (a crash, a power cut): give it back first");
Check(BarRules.AtStart(false, true, true, true) == BarStart.GiveBackThenStrip, "…whoever is first in line: what we hid, we give back");
Check(BarRules.AtStart(true, true, false, false) == BarStart.TakeOver && BarRules.AtStart(true, true, true, false) == BarStart.TakeOver, "on: take over, with or without the note");
Check(BarRules.AtStart(true, true, false, true) == BarStart.RefuseForeign && BarRules.AtStart(true, true, true, true) == BarStart.RefuseForeign, "on, but another program's taskbar is first: refuse");
Check(BarRules.AtStart(true, false, false, false) == BarStart.Strip && BarRules.AtStart(true, false, true, false) == BarStart.GiveBackThenStrip, "on, but not Windows 11: as if it were off");
```

- [ ] **Step 2: Build, see it stop at `BarSwitch`.**
- [ ] **Step 3: Write `BarSwitch`, `BarStart` and `BarRules`.** The switch file is empty;
      only whether it exists counts.
- [ ] **Step 4: Run the check every task ends with.**
- [ ] **Step 5: Commit** `Taskbar Widgets: the new bar's switch lives in this PC's own folder, so a shared settings file cannot turn it on elsewhere`

**Done when:** the self-test passes in all three number formats.

---

### Task 3: Hiding the taskbar and giving it back

**After Task 0** (row a). The interface holds for either answer; the checks say which
lines belong to which.

**Files:**
- Modify: `src/Bar/Takeover.cs` (`Takeover`), `src/SelfTestBar.cs` (`TestTakeover`;
  `TestWindow`, `ShowW`, `WaitUntil`)

**Interfaces:**
- Consumes: `BarSwitch.Dir`, `BarSwitch.IsOn`; `Native.Taskbar()`,
  `Native.SecondaryTaskbars()`, `Native.TaskbarIsForeign()` (Task 1).
- Produces:

```csharp
public static class Takeover
{
    public static string StateFile { get; }             // BarSwitch.Dir\taskbar.hidden: the note that we hid it
    public static bool WeHidIt { get; }                 // the note exists
    // The self-test swaps all four. The real ones are the only code that touches Windows' taskbar.
    public static Func<int> GetState;                   // ABM_GETSTATE
    public static Action<int> SetState;                 // ABM_SETSTATE on the shell's main taskbar
    public static Func<List<IntPtr>> Taskbars;          // Native.Taskbar() first, then the secondary ones; empty if none
    public static Func<bool> ForeignFirst;              // Native.TaskbarIsForeign
    public static int Tick();                           // write the note once, then ask what shows to hide; how many it asked
    public static void GiveBack(bool evenWithoutNote);  // ask every taskbar window to show, then delete the note
    public static void Begin(Action<string> mustStop);  // every 100 ms, on a timer thread of its own
    public static void End();                           // stop the timer, then give back
    public static bool Active { get; }                  // Begin has run, and neither End nor a stop has
}
```

Rules, for either answer:

- Hiding and showing are `SetWindowPos` with `SWP_HIDEWINDOW` or `SWP_SHOWWINDOW`, no
  size, move, z-order or activation, and `SWP_ASYNCWINDOWPOS`: the request is posted to
  the thread that owns the window, so a shell that hangs can never hang the check, the
  guard or a quit. Requests are carried out in the order they were asked for.
- The note is written whole: under a temporary name, then renamed.
- `Tick`: with no taskbar window it does nothing and writes nothing. With no note it
  writes the note first; if that fails it hides nothing. Then it asks every window of
  `Taskbars()` that is visible to hide, and returns how many it asked.
- `GiveBack(false)`: without a note it does nothing. With one: it asks every window of
  `Taskbars()` to show, whether it looks hidden or not (a hide may still be on its way),
  then deletes the note. A note that cannot be read changes none of that.
- `GiveBack(true)` (`--restore`, and the two cases below): the same, also without a note.
- `Tick` and `GiveBack` never run at the same time (one lock).
- `Begin`: one tick at a time; an exception in a tick is logged and the next tick runs.
  A timer tick does all its work, reading the four functions included, while holding
  that lock, and only while the timer is marked running: if the switch is off, the
  reason is "the new bar was switched off"; else if `ForeignFirst()`, "another taskbar
  program is running"; else `Tick()`. On a reason it clears the mark, gives the taskbar
  back there and then on the timer's thread, lets the lock go and calls
  `mustStop(reason)` once. So the taskbar comes back even when the program's own thread
  is stuck. The give-back is `GiveBack(true)` for the first reason and
  `GiveBack(false)` for the second. The first: `--restore` runs in another process, and
  can delete the note between a tick's look at the switch and its hide; then nothing else
  would ever show the taskbar again. The second: windows that another taskbar program hid
  are not ours to show.
- `End` takes the lock, clears the mark and gives back: `GiveBack(true)` if the timer was
  running (for the same reason), `GiveBack(false)` if it was not (a start that failed may
  have found an old note). So a tick that was under way when `End` was called has
  finished before `End`'s give-back, and one that comes later finds the mark cleared and
  does nothing. Without this a late tick could hide the taskbar again after it was given
  back, and in the self-test it could do so to the real one, once the real functions are
  back in place.
- `mustStop` is never called with the lock held, and whatever it does on the program's
  own thread is posted there, never waited for: `End` may be waiting for the lock on
  that thread.

In the self-test the "taskbar" windows belong to the test's own thread. What the timer
asks for happens only once the test pumps messages, so those checks wait for the state
(`WaitUntil`); what the test's own thread asks for happens at once.

**If row a says "hide only":** the note holds no state, and `GetState` and `SetState` are
never called. With no taskbar window (the shell is restarting) `GiveBack` still deletes
the note: a new shell shows its taskbar by itself.

**If row a says "auto-hide":** the note holds the state `Tick` found, as a whole number in
invariant text, and is never written a second time. `Tick` sets that number with the
auto-hide bit (1) whenever the bit is clear, before hiding. `GiveBack` sets the number
from the note first when the state now differs from it. With a note that cannot be read
it clears the auto-hide bit (the commonest state before). With no taskbar window there is
no shell to give the state back to: it does nothing and keeps the note, the guard tries
again once a second for up to a minute, and after that the next start gives back. Without
a note (`GiveBack(true)`) it leaves the state alone. `GetState` and `SetState` are calls
into the shell and wait for it, so on this path `End` waits for the lock no longer than
2 seconds; when that runs out it clears the mark without the lock and leaves the
give-back to the guard. Two more members,
`HoldSpace(IntPtr window, RECT bar)` (`ABM_NEW`, `ABM_QUERYPOS`, `ABM_SETPOS`, bottom
edge) and `ReleaseSpace(IntPtr window)` (`ABM_REMOVE`). Only a run that took over holds
space: the host calls `HoldSpace` for a bar's strip window when its rectangle is first
known or changes and again after the shell restarts (Tasks 7 and 8), and `ReleaseSpace`
when that window closes and, for every bar, in `Host.Shutdown` before `Takeover.End()`.

- [ ] **Step 1: Write the check**

```csharp
Group("hiding the taskbar and giving it back (on windows of our own)");
int state = 2; var sets = new List<int>();
Takeover.GetState = () => state;
Takeover.SetState = v => { sets.Add(v); state = v; };
Takeover.ForeignFirst = () => false;
var none = new List<IntPtr>();
Takeover.Taskbars = () => none;
Check(Takeover.Tick() == 0 && !Takeover.WeHidIt, "the shell has no taskbar yet (sign-in): nothing is written down, nothing hidden");
IntPtr w1 = TestWindow(), w2 = TestWindow();
Takeover.Taskbars = () => new List<IntPtr> { w1, w2 };
Check(Takeover.Tick() == 2 && !Native.IsWindowVisible(w1) && !Native.IsWindowVisible(w2) && Takeover.WeHidIt, "the first tick writes the note, then hides both");
ShowW(w1, true);                                                      // Windows shows one again
Check(Takeover.Tick() == 1 && !Native.IsWindowVisible(w1), "Windows showed one again: hidden again");
Takeover.GiveBack(false);
Check(Native.IsWindowVisible(w1) && Native.IsWindowVisible(w2) && !Takeover.WeHidIt, "given back: both show, the note is gone");
ShowW(w1, false);                                                     // someone else hides one
Takeover.GiveBack(false);
Check(!Native.IsWindowVisible(w1), "no note: an ordinary give-back leaves a hidden window alone");
Takeover.GiveBack(true);
Check(Native.IsWindowVisible(w1), "…but --restore shows it anyway");
string realDir = BarSwitch.Dir;
string blocker = Path.Combine(realDir, "a-file"); File.WriteAllText(blocker, "");
BarSwitch.Dir = Path.Combine(blocker, "x");
Check(Takeover.Tick() == 0 && Native.IsWindowVisible(w1), "the note cannot be written: nothing is hidden");
BarSwitch.Dir = realDir; File.Delete(blocker);
Takeover.Tick(); File.WriteAllText(Takeover.StateFile, "not a number");
Takeover.GiveBack(false);
Check(Native.IsWindowVisible(w1) && Native.IsWindowVisible(w2) && !Takeover.WeHidIt, "a note that cannot be read: the windows still come back");

Func<bool> bothHidden = () => !Native.IsWindowVisible(w1) && !Native.IsWindowVisible(w2);
Func<bool> bothShown = () => Native.IsWindowVisible(w1) && Native.IsWindowVisible(w2);
string why = null;
BarSwitch.Set(true);
Takeover.Begin(r => why = r);
Check(WaitUntil(bothHidden, 2000) && Takeover.Active, "while the bar is on, the check hides them by itself");
BarSwitch.Set(false);                                                 // what --restore does, from another process
Check(WaitUntil(() => why != null && bothShown(), 2000) && why.Contains("switched off") && !Takeover.WeHidIt && !Takeover.Active,
      "the switch goes off from outside: it gives back by itself, stops, and says why");
Takeover.End();
Check(bothShown(), "ending after that changes nothing");
BarSwitch.Set(true); why = null;
Takeover.Begin(r => why = r);
WaitUntil(bothHidden, 2000);
File.Delete(Takeover.StateFile); BarSwitch.Set(false);                 // --restore got in between: the note is already gone
Check(WaitUntil(() => why != null && bothShown(), 2000), "…and it gives back even when the note is already gone");
BarSwitch.Set(true); why = null; Takeover.ForeignFirst = () => true;
Takeover.Begin(r => why = r);
Check(WaitUntil(() => why != null, 2000) && why.Contains("another taskbar program") && bothShown() && !Takeover.WeHidIt, "another program's taskbar is first: it stops before hiding anything");
Takeover.ForeignFirst = () => false;
Takeover.Begin(r => { });
WaitUntil(bothHidden, 2000);
Takeover.End();
Check(bothShown() && !Takeover.WeHidIt && !Takeover.Active, "ending gives everything back");
BarSwitch.Set(false);
```

With the answer "hide only", one more line before the last:

```csharp
Check(sets.Count == 0, "the taskbar's own setting is never touched");
```

With the answer "auto-hide", these instead:

```csharp
state = 2; sets.Clear();
Takeover.Tick();
Check(state == 3 && File.ReadAllText(Takeover.StateFile).Trim() == "2", "the state it found is written down before auto-hide is set");
Takeover.Tick();
Check(File.ReadAllText(Takeover.StateFile).Trim() == "2", "a later tick sees auto-hide set and never writes that down as 'how it was'");
Takeover.Taskbars = () => none;
Takeover.GiveBack(false);
Check(state == 3 && Takeover.WeHidIt, "no shell to give the state back to: the note is kept for a later try");
Takeover.Taskbars = () => new List<IntPtr> { w1, w2 };
Takeover.GiveBack(false);
Check(state == 2 && !Takeover.WeHidIt, "given back: the state is the one written down");
Takeover.Tick(); File.WriteAllText(Takeover.StateFile, "not a number");
Takeover.GiveBack(false);
Check((state & 1) == 0, "a note that cannot be read: auto-hide is switched off rather than left on");
```

- [ ] **Step 2: Build, see it stop at `Takeover`.**
- [ ] **Step 3: Write `Takeover`** to the rules above, for the answer in row a. At the end
      of `TestTakeover`, in a `finally`, in this order: `Takeover.End()` (it waits for a
      tick that is under way), delete the note, put the four real functions back, close
      the two test windows. (A late tick, or a note left behind, with the real functions
      in place could reach the real taskbar.)
- [ ] **Step 4: Run the check every task ends with.**
- [ ] **Step 5: Commit** `Taskbar Widgets: one place hides Windows' taskbar and gives it back, and hides nothing it has not written down`

**Done when:** the self-test passes in all three number formats, and during it the real
taskbar never blinks (the owner's eyes, once).

---

### Task 4: The guard

After Task 3.

**Files:**
- Modify: `src/Bar/Takeover.cs` (`Guard`), `src/Detach.cs` (`StartFree`),
  `src/Program.cs` (the `--guard` branch), `src/SelfTestBar.cs` (`TestGuard`; `SameFile`,
  `ParentPid`)

**Interfaces:**
- Consumes: `Takeover.WeHidIt`, `Takeover.GiveBack`, `Takeover.Taskbars`,
  `Takeover.GetState`, `Takeover.SetState`, `BarSwitch.Dir`.
- Produces:

```csharp
public static class Guard
{
    public const string FileName = "TaskbarWidgetsGuard.exe";
    public static string ExePath { get; }              // BarSwitch.Dir\FileName
    public static bool Start(int watchPid, IList<IntPtr> testWindows = null);   // copy this exe there, start it; false if no guard is waiting afterwards
    public static bool WaitForOld(int waitMs = 5000);  // no guard of an earlier run is left (waits, then ends them)
    public static int Run(string[] args);              // the guard's whole life
}
// Detach
public static bool StartFree(string exe, string arguments);   // CreateProcess with CREATE_BREAKAWAY_FROM_JOB; an ordinary start when Windows refuses that
```

Rules:

- `Program.Main`, first thing after `dir` is known: `if (args.Length > 0 && args[0] ==
  "--guard") return Guard.Run(args);`. Nothing else of `Main` runs in a guard: no
  single-instance check, no moving out of a process group, no setup, no updates.
- `Run`: arguments are `--guard <pid>` and, from the self-test only, `--windows
  <handle,handle>`.
  - Without `--detached` among them: it starts its own file again with the same arguments
    plus `--detached`, through `Detach.StartFree`, and returns. So the guard that waits is
    not a child of the program, and is outside the program's process group where Windows
    allows it. Ending the program with everything it started leaves it alive.
  - With `--detached`: `BarSwitch.Dir` becomes the folder the guard's own file is in. Its
    log is `guard.log` in that folder. It waits for the process to end (a process that is
    already gone counts as ended), then calls `Takeover.GiveBack(false)` if `WeHidIt`,
    and returns 0. With `--windows`, `Takeover.Taskbars` is those windows, and `GetState`
    and `SetState` never touch Windows (0, and nothing).
- "A guard" everywhere means a process named `TaskbarWidgetsGuard` whose file is
  `Guard.ExePath`. So the self-test, whose folder is a temp one, never waits for or ends
  the real guard.
- `Start`: `File.Copy` over any old copy, start it without a shell and without a window,
  wait up to 3 seconds for that first copy to end, and answer whether a guard is running
  then. A guard that cannot be copied or started means the bar must not turn on
  (Task 11).
- `WaitForOld` runs before every take-over. Without it, the guard of the copy that just
  ended could find the new copy's note and give the taskbar back under the new bar.
- The name must stay free of "setup" (`Installer.IsSetup`) and different from
  `TaskbarWidgets`: `build.cmd`, `install.ps1` and the friends' installer all stop the
  program by that exact name.

- [ ] **Step 1: Write the check**

```csharp
Group("the guard: a force-closed program still gives the taskbar back");
IntPtr w1 = TestWindow(), w2 = TestWindow();
Takeover.Taskbars = () => new List<IntPtr> { w1, w2 };
Takeover.GetState = () => 2; Takeover.SetState = v => { };
Func<Process> standIn = () => Process.Start(new ProcessStartInfo("cmd.exe", "/c pause") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true });
Func<Process> guard = () => Process.GetProcessesByName("TaskbarWidgetsGuard").FirstOrDefault(p => SameFile(p, Guard.ExePath));
var prog = standIn();   // stands in for the program: does nothing until it is ended
Takeover.Tick();
Check(!Native.IsWindowVisible(w1) && Takeover.WeHidIt, "the 'program' has hidden the 'taskbar' and written it down");
Check(Guard.Start(prog.Id, new[] { w1, w2 }) && File.Exists(Guard.ExePath) && guard() != null, "the guard starts from its own copy, under its own name");
Check(guard() != null && ParentPid(guard()) != Process.GetCurrentProcess().Id, "the guard that waits was not started by the program itself: ending the program with everything it started leaves it");
Pump(700);
Check(!Native.IsWindowVisible(w1) && Takeover.WeHidIt && guard() != null, "while the program lives, the guard does nothing");
prog.Kill();
Check(WaitUntil(() => Native.IsWindowVisible(w1) && Native.IsWindowVisible(w2) && !Takeover.WeHidIt, 10000), "the program is force-closed: both windows are back and the note is gone");
Check(WaitUntil(() => guard() == null, 5000), "…and the guard has ended by itself");

prog = standIn();
Takeover.Tick();
Guard.Start(prog.Id, new[] { w1, w2 });
Takeover.GiveBack(false);                                             // the program gives it back itself…
ShowW(w1, false);                                                     // …and something else hides a window afterwards
prog.Kill();
bool gone = WaitUntil(() => guard() == null, 5000); Pump(200);
Check(gone && !Native.IsWindowVisible(w1), "the note is gone when the program ends: the guard keeps its hands off");

prog = standIn();
Guard.Start(prog.Id, new[] { w1, w2 });
Check(guard() != null && Guard.WaitForOld(300) && guard() == null, "a guard left over from an earlier run is ended before a new take-over");
prog.Kill();
```

At the end, in a `finally`: the note is deleted, the real functions go back, the test
windows close, and any stand-in or guard of this check still running is ended.

- [ ] **Step 2: Build, see it stop at `Guard`.**
- [ ] **Step 3: Write `Guard`, `Detach.StartFree` and the `--guard` branch.** `StartFree`
      uses the `CreateProcess` declaration `Detach` already has.
- [ ] **Step 4: Run the check every task ends with.** Afterwards no
      `TaskbarWidgetsGuard` process is left.
- [ ] **Step 5: Commit** `Taskbar Widgets: a guard under its own name gives the taskbar back when the program is force-closed`

**Done when:** the self-test passes three times in a row in each number format (this
check starts processes, so it is the one most likely to be flaky; find out now).

---

### Task 5: Where tiles go

**Files:**
- Create: `src/Bar/BarLayout.cs`
- Modify: `src/SelfTestBar.cs` (`TestBarLayout`)

**Interfaces:**
- Produces:

```csharp
public enum Anchor { Left, Center, Right }
public struct TileAsk
{
    public Anchor Anchor;
    public double X;        // its remembered place; NaN = none yet
    public double Width;
    public int Rank;        // starting order among the tiles of its group that have no place (lower = nearer the group's end of the bar)
    public bool Keep;       // never left out
}
public static class BarLayout
{
    public const double Gap = 8, Margin = 8;     // DIPs: between tiles, and from the ends of the bar
    public static double[] Place(TileAsk[] tiles, double barWidth);   // each tile's left edge; NaN = left out, no room
    public static Anchor AnchorAt(double middle, double barWidth);    // left third, middle third, right third
    public static double XFor(Anchor a, double left, double width, double barWidth);
}
```

What `X` means: for `Left`, how far the tile's left edge is from the bar's left end; for
`Right`, how far its right edge is from the bar's right end; for `Center`, the left edge
it had when it was last dropped, used only to order the row.

`Place`, in words (the checks pin the numbers):

1. *Left group.* First the tiles with a place, by `X` (ties: `Rank`, then order of input),
   each at the largest of its `X`, `Margin`, and where the one before it ended plus `Gap`.
   Then the tiles without a place, by `Rank` (then order of input), each right behind the
   one before it; the first at `Margin` when the group has no placed tile.
2. *Right group:* the same, mirrored from the right end.
3. *Centre row:* the tiles with a place by `X` (same ties), then those without by `Rank`,
   side by side with `Gap` between, centred on the bar. The row moves right until it
   clears the left group by `Gap`; if it then runs into the right group it moves back
   left, but never into the left group.
4. *Fit* means: every tile lies between `Margin` and `barWidth − Margin`, and the groups
   keep `Gap` between them. If they do not fit: once more with the left and right groups
   closed up to their ends, in the same order.
5. If they still do not fit: the last tile of the input that is not `Keep` is left out,
   and everything starts again from 1. When only `Keep` tiles are left, the result of 4
   stands, even past the edge.

Why tiles without a place come after the placed ones and are never compared with them by
position: a place worked out for an unplaced tile moves whenever a neighbour changes
width, and a tile sorted by it would hop over its neighbours. The host (Task 6) gives a
tile's neighbours a place at the moment the owner drops it, so this order only decides
where a tile that turns up later goes: at the inner end of its group.

A negative or infinite `X` counts as 0. A NaN, negative or infinite `Width` counts as 0.
With a `barWidth` that is NaN or not above 0, every tile that is not `Keep` is left out.

- [ ] **Step 1: Write the check**

```csharp
Group("the new bar's layout: anchors, pushing, a full bar");
Func<Anchor, double, double, TileAsk> T = (a, x, w) => new TileAsk { Anchor = a, X = x, Width = w };              // has a place
Func<Anchor, int, double, TileAsk> U = (a, rank, w) => new TileAsk { Anchor = a, X = double.NaN, Width = w, Rank = rank };   // no place yet
Func<TileAsk, TileAsk> K = t => { t.Keep = true; return t; };
Func<TileAsk[], string> at = t => string.Join(",", BarLayout.Place(t, 1000).Select(v => double.IsNaN(v) ? "-" : v.ToString("0", CultureInfo.InvariantCulture)));
Check(BarLayout.Place(new TileAsk[0], 1000).Length == 0, "no tiles");
Check(at(new[] { T(Anchor.Left, 8, 100) }) == "8" && at(new[] { T(Anchor.Left, 0, 100) }) == "8" && at(new[] { U(Anchor.Left, 0, 100) }) == "8", "held left: at its place, never inside the margin; with no place, at the start");
Check(at(new[] { U(Anchor.Left, 1, 120), U(Anchor.Left, 0, 100) }) == "116,8", "tiles nobody has placed: side by side from the left, in their starting order");
Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 300, 80) }) == "8,300", "with room, each stays where it was put");
Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 50, 80) }) == "8,116", "a neighbour in the way is pushed to the right");
Check(at(new[] { T(Anchor.Left, 40, 100), T(Anchor.Left, 116, 120) }) == "40,148", "a tile nudged to the right pushes its neighbour; they do not swap");
Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 116, 120), T(Anchor.Left, 3, 60) }) == "76,184,8", "dropped at the very start: it goes first and the others move over");
Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 116, 120), T(Anchor.Left, 100, 60) }) == "8,184,116", "dropped onto a tile: it lands after it, before the next");
Check(at(new[] { T(Anchor.Left, 8, 100), T(Anchor.Left, 116, 120), T(Anchor.Left, 500, 60) }) == "8,116,500", "dropped in open space: nothing else moves");
Check(at(new[] { U(Anchor.Left, 0, 100), U(Anchor.Left, 1, 120), T(Anchor.Left, 300, 60) }) == "368,476,300", "tiles that turn up later come after the placed ones of their group, in their starting order");
Check(at(new[] { T(Anchor.Right, 8, 100) }) == "892" && at(new[] { T(Anchor.Right, 0, 100) }) == "892", "held right: counted from the right end");
Check(at(new[] { T(Anchor.Right, 8, 100), T(Anchor.Right, 20, 50) }) == "892,834", "…and pushed to the left");
Check(at(new[] { U(Anchor.Right, 3, 80), U(Anchor.Right, 0, 10), U(Anchor.Right, 1, 70) }) == "816,982,904", "…in their starting order, counted from the right end");
Check(at(new[] { T(Anchor.Center, 1, 200), T(Anchor.Center, 0, 40) }) == "424,376" && at(new[] { U(Anchor.Center, 0, 40) }) == "480", "held in the centre: one row in their order, centred together");
Check(at(new[] { T(Anchor.Center, 480, 40), T(Anchor.Center, 600, 60) }) == "446,494" && at(new[] { T(Anchor.Center, 480, 40), T(Anchor.Center, 300, 60) }) == "514,446", "dropped right or left of a centre tile: it joins the row on that side");
Check(at(new[] { U(Anchor.Center, 0, 40), T(Anchor.Center, 600, 60) }) == "514,446", "…and a centre tile that turns up later goes to the end of the row");
Check(at(new[] { T(Anchor.Left, 8, 400), T(Anchor.Center, 0, 40), T(Anchor.Center, 1, 200) }) == "8,416,464", "a long left group pushes the centre row to the right");
Check(at(new[] { T(Anchor.Right, 8, 400), T(Anchor.Center, 0, 40), T(Anchor.Center, 1, 200) }) == "592,336,384", "a long right group pushes it to the left");
Check(at(new[] { T(Anchor.Left, 8, 300), T(Anchor.Left, 500, 300), T(Anchor.Right, 8, 300) }) == "8,316,692", "no room as placed: the gaps go first, nothing is left out");
Check(at(new[] { T(Anchor.Left, 950, 100) }) == "8", "a place past the end of the bar: brought back in");
Check(at(new[] { T(Anchor.Left, 8, 400), T(Anchor.Right, 8, 400), K(T(Anchor.Center, 0, 40)), K(T(Anchor.Center, 1, 200)) }) == "8,-,416,464", "still no room: the last tile that may go is left out; Start and the clock never are");
Check(at(new[] { T(Anchor.Left, 8, 600), T(Anchor.Left, 9, 600), T(Anchor.Left, 10, 600) }) == "8,-,-", "…one after another, from the end");
Check(at(new[] { K(T(Anchor.Left, 8, 600)), K(T(Anchor.Left, 9, 600)) }) == "8,616", "only tiles that must stay: they stay, even past the edge");
Check(at(new[] { T(Anchor.Left, -50, 100), T(Anchor.Left, double.PositiveInfinity, 100) }) == "8,116" && at(new[] { T(Anchor.Left, 8, double.NaN) }) == "8", "a place or a width that is no number: counted as 0, nothing throws");
Check(double.IsNaN(BarLayout.Place(new[] { T(Anchor.Left, 8, 100) }, 0)[0]) && double.IsNaN(BarLayout.Place(new[] { T(Anchor.Left, 8, 100) }, double.NaN)[0]), "a bar with no width yet: nothing is placed");
Check(BarLayout.AnchorAt(299, 900) == Anchor.Left && BarLayout.AnchorAt(300, 900) == Anchor.Center && BarLayout.AnchorAt(600, 900) == Anchor.Center && BarLayout.AnchorAt(601, 900) == Anchor.Right, "dropped in the left third, the middle, the right third");
Check(BarLayout.XFor(Anchor.Left, 120, 50, 1000) == 120 && BarLayout.XFor(Anchor.Right, 800, 50, 1000) == 150 && BarLayout.XFor(Anchor.Center, 430, 50, 1000) == 430, "what is remembered for a drop");
Check(at(new[] { T(Anchor.Right, BarLayout.XFor(Anchor.Right, 800, 50, 1000), 50) }) == "800", "a tile dropped at the right comes back where it was dropped");
```

- [ ] **Step 2: Build, see it stop at `BarLayout`.**
- [ ] **Step 3: Write `BarLayout`.**
- [ ] **Step 4: Run the check every task ends with.**
- [ ] **Step 5: Commit** `Taskbar Widgets: the new bar places tiles by left, centre and right, and says which do not fit`

**Done when:** the self-test passes in all three number formats.

---

### Task 6: Bar mode in the host

Everything here is driven without real windows, as today's layout checks are.

**Files:**
- Modify: `src/Host.cs` (`partial`; the constructor; `Bar`; `Relayout`, `MoveToBar`,
  `ResetLayout`, `BuildMenu`, `AddTestBar`), `src/Windows.cs` (`SectionView`:
  `LayoutKey`, `X`, `Monitor`, `Anchor`, `Placed`, `Release`), `src/Widget.cs`
  (`BarOnly`), `src/Bar/BarRules.cs` (`FirstPlace`)
- Create: `src/Bar/HostBar.cs`
- Modify: `src/SelfTestBar.cs` (`TestBarHost`; `NewBarHost`; `BarFake`)

**Interfaces:**
- Consumes: `BarLayout` (Task 5).
- Produces:

```csharp
// Host
public Host(Config config, bool headless, IEnumerable<Widget> customWidgets = null, bool barMode = false);
public readonly bool BarMode;
public const double BarHeight = 48, TileHeight = 40;   // DIPs: the bar, and a tile inside it (4 above, 4 below)
public IList<SectionView> LeftOut(Bar bar);            // the tiles that bar had no room for, in the order the layout was given them
public void DropTile(SectionView s);                   // after a drag: where it was let go becomes its place
public string TileName(SectionView s);                 // a tile of one widget: that widget's Title (or Id); of several: SettingsView.PluginName(Plugin)
// Host.Bar
public bool Tiles;                                     // a bar of tiles: Gap is BarLayout.Gap
// SectionView
public Anchor Anchor { get; set; }                     // "anchor" in its entry: "left", "center", "right"
// Widget
public virtual bool BarOnly { get { return false; } }  // made only for the new bar
// BarRules
public static int FirstPlace(string kind, out Anchor anchor);   // pure: the group a tile starts in, and its rank there
```

Rules:

- In bar mode a section's entry is `"section:bar:" + Plugin`, with `x`, `anchor` and
  `monitor` only. Today's `"section:" + Plugin` entries are never written in bar mode,
  and are read for one thing, the screen.
- **The screen of a tile** is the bar entry's `monitor`; when that entry has none, the
  strip entry's `monitor` (a widget of today's starts on the screen it is on now). Moving
  a tile to the main screen in bar mode writes an empty text there, which means "the main
  screen" and ends the look into the strip entry. Callers of `SectionView.Monitor` still
  get null for the main screen.
- **A tile's place.** A tile has one only when its entry has an `x`. Without one, its
  group and rank come from `FirstPlace` every time, whatever `anchor` its entry holds,
  and `SectionView.Anchor` gives that group. In bar mode `SectionView.Placed` is just
  `HasVisible`: a tile needs no remembered place to be on the bar.
- `FirstPlace`, by plugin name without any `#n`: held left, "core" (the ⋯ handle) −1,
  "weather" 0, "system" 1, anything else 10; held in the centre, "start" 0; held right,
  "desktop" 0, "clock" 1, "quick" 2, "spotify" 3.
- A bar is never vertical in bar mode. `Bar.H` is `TileHeight`, `Bar.Tiles` is true and
  `Bar.TrayLeft` stays 0, so `Bar.Usable` is the whole bar; `AddTestBar` makes its bar
  that way too. `Auto`, `NextFreeX`, `KeepJoined` and the divider lines are not used.
  Without real windows, the main bar of a bar host gets what `AddTestBar` gives a test
  bar: `HaveRect`, a `Rect` that is the bottom 48 px of a screen 1080 high, as wide as
  the bar and starting at 0, and that screen as `Mon`. So a drag across screens can be
  driven by `HandleMouse`. In the strip-mode constructor every `BarOnly` widget is
  dropped from the list, whether it was discovered or passed in.
- `Relayout` in bar mode, per bar: its sections that have something to show and are
  ready, in the order of `Sections`, become `TileAsk`s (`X` is NaN without a place;
  `Rank` from `FirstPlace`; `Keep` false until Task 9); `BarLayout.Place(asks, bar.W)`; a
  NaN hides the section and puts it on `LeftOut(bar)`; the others get `SetPos`.
- `SectionView.Release` after a drag, in bar mode: the five lines from `X = Left` to
  `host.Config.SaveSoon()` become `host.DropTile(this)`.
- `DropTile(s)`, on the bar `s` is on:
  1. the group is `BarLayout.AnchorAt(s.Left + s.Width / 2, bar.W)`;
  2. every other tile of that group on that bar without a place takes the one it stands at;
  3. `s` takes the group and the `X` where it lands (behind the tile before it);
  4. tiles behind it that it reaches take the place it pushes them to, the rest keep theirs;
  5. each of them also remembers its screen; `Relayout`; the settings are saved soon.
  (Changed after two reviews: saving where every tile is *shown* also saved what pushes
  tiles only for now, such as a visitor, the ⋯, a neighbour that is wide at the moment or a
  full bar's closed gaps, and each drop sent them further along.) The group a tile left is
  not touched.
- `MoveToBar` in bar mode sets the screen. With a place (a drag onto another screen) the
  tile is put at that left edge and dropped as `DropTile` does; without one (the menu)
  its `x` is set to nothing.
- `ResetLayout` in bar mode sets `x`, `anchor` and `monitor` of every bar entry to
  nothing, as `X = null` does today.
- `BuildMenu` in bar mode, in every tile's menu and the handle's: for each bar that has
  tiles left out, right before the separator above "SHOW ON TASKBAR", come a separator,
  `MenuEntry.Header("NO ROOM ON THE " + BarName(b).ToUpperInvariant() + " FOR")` and one
  `MenuEntry.Item(TileName(s), delegate { })` per tile of `LeftOut(b)`.

- [ ] **Step 1: Write the check**

`BarFake` is a `Fake` whose `BarOnly` is true.

```csharp
Group("bar mode: today's widgets as tiles");
string B = "\\\\.\\DISPLAY2";
var cfg = new Config(null);
Func<bool, Host> make = barMode =>
{
    var ws = new Widget[] { new Fake("weather.now", "weather", 1, 100), new Fake("system.cpu", "system", 2, 120), new Fake("spotify.now", "spotify", 3, 80),
                            new Fake("x.one", "x", 4, 60), new BarFake("only.one", "only", 5, 30) };
    var n = new Host(cfg, true, ws, barMode) { AutoSchedule = false };
    n.Start(); n.AddTestBar(B, 1920, -1920);
    foreach (var w in n.Widgets.ToList()) if (!(w is HandleWidget)) n.UpdateNow(w);
    return n;
};
var strip = make(false);
Check(strip.Widgets.All(w => w.Id != "only.one"), "a widget made for the new bar is not in today's strip");
strip.MoveToBar(Sec(strip, "x"), strip.Bars[1], null);               // in today's strip the owner keeps "x" on the other screen
Func<object> stripX = () => cfg.Get("layout", "section:weather", "x");
object stripWas = stripX();

var h = make(true);
var bar = h.Bars[0]; var left = h.Bars[1];
SectionView a = Sec(h, "weather"), b = Sec(h, "system"), c = Sec(h, "spotify"), d = Sec(h, "x"), o = Sec(h, "only");
var onlyW = (Fake)o.Widgets[0];
Func<string, object> placeOf = plugin => cfg.Get("layout", "section:bar:" + plugin, "x");
Func<List<string>> noRoom = () =>      // the entries under the menu's "no room" heading for the main screen
{
    var l = h.LastMenu.Select(m => m.Label ?? "").ToList();
    int i = l.IndexOf("NO ROOM ON THE MAIN MONITOR FOR");
    return i < 0 ? new List<string>() : l.Skip(i + 1).TakeWhile(t => t != "").ToList();
};
Check(bar.H == Host.TileHeight && left.H == Host.TileHeight, "a tile is 40 high inside the 48 bar");
Check(a.Left == 8 && b.Left == 8 + a.Width + 8 && o.Left == b.Left + b.Width + 8, "starting order on the left: weather, system, then the rest");
Check(Math.Abs(c.Left + c.Width - (bar.W - 8)) < 0.01 && c.Anchor == Anchor.Right, "music starts at the right end");
Check(h.BarOf(d) == left && d.Left == 8, "a widget of today's starts on the screen it is on now");
Check(placeOf("weather") == null && Equals(stripX(), stripWas), "nothing is remembered until the owner puts a tile somewhere; the strip's places are untouched");
o.Press(o.Left + 5, onlyW); o.MoveTo(bar.W / 2); o.Release(false);
Check(o.Anchor == Anchor.Center && Math.Abs(o.Left + o.Width / 2 - bar.W / 2) < 1 && o.X.HasValue, "dropped in the middle: held in the centre, centred, and remembered");
Check(a.Left == 8 && b.Left == 8 + a.Width + 8 && placeOf("weather") == null, "the group it left stays as it was, with nothing remembered");
o.Press(o.Left + 5, onlyW); o.MoveTo(bar.W + 500); o.Release(false);
Check(o.Anchor == Anchor.Right && Math.Abs(o.Left + o.Width - (bar.W - 8)) < 0.01 && Math.Abs(c.Left + c.Width - (o.Left - 8)) < 0.01, "dropped at the right end: it takes the end, and music moves over");
Check(placeOf("spotify") != null && onlyW.Clicks == 0, "the tile it landed beside remembers its place too; a drag is never a click");
double was = o.Left, musicWas = c.Left, full = bar.W, tight = 8 + a.Width + 8 + b.Width + 8;
h.Relayout();
Check(Math.Abs(o.Left - was) < 0.01 && Math.Abs(c.Left - musicWas) < 0.01, "laid out again: nothing moves");
h.SetTestEdge(bar, Edge.Bottom, Host.TileHeight, tight);
Check(Shown(a) && Shown(b) && !Shown(c) && !Shown(o) && h.LeftOut(bar).Count == 2, "a bar with room for two: the last tiles are left out");
Check(NoOverlap(h) && a.Left >= 8 && b.Left + b.Width <= tight - 8 + 0.01, "…nothing overlaps, nothing runs off either end");
h.ShowMenu(a.Widgets[0]);
Check(noRoom().SequenceEqual(new[] { "Item spotify.now", "Item only.one" }), "…and the menu says which, and why");
h.CloseMenu(false);
h.ShowMenu(d.Widgets[0]);
Check(noRoom().Count == 2, "…from a tile on the other screen too");
h.CloseMenu(false);
h.SetTestEdge(bar, Edge.Bottom, Host.TileHeight, full);
h.ShowMenu(a.Widgets[0]);
Check(Shown(o) && Shown(c) && h.LeftOut(bar).Count == 0 && Math.Abs(o.Left - was) < 0.01 && noRoom().Count == 0, "room again: each is back where it was, and the menu says nothing");
h.CloseMenu(false);
h.MoveToBar(d, bar, null);                                            // the menu's "Move to main monitor"
Check(h.BarOf(d) == bar && d.Monitor == null, "moved to the main screen in the new bar");
var h2 = make(true);
Check(h2.BarOf(Sec(h2, "x")) == h2.Bars[0] && Sec(make(false), "x").Monitor == B, "…it is still there after a restart, and today's strip still has it on the other screen");
int ix = h.Sections.IndexOf(d);
h.HandleMouse(HookAction.LeftDown, ix, (int)d.Left + 10, 1050);
h.HandleMouse(HookAction.Move, ix, (int)d.Left + 40, 1050);
h.HandleMouse(HookAction.Move, ix, -1000, 1050);                      // the pointer is on the other screen now
Check(d.Dragging && h.BarOf(d) == left, "dragged onto the other screen: the tile is on that bar right away");
h.HandleMouse(HookAction.LeftUp, ix, -1000, 1050);
Check(h.BarOf(d) == left && d.Anchor == Anchor.Center && d.X.HasValue && NoOverlap(h), "…and let go in its middle: it lives there now, held in the centre");
var layout = new Dictionary<string, object> { { "section:bar:weather", new Dictionary<string, object> { { "x", 8.0 }, { "anchor", "right" }, { "monitor", B } } } };
var cleaned = (Dictionary<string, object>)Config.WithoutPlaces(layout)["section:bar:weather"];
Check(!cleaned.ContainsKey("x") && !cleaned.ContainsKey("monitor"), "a layout copied for another PC loses the bar's places and screens (the existing rule, unchanged)");
cfg.Set("layout", "section:bar:weather", "anchor", "right");          // all such a copy leaves behind
h.Relayout();
Check(a.Anchor == Anchor.Left && a.Left == 8, "an anchor without a place means nothing: the tile is at its starting place");
h.ResetLayout();
Check(o.Anchor == Anchor.Left && c.Anchor == Anchor.Right && !o.X.HasValue && h.BarOf(d) == left && NoOverlap(h), "Reset layout: every tile back at its starting place and screen");
Check(Equals(stripX(), stripWas) && Sec(make(false), "x").Monitor == B, "back to today's strip: everything where it was");
```

- [ ] **Step 2: Build, see it stop at the fourth constructor argument.**
- [ ] **Step 3: Write it.** `Host.cs` gets `partial`, the flag and one-line branches
      (`if (BarMode) { RelayoutBar(); return; }`); the bodies go in `src/Bar/HostBar.cs`.
- [ ] **Step 4: Run the check every task ends with.** The checks that existed before
      this task are unchanged and all pass.
- [ ] **Step 5: Commit** `Taskbar Widgets: the host can lay today's widgets out as tiles, with places of their own`

**Done when:** the self-test passes in all three number formats with no existing check
edited.

---

### Task 7: Glass windows, and the mouse on a tile

**After Task 0** (rows b1 and d).

**Files:**
- Create: `src/Bar/Glass.cs`
- Modify: `src/Bar/HostBar.cs`, `src/Host.cs` (`Start`, `OpenWindow`, `Follow`, `Tick`,
  `BeginHold`, `DragAcross`, `RemoveWidget`), `src/Windows.cs` (`SectionView.SetPos`
  tells the host in bar mode), `src/Program.cs` (`--bar-try`), `src/SelfTestBar.cs`
  (`TestBarMouse`), `src/SelfTest.cs` (`RunSnapshot`: `test-bar.png`)

**Interfaces:**
- Consumes: Task 6; `Native.Taskbar()` and `Native.SecondaryTaskbars()` (Task 1).
- Produces:

```csharp
public static class Glass
{
    public static byte TintAlpha = 0xB3;                          // row b1: 0x80, 0xB3 or 0xD9
    public static Func<bool> Transparency;                        // Windows' "Transparency effects" is on (EnableTransparency under …\Themes\Personalize; missing counts as on)
    public static uint Abgr(Color c);                             // pure: alpha, blue, green, red, high byte first
    public static Color Fill(bool transparency, Color tint);      // pure: #01000000 under glass; the tint, solid, without
    public static void Apply(IntPtr hwnd, bool on, Color tint);   // accent state 4 and flags 2 when on, state 0 when off
    public static void Round(IntPtr hwnd, int corners);           // DWMWA_WINDOW_CORNER_PREFERENCE (33): 2 soft, 3 squarer, 1 none
}
public class TileWindow : QuietWindow
{
    public TileWindow(Host host, SectionView section);
    public void MoveTo(RECT bar, double scale, double left, double width);   // physical pixels; never activates, never changes the z-order
}
// Host
public void PlaceTile(SectionView s);      // bar mode, real windows only: its window is on its bar, where SetPos put it, and shows exactly while the section does
```

Rules:

- A tile window's content is a `Border` around `section.Root`: fill `Glass.Fill(…)` (under
  glass `#01000000`, so every pixel takes the mouse), a 1 px edge of white at 10 %, and a
  corner radius of 8 or 4 to match Windows' rounding. The tint is the colour of
  `Lumen.Surface1` with `Glass.TintAlpha`. Corners: 2, or 3 when
  `Config.GetStr("settings", "bar", "corners") == "square"`.
- With Windows' "Transparency effects" off, `Apply` is not used and the fill is the tint
  colour, solid (the design: "they are that colour, solid"); the strip of Task 8
  likewise. The setting is read when the program starts.
- Without real windows (the self-test) sections stay in the bar's `Canvas` as today.
  With real windows each section's `Root` lives in its `TileWindow`, and `Canvas.Left` on
  it is still the one place its position is kept (`SetPos`, `Left`).
- **The strip window** (`OpenWindow` in bar mode): a `QuietWindow` over the bar's
  rectangle, topmost, owned by nothing, click-through as today's strip is, corners not
  rounded, always shown at full opacity, glass off and fully see-through until Task 8
  turns it on. It owns the bar's tile windows, pop-ups and menus.
- **Order on screen.** A tile window is owned by the strip window of the bar its tile is
  on, so it is always above the strip. `PlaceTile` sets that owner again whenever the
  tile's bar has changed (a drag across, a move from the menu, a screen that went).
  `MoveTo` never changes the z-order, so a menu or pop-up shown later stays above the
  tiles. A tile window that is first shown while a menu or pop-up is open is put below
  that window.
- **Shown or not.** `PlaceTile` shows a tile's window exactly while its section's `Root`
  is visible and its bar is not hidden, and hides it otherwise: a section with nothing to
  show, one left out for lack of room, or a bar that stepped aside leaves no empty glass
  square behind. `Relayout` in bar mode ends by calling it for every section.
  `RemoveWidget` closes the window of a section that goes away. A tile window shows and
  hides at a stroke: whether a glass window can fade is not known, and Task 0 tries a
  fade for the strip only.
- The tile window turns WPF's mouse events into the existing
  `HandleMouse(HookAction, index, x, y)` with `Native.GetCursorPos`: left down (and it
  captures the mouse), move while pressed, left up, right up as `RightClick`. Losing the
  capture while pressed calls the section's `Release(true)`. The pointer coming and going
  calls `SetHover`.
- **If row d says no:** tiles are click-through as today's strip is, `MouseHook` runs in
  bar mode too and hit areas are published as today. Wherever today's code asks "is the
  taskbar under the pointer" (`Native.IsTaskbarAt` in the hook, in `IsOverSection` and in
  `UpdateHover`), bar mode asks "is no window of ours under it, a bar's strip window
  aside". A click-through tile is never the window found at a point; a strip that is on
  is, and it must not stop the clicks on its own tiles.
- `Start` in bar mode, with real windows: no `MouseHook`.
- `Follow` in bar mode, in place of today's body. With no `bar.Tray` right now it changes
  nothing. Otherwise it sets for its bar:
  - `Mon`: the rectangle of the monitor that holds `bar.Tray` (known while the taskbar is
    hidden); `Scale` as today;
  - `Rect`: the bottom `BarHeight × Scale` pixels of `Mon`; in a `--bar-try` copy, the
    same height directly above `bar.Tray`'s own rectangle;
  - `HaveRect = true`, `Edge = Edge.Bottom`, `TopDocked = false`, `TrayLeft`, `AppStart`
    and `AppEnd` 0, `W = Rect.Width / Scale`, `H = TileHeight`, `Tiles = true`;
  - `Hidden = bar.Fullscreen` (false until Task 8's check sets it);
  - when `Rect` changed: the strip window moves to it, then `Relayout`. With row a
    "auto-hide" and a run that took over: `Takeover.HoldSpace` for the strip window.
  It never raises anything and never looks at the taskbar's visibility.
- `BeginHold` in bar mode remembers the app in front and never touches a taskbar window.
- `Tick` in bar mode publishes no hit areas, does not poll the pointer for the hover mark,
  watches no hook and skips today's full-screen check (Task 8 gives the bar its own).
  Everything it does for pop-ups and menus stays.
- `DragAcross` in bar mode does not re-parent the tile's `Root`: the tile's window moves
  to the other bar through `PlaceTile`.
- `--bar-try`: bar mode directly above Windows' taskbar. It changes nothing about Windows
  or the installed copy and stays with whatever started it, so it can be ended by its
  process id. It skips moving out of a process group, going back from a broken update,
  the single-instance check, the take-over and the guard, the update check, and the three
  start-up fixers (`Startup.MigrateLegacy`, `Startup.FixPath`, `StartMenu.Ensure`);
  `Program.Restart` passes `--bar-try` on; Settings shows no "New bar" switch in it
  (Task 11).

- [ ] **Step 1: Write the check**

```csharp
Group("bar mode: the mouse on a tile");
var tint = Color.FromArgb(0xB3, 0x16, 0x18, 0x19);
Check(Glass.Abgr(tint) == 0xB3191816, "the tint as Windows wants it: alpha, blue, green, red");
Check(Glass.Fill(true, tint) == Color.FromArgb(1, 0, 0, 0) && Glass.Fill(false, tint) == Color.FromArgb(255, 0x16, 0x18, 0x19), "under glass a tile's own fill is all but clear; with Windows' transparency off it is the tint, solid");
var one = new Fake("a.one", "a", 1, 100); var two = new Fake("b.one", "b", 2, 100);
var h = NewBarHost(one, two); h.UpdateNow(one); h.UpdateNow(two);
var sa = Sec(h, "a");
int ia = h.Sections.IndexOf(sa);
h.HandleMouse(HookAction.LeftDown, ia, 20, 1050); h.HandleMouse(HookAction.LeftUp, ia, 20, 1050);
Check(one.Clicks == 1, "press and let go on a tile: a click");
h.HandleMouse(HookAction.RightClick, ia, 20, 1050);
Check(h.MenuOpen && h.LastMenu[0].Label == "ITEM A.ONE", "right-click: its menu");
h.CloseMenu(true);
sa.Press(20, one); sa.MoveTo(900); sa.Release(true);
Check(one.Clicks == 1 && !sa.Pressed && sa.X.HasValue && NoOverlap(h), "a press whose release never came: dropped where it was, never a click");
```

- [ ] **Step 2: Build, see it stop at `Glass`.**
- [ ] **Step 3: Write `Glass`, `TileWindow`, the bar-mode branches and `--bar-try`.**
- [ ] **Step 4: Add `test-bar.png` to `--snapshot`:** a 1000 by 48 picture of a headless
      bar host with a left, a centre and a right tile over `Lumen.Surface1`.
- [ ] **Step 5: Look.** Run `TaskbarWidgets.new.exe --bar-try` from the repo folder,
      capture the 60 px above Windows' taskbar on each screen into the session's scratch
      folder (never the repo), and go through the visual-layout skill's list line by
      line: every tile's edge and corners, nothing clipped in a 40 px tile, equal gaps,
      the hover mark, a pop-up and a menu opening above their tile and not covered by
      it, and no empty glass square where a tile has nothing to show. Drag a tile with
      the real mouse if the owner is there to do it; otherwise say it was not tried. End
      the copy by its process id.
- [ ] **Step 6: Run the check every task ends with.**
- [ ] **Step 7: Commit** `Taskbar Widgets: each tile is a small glass window of its own that takes the mouse itself`

**Done when:** the self-test passes, and the look in Step 5 found nothing, or what it
found is fixed or written into `KNOWN-ISSUES.md`.

---

### Task 8: The strip, stepping aside, and things that change under the bar

**After Task 0** (rows b2 and b3).

**Files:**
- Modify: `src/Bar/BarRules.cs` (`Touches`), `src/Native.cs` (`IsAppWindow`,
  `AppWindows`), `src/Bar/HostBar.cs`, `src/Host.cs` (`Bar.StripOn`; `RefreshBars`,
  `Tick`, `Follow`), `src/SelfTestBar.cs` (`TestBarStrip`)

**Interfaces:**
- Produces:

```csharp
// BarRules
public static bool Touches(RECT window, RECT bar);   // window.Bottom >= bar.Top - 1 && window.Top < bar.Top
// Native
public static bool IsAppWindow(IntPtr hwnd);         // the taskbar's own rule, see below
public static List<IntPtr> AppWindows();             // every top-level window that passes it
// Host
public Func<List<KeyValuePair<RECT, string>>> AppWindowRects;   // each app window's rectangle and its monitor's device name; the self-test swaps it
public void CheckStrips();                           // every 5th tick
public void SetTestCovered(Bar b, bool covered);     // test hook: what the full-screen check found for this bar
// Host.Bar
public bool StripOn;
```

Rules:

- `IsAppWindow`: visible, not minimized, not cloaked, not a tool window, no owner unless
  it has the app-window style, not one of ours, and not the desktop or a taskbar (classes
  `Progman`, `WorkerW`, `Shell_TrayWnd`, `Shell_SecondaryTrayWnd`). Step 2's apps list
  will use the same function.
- A window counts for the bar whose `Device` is its monitor's name
  (`Native.MonitorDevice`). The main bar has one too: `RefreshBars` keeps it. Without
  real windows it is null, and so is what the check passes for a window on the main
  screen. A window on a screen without a bar counts for none. The strip of a bar is on
  while any of its windows `Touches` the bar's rectangle, and off otherwise.
- Turning a strip on is its glass going on; its tiles are its owned windows and stay
  above it. Row b2 "clear tiles": the tiles of that bar switch their own glass off while
  its strip is on. Row b3 "fades": the tint's alpha goes from 1 to `Glass.TintAlpha` in
  12 steps over 200 ms, and back when it goes off; "just appears": no steps.
- While a strip is on, a click on the glass between tiles goes nowhere: the strip window
  is not click-through then and has a `#01000000` fill, so the click never lands on the
  desktop under it. A press there closes an open pop-up or menu, as a click anywhere else
  does. While the strip is off it has neither the fill nor the mouse.
- Stepping aside, every 10th tick: skipped while a pop-up or menu is open, as today, but
  not while Windows' taskbar auto-hides (with row a "auto-hide" it always does).
  `Native.FullscreenOver(bar.Tray, above, bar.Mon, out what)`, where `above` is the bar's
  rectangle moved up by its own height. In the bar's own rectangle the answer would
  always be no: one sample that lands on a window of ours means "not covered", and our
  tiles are there. Above it they are not, and a full-screen window is. Covered: `bar.Fullscreen` and with it `bar.Hidden` become true, a press in
  progress is let go, the bar's widgets get `OnBarShownChanged(false)` as `Follow` does
  it today, and its strip and, through `PlaceTile`, its tile windows are hidden. Back
  when it is no longer covered.
- `RefreshBars` in bar mode:
  - it never makes a taskbar window the owner of anything (an owned window dies with its
    owner, and the taskbar is hidden);
  - while the shell has no taskbar window at all (it is restarting), every bar stays as
    it is;
  - the main bar goes with the shell's main taskbar window, as today; every other bar is
    matched to a taskbar window by its screen (`Device`), not by the window: a new window
    on a screen that has a bar becomes that bar's `Tray`;
  - a screen's bar is dropped only when no taskbar window was on its screen on two checks
    in a row; a taskbar window on a screen without a bar gets a new bar;
  - a dropped bar is taken off the list first, then comes `Relayout` (its tiles are on the
    main bar now, and `PlaceTile` gives their windows that bar's strip window as owner),
    and only then is its strip window closed: an owned window dies with its owner.
  The 100 ms check of Task 3 hides a new shell's windows by itself. With row a
  "auto-hide" and a run that took over: `Takeover.HoldSpace` again for every bar when
  the main taskbar window changes, and `Takeover.ReleaseSpace` for a bar that is dropped.

- [ ] **Step 1: Write the check**

```csharp
Group("bar mode: the strip, and stepping aside");
RECT barR = Rc(0, 1032, 1920, 1080);
Check(BarRules.Touches(Rc(-8, -8, 1928, 1040), barR), "a full-size window reaches the bar");
Check(BarRules.Touches(Rc(0, 0, 960, 1032), barR) && BarRules.Touches(Rc(0, 0, 960, 1031), barR), "a snapped window touches it (a pixel short still counts)");
Check(!BarRules.Touches(Rc(100, 100, 900, 700), barR), "a window floating above it does not");
Check(!BarRules.Touches(Rc(0, 1040, 300, 1080), barR), "something wholly inside the bar's own space does not");
string B = "\\\\.\\DISPLAY2";
var f = new Fake("a.one", "a", 1, 100);
var h = NewBarHost(f); h.UpdateNow(f);
var left = h.AddTestBar(B, 1920, -1920);
RECT m = h.Bars[0].Rect, l = left.Rect;
Func<RECT, string, List<KeyValuePair<RECT, string>>> one = (r, dev) => new List<KeyValuePair<RECT, string>> { new KeyValuePair<RECT, string>(r, dev) };
h.AppWindowRects = () => one(Rc(m.Left - 8, -8, m.Right + 8, m.Top + 8), h.Bars[0].Device);
h.CheckStrips();
Check(h.Bars[0].StripOn && !left.StripOn, "a full-size window on the main screen: the strip fills in there, not on the other screen");
h.AppWindowRects = () => one(Rc(l.Left - 8, -8, l.Right + 8, l.Top + 8), B);
h.CheckStrips();
Check(!h.Bars[0].StripOn && left.StripOn, "a full-size window on the other screen spills 8 px across the edge: only its own screen's strip is on");
h.AppWindowRects = () => one(Rc(l.Left - 8, -8, l.Right + 8, l.Top + 8), "\\\\.\\DISPLAY7");
h.CheckStrips();
Check(!h.Bars[0].StripOn && !left.StripOn, "a window on a screen that has no bar lights nothing");
h.AppWindowRects = () => new List<KeyValuePair<RECT, string>>();
h.CheckStrips();
Check(!h.Bars[0].StripOn && !left.StripOn, "no window touches a bar: both strips are off");
f.ShownCalls.Clear();
h.SetTestCovered(h.Bars[0], true);
Check(f.ShownCalls.SequenceEqual(new[] { false }) && h.Bars[0].Hidden, "a full-screen window: that screen's bar steps aside and its widgets stop");
h.SetTestCovered(h.Bars[0], false);
Check(f.ShownCalls.SequenceEqual(new[] { false, true }) && !h.Bars[0].Hidden, "…and comes back after it");
```

- [ ] **Step 2: Build, see it stop at `Touches`.**
- [ ] **Step 3: Write it.**
- [ ] **Step 4: Look**, with `--bar-try` as in Task 7: make a window of your own
      full-size on each screen and see the strip come and go there only; play a video
      full-screen and see the tiles go and return. Say what was not tried.
- [ ] **Step 5: Run the check every task ends with.**
- [ ] **Step 6: Commit** `Taskbar Widgets: a glass strip fills in behind the tiles when a window reaches the bar, and the bar steps aside for full-screen`

**Done when:** the self-test passes and Step 4 was seen, or what could not be seen is
handed to Task 12.

---

### Task 9: A tile on every screen

After Task 6.

**Files:**
- Create: `src/Bar/PerScreen.cs`
- Modify: `src/Bar/HostBar.cs` (`SyncCopies`, `CanLeaveScreen`, the order of tiles),
  `src/Host.cs` (`IsItemEnabled`, `SetEnabled`, `BuildMenu`, `MoveToBar`,
  `DropOnOtherBar`, `DragAcross`, `ResetLayout`), `src/Settings.cs` (`PluginName`,
  `BuildWidgets`), `src/SelfTestBar.cs` (`TestPerScreen`; `FakeCopy`)

**Interfaces:**
- Produces:

```csharp
public abstract class PerScreenWidget : Widget
{
    protected PerScreenWidget(string kind, int copy);
    public readonly string Kind; public readonly int Copy;     // Id and Plugin are both Kind + "#" + Copy
    public override bool BarOnly { get { return true; } }
}
public class PerScreenKind { public string Kind; public Func<int, PerScreenWidget> Make; public bool MainOnly; }
public static class PerScreen
{
    public static readonly List<PerScreenKind> Kinds = new List<PerScreenKind>();
    public static int[] Assign(IList<string> screens, IList<string> names, out string[] newNames);   // pure
    public static string KindOf(string pluginOrId);            // "clock#2" gives "clock"; no '#' gives the text itself
}
// Host
public void SyncCopies();                      // real runs: at start and whenever the bars change; the self-test calls it itself
public bool CanLeaveScreen(SectionView s);     // false for a per-screen tile
```

`Assign` is the design's rule, word for word. `screens` holds one name per bar, the main
one first and written as `null`. `names[i]` is the screen that copy `i + 1` names (`null`
for the main one). (1) A copy keeps the screen it names, if that screen is there and no
lower-numbered copy has it. (2) Every screen still without a copy takes a copy left over
from (1), lowest number first. (3) A new copy is made only when none is left over. (4) A
copy still left over is kept and not shown. The result is the copy number for each
screen; `newNames` holds every copy's screen afterwards, new copies included.

Rules in the host:

- The number of copies of a kind is `Config.GetNum("layout", kind, "copies")`. A copy's
  screen is its section's `monitor` value. `SyncCopies` runs `Assign` per kind, writes
  what changed, makes a widget for each copy that has a screen (`AddWidget`, then one
  `UpdateNow` so it shows at once) and takes away the widgets of copies that have none
  (`RemoveWidget`); their entries stay. In real runs `RefreshBars` calls it after a bar
  was added or taken off the list, before its `Relayout`.
- A `MainOnly` kind is assigned over the main screen alone.
- On or off of a per-screen tile is `Config.GetBool("layout", kind, "enabled", true)`:
  `IsItemEnabled` and `SetEnabled` use the kind in place of the widget's id, `SetEnabled`
  tells every copy's widget, and its rule that the last tile cannot be switched off
  counts a kind once.
- `AddWidget` puts a section made later at the end of `Sections`. So from this task on,
  `Relayout` in bar mode and Settings → Widgets take the sections by the `Order` of their
  first widget, then by their place in `Sections`. For today's widgets that is the order
  they already have.
- The menu's "SHOW ON TASKBAR" list and Settings → Widgets show one line per kind (the
  lowest-numbered copy there is). `PluginName` is given the kind.
- `CanLeaveScreen` is false for a per-screen tile. The menu offers such a tile no "Move
  to"; `MoveToBar`, `DropOnOtherBar` and `DragAcross` do nothing for it; `ResetLayout`
  keeps its `monitor`. Its `TileAsk` has `Keep = true`.

- [ ] **Step 1: Write the check**

`FakeCopy` is a `PerScreenWidget` with the `Fake`'s fixed-width view and the title
"Item tk".

```csharp
Group("a tile on every screen: which copy goes where");
string B = "\\\\.\\DISPLAY2", C = "\\\\.\\DISPLAY3"; string[] nn;
Func<string[], string[], string> run = (screens, names) => string.Join(",", PerScreen.Assign(screens, names, out nn)) + " | " + string.Join(",", nn.Select(n => n ?? "main"));
Check(run(new string[] { null }, new string[0]) == "1 | main", "one screen, nothing yet: the first copy, on the main screen");
Check(run(new string[] { null, B }, new string[0]) == "1,2 | main," + B, "two screens: a copy each");
Check(run(new string[] { null, B }, new string[] { null, null }) == "1,2 | main," + B, "a layout from another PC (no screens named): the second copy takes the other screen");
Check(run(new string[] { null }, new string[] { null, B }) == "1 | main," + B, "its screen is gone: the copy is kept, and still names it");
Check(run(new string[] { null, B }, new string[] { null, B }) == "1,2 | main," + B, "…so it is back in place when the screen returns");
Check(run(new string[] { null, C }, new string[] { null, B }) == "1,2 | main," + C, "the screen comes back under another name, or the main display changed: the left-over copy takes it");
Check(run(new string[] { null, B }, new string[] { null, B, B }) == "1,2 | main," + B + "," + B, "two copies name one screen: the lower number has it, the other waits");
Check(run(new string[] { null, B, C }, new string[] { null, B }) == "1,2,3 | main," + B + "," + C, "a third screen: a new copy only now");
Check(PerScreen.KindOf("clock#2") == "clock" && PerScreen.KindOf("weather") == "weather", "the kind of a copy");

Group("a tile on every screen: in the host");
var kinds = PerScreen.Kinds.ToList();                                  // the real kinds stay out of this check
PerScreen.Kinds.Clear();
PerScreen.Kinds.Add(new PerScreenKind { Kind = "tk", Make = n => new FakeCopy("tk", n, 50) });
try
{
    var once = new Fake("a.one", "a", 1, 100);
    var h = NewBarHost(once); h.UpdateNow(once); h.SyncCopies();
    Check(h.Sections.Count(s => s.Plugin.StartsWith("tk#")) == 1 && h.BarOf(Sec(h, "tk#1")) == h.Bars[0] && Shown(Sec(h, "tk#1")), "one screen: one copy, on it, showing");
    var left = h.AddTestBar(B, 1920, -1920); h.SyncCopies();
    Check(h.BarOf(Sec(h, "tk#2")) == left && h.Config.GetNum("layout", "tk", "copies") == 2, "a second screen gets a copy of its own");
    Func<Widget, List<string>> menuOf = w => { h.ShowMenu(w); return h.LastMenu.Select(m => m.Label ?? "").ToList(); };
    var c2 = Sec(h, "tk#2");
    Check(!menuOf(c2.Widgets[0]).Any(t => t.StartsWith("Move to")) && menuOf(once).Any(t => t.StartsWith("Move to")), "a copy cannot be sent to another screen; a tile that exists once can");
    Check(menuOf(once).Count(t => t == "Item tk") == 1, "the menu's list names it once");
    h.CloseMenu(false);
    h.MoveToBar(c2, h.Bars[0], null);
    Check(!h.CanLeaveScreen(c2) && h.CanLeaveScreen(Sec(h, "a")) && h.BarOf(c2) == left, "…nor by any other way of moving a tile");
    int i2 = h.Sections.IndexOf(c2);
    h.HandleMouse(HookAction.LeftDown, i2, -1920 + (int)c2.Left + 10, 1050);
    h.HandleMouse(HookAction.Move, i2, -1920 + (int)c2.Left + 40, 1050);
    h.HandleMouse(HookAction.Move, i2, 500, 1050);                    // the pointer is on the main screen now
    Check(c2.Dragging && h.BarOf(c2) == left, "dragged onto the other screen: the copy stays on its own bar");
    h.HandleMouse(HookAction.LeftUp, i2, 500, 1050);
    Check(h.BarOf(c2) == left && c2.Anchor == Anchor.Right && c2.Left + c2.Width <= left.W - 8 + 0.01, "…and is dropped at the end of it");
    double keep = c2.Left;
    h.MoveToBar(Sec(h, "a"), left, null);
    h.Bars.Remove(left); h.SyncCopies(); h.Relayout();
    Check(h.Sections.All(s => s.Plugin != "tk#2") && h.Config.GetNum("layout", "section:bar:tk#2", "x") != null, "its screen goes away: the copy is not shown, its place is kept");
    Check(h.BarOf(Sec(h, "a")) == h.Bars[0] && Shown(Sec(h, "a")), "…and a tile that exists once shows on the main screen until its own is back");
    left = h.AddTestBar(B, 1920, -1920); h.SyncCopies();
    Check(Math.Abs(Sec(h, "tk#2").Left - keep) < 0.01 && h.BarOf(Sec(h, "a")) == left, "the screen comes back: both are where they were left");
    h.SetTestEdge(left, Edge.Bottom, Host.TileHeight, 30);
    Check(Shown(Sec(h, "tk#2")) && !Shown(Sec(h, "a")) && h.LeftOut(left).Count == 1, "a bar with no room at all: the per-screen tile stays, the other is left out");
    h.SetTestEdge(left, Edge.Bottom, Host.TileHeight, 1920);
    h.SetEnabled(Sec(h, "tk#1").Widgets[0], false);
    Check(!Shown(Sec(h, "tk#1")) && !Shown(Sec(h, "tk#2")), "switched off once: off on every screen");
    h.SetEnabled(Sec(h, "tk#1").Widgets[0], true);
    h.ResetLayout();
    Check(h.BarOf(Sec(h, "tk#2")) == left && h.BarOf(Sec(h, "tk#1")) == h.Bars[0], "Reset layout: each copy stays on its own screen");
}
finally { PerScreen.Kinds.Clear(); PerScreen.Kinds.AddRange(kinds); }
```

- [ ] **Step 2: Build, see it stop at `PerScreen`.**
- [ ] **Step 3: Write it.**
- [ ] **Step 4: Run the check every task ends with.**
- [ ] **Step 5: Commit** `Taskbar Widgets: a tile can have a copy on every screen, each with its own place and one switch for all`

**Done when:** the self-test passes in all three number formats.

---

### Task 10: Start, Clock, Quick settings, Show desktop

**After Task 0** (row c).

**Files:**
- Create: `src/Bar/WinPanels.cs`, `src/Widgets/BarTiles.cs`
- Modify: `src/Bar/PerScreen.cs` (the two kinds), `src/Settings.cs` (`PluginName`:
  "quick" is "Quick settings", "desktop" is "Show desktop"), `src/SelfTestBar.cs`
  (`TestBarTiles`; `TextOf`), `src/SelfTest.cs` (`RunSnapshot`: the four tiles)

**Interfaces:**
- Consumes: `PerScreenWidget`, `PerScreen.Kinds` (Task 9); `Bar.Tray`; `Host.BarOf`,
  `Host.SectionOf`.
- Produces:

```csharp
public static class WinPanels
{
    public static Action<byte[]> Press;        // presses the keys in order and lets go in reverse; the self-test records them
    public static Action<IntPtr, int, IntPtr> Post;   // PostMessage(window, WM_SYSCOMMAND, wParam); only for row c "by the message"
    public static Func<bool> ModifierHeld;     // Ctrl, Shift or Alt is down right now
    public static void Start(Host.Bar bar);    // row c
    public static void NotificationCentre();   // Win+N
    public static void QuickSettings();        // Win+A
    public static void ShowDesktop();          // Win+D
}
public class StartTile : PerScreenWidget       // new StartTile(int copy); kind "start", title "Start", Order -40
public class ClockTile : PerScreenWidget       // new ClockTile(int copy); kind "clock", title "Clock", Order -30: the time over the date, right-aligned
public class QuickTile : Widget                // id "quick.status", plugin "quick", title "Quick settings", Order -20
public class DesktopTile : Widget              // id "desktop.show", plugin "desktop", title "Show desktop", Order -10
```

Rules:

- The four `Order` values put these tiles first in Settings → Widgets and make them the
  last to be left out of a full bar.
- A section is as wide as its views plus `ItemPadding` on both sides of each, plus 2.
  `StartTile`: the Windows mark in a view 20 wide with the usual padding of 9, so the
  tile is 40 wide, a square. `DesktopTile`: a view 10 wide with `ItemPadding` 0, a sliver
  12 wide.
- `StartTile`'s click is `WinPanels.Start` with the bar it is on
  (`Host.BarOf(Host.SectionOf(this))`).
- `ClockTile` shows `Now().ToString("t")` over `Now().ToString("d")` in the PC's own
  format, checks every second and redraws only when the text changes. `ClockTile.Now` is
  a `Func<DateTime>` the self-test swaps. Its click is `NotificationCentre`.
- `QuickTile` shows a connected or not-connected mark from `QuickTile.Online`
  (`NetworkInterface.GetIsNetworkAvailable`) and, when `QuickTile.Battery` (a
  `Func<int?>` over `GetSystemPowerStatus`; null on a PC without a battery) gives a
  number, that number with a percent sign. Its click is `QuickSettings`.
- `DesktopTile`'s click is `ShowDesktop`. `QuickTile` and `DesktopTile` are `BarOnly`.
- A click while `ModifierHeld()` does nothing: with Ctrl, Shift or Alt down the keys
  would mean something else.
- Row c. "By the key": `Start` presses the Windows key. "By the message": `Start` posts
  `WM_SYSCOMMAND` (0x0112) with `SC_TASKLIST` (0xF130) to `bar.Tray`. "Main screen
  only": the kind "start" is registered with `MainOnly = true` and `Start` presses the
  Windows key.
- `PerScreen.Kinds` gets "start" and "clock" in a static constructor of `PerScreen`.
- The marks are drawn with `Lumen.Icon` in `Lumen.Ink`; text with `Theme.Text`, as the
  other widgets on the strip do.

- [ ] **Step 1: Write the check**

```csharp
Group("the new tiles");
var keys = new List<string>();
WinPanels.Press = k => keys.Add(string.Join("+", k.Select(v => v.ToString("X2", CultureInfo.InvariantCulture))));
WinPanels.ModifierHeld = () => false;
var clock = new ClockTile(1); var quick = new QuickTile(); var desk = new DesktopTile(); var start = new StartTile(1);
var h = NewBarHost(clock, quick, desk, start);
clock.OnClick(); quick.OnClick(); desk.OnClick();
Check(keys.SequenceEqual(new[] { "5B+4E", "5B+41", "5B+44" }), "the clock opens the notification centre (Win+N), quick settings Win+A, show desktop Win+D");
keys.Clear(); WinPanels.ModifierHeld = () => true; clock.OnClick(); desk.OnClick(); start.OnClick();
Check(keys.Count == 0, "with Ctrl, Shift or Alt held, a click presses nothing");
WinPanels.ModifierHeld = () => false;
var when = new DateTime(2026, 3, 9, 14, 5, 0);
ClockTile.Now = () => when;
clock.Update(); clock.Refresh();
Check(TextOf(clock.View).Contains(when.ToString("t")) && TextOf(clock.View).Contains(when.ToString("d")), "the clock shows the time and the date the way this PC writes them (" + when.ToString("t") + ", " + when.ToString("d") + ")");
QuickTile.Online = () => true; QuickTile.Battery = () => null;
quick.Update(); quick.Refresh();
Check(!TextOf(quick.View).Contains("%"), "a PC without a battery: no level");
QuickTile.Battery = () => 80; quick.Update(); quick.Refresh();
Check(TextOf(quick.View).Contains("80") && TextOf(quick.View).Contains("%"), "a battery: its level");
foreach (var w in new Widget[] { clock, quick, desk, start }) h.UpdateNow(w);
SectionView sd = Sec(h, "desktop"), sc = Sec(h, "clock#1"), sq = Sec(h, "quick"), ss = Sec(h, "start#1");
Check(sd.Width == 12 && ss.Width == 40, "show desktop is a sliver 12 wide; Start is a square, 40 wide");
Check(Math.Abs(sd.Left + sd.Width - (h.Bars[0].W - 8)) < 0.01 && sc.Left < sd.Left && sq.Left < sc.Left && Math.Abs(ss.Left + ss.Width / 2 - h.Bars[0].W / 2) < 1,
      "starting order: Start in the centre; quick settings, the clock, then show desktop at the right end");
Check(clock.BarOnly && quick.BarOnly && desk.BarOnly && start.BarOnly, "none of them is made for today's strip");
Check(PerScreen.Kinds.Any(k => k.Kind == "start") && PerScreen.Kinds.Any(k => k.Kind == "clock"), "Start and the clock are the two kinds every screen gets");
```

For row c, one more check: with "by the key" or "main screen only", `start.OnClick()`
records `"5B"`; with "by the message", `WinPanels.Post` (swapped the same way) records
the window `h.Bars[0].Tray`, 0x0112 and 0xF130, and `keys` stays empty. With "main screen
only", also `PerScreen.Kinds.First(k => k.Kind == "start").MainOnly`.

- [ ] **Step 2: Build, see it stop at `WinPanels`.**
- [ ] **Step 3: Write the tiles and `WinPanels`** for the answer in row c. Put the real
      functions back at the end of the check, in a `finally`.
- [ ] **Step 4: Add the four tiles to `--snapshot`** (`test-item-start.png`,
      `test-item-clock.png`, `test-item-quick.png` with a battery, `test-item-desktop.png`)
      and look at them with the visual-layout skill's list.
- [ ] **Step 5: Look**, with `--bar-try`: the starting order on both screens, and each
      tile's click opening Windows' own panel.
- [ ] **Step 6: Run the check every task ends with.**
- [ ] **Step 7: Commit** `Taskbar Widgets: Start, clock, quick settings and show desktop as tiles that open Windows' own panels`

**Done when:** the self-test passes in all three number formats and the pictures were
looked at line by line.

---

### Task 11: Turning it on

Needs Tasks 2 to 10. From here the bar can really take the taskbar's place, so nothing
in this task is tried on the real taskbar by Claude: that is Task 12, with the owner.

**Files:**
- Modify: `src/Program.cs`, `src/Host.cs` (`Shutdown`, `BuildMenu`; `BarWhyNot`,
  `TookOver`), `src/Settings.cs` (`SettingsView.BuildGeneral`; three seams),
  `src/SelfTestBar.cs` (`TestBarSettings`)

**Interfaces:**
- Consumes: `BarRules.AtStart`, `BarSwitch`, `Takeover`, `Guard`, the fourth constructor
  argument of `Host`.
- Produces:

```csharp
// Host
public string BarWhyNot;      // the bar turned itself off before this start: why, in a few words; null otherwise
public bool TookOver;         // this run hid Windows' taskbar (not set by --bar-try)
public void RoundTiles();     // the corner setting changed: round every tile window again
// SettingsView (next to StartupIsOn and StartupToggle; the self-test swaps them)
public static Action RestartApp = Program.Restart;
public static Func<bool> ForeignFirst = Native.TaskbarIsForeign;
public static Func<bool> BarSupported = () => BarSwitch.Supported;
```

`Program.Main`, in this order:

1. `--guard` (Task 4), before everything.
2. `--restore`, right after `Log.Init`: `BarSwitch.Set(false)`, `Takeover.GiveBack(true)`,
   return 0. It never starts a host and never waits for the single-instance check. A
   running copy notices within 100 ms (Task 3) and restarts as today's strip.
3. Self-test, snapshot, setup, moving out of a process group, going back from a broken
   update, the single-instance check: as today (`--bar-try` skips what Task 7 lists).
4. After the single-instance check and before the host is made. Two kinds of copy skip
   this step, read no notice in step 5 and never call `Takeover.End()`: a `--bar-try`
   copy, and one started with `--no-detach`. The second stays inside the process group of
   the app that started it, where it and its guard could be ended together, so it only
   ever runs today's strip.

```
switch (BarRules.AtStart(BarSwitch.IsOn, BarSwitch.Supported, Takeover.WeHidIt, Native.TaskbarIsForeign()))
  Strip:              nothing
  GiveBackThenStrip:  Takeover.GiveBack(false)
  RefuseForeign:      TurnOff("another taskbar program is running")
  TakeOver:           if (Guard.WaitForOld() && Guard.Start(this process's id)) barMode = true;
                      else TurnOff("the helper that brings Windows' taskbar back could not be started")

TurnOff(why):         Takeover.GiveBack(false); BarSwitch.Set(false); BarSwitch.LeaveNotice(why)
```

   So whenever the bar does not come up, what an earlier run hid is given back.
5. `string notice = BarSwitch.TakeNotice()` (left just now, or by the copy that stopped a
   second ago); `host = new Host(config, false, null, barMode || tryBar)`;
   `host.BarWhyNot = notice`; `host.Start()`; and when `notice` is not null,
   `host.OpenSettings(null)`: Settings opens on General, where the reason stands.
6. Only when `barMode`, after `host.Start()` so the tiles are up first:
   `host.TookOver = true`; "Start with Windows" is switched on if it is off (only for a
   file named `TaskbarWidgets.exe`, as `Startup.FixPath` does it); then
   `Takeover.Begin(reason => …)`. Its callback is posted to the UI thread, never waited
   for, and writes the reason to the log; for any reason but "the new bar was switched
   off" it also does
   `BarSwitch.Set(false)` and `BarSwitch.LeaveNotice(reason)`; then `Program.Restart`.

`Program.Restart` does nothing when a restart is already under way (turning the switch
off in Settings and the 100 ms check can both ask for one).

Every way out gives the taskbar back before anything else:

- `Host.Shutdown` calls `Takeover.End()` first when `TookOver`. `Program.Quit`,
  `Program.Restart` and an update all go through it.
- The `catch` around start-up and the handler for a fatal unhandled exception each call
  `Takeover.End()`: a start that failed gives back what an earlier run left hidden. The
  guard covers what these cannot.
- A bar start that throws must not fail the same way at every sign-in, with Settings
  inside a program that never came up. So when `barMode` was set, the `catch` around
  start-up also does `BarSwitch.Set(false)` and
  `BarSwitch.LeaveNotice("it could not start")`, and, unless `Updater.GoBack` has just
  started the version before (it answers true then), starts the program's own file once
  more with `--restarted` before it returns. That copy comes up as today's strip, with
  the reason in Settings. A strip start that throws ends as today, so this cannot go
  round twice.
- Signing out or shutting down gives nothing back: a sign-out that someone cancels would
  leave Windows' taskbar and ours both up. Nothing needs it either. The next sign-in
  starts Windows' shell afresh, and the program, which starts with Windows while the bar
  is on, takes over again and finds its note.

"Start with Windows" while `TookOver`. The menu entry takes its state and its action from
`SettingsView.StartupIsOn` and `SettingsView.StartupToggle`, as Settings does (today it
calls `Startup` directly): it shows checked and does nothing. The row in Settings shows
on, with the note "Stays on while the new bar is on.", and does nothing but rebuild
(`UiToggle.Click` flips the switch's own look before the handler runs, so a click that is
refused must rebuild the page).

Settings → General, a card under "Start with Windows", only when `BarSupported()`
(`Program` makes that false in a `--bar-try` copy):

- `ToggleRow("New bar", "Taskbar Widgets takes the place of Windows' taskbar on this PC. Turning it off brings Windows' taskbar back.", BarSwitch.IsOn, …, "toggle:newbar")`
- `ToggleRow("Squarer corners", null, …, "toggle:barcorners")`, which sets or clears
  `Config.Set("settings", "bar", "corners", "square")`, saves soon and calls
  `host.RoundTiles()`.
- When `host.BarWhyNot` is set: a note, "The new bar turned itself off: " + `BarWhyNot`
  + ".".
- Turning it on: if `ForeignFirst()`, `Rebuild()` and then
  `Say("Another taskbar program is running. Close it first, then turn the new bar on.", true)`,
  and stop. If `BarSwitch.Set(true)` fails, `Rebuild()` and then
  `Say("The new bar could not be turned on: this PC's folder for it cannot be written.", true)`,
  and stop. Else `RestartApp()`.
- Turning it off: `BarSwitch.Set(false)`, `RestartApp()`.

- [ ] **Step 1: Write the check**

```csharp
Group("Settings: the new bar's switch");
int restarts = 0; bool foreign = false, supported = true;
SettingsView.RestartApp = () => restarts++; SettingsView.ForeignFirst = () => foreign; SettingsView.BarSupported = () => supported;
var h = NewHost(new Fake("a.one", "a", 1, 100));
var v = new SettingsView(h);
Func<UiToggle> sw = () => ByTag<UiToggle>(v.Root, "toggle:newbar");
Func<string, bool> says = text => FindAll<TextBlock>(v.Root).Any(t => (RunText(t) ?? "").Contains(text));
Check(sw() != null && !sw().On, "General has 'New bar', off");
foreign = true; sw().Click();
Check(!BarSwitch.IsOn && restarts == 0 && !sw().On && v.StatusText.Contains("Another taskbar program"), "another taskbar program is running: it stays off, shows off, and says why");
foreign = false; sw().Click();
Check(BarSwitch.IsOn && restarts == 1, "turned on: the switch is on and the program restarts once");
v.Rebuild(); sw().Click();
Check(!BarSwitch.IsOn && restarts == 2, "turned off: off, and a restart");
h.BarWhyNot = "another taskbar program is running"; v.Rebuild();
Check(!sw().On && says("The new bar turned itself off: another taskbar program is running."), "after the bar turned itself off: Settings says why");
ByTag<UiToggle>(v.Root, "toggle:barcorners").Click();
Check(h.Config.GetStr("settings", "bar", "corners") == "square", "squarer corners are remembered");
supported = false; v.Rebuild();
Check(sw() == null, "not Windows 11, or a try-out copy: no switch at all");
bool startup = false;
SettingsView.StartupIsOn = () => startup; SettingsView.StartupToggle = () => startup = !startup;
var bh = NewBarHost(new Fake("a.one", "a", 1, 100)); bh.TookOver = true;
bh.ShowMenu(bh.Widgets.First());
Check(bh.LastMenu.Any(m => m.Label == "Start with Windows" && m.Checked == true), "the bar is up: 'Start with Windows' shows on in the menu, whatever the PC says");
bh.CloseMenu(false);   // not picked here: a mistake in the menu could change this PC's real start-up entry
var bv = new SettingsView(bh);
ByTag<UiToggle>(bv.Root, "toggle:startup").Click();
Check(!startup && ByTag<UiToggle>(bv.Root, "toggle:startup").On, "…and in Settings, where it cannot be switched off while the bar is on");
```

- [ ] **Step 2: Build, see it stop at `RestartApp`.**
- [ ] **Step 3: Write it.** Put the real functions back at the end of the check, in a
      `finally`.
- [ ] **Step 4: Run the check every task ends with.**
- [ ] **Step 5: Read `Program.Main` once more against the list above,** line by line:
      nothing is hidden before the guard runs; every way out ends in `Takeover.End()`;
      every start where the bar does not come up gives back; a bar start that throws
      switches the bar off. Then give `src/Program.cs`, `src/Bar/Takeover.cs` and this
      task's text to a `reviewer` agent with one question: name a way the program can
      end, or fail to start, that leaves Windows' taskbar hidden, or that tries the bar
      again at every sign-in although it cannot start. Check each thing it names in the
      code before acting on it.
- [ ] **Step 6: Commit** `Taskbar Widgets: one switch in Settings turns the new bar on, and every way out gives Windows' taskbar back`

**Done when:** the self-test passes in all three number formats, and the reviewer's list
is empty or every point on it is fixed or shown wrong.

---

### Task 12: Tried on the owner's PC, and written down

- [ ] **Step 1: Ask the owner** whether to install this build on their PC. On a yes:
      `install.ps1 -Yes`. The switch is off, so nothing looks different yet.
- [ ] **Step 2: With the owner at the PC, in this order.** Before the first one, tell
      them the ways out: the switch in Settings; `TaskbarWidgets.exe --restore` (Win+R
      takes it, with the program's full path, which Claude gives them); or ending
      `TaskbarWidgets.exe` in Task Manager (Ctrl+Shift+Esc), after which the guard brings
      the taskbar back.
  1. Settings → General → "New bar" on. Windows' taskbar goes; tiles are on both
     screens; the clock is on both, and Start on both unless row c said main screen only.
     Then, from the owner's own terminal (not Claude's shell): `newbar.on` is in
     `%LOCALAPPDATA%\Taskbar Widgets`, and a `TaskbarWidgetsGuard` process is running. If
     the file is not there, this copy keeps its files where only the app that started it
     can see them, and `--restore` typed elsewhere could not switch it off: turn the bar
     off in Settings, have the owner start the program from the Start menu, and begin
     again.
  2. Drag a tile to the left, the middle and the right on each screen. Nudge one a
     little: its neighbours make room and nothing jumps. Drag one of today's widgets to
     the other screen and back. Try to drag a clock to the other screen: it stays.
  3. Open a pop-up and a right-click menu from a tile on each screen.
  4. Make a window full-size on each screen: the strip fills in there only.
  5. Play a video full-screen, or start a game, on each screen: the bar steps aside and
     comes back.
  6. Menu → Restart: every tile, and each screen's copies, are where they were left.
  7. Task Manager → end `TaskbarWidgets.exe`: Windows' taskbar is back within a few
     seconds. Start the program again from the Start menu: the bar is back.
  8. Task Manager → restart "Windows Explorer" once: the bar is back by itself, with one
     Start and one clock on each screen.
  9. Switch both screens to one other scaling in Windows' display settings, look at the
     bar, switch back.
  10. Switch the second screen off and on in Windows' display settings: its Start and
      clock go and come back where they were.
  11. Turn Windows' "Transparency effects" off, then Menu → Restart: tiles and strip are
      solid. Turn it on again and restart.
  12. Settings → General → "New bar" off: Windows' taskbar is as it was, with its tray.
- [ ] **Step 3: Write down what happened.** Anything in 9, 10 or 11 the owner would
      rather not do goes into `KNOWN-ISSUES.md` as not tested. So do these, which Step 1
      of the design leaves as they are: with the bar on there is no apps list and no tray
      yet, so for now it is something to try and turn off again; the guard is started
      once, so if something ends it, a later force-close leaves the taskbar hidden until
      `--restore`; a bar that is running but frozen keeps the taskbar hidden until the
      program is ended; and another program's always-on-top window can cover the tiles.
      Only if row a says "auto-hide": after a power cut, an update that goes back to the
      build from before the bar never reads the note, and Windows' taskbar stays on
      auto-hide until that is switched off in Windows' Settings.
- [ ] **Step 4: `CLAUDE.md`** gets a short section on the new bar: where its code is
      (`src/Bar/`), the per-PC folder and what is in it, the guard's name, `--restore`
      and `--bar-try`, and the rule that no automatic test uses the real class names.
- [ ] **Step 5: The design:** anything that turned out different from what it says is
      corrected there, and "Not tested yet" loses what Step 1 has now tested.
- [ ] **Step 6: Run the check every task ends with, then commit**
      `Taskbar Widgets: what the new bar's first step did on a real taskbar, and what it does not do yet`
- [ ] **Step 7:** The owner's vault note for this project and its `updated:` date.

**Done when:** every line of the design's "Step 1 … Done when" has been seen by the
owner or is in `KNOWN-ISSUES.md` as not tested, and the self-test passes in all three
number formats.

---

## Later steps

Each gets its own plan when the step before it has landed and been tried.

- **Step 2, apps:** the Apps tile on every screen, on top of Task 9's copies and Task 8's
  `IsAppWindow`.
- **Step 3, tray:** the stand-in, the Tray tile and "Peek", from rows f, g and h. It also
  has to deal with `Native.IsTaskbarWindow`, which still goes by class name alone, and
  with our own stand-in being first in line (`FirstIsForeign` must not call it foreign).
  Since the bar is meant for all-day use from here on, this step also adds a watch that
  gives the taskbar back when the bar itself stops answering, and looks after the guard.
- **Step 4, previews and the extras:** live previews, the music tint, the in-use light,
  the timer.
- **Step 5, for friends:** wording, the notes, the other PC, and a release when the owner
  says "release".
