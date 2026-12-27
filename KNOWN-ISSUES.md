# Known issues

From the review on 16 December 2026. Status: **confirmed** = code path traced;
**likely** = plausible, depends on rare conditions.

## Open problems

| # | Problem | When it bites | Status | What fixing it takes |
|---|---|---|---|---|
| 1 | Mixed monitor scaling: the mouse hook gets physical pixels, but the app is only "system DPI aware". | A laptop screen at 125–150% next to a 100% monitor: clicks land beside widgets. | Likely | Read the cursor position for button presses, or move to per-monitor DPI. About 1–2 h, then test on a scaled screen. |
| 2 | Late games may drop off the sports board around midnight US Eastern (the scoreboard request has no date). | A late game running past midnight Eastern. | Likely | Before 6 AM, also fetch yesterday's board. About 30 min. |
| 3 | The automatic weather location is saved and shared by both PCs. | A laptop that travels shows the other place's weather. | Confirmed | Owner's choice: per PC or shared? |
| 4 | Settings changed on the other PC show up only after a restart. | Changing something on one PC while both run. | Confirmed | A reload when config.json changes. About 2 h. |
| 5 | Command widgets in the shared config run on both PCs. | A command that only makes sense on one PC. | Confirmed | Owner's choice: allow marking a command per PC? |
| 6 | The automatic location lookup (ip-api.com) uses plain http. | Always; the lookup is visible on the network. | Confirmed | Its https needs a paid plan; could switch provider. |
| 7 | Widgets hidden because an app is missing or a fetch failed don't say why. | When something is missing. | Confirmed | Small, but needs wording decisions. |
| 8 | During a live followed college game, the whole board (up to 300 games) is fetched every 15 s. | College football Saturdays. | Confirmed | Fetch only that game's summary. About 1 h. |
| 9 | An older build (from before profiles) on another PC writes the old one-layout format into the shared config.json, removing every PC's profile. OneDrive can also hand one PC an out-of-date copy. The next PC to start then makes itself a fresh, empty layout. | Two PCs on different builds, or one PC syncing after a long time offline. | Confirmed (happened 17 Dec 2026) | Rule: both PCs run the same build. Since then each PC keeps its own last good copy (`config.json.<PC>.bak` plus one per day for 3 days), and a copy is kept before converting an old file or dropping another PC's layout (`config.json.before-*.bak`). Putting a lost layout back is still by hand; it could be automatic. |
| 10 | The weather pop-up rebuilds when new data arrives (every 10 minutes while it is open): the radar starts again from its first frame (a pause is kept), and a scrolled pop-up flashes at the top for a moment before going back (its scroll position is kept). | Leaving the weather pop-up open. | Confirmed | Keep the radar's frame across a rebuild. About 30 min. |
| 11 | Keyboard and screen-reader use: the close button, menu rows, links and Settings navigation can't be reached with Tab and have no accessible names. | Anyone not using a mouse. | Confirmed | One shared Lumen button/link control. About 3 h. |
| 12 | Pop-ups don't move when their widget is moved or its taskbar changes while open. | Dragging a widget with its pop-up open. | Confirmed | Re-place the pop-up on move. About 30 min. |
| 13 | Storm movement is always in knots and pressure always in hPa, also with imperial units. | Imperial units. | Confirmed | Owner's choice: inHg and mph? |
| 14 | The earthquake list only covers a box around North America (west of 170°W, the Aleutians, is cut). | Quakes in the far Aleutians. | Confirmed | Owner's choice of region. |
| 15 | A press-and-hold of a taskbar section stays "glued" to the cursor after Ctrl+Alt+Del. | Rare. | Likely | No cheap fix (the hook swallows the press). |
| 16 | The setup file isn't signed, so Windows shows "Windows protected your PC" before installing, and the app has no entry in Windows' Installed apps list (removing it is by hand, see README). | Every friend's first install. | Confirmed | Signing costs money each year; an uninstall entry is about 1 h. |
| 17 | While another taskbar replacement runs (Smooth, RetroBar and the like), the widgets can't be seen. Such a program hides Windows' taskbar, which the strip sits on, and puts up its own invisible window with the taskbar's name; the app follows that window instead of Explorer's. | Running any taskbar replacement. | Confirmed (seen with Smooth 0.6.0, 27 Dec 2026) | Looking for the taskbar among Explorer's own windows only is about 30 min, but the strip still has nowhere to sit while the real taskbar is hidden. The real fix is a bar that sits at the screen's edge by itself (planned). |

## Not tested yet

- Mixed DPI (needs a scaled screen next to an unscaled one).
- Running on the second PC.
- A real update from GitHub and a real friend's install (tested only against a stand-in GitHub on this PC, until the first release).
- Live ESPN data for postponed games, the football ball position, and the midnight rollover.
- Clicks and drags on the real taskbar (only tested with the self-test's simulated input).
- The Settings and Discord buttons, clicked by hand.
