# The new bar: design

Written 2026-12-28; changed 2026-12-29, when the owner chose an apps list and a clock on
every screen. Status: **the owner said yes to this design on 2026-12-29.** The build plan
for steps 0 and 1 is `docs/superpowers/plans/2026-12-29-new-bar-steps-0-and-1.md`.

The picture that goes with this text is `docs/new-bar/first-drawing.png`. It shows one
screen. Two parts of it have changed since: the preview card (see "Live previews"), and the
network symbol, which moves out of the tray into a Quick settings tile of its own.

## What it is and why

Today Taskbar Widgets is a see-through strip on top of Windows' taskbar. The widgets can be
dragged anywhere, so they can end up in front of the app icons, and the look is only as
finished as the taskbar underneath.

The owner wants the widgets to *be* the taskbar: Taskbar Widgets takes over the taskbar's
place, and everything on it is a widget that can be moved: the apps, the clock, the tray icons
and today's widgets. Each widget group is a "smooth square" of frosted glass. Same widgets and
functions as today, but finished.

## Goals

1. One switch turns the new bar on. It hides Windows' taskbar and takes its place on every
   screen that has one. Turning it off, quitting, a crash, an update or an install gives
   Windows' taskbar back exactly as it was.
2. Every tile can be dragged anywhere along its bar. A tile that exists once can also be
   dragged onto another screen's bar. Tiles never overlap.
3. The look: tiles of frosted glass with small rounded corners, floating on their own while
   the desktop shows; a strip of glass fills in behind them when a window reaches the bar.
