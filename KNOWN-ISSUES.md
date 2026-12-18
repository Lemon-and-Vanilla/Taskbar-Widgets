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

## Not tested yet

- Mixed DPI (needs a scaled screen next to an unscaled one).
- Running on the second PC.
- Live ESPN data for postponed games, the football ball position, and the midnight rollover.
- Clicks and drags on the real taskbar (only tested with the self-test's simulated input).
- The Settings and Discord buttons, clicked by hand.
