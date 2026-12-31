**TCF Mod Manager** is a desktop app for Windows - and for Linux under Wine or Proton - for finding, installing and keeping track of your SPT mods, built directly against the sp-mod catalog. Browse the full mod list, filter it down to what actually works on your SPT version, install with dependencies resolved for you, turn mods on and off without deleting anything, and see at a glance what's out of date.

![Browse screen](https://raw.githubusercontent.com/TheCrimsonFckr/TCFModManager/refs/heads/main/assets/browse.png)

It also keeps **mod lists** - save the set you run, switch between sets, send one to a friend, or follow the list a server publishes and keep up with it automatically. Plus a config editor, a start button for the server and the launcher, themes, and an optional page that reads what each installed mod actually ships.

## The full guide is on the wiki
**[github.com/TheCrimsonFckr/TCFModManager/wiki](https://github.com/TheCrimsonFckr/TCFModManager/wiki)** - every page of the app, mod lists, configs, Monitor mode, update notifications, the Server Map, limitations and troubleshooting. This page only covers getting it installed.

Inside the app, the **Help** page in the sidebar has short step-by-step answers for every page, in your language. Press **?** in the title bar or **F1** to open it at the page you're on, and **Open the full guide** takes you to the wiki.

# {.tabset}

## Install
**You need**

- Windows, or Linux with Wine 10+ / Proton 10+ (see **On Linux** below)
- An SPT install

The released build is entirely self-contained - nothing else to install.

**Steps**

1. Download `TCF-ModManager-<version>.zip` from this page.
2. Extract it into your SPT folder as `<SPT root>\TCFModManager\` - a sibling of `BepInEx\` and `user\`.
3. Run `TCFModManager.exe`.
4. Open **Options**, point it at your SPT install folder - the top one, with `EscapeFromTarkov.exe` and `BepInEx\` in it - and hit Save. The detected server version appears underneath - everything else keys off that.

#### warning
This is **not** a mod. Don't extract it into `BepInEx\plugins` or `user\mods`. It's a standalone application that manages that folder for you. Anywhere on disk works, really - it just needs to be told where SPT lives. Keep it out of `Program Files`, where Windows won't let it update itself.

#### On Linux
Run it under Wine or Proton in the **same prefix as your SPT game** - in its own prefix it can't see the game or server running. Point Options at the install as the prefix sees it (`Z:\home\you\...` or the prefix's `C:\...`). Update notifications and the tray are hidden there. For SPT 4.1 and 5.0 that prefix also needs the Windows x64 **.NET 10 Desktop Runtime**, which SPT's launcher uses.

SPT's Windows server can't run under Wine or Proton, so the app plays on SPT's Linux server: press **Create desktop shortcut** in **Options > Starting SPT** and play from that, or start `SPT.Server.desktop` yourself before pressing **Quick play**.

Tested on Wine 10, Wine 11 and GE-Proton 11 with umu, though not with the real game under Proton - please report how it goes. Setup steps are on the wiki's [Linux page](https://github.com/TheCrimsonFckr/TCFModManager/wiki/Linux).

#### Updating from v1.31.1-beta or older
Go through **v1.37.1-beta** first, or your installed mods, lists, groups and notes won't carry over. From v2.1.0 the app asks for this when it opens: press **Get v1.37.1-beta**, then update again from there. Under Wine with a version before 1.28.0, extract v1.37.1-beta over it by hand, because the built-in update can't run there.

#### If the SPT version doesn't detect
The version is read from the server executable - `SPT.Server.exe`, or the older `Aki.Server.exe` - at the install root or under `SPT\` / `SPT_Runtime\`. Point Options at the install root, the folder with `EscapeFromTarkov.exe` in it, not at the server folder or any other subfolder. If you do pick `SPT\` or `SPT_Runtime\` itself, the app moves the setting up to the folder above it.

## Features
**Finding and installing**

- **Browse** the whole sp-mod catalog - search by name, teaser or `@author`, filter by SPT version, category, Fika compatibility, publish or update date and authors you follow, and pin the filters you use most under the search bar
- **Install** with dependencies resolved and queued for you - up to three downloads at once, with retry, resume and pause, and a bar along the bottom of the window while the queue runs
- **Follow mods** you're waiting on - a notification when one gets a release for your SPT, and a star on its card
- Paste a sp-mod link into search to go straight to that mod
- **Sign in to sp-mod** from the app so your downloads count, and endorse or react to mods from their cards
- **Addons** on their own cards and listed under their mod, checked against the version you actually have, with a filter for addons only
- **Editions** - a mod whose download holds more than one asks which to install, and updates keep your choice
- **Author pages** - every mod by an author, and follow them to hear about their new releases
- Mod descriptions and changelogs laid out as on sp-mod, with their tabs and tables - pictures hosted on sp-mod itself only show on the site
- **Easy on sp-mod** - the app keeps to 2,000 requests a day, with the count in the title bar

**Keeping track**

- **Installed** - everything in your SPT folder matched back to sp-mod, in Cards, Groups or List view, with what's out of date at a glance
- An **Update** button on every card, a right-click menu on every mod, and multi-select to update, enable, disable or remove several at once
- **Switch to any version** - update, downgrade or redownload from the version history
- **Skip** an update, **go back** to the version you updated from, or wait a few days before updates are offered
- **Notes** on mods, **groups** with icons and colours, and your own **card layouts**
- **Disable** a mod without deleting anything - its files and settings come back exactly as they were
- **Dependencies and Conflicts** - missing or wrong-version dependencies, mods installed twice, and clashing copies of the same file
- **SPT upgrade check** - pick a newer SPT and see which of your mods are ready for it
- **Held-back updates** - an update that would break another installed mod isn't offered, and the card says why

**Mod lists**

- Save the set you run, switch between sets, and send one to a friend
- **Playlists** - give each profile its own mod list, and Play offers to apply it first
- Import an sp-mod Mod List from its link, or a hidden one from its share link
- **Pin** the mods you always want on, so no list you apply sets them aside
- Preview exactly what applying a list will do before anything moves
- **Where each mod goes** - server, client or headless, so a served list gives each machine only what it needs
- **Lists follow your updates** - update a mod and your own lists move to the new version
- **Add to list** from Installed's right-click menu
- **Configs in a list** (experimental) - send your settings along with the list

**Playing**

- **Play** starts the server, the launcher and a Fika headless, with a check before launch - or **Quick play** does the server and your last profile in one click, from the sidebar or a desktop shortcut
- **Keep up with the server** automatically - the app installs, updates and turns off mods to match the server's list each time it connects
- **Restart server to install** - an update the server reads can stop the server, install and start it again, and with the option on it does so by itself when nobody is in a raid
- **Find the mod causing it** - a crash bar when the server or game crashes, and a search that turns mods off in halves to find the one at fault
- **Web interface pages** for server mods that have one
- **Stop the server when the game closes**, after a countdown you choose
- **Configs** - edit client, server and BepInEx settings in the app, as a form or as text, with your settings kept when a mod updates
- **Server Map** (optional) - share your server with your players from the app, or see what a server runs and get on the same list before you join

**Safety**

- An install that is interrupted is never left half-done - the app shows it as partly installed so a reinstall puts it right
- Each SPT profile is backed up before any install, update, remove, disable or list apply, and can be restored from the Profile page or Options
- Warned before installing a version sp-mod marks as not working with Fika, and before removing a mod that may have changed your profile
- SPT's own files are never overwritten or removed
- Profiles checked before mods go, and cleaned of their items if you want - what comes out is kept, and offered back when the mod returns (SPT 4.0 to 4.1.6; newer SPT does this itself)

**And**

- **Monitor mode** - let the app download each mod for you to install by hand, and still keep track of what you have
- **Update notifications** - told when a mod you have gets a new release, even from the tray
- **Mod footprint** (optional) - what each installed mod's files contain, read from disk without running anything
- **Help** built in, with step-by-step answers for every page, and feature tours
- **Themes** - built-in presets or your own, made in the theme editor
- **Size of text and icons** from 100% to 200%
- **Back and Forward**, keyboard shortcuts, copy any text, and hide sidebar items you don't use
- **Report a problem** - builds a bug report with your versions and the log, personal details taken out, ready for the Issues tab
- Works with SPT 5.0 as well as 4.0 and 4.1
- Runs on **Linux** under Wine or Proton
- English, Deutsch, Français, Italiano, Русский and 简体中文
- **Self Updating** - Once it's set up, the app keeps itself up to date from this page. On launch it checks for a newer release and shows a banner and a badge on **App update** in the sidebar; you're asked to open this page before anything is downloaded. Your settings, install history and kept configs survive an update.

## Planning

- Dragging a zip you downloaded from sp-mod into the app to install it
- Keeping the downloaded file after an install
- History of every change to your mods, and putting them back as they were at any point
- Moving to a new SPT install - bring your mods, at versions that fit, and their settings across
- Copies of your character from a friend's Fika server, kept on your PC
- Proton - confirming it with the real game and on a Steam Deck; testers welcome

Ideas are welcome on the [Issues tab](https://sp-mod.com/mod/2945/tcf-mod-manager#issues).
The [Planning page](https://github.com/TheCrimsonFckr/TCFModManager/wiki/Planning) on the wiki has a full list of historical plans and changes. 

## Issues
### I will not respond to issues raised in the comments.
Use the [Issues tab](https://sp-mod.com/mod/2945/tcf-mod-manager#issues) - bugs, wording, translations, feature requests or questions. The easiest way is **Help - Report a problem** in the app (or **Details** beside a failure): it builds the report with the log attached for you. Otherwise attach `data\logs\tcfmm-<date>.log`, ideally after turning on **Debug mode** in **Options > Advanced** and making the problem happen again. The [wiki](https://github.com/TheCrimsonFckr/TCFModManager/wiki/Troubleshooting) covers the common ones first.


## Disclaimer
I use AI to help write this mod, everything is initially written by myself (I'm a developer by profession), then passed though Claude (Fable model) for refinements and to highlight any additional changes the LLM thinks are worth making. Absolutely everything is reviewed and tested by myself before I commit anything. This is done because I simply do not have enough time in day to make full refinements and multiple passes myself. If you are not comfortable using an application that uses AI as a tool then please do not download it.

{.endtabset}
