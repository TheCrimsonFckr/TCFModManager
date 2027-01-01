## The SPT version shows as unknown
Options needs your SPT install root - the folder with `EscapeFromTarkov.exe` and `BepInEx\` in it. The server exe (`SPT.Server.exe`, or `Aki.Server.exe`) is found from there, at the top or under `SPT\` / `SPT_Runtime\`, but not deeper.

## Mods went into `SPT\SPT\...` or `SPT\BepInEx\...`
The install folder was set to the server folder - `SPT\` on 4.0, `SPT_Runtime\` on 4.1 - instead of the install root, so everything installed went one level too deep. Before v1.13.2 Options accepted that without complaint; from v1.13.2 the setting is moved up to the install root by itself the next time the app starts. Mods that already went into the wrong place stay there: look inside the server folder for a stray `BepInEx\` or a second `SPT\` / `SPT_Runtime\` / `user\` folder, and move what is in them into the real `BepInEx\plugins` at the install root and your server's `user\mods` - or delete them and install those mods again.

## Remove or Update says the mod "was made in another SPT install"
The app only touches files it placed in the install it placed them in. If you renamed or moved your SPT folder after installing mods, their records still name the old folder; from v1.22.0-beta the app notices the old folder is gone and moves the records to the new one when it starts. If the old folder still exists, it really is another install - switch Options to it to remove or update the mod there.

## I upgraded SPT and mods say "not for this SPT"
The versions you have were made for the SPT you had. Installed now says so per mod: an update arrow where a newer release runs on your SPT, or "nothing fits" where none does yet - wait for the author, or roll SPT back. **Show - Not for this SPT** lists them all. Before upgrading next time, **Moving to a newer SPT** on Dependencies and Conflicts says which mods would come with you.

## A mod I know exists shows "nothing compatible"
The mod has no version published for your SPT release line. That's a statement about the mod page, not about your install - check the mod's own versions list.

## Downloads suddenly stall or fail
sp-mod limits how much one connection can ask for: 50 requests in a minute. Past that it turns the app away for an hour. The app then stops asking and says when that ends: *sp-mod has paused requests from your connection until 20:49.*

Restarting the app or retrying won't end it sooner. If you've changed connection since, press **Refresh cache** or **Check now** and the app asks once more. Other PCs on the same connection count towards the limit too. Downloading in your browser still works meanwhile.

## Downloads wait with "sp-mod's download limit reached"
sp-mod's website takes 10 requests a minute from one connection, and every download starts there. The app starts up to 8 a minute, and the sp-mod pages you open from it count too. The card says how long the next one waits, so a long list takes a while: about 6 minutes for 50 mods.

If you go past 10, for example by opening many mod pages at once, sp-mod asks your browser to check that you're human. The app can't answer that, so its downloads wait a minute and try again, up to three times. If one still fails, press **Retry**.

## The app says it has reached its daily limit
The app keeps to 1,200 requests to sp-mod in 24 hours from one connection, to go easy on the site. It keeps count, and the title bar shows it: the last number is the last 24 hours. Click it to open Help on how the limits work.

The first number is the last minute. At **25** the app's own checks wait, and at **40** everything waits until it drops, which keeps you under sp-mod's 50. Other copies of the app on this PC count too, and other PCs once you turn that on below. Hover over the numbers for this copy's own minute and the last hour.

- At **450** the app's own checks stop. Browse, installs and updates still work.
- At **720** it asks before going on.
- At **1,200** it sends nothing until the count drops, and says when that is. Another 300 are kept as overflow, for PCs it can't see.

The count covers the last 24 hours, so older requests keep dropping out of it. It doesn't start again at a set time.

Every copy of the app on this PC is in the count. For other PCs on your network, turn on **Options > Requests to sp-mod > Add other PCs on this network** on each of them, and let the app through Windows' firewall if it asks. The switch is shared by every copy on the same PC.

## The app says sp-mod is refusing every request
sp-mod is turning your connection away. The app stops its own checks for 24 hours and then tries again. If you've changed connection since, press **Refresh cache** or **Check now**: it asks once, at most every hour.

The usual reason is a ban for sending sp-mod's API more than 1,500 requests in 24 hours. Everything on your connection counts together: other PCs, other apps, and older versions of this app, which send more than sp-mod now allows, so update every copy. The first ban lasts 24 hours and the second 7 days.

It only covers the API. You can still use the sp-mod website and download mods there. If you think it's a mistake, tell the sp-mod team on the SPT Discord.

## A download fails with 502, 503 or 504
That's the server, not your connection: sp-mod, or the site the mod's file is hosted on (often github.com), didn't answer in time or turned the request away. The card says which. The app has already tried again for about a minute before showing it. Give it a few minutes, then **Retry** - or **Retry failed** for a whole list. If it keeps happening for one mod only, try the download button on its sp-mod page: if that fails too, it's the file host.

## A download fails with 404 or 403
The file host turned the download away. **404** (or 410) means the file for that version is gone - the author removed or replaced it. Check the mod for a newer version and install that. If there isn't one, tell the mod's author. **403** (or 401) means the host refused it - try again later, and tell the author if it keeps happening. The card names the host that answered.

## A mod I installed by hand isn't listed under Installed
It isn't in `BepInEx\plugins`, `BepInEx\patchers` or one of the `user\mods` layouts - see Limitations for the folder shapes that aren't scanned. A mod that *is* listed but shows as not found on sp-mod is there, just unmatched.

## A mod I disabled is still loading in game
Check it isn't installed twice. If the same mod sits in both the normal folder and the `.disabled` one, its card says so and offers **Sort out** to keep one copy and set the other aside.

## A mod is installed but doesn't load in game
Open **Dependencies and Conflicts**. The usual reason is under **Conflicts**: the same mod installed twice - SPT loads neither copy of a server mod it finds twice - or two mods shipping different copies of one file. **Keep this one** clears a mod installed twice. With no conflicts, check **Version conflicts** and **Dependencies** for what it needs, then that it's turned on and made for your SPT version.

## "Close T***** / SPT.Server before installing a mod"
Those hold open the files being replaced. A queued install waits for them on its own and carries on once they close; this only shows if SPT was started at the moment something else was already changing the install. Close the game and the server window, then try again.

## An install failed halfway
The files placed before it failed are recorded, so they stay under the app's control - install the mod again to complete it, or remove it to clear them out. The scratch folder `.tcfmm-work\` inside your SPT install is swept on the next run. The usual cause is SPT being started mid-install.

## An app update didn't go through
Your existing version is untouched and still works - that's by design. The new build is sitting in `.tcfmmUpdate\payload\` next to the exe if you want to copy it over by hand, and `data\logs\tcfmm-<date>.log` says what stopped it. The usual causes are no write access to the folder (move the app out of `Program Files`) and not enough free disk space.

## I applied a list and my server's mods switched off
You applied a list that names none of them - usually the pruned one meant for players - on the machine that hosts. Nothing was deleted: press **Undo** on the Mod lists page and everything comes straight back. Keep two lists on that machine, one to apply there and one to publish.

## The list from my server never updates
Press **Refresh from server** on the list, on the Mod lists page. It asks again whether or not the revision has moved. If you are the operator and clients aren't seeing a change, **Preview** and **Serve** after saving - serving is what hands the new version out.

## My headless installed a pile of mods it doesn't need
It is reading as an ordinary player. **Options - What this machine is** says whether anybody plays there and whether it runs a headless client; a served list is only trimmed once that is answered. If the app never asked, it didn't find `FikaHeadlessManager.exe` at the top of the install folder - point **Options - Fika headless launcher** at it.

## No update notifications appear
First make sure a check has actually run: press **Check now** in **Options - Update notifications** and read the line under it. The first check after switching on only notes what's already there, so it never shows one. A check is also skipped while downloads are running, while no SPT install is set, and while sp-mod can't be reached - the log's `Updates` lines say which. If checks are finding updates and still nothing appears, Windows is holding them back: check **Windows Settings - System - Notifications** allows TCF Mod Manager, and that Do not disturb is off.

## On Linux, the app closes as soon as it opens
The release build needs Wine 10 or Proton 10 or newer. See [Linux](Linux).

## Reporting a bug
Use **Help - Report a problem**, or **Details** beside the failure. It builds the report with your versions and the log, personal details taken out, ready for the [Issues tab](https://sp-mod.com/mod/2945/tcf-mod-manager#issues). See [Reporting issues](Reporting-issues).
