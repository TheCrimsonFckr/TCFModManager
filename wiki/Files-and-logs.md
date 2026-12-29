Everything lives next to the exe:

| Path | What |
| --- | --- |
| `data\settings.json` | SPT install path and app settings |
| `data\installedMods.json` | What this app installed, and every file it placed |
| `data\modCache.json` | Cached catalog |
| `data\sptVersions.json` | Cached SPT release list, refetched daily |
| `%LocalAppData%\TCFModManager\spModRequests\` | How many requests each copy of the app on this PC sent to sp-mod in the last 24 hours. The one thing kept outside the app's folder, so the copies can add up |
| `data\dependencyFlags.json` | Per-mod "has dependencies" answers, re-checked when a mod publishes |
| `data\modGroups.json` | Your groups, and which mod is in which |
| `data\modLists.json` | Your mod lists, which ones you follow, your pinned mods, and the single undo point |
| `data\downloads.json` | Monitor mode: each archive saved for you to install, what it would place, and whether you've confirmed it |
| `data\updateNotifications.json` | Update notifications: which releases have already been announced, so none is announced twice |
| `data\addonCache.json` | Cached addon catalog |
| `data\modFootprints.json` | Cached footprint readings, only if that page is on |
| `data\configBackups\` | One timestamped folder per config save, laid out like your install |
| `data\backups\` | The last 5 backups of each file that holds your own work - installed mods, mod lists, groups, notes, links, settings and a few more - taken at most every 10 minutes. If one of those files is damaged, the app loads its newest good backup and tells you |
| `data\<file>.damaged-<time>` | A damaged file, kept when its backup is loaded in its place |
| `data\logs\tcfmm-<date>.log` | Daily log |
| `data\logs\last-crash.txt` | Left by a crash the app couldn't show. Offered as a report on the next start, then removed |
| `data\legacyConfigs\` | Config files kept from removed and updated mods, one timestamped folder each |
| `data\profileBackups\` | Copies of your SPT profiles taken before mods change, one folder per SPT install, the last 10 kept - see **Options, SPT profile backups** |
| `data\gameLogs\` | The last few game sessions' `Logs\log_*` folders, kept when the game is started from the Play card, for Diagnose logs |
| `data\webView2\` | The comments tab's browser profile - your sp-mod sign-in there |
| `data\installJournal\` | A note for an install in progress, gone once it finishes; one left over means the app was stopped part way, and that mod is shown as partly installed |
| `data\overwritten\` | Files an install replaced that weren't another installed mod's, kept to put back when that mod is removed |
| `data\configUpdates.json` | What the last few updates did to your configs |
| `data\listConfigs.json`, `data\listConfigs\` | Which configs mod lists have set, and your own files from before they did |
| `data\configBaselines\` | A copy of the config files each mod version shipped, which is what lets an update tell your changes from the author's |
| `data\acceptedDependencyWarnings.json` | Amber dependency warnings you accepted on Dependencies and Conflicts - per pair of versions |
| `data\dismissedSptWarnings.json` | "Not for this SPT" warnings you dismissed on Installed - per mod, version and SPT |
| `data\modConfigs.json` | Your per-mod choice of what an update does with that mod's configs, and any unusual places it keeps them |
| `data\themes\` | Your own themes, one file each - see [Themes](Themes) |
| `data\modNotes.json` | Your notes on mods |
| `data\modLinks.json` | Hand-installed mods and addons you linked to their sp-mod page |
| `data\uninstalledMods.json` | Mods and addons you removed, so a list shows them as removed rather than missing |
| `data\keptUpInstalls.json` | Mods installed to keep up with a server's list |
| `data\endorsedMods.json` | Which mods and addons you've endorsed on sp-mod |
| `data\headlessAdvice.json`, `data\headlessAdviceKept.json` | What mods' sp-mod pages say about a Fika headless, and the advice you chose not to take |
| `data\spModDependencies.json`, `data\olderModVersions.json`, `data\dllReads.json` | Caches: dependencies sp-mod lists, older releases that run on your SPT, and what was read from mods' DLLs |
| `data\pictureCache\` | Cached pictures, up to 200 MB |
| `data\serverLastUp.json`, `data\brokenModSearch.json`, `data\brokenModResult.json` | For **Find the mod causing it**: when the server last ran, a search under way, and how the last one ended |
| `data\profileModIds.json` | Which item and trader ids each server mod's files carry, by file size and time, for the profile check |
| `data\downloadQueue.json` | Unfinished downloads kept when the app closed, read back and cleared on the next start |
| `data\ServerMap\` | On a server: the shared key (`servermap-key.txt`), the list it publishes, its switches (`servermap.json`), the map's machines (`clients.json`), and which machine and playlist each profile belongs to |
| `.tcfmmUpdate\` | Hidden. Only exists while an app update is downloading, or after one that didn't go in - kept then, so you can finish it by hand, and cleared once the app is up to date |

Three more folders are created inside your **SPT install**, all hidden: `.tcfmm-work\` (scratch space while a mod installs, swept each run), `.tcfmm-duplicates\` (copies set aside by **Sort out**, kept until you delete them) and `.tcfmm-removed\` (removed mods, kept for Undo as long as **Keep removed mods** says).

`data\installedMods.json` - not folder names, not DLL file versions - is the authority on what's installed and at what version.

## Logging
Info level by default, one file a day as `tcfmm-<yyyyMMdd>.log`. Files over 7 days old are cleared at start and when the day changes.

**Debug mode** in **Options - Advanced** adds Debug lines to the same log, straight away and until you turn it off. An empty file named `verbose` - no extension - next to the exe or in `data\logs` does the same from the next start, for when the app closes before you can get to Options.

`[Http]` lines are the app's requests to sp-mod: the address, the answer, how long it took and whether it was a saved copy. Most need Debug mode. A 429, sp-mod asking the app to slow down, is always logged, and so is a count of the requests, once an hour and when the app closes.
