Everything lives next to the exe:

| Path | What |
| --- | --- |
| `data\settings.json` | SPT install path and app settings |
| `data\installedMods.json` | What this app installed, and every file it placed |
| `data\modCache.json` | Cached catalog |
| `data\sptVersions.json` | Cached SPT release list, refetched daily |
| `data\dependencyFlags.json` | Per-mod "has dependencies" answers, re-checked when a mod publishes |
| `data\modGroups.json` | Your groups, and which mod is in which |
| `data\modLists.json` | Your mod lists, which ones you follow, your pinned mods, and the single undo point |
| `data\downloads.json` | Monitor mode: each archive saved for you to install, what it would place, and whether you've confirmed it |
| `data\updateNotifications.json` | Update notifications: which releases have already been announced, so none is announced twice |
| `data\addonCache.json` | Cached addon catalog |
| `data\modFootprints.json` | Cached footprint readings, only if that page is on |
| `data\configBackups\` | One timestamped folder per config save, laid out like your install |
| `data\logs\tcfmm-<date>.log` | Daily log |
| `data\logs\last-crash.txt` | Left by a crash the app couldn't show. Offered as a report on the next start, then removed |
| `staging\` | Default destination for manually downloaded archives |
| `data\legacyConfigs\` | Config files kept from removed and updated mods, one timestamped folder each |
| `data\profileBackups\` | Copies of your SPT profiles taken before mods change, one folder per SPT install, the last 10 kept - see **Options, SPT profile backups** |
| `data\gameLogs\` | The last few game sessions' `Logs\log_*` folders, kept when the game is started from the Play card, for Diagnose logs |
| `data\webView2\` | The comments tab's browser profile - your sp-mod sign-in there |
| `data\installJournal\` | A note for an install in progress, gone once it finishes; one left over means the app was stopped part way, and that mod is shown as partly installed |
| `data\overwritten\` | Files an install replaced that weren't another installed mod's, kept to put back when that mod is removed |
| `data\configBaselines\` | A copy of the config files each mod version shipped, which is what lets an update tell your changes from the author's |
| `data\acceptedDependencyWarnings.json` | Amber dependency warnings you accepted on Dependencies and Conflicts - per pair of versions |
| `data\dismissedSptWarnings.json` | "Not for this SPT" warnings you dismissed on Installed - per mod, version and SPT |
| `data\modConfigs.json` | Your per-mod choice of what an update does with that mod's configs, and any unusual places it keeps them |
| `data\themes\` | Your own themes, one file each - see [Themes](Themes) |
| `data\modNotes.json` | Your notes on mods |
| `data\modLinks.json` | Hand-installed mods and addons you linked to their sp-mod page |
| `data\profileModIds.json` | Which item and trader ids each server mod's files carry, by file size and time, for the profile check |
| `data\downloadQueue.json` | Unfinished downloads kept when the app closed, read back and cleared on the next start |
| `data\ServerMap\` | On a server: the shared key (`servermap-key.txt`), the list it publishes, and the map's machines (`clients.json`) |
| `.tcfmmUpdate\` | Hidden. Only exists while an app update is downloading, or if one failed; cleaned up on the next launch |

Three more folders are created inside your **SPT install**, all hidden: `.tcfmm-work\` (scratch space while a mod installs, swept each run), `.tcfmm-duplicates\` (copies set aside by **Sort out**, kept until you delete them) and `.tcfmm-removed\` (removed mods, kept for Undo as long as **Keep removed mods** says).

`data\installedMods.json` - not folder names, not DLL file versions - is the authority on what's installed and at what version.

## Logging
Info level by default, rotated daily as `tcfmm-<yyyyMMdd>.log`. To get Debug-level output in the same log, drop an empty file named `verbose` - no extension - next to the exe.