4. Today's widgets, pop-ups, Settings, profiles, updates and saving keep working unchanged.
5. New tiles so the bar can replace the taskbar: Start button, apps, tray icons, clock,
   quick settings, show desktop. Every screen has its own apps list and clock, as Windows'
   taskbar has (the owner's pick, 2026-12-29).
6. Taken from the bar the owner tried for ideas: an app's icon lights up when it wants
   attention, middle-click an app, drag to reorder apps, live window previews, the music tile
   takes its colour from the album art, a light when the mic or camera is in use, a timer,
   stepping aside for full-screen games.

## Not in this design

- Windows keeps its own Start menu, search, Alt+Tab, clipboard history, quick settings and
  notification centre. Our tiles only open them.
- Rings for an AI plan's limits (the owner does not want them).
- A bar on the top or the sides, or a bar that hides itself. It sits on the bottom edge and is
  always there (the owner's pick).
- Windows' jump lists (the list of recent files when you right-click an app), progress bars
  and badges on app icons, and dropping a file onto an app icon. A right-click on an app
  gives a short menu of our own.
- Touch and tablet use; keyboard access to the bar (today's strip has none either).
- Windows 10. The glass and the rounded corners need Windows 11, so the switch is not shown
  on anything older.
- Screens with different scaling side by side (say a laptop at 150 % beside a monitor at
  100 %). Today's strip has the same limit (known issue 1). All screens at one scaling is
  the supported case; only 100 % has been tested.
- "Liquid glass" that bends what is behind it. Windows gives apps frosted glass only.
- An apps list that shows only the windows on its own screen. Windows has a setting for
  that; the bar lists every app on every screen, which is what the owner's Windows does.
- Taking Start, the apps list or the clock off one screen while keeping it on another.

## What would make it a failure

- Windows' taskbar does not come back. This must hold when the app is force-closed, crashes
  while starting, is replaced on disk by an update, or the PC loses power.
- Friends or the owner's other PC get the new bar without asking for it.
- An app's icon is lost from Windows' own tray, or a click on a tray icon does the wrong
  thing. (An icon that is missing only from our tile is a lesser fault with a way out: see
  "Peek at Windows' taskbar".)
- The settings file is damaged or widget positions are lost. The code that saves and merges
  settings is the riskiest in the app and is not to be changed for this.
- The bar makes the PC feel slower, or stalls other apps.

## What was tested on the owner's PC

Windows 11 build 26300, two screens, both at 100 % scaling, an animated wallpaper running.
All tests were throwaway programs; none of that code is in the repo.

**Taking over the taskbar (2026-12-27).** Switching Windows' taskbar to auto-hide and then
hiding its windows freed its space on both screens within half a second, and undoing both put
everything back exactly. Windows showed a taskbar window again 10 times in 20 seconds; a check
every 100 ms hid it each time. Registering our own strip as a docked bar (48 px, bottom edge,
one per screen) made windows stop above it. With the taskbar hidden, the Windows key, Win+A
and Win+N still opened Windows' own panels, and those panels sit right above a 48 px bar.

**Glass (2026-12-27).** Frosted glass works on windows that never take focus, with Windows'
own rounded corners in two sizes (about 8 px and about 4 px), once Windows' "Transparency
effects" setting is on. With the setting off Windows shows a solid colour instead, by itself.
Moving a glass tile costs the same as moving a plain one. The call that turns the glass on is
not an official Windows feature.

**Live previews (2026-12-28).** A window of ours can show a live miniature of another window
(Windows' own thumbnail feature) without taking focus. Registering one takes about a
millisecond. Limits:

- The miniature is drawn over everything of ours inside its rectangle.
- Only Windows' own corner rounding of the whole window clips it. A rounded panel of ours
  does not.
- If the window being shown moves to another screen while the miniature exists, the miniature
  goes blank or shows a displaced piece. Making it again cures it every time.
- A window that is already on the other screen when the miniature is made shows right and
  stays live (tried with test windows of our own).

**Tray icons (2026-12-28).** A hidden stand-in window with the taskbar's class name, made
topmost, became the window apps find when they look for the taskbar, and stayed that for 13
seconds without Windows taking the place back. Findings:

- The messages apps send it were decoded exactly (layout in "Facts for the builder").
- Passing every message on to Windows' real taskbar, unchanged, and giving Windows' answer
  back, kept Windows' own tray working. A question that needs Windows to write an answer into
  shared memory (where is the taskbar?) came back right through the stand-in.
- After one "the taskbar was created" broadcast, 9 programs registered 10 icons again, with
  their pictures, nearly all within 40 ms. Windows' own volume and microphone icons came this
  way too. The network icon and the clock did not.
- About half the programs removed their icon and added it again; the others only added, and
  Windows said no because it already had the icon. One retried five times before removing
  and adding. One program re-made its icon twice.
- Clicks sent in the newer of the two formats reached a test icon correctly.
- The owner's running widgets attached themselves to the stand-in, because today's code takes
  the first taskbar window it finds. They moved back when the stand-in stepped behind Windows'
  taskbar window. Nothing was lost, but see "Safety rules".

**What Windows shows on a second screen (2026-12-29).** Read from the owner's running
taskbar, nothing changed. The second screen's taskbar has a Start button, the pinned apps,
the open windows and a clock, and no tray icons. It lists every app, not only that screen's:
of seven apps whose windows were all on the main screen, six were matched by name to an
app marked as running on the second screen's taskbar.

**Not tested yet**, and the step that tests each:

- Step 0: everything above running together, with tiles on both screens; the pointer on
  the bottom edge while the taskbar is hidden; glass over the moving wallpaper and a glass
  strip behind glass tiles; Windows' real Start menu (only its search panel was seen);
  where Windows opens Start, the notification centre and quick settings when the tile that
  was clicked is on the second screen (only keys were tried, and the panels opened on the
  main screen); clicking a real app's tray icon, where its menu opens, and the older click
  format; showing Windows' taskbar for a few seconds and hiding it again ("Peek") while
  everything else runs; an app that shows progress on its taskbar icon while the stand-in
  is first.
- Step 1: a full-screen game or video; a scaling other than 100 %; Windows' shell
  restarting while the bar is on; a screen switched off and on while the bar is on.
- Step 2: reading the apps pinned to Windows' taskbar; an app asking for attention.
- Step 3: apps that ignore the broadcast; the question apps ask about where their icon is
  (it never arrived during the test); an app that runs as administrator; an app's
  notification balloon.
- Step 4: previews of minimized windows and of windows that forbid being captured; many
  previews at once; a window dragged to the other screen by hand; a card on one screen
  showing a real app's window that is on the other (it worked with test windows of our
  own); reading which app uses the mic or camera; reading a colour from the album art.
- Step 5: the owner's other PC, and so another Windows build.

## Approaches

### How to build it

1. **A second mode inside today's app (chosen).** A switch, off by default. The widgets,
   pop-ups, Settings, profiles, updater and self-test are reused. Only the part that places
   things on the taskbar is new. Today's strip stays the default until the new bar has proved
   itself, and stays available afterwards.
2. A new app from scratch. Cleanest code, but it rebuilds settings, saving, updates and every
   widget's hosting, and leaves two apps to keep in step. The risk is in exactly the parts
   that already work.
3. Building on someone else's shell code. The bar the owner tried is GPL-3.0, so nothing of it
   may be copied. A C# library for replacement shells exists (ManagedShell, Apache-2.0), but
   this app is compiled by the C# 5 compiler that ships with Windows, with no packages, and
   the library would not compile there. We learn from how these behave and write our own
   small pieces. If any code is ever ported from the library, it needs attribution.

The owner said a ground-up rebuild would be fine; approach 1 gets the same result with less
to break. This is Claude's call.

### What a tile is made of

1. **One small window per tile, plus one strip window per screen (chosen).** Windows gives
   each window its own frosted glass and rounded corners, and a solid fallback, for free.
   Dragging a tile is moving a window, which was measured as cheap.
2. One wide window per screen that draws the tiles itself. Windows' glass fills a whole
   window, so the gaps between tiles would be glass too, and rounded tiles would need our own
   blur of a moving wallpaper, which is not possible to do well.

### How one kind of tile gets onto every screen

Today every widget exists once: it builds its picture once and belongs to one tile, and
that tile has one remembered place on one screen.

1. **One copy of the widget per screen, sharing what they show (chosen).** "My widgets"
   already works this way: several widgets of one kind side by side, each a tile of its own
   with its own place, added and removed while the program runs. Start, Apps and Clock get
   one copy per screen. The list of windows, the pins and their order are kept once, and
   every copy draws from them. Each copy's place is one more ordinary entry in the settings
   file, so the code that saves and merges settings is not touched.
2. One widget drawn on several screens. Every widget, and the code that places, drags and
   saves tiles, assumes one picture in one place. All of it would have to change.
3. A picture of the main screen's tile repeated on the other screens. A copy could not
   have a width or place of its own, and clicks, hover and previews would have to be
   mapped back.

### How tray icons reach us

1. **Stand in front, pass everything on, and keep our own copy (chosen; the passing-on is
   what was tested).** Windows' real tray stays correct the whole time, so if our bar stops
   for any reason nothing needs repairing.
2. Stand in front and answer alone, without telling Windows (what the library above does).
   Windows' tray goes stale while the bar runs and has to be rebuilt by a second broadcast
   when the bar stops, which cannot happen if the bar crashed.

## The design

### What the owner sees

- **Every screen** that Windows gives a taskbar has a bar, with its own Start button, apps
  list and clock. The other tiles exist once and sit where the owner puts them.
- **Desktop showing:** the tiles float on the wallpaper, each a frosted square. Between the
  tiles the desktop shows and can be clicked.
- **A window reaches the bar** (it is full-size or snapped, so its bottom edge touches the
  bar): a strip of glass the width of the screen fades in behind the tiles, so no desktop
  peeks through. It fades out when no window on that screen touches the bar. Each screen
  decides for itself.
- **A full-screen game or video:** the bar on that screen steps aside, as today's strip does.
- Windows that are made full-size stop above the bar. The bar is 48 px high at 100 %
  scaling, because Windows opens its own panels right above that height.

### Tiles and moving them

- A tile is what today's code calls a section: one widget or a group of widgets. Today's
  grey divider lines go away; the gaps between tiles do that job.
- Each tile is held by its nearest anchor: the left edge, the centre or the right edge of
  its screen. A tile held left grows to the right and one held right grows to the left. The
  tiles held in the centre are centred together, as one row in their order: Start and the
  apps list stay side by side, and the pair stays centred while the list changes width. The
  anchor is picked from where the tile is dropped (left third, middle, right third). This
  keeps the clock at the right end and the apps centred.
- Tiles never overlap: a growing tile pushes its neighbours, as today.
- The new bar keeps its own remembered places, separate from today's strip, so switching
  back and forth loses nothing. Places are per PC and per screen, as today.
- Right-click menus, Settings and pop-ups stay as they are, with three changes for the
  tiles that every screen has: the menu's list of widgets names each of them once, "Move
  to" another screen is not offered on them, and "Reset layout" puts each copy back on its
  own screen. The ⋯ handle shows as today: when nothing else is on any bar, and while an
  update waits.

**On every screen, or once.** Start, the apps list and the clock are on every screen. The
owner chose an apps list and a clock on every screen, as Windows has; Start goes with the
apps list as Claude's call. Each screen's copy has its own place and is moved along its own
bar. It cannot be dragged to another screen, which has its own already. Every other tile
exists once, exactly like today's widgets: the tray, quick settings, show desktop, the
timer, the in-use light and all of today's widgets. The owner puts each on the screen they
like.

**Which screens have a bar.** Every screen that Windows gives a taskbar, as with today's
strip: Windows' own setting for showing the taskbar on all displays still decides. The bar
is there even when no tile is left on that screen. It then holds its space empty, and the
strip still fills in under a window. Such a bar has nothing to click; the menu is reached
from a tile on another screen.

**When a bar is full.** Each screen fits its own tiles. The apps list is the one that gives
way: it shows as many icons as fit and puts the rest behind a "more" button, down to three
icons. Start, the apps list and the clock, and the tray on the screen that holds it, are
placed first and are never pushed off. If the other tiles still do not fit, the last ones
are left out and the right-click menu of any tile says which and why, in place of today's
behaviour of running off the right edge.

### New tiles

| Tile | Where | Shows | Click |
|---|---|---|---|
| **Start** | Every screen | The Windows mark | Opens Windows' own Start menu |
| **Apps** | Every screen | Pinned apps and open windows, one icon per app; a mark under open ones; the icon lights up when the app wants attention | Left: switch to it, or minimize it if it is in front. Middle: a new window. Right: a short menu (new window, pin or unpin, close). Hover: live previews. Drag: reorder |
| **Tray** | Once | The icons apps put in Windows' tray | Passed to the app, which reacts as it does today |
| **Clock** | Every screen | Time and date | Opens Windows' notification centre and calendar |
| **Quick settings** | Once | Whether the network is connected and, on a PC with a battery, its level | Opens Windows' quick settings (Wi-Fi, sound, brightness) |
| **Show desktop** | Once | A thin sliver at the far right | Shows the desktop; again brings the windows back |
| **Timer** | Once | A countdown | Set, pause, reset in its pop-up |
| **In-use light** | Once | Lit while the mic or camera is in use | Says which app is using it |

Where Windows opens its Start menu and its panels when the tile that was clicked is on
another screen is not known yet (step 0). If Windows cannot be made to open Start on the
screen that was clicked, the Start tile is shown on the main screen only and stays there.
A clock on another screen always shows the time; its click opens the panel wherever
Windows puts it.

The music tile takes its glass tint from the album art. Windows' volume icon arrives as a
tray icon; it has no click of its own to pass on, so clicking it opens Windows' quick
settings. Windows' network icon does not arrive at all, which is why the Quick settings
tile shows the network itself. The owner already chose to leave quick settings to Windows
and only open them from the bar.

### Apps

- The list is the windows Windows' own taskbar would show, grouped by app. The rule for which
  windows count was checked against the real taskbar on the owner's PC.
- Pins start as a copy of the apps pinned to Windows' taskbar, as far as those can be read
  (not tested), and are ours from then on. They are kept per PC, in a file of their own
  beside the settings file, not inside it.
- An app with several windows: a left click shows its preview cards to pick from. Until
  step 4 exists, it shows a plain Lumen list of the window titles.
- Every screen's list shows the same apps: the pins and every open window, whichever
  screen the window is on. This is what Windows does on the owner's PC today. A click
  switches to the window on whatever screen it is.
- Pins, their order, the open marks and the attention lights are kept once. Reordering on
  one screen reorders the list on all of them.
- Known limit: Win+1, Win+2 and so on still follow Windows' own hidden pin order.

### Live previews

Hovering an app for a moment shows a card per open window: a title row (icon, window title,
close button) with the live miniature under it. Clicking a card switches to that window.
The cards open on the screen whose list was pointed at, whichever screen the windows are on.

Changed from the first drawing, because of the test:

- The card is an ordinary flat Lumen panel whose corners are rounded by Windows, in the same
  corner size as the tiles. The miniature fills the card below the title row, edge to edge.
- Nothing is drawn on top of the miniature.
- The miniature is made when the card opens and removed when it closes. If the window
  changes screen while the card is open, the miniature is made again.

### Tray

- A hidden stand-in window sits first in line. It lives on a thread of its own that does
  nothing else, so an app waiting for an answer is never held up by our drawing.
- Every message is passed on to Windows unchanged, with a time limit so a busy Windows
  shell cannot hang us (the test used 3 seconds). Icon messages are also copied into our own
  list, which the Tray tile draws.
- Apps that show progress or a badge on their taskbar icon look up a second window through
  a property on the taskbar window ("TaskbandHWND"). The stand-in carries the same property,
  pointing at Windows' own, so those apps keep talking to Windows. This is known from
  reading only, and another replacement's notes say such apps crashed at start until it
  dealt with this, so step 0 tries it before anything is built.
- What the app is told: yes to an add (a known icon is updated instead); for anything else,
  yes if we hold the icon or Windows said yes. An app is never told no about something that
  worked. This is new: in the test Windows' answer was passed back as it came, and the
  programs that were told no retried or re-made their icon.
- A removal followed at once by an add is the same icon: it keeps its place on the tile.
- At start the bar sends the one broadcast that makes apps register again. An app that
  ignores it shows up the first time it changes its icon, once a message carries its
  picture.
- Clicks go to the app in the format that icon asked for (two formats exist). Hover shows
  the icon's text in a Lumen tooltip.
- When an app asks where its icon is, we answer with its place on our bar.
- All icons show at first. Each can be moved into a "more" pop-up.

**Peek at Windows' taskbar.** The bar's menu has a command that shows Windows' own taskbar
for a few seconds, on top of ours, then hides it again. It is the way out for anything our
bar does not do: an app that never registered its icon with us (the icon is still in
Windows' tray), a list of recent files, a progress bar. Whether such a missing icon can be
found more directly is not known; reading Windows' tray from outside is not planned. How
the peek is done follows from step 0 (a taskbar in auto-hide mode may only stay up while
the pointer is on it).

### Taking over and giving back

- Turning the bar on: record the taskbar's present state in a small file, hide Windows'
  taskbar on every screen, hold the bar's space, put up the stand-in, show the tiles.
- A check every 100 ms hides the taskbar again whenever Windows shows it.
- **The guard:** a second small process, started from its own copy of the program under a
  different file name. It waits for the main program to end, and if the taskbar has not been
  given back by then, it gives it back. Its own copy and name matter: `build.cmd` closes the
  program by name, an update closes every copy started from the program's file, and both
  replace that file. Neither may take the guard with it.
- `TaskbarWidgets.exe --restore` gives the taskbar back from the command line.
- Turning the bar on also turns on "Start with Windows", and that stays on while the bar is
  on: a bar that takes the taskbar's place has to be there after sign-in.
- The one case nothing of ours can catch is a power cut while the bar is on, on a PC where
  our program then never starts again. If hiding alone is enough (step 0), a restart of the
  PC undoes everything by itself. If the taskbar must be switched to auto-hide, it would be
  left in Windows' own auto-hide mode, which Windows' Settings can switch back.
- At every start: if the file says we hid the taskbar and the new bar is off, give it back.
- The file is written once, when it does not exist yet, and deleted only after the taskbar
  has been given back. A start that finds the file never records again: what it would
  record is our own hidden taskbar, and giving that "back" would leave it hidden.
- If the first taskbar window belongs to another program (another replacement is running),
  the bar refuses to turn on and says why. The taskbar's state is never recorded then.
- If Windows' shell restarts: hide again, hold the space again, put the stand-in back, ask
  for the icons again.
- Screens added, removed or changed: bars follow the screens, as today's strip follows
  taskbars. A screen that appears gets its own Start, apps list and clock. One that goes
  away takes its copies with it, and their places are remembered for when it comes back. A
  tile that exists once and sat on the screen that went shows on the main screen until its
  own is back, as today.

### Glass and looks

- Tiles and strip: frosted glass tinted with Lumen's darkest surface colour, dark enough
  that text stays readable over a bright wallpaper. With Windows' transparency setting off,
  they are that colour, solid.
- Corners: Windows' two sizes. The softer one (about 8 px) is the default; the squarer one
  (about 4 px) is a setting.
- Pop-ups, menus, Settings and tooltips stay flat Lumen. Lumen's own rules forbid glass, and
  this keeps them. Data keeps its colours, as today.
- Fades take about 200 ms; nothing moves unless the owner did something or a window did.

### Settings

- Settings → General gets "New bar" (off by default), with the corner size beside it. The
  switch is per PC. Friends and the other PC see no change until it is turned on there.
- New tiles appear in Settings → Widgets like any other widget and can be turned off.
  Start, Apps and Clock are listed once each; their switch covers every screen.

### Safety rules

- Looking for Windows' taskbar always means the window that belongs to Windows' shell,
  never just the first one with that class name. Today's code does the latter (known issue
  17); with our own stand-in running it would find itself.
- The stand-in never touches Windows' taskbar window or its place in the stack. It only
  raises itself, and only above Windows' own taskbar window. If another program's taskbar
  window takes first place while the bar is on, the bar does not fight for it: it turns
  itself off, gives the taskbar back and says why.
- Before the stand-in is removed, it steps behind Windows' taskbar window and waits a few
  seconds, so programs that attached windows to it can move back.
- Broadcasts from other programs are not passed on (Windows receives them itself).
- No test ever makes a window with the real taskbar class name. Tests use another name
  through a parameter. A test window with the real name would capture the tray of the PC
  the test runs on.
- Tests click no real app's icon and send no broadcast.

## Steps

Each step ends with something the owner can try. A step is built in the source folder and
installed on the owner's PC only when the owner says so. The switch stays off by default
through all of them.

**Step 0: everything together, as a try-out.** A throwaway program, not product code, run
for a few minutes with the owner watching and a guard. It answers what is still open before
anything is built:

- hidden taskbar, held space, glass tiles, glass strip and stand-in at the same time, with
  tiles on both screens;
- whether only hiding the taskbar's windows, without switching it to auto-hide, is enough.
  Windows would then keep holding the space itself on every screen, and a restart of the
  PC would undo everything by itself. Every screen with a taskbar now has a bar, so this
  is the way to use if it works. If it does not, the tested way stays: auto-hide, and
  holding the space ourselves;
- "Peek": Windows' taskbar shown for a few seconds over ours and hidden again, with the
  hiding check and the stand-in running;
- tiles on the strip: glass on glass, or plain tiles on a glass strip;
- glass over the moving wallpaper; the pointer on the bottom edge;
- the real Start menu from our Start tile, and where Windows opens Start, the notification
  centre and quick settings when the tile that was clicked is on the second screen;
- a file copy in Windows' file manager, which shows progress on its taskbar icon, started
  while the stand-in is first;
- one real tray icon of the owner's choosing: left click, right click, where the menu
  opens, in both click formats if both exist among the owner's icons.

Done when: the owner has seen it and says go, and each point has an answer written into
this document.

**Step 1: the bar.** The switch, taking over and giving back with the guard, today's widgets
as glass tiles that can be moved anywhere, the strip, stepping aside, tiles that every
screen has its own copy of, and the Start, Clock, Quick settings and Show desktop tiles.
Done when: the owner can turn it on, see the clock on both screens (and Start on both,
unless step 0 found that Windows opens it on the main screen only), move tiles on both
screens, turn it off, and Windows' taskbar is as before; each screen's copies are where
the owner left them after the program is started again; force-closing the program gives
the taskbar back; after Windows' shell is restarted once from Task Manager the bar is back
by itself; the bar steps aside for a full-screen game or video and comes back after it;
the self-test passes in all three number formats. The owner is asked for two things that
take a minute each: to switch both screens to one other scaling, so a scaling other than
100 % is seen once, and to switch the second screen off and on in Windows' display
settings. Whichever they would rather not do is written into `KNOWN-ISSUES.md` as
untested.

**Step 2: apps.** The Apps tile with pins, open windows, attention, the three clicks and
reordering. Done when: every window Windows' taskbar would show is on the list on both
screens, switching works from either, and an order changed on one screen shows on the
other; the pins were copied from Windows' taskbar, or this document says why they could
not be read; and a window that asks for attention lights up its icon (tried with a test
window of our own).

**Step 3: tray.** The stand-in, the Tray tile and "Peek at Windows' taskbar". Done when:
the owner has compared our tile with Windows' own tray through the peek and every missing
icon is written down; clicks and menus work on the icons we show; and Windows' own tray is
correct after the bar is turned off.
From here the bar can be used all day.

**Step 4: previews and the extras.** Live previews, the music tint, the in-use light, the
timer. Done when: a preview shows for an open window, a minimized one, one on the other
screen and one dragged there while its card is open, and what a window that forbids capture
shows is written down; the music tile takes its colour from the art of a track that is
playing; the in-use light comes on while the mic is in use and names the app; the timer
counts down and can be paused and reset.

**Step 5: for friends.** Wording in Settings, the notes, and a release when the owner says
"release". Before that the bar is tried on the owner's other PC if it runs Windows 11; what
could not be tried there is written into `KNOWN-ISSUES.md`.

## Testing

- Pure rules get self-test checks: anchors and pushing, when the strip shows, decoding
  tray messages (built by the test itself, no real data), what an app is told, both click
  formats, grouping windows into apps, when the taskbar is given back, and which copy of a
  tile goes to which screen (a screen added, a screen gone, the main display changed,
  "Reset layout", places stripped for another PC).
- Windows that stand in for the taskbar or tray in tests use their own class names.
- Pictures of the new tiles are added to `--snapshot`.
- Each step lists what must be checked by hand on the owner's PC, because the real taskbar
  cannot be part of an automatic test.

## Facts for the builder

- Tray-icon message (`WM_COPYDATA`, `dwData` 1), 1484 bytes: signature `0x34753423` at 0,
  the `NIM_` message at 4, then the 956-byte icon data with 32-bit handles: size at 8, window
  at 12, id at 16, flags at 20, callback message at 24, icon at 28, hover text (128 UTF-16
  characters) at 32, version at 808, GUID at 944. The last 520 bytes were not decoded. Read
  back exactly for id, callback, flags, text and version; the icon handle is proven by
  pictures; the GUID offset was not checked against a known value.
- Taskbar question (`dwData` 0), 64 bytes, message number at 40. The number at 56 is the
  process that holds the shared-memory handle, which is the stand-in's own process, not the
  asker. Passing the message on unchanged works.
- The question apps ask about where their icon is (`dwData` 3) never arrived during the
  test. Its layout is known only from reading another project's code, not from this PC:
  four 32-bit numbers (a magic value, which question, the size, padding), then the window
  and the id as 32-bit numbers, then a GUID. How the answer is given back was not checked.
- Click, newer format (version 4): callback message with `wParam` = x and y of the pointer,
  `lParam` = event in the low half and the icon's id in the high half. Older format:
  `wParam` = id, `lParam` = event (not tested). Events sent in the test: left down, left up,
  `NIN_SELECT`, right down, right up, `WM_CONTEXTMENU`. Allow the app to take focus first.
- For the two icons that belong to Windows the version is unknown (their add was refused
  and no version message came).
- Glass: `SetWindowCompositionAttribute`, accent state 4, flags 2, a tint with alpha;
  corners through `DWMWA_WINDOW_CORNER_PREFERENCE` (2 or 3). The system-backdrop way stays
  flat on windows that never take focus.
- Hiding: `ABM_SETSTATE` with the auto-hide bit, then `SetWindowPos` with `SWP_HIDEWINDOW`
  on the main and every secondary taskbar window of the shell's process. Giving back: the
  state first, then `SWP_SHOWWINDOW`. Space: `ABM_NEW`, `ABM_QUERYPOS`, `ABM_SETPOS`;
  `ABM_REMOVE` to let go.
- Previews: `DwmRegisterThumbnail` and `DwmUpdateThumbnailProperties`.
- The stand-in as tested: a hidden top-level window of class `Shell_TrayWnd`, extended style
  topmost and tool window, style pop-up, at the real taskbar's rectangle, with a hidden
  child of class `TrayNotifyWnd` at the real one's rectangle; made topmost once. Messages
  were passed on with `SendMessageTimeout` (abort if hung, 3 s). The broadcast is
  `SendNotifyMessage(HWND_BROADCAST, RegisterWindowMessage("TaskbarCreated"), 0, 0)`.
- Which windows Windows' taskbar shows, checked against the real one on the owner's PC:
  visible, not cloaked, no owner unless it has the app-window style, and not a tool window.
  Crisp app icons come from `IShellItemImageFactory` on `shell:AppsFolder\<app id>` or on
  the program's path; this works from C# 5.
- Today's code that assumes a taskbar window. In `src/Host.cs`: `Start`, `OpenWindow` (the
  strip's owner), `RefreshBars`, `Follow`, `IsOverSection`, `UpdateHover`, `BeginHold` and
  `EndHold`, through `Native.Taskbar()` and `Native.IsTaskbarAt`. In `src/MouseHook.cs`:
  the click hook acts on a press only when the taskbar is the window under the pointer
  (`Native.IsTaskbarAt`), so with the taskbar hidden it would ignore every click.
  `Native.IsTaskbarWindow` has more callers, in `src/Native.cs` and in `Host.Tick`.
- `Host.Tick` skips its full-screen check whenever Windows' taskbar is set to auto-hide
  (`Native.TaskbarAutoHides`). The new bar sets exactly that when it uses the auto-hide
  way, and either way Windows' taskbar is hidden, so its stepping aside needs a check of
  its own.
- A widget today gets one call for a click, `Widget.OnClick()`, with no position, no
  middle or right button and no hover. The Apps and Tray tiles need all four.
- `Config.WithoutPlaces` (`src/Core.cs`) strips a layout's places when it is copied to
  another PC (a PC the file has not seen starts from a copy). It removes exactly `x`, `y`,
  `auto`, `autoy` and `monitor` from entries whose key starts with `section:`. The new
  bar's places must not travel either. Two ways: keep them in entries and under names this
  code already cleans, with anything else (the anchor) harmless once the place is gone; or
  add the new names to it, which is a change to the settings code and gets the review the
  project's rules ask for.
- Why a widget is in one place today: `Widget.View` builds its picture once and keeps it
  (`src/Widget.cs`); a tile is one `section:<Plugin>` entry with one place and one screen
  (`LayoutKey`, `X` and `Monitor` of `SectionView` in `src/Windows.cs`); `Host.BarOf`
  returns the one bar it is on; and the host makes one of each widget class
  (`Activator.CreateInstance` in `src/Host.cs`).
- The pattern for copies: a custom widget is a tile of its own because its `Plugin` is its
  own id (`src/Widgets/Custom.cs`), and the host adds and removes them while running
  (`SaveCustom`, `DeleteCustom`).
- A copy's key is numbered and never holds a screen's name, so no screen name travels to
  another PC in a key. A copy names its screen in its entry's `monitor` value, as a moved
  section does today (nothing there means the main screen), and `Config.WithoutPlaces`
  removes that value like any section's.
- Which copy shows on which screen is one pure rule, run at start and whenever the screens
  change. (1) A copy keeps the screen it names, if that screen is there and no
  lower-numbered copy has it. (2) Every screen still without a copy takes a copy left over
  from (1), lowest number first, and that copy's entry then names its new screen. (3) A
  new copy is made only when none is left over. (4) A copy that is still left over is
  kept but not shown, so its place is there when its screen comes back. The rule must give
  every screen exactly one copy after the main display is changed, after a screen comes
  back under another name, after "Reset layout" and with a layout made on another PC.
- The menu code that copies touch, in `src/Host.cs`: `BuildMenu` lists every widget under
  "Show on taskbar" and offers "Move to" another screen for every section, and
  `ResetLayout` clears every section's `monitor` value.
- On or off is saved under each widget's own id (`Host.IsItemEnabled`). Copies need ids
  and plugin names of their own, so a per-screen tile's switch and settings must be read
  from one shared entry.
- `MoveToBar`, `DropOnOtherBar` and `DragAcross` in `src/Host.cs` move a section to
  another screen today. Whatever replaces them must leave per-screen copies on their own
  screen.
- Opening Start on a chosen screen, two things to try in step 0, neither tested: the key
  press while the pointer is on that screen, and `WM_SYSCOMMAND` with `SC_TASKLIST` posted
  to that screen's hidden taskbar window.

## Left to the builder

- Whether tiles take the mouse themselves or through today's click hook.
- How the new places are named in the settings file, as long as they go through the
  existing get and set calls and the save and merge code is not changed. If it must change,
  that change gets its own review, as the project's rules say.
- The guard's file name and how it learns that the taskbar was given back.
- The exact tint, edge line and fade timings, inside Lumen's tokens.
- How windows are watched (events or the existing 40 ms tick).
- How the copies of a per-screen tile are numbered, and how a copy reaches what it shares
  with the others.

## Claude's defaults, for the owner to check

The owner decided on 2026-12-29: an apps list and a clock on every screen, as Windows has.
None of the points below was decided by the owner. Say so if any is wrong. Points 5 and 15
to 18 follow from that decision and are new. Points 19 to 22 come from the build plan
(2026-12-29).

1. Corners: the softer size by default, the squarer one as a setting.
2. Glass on the bar only; pop-ups stay flat Lumen.
3. The strip fills in when any window touches the bar, not only a full-size one.
4. Starting order: weather, system and timer on the left; Start and apps in the centre;
   music, in-use light, tray, quick settings, clock and show desktop on the right. On
   another screen: Start and apps in the centre, the clock on the right. A widget of
   today's starts on the screen it is on now; the new tiles that exist once start on the
   main screen.
5. Start is on every screen too, beside the apps list. The owner was asked about the apps
   list and the clock only.
6. All tray icons show at first; each can be moved into "more".
7. Middle-click on an app opens a new window.
8. Right-click on an app gives our own short menu, not Windows' list of recent files.
9. The preview card as described above, which differs from the first drawing.
10. Windows 11 only, and all screens at the same scaling.
11. A Quick settings tile that shows the network and, where there is one, the battery.
12. When a bar is full, its apps list shrinks first, and Start, apps, tray and clock are
    never pushed off.
13. "Peek at Windows' taskbar" as the way out for anything the bar does not do.
14. "Start with Windows" is switched on with the bar and stays on while the bar is on.
15. Every screen's apps list shows every app, as the owner's Windows does today. There is
    no setting for a list of only that screen's windows.
16. Start, the apps list and the clock stay on their own screen: each can be moved along
    its bar but not to another screen, and switching one off switches it off everywhere.
17. Every screen with a Windows taskbar has a bar, even with no tiles left on it. (Before
    the owner's answer this text said a screen without tiles has no bar.)
18. If Windows cannot open Start on the screen that was clicked, only the main screen gets
    a Start tile, and it stays there.
19. Turning the new bar on or off restarts the program: about a second later the other
    look is up.
20. Whether the new bar is on is kept on each PC by itself, outside the settings file the
    two PCs share. Turning it on on one PC never turns it on on the other.
21. `TaskbarWidgets.exe --restore` also turns the new bar off on that PC, so Windows'
    taskbar stays back until the owner turns the bar on again.
22. When the new bar cannot start, or has to stop while it is on (another taskbar program
    took first place, or the helper that brings Windows' taskbar back could not be
    started), it turns itself off on that PC, and Settings opens to say why.

## Questions a fresh reader raised (2026-12-28)

A reviewer read this document as someone who has to build it and asked six things. One was
the owner's to answer: which tiles are on every screen. The owner answered on 2026-12-29
(an apps list and a clock on every screen), and what follows from it is in the text above
and in defaults 5 and 15 to 18. The other five were settled by Claude and are written into
the text above: network and battery (default 11), a full bar (12), apps that never
register their tray icon (13), which PCs (10), and a power cut (14).
