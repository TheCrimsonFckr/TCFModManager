TCF Mod Manager is a Windows app, but it runs on Linux under **Wine** or **Proton** - the same way the SPT client does. Support is best effort: it is tested by people playing on Linux, not before every release.

> [!WARNING]
> Run it in the **same Wine prefix as the game**. In a different prefix it can't tell the game is running, and it will change mods under it.

## You need
- **Wine 10 or newer**, or **Proton 10 / GE-Proton10 or newer**. Wine 9 and Proton 9 don't start the release build.
- SPT already working in that prefix.
- **.NET 10 in that prefix**, for SPT 4.1 and 5.0: the Windows x64 **.NET Desktop Runtime** from [Microsoft](https://dotnet.microsoft.com/download/dotnet/10.0). SPT's launcher needs it when the app opens it, and can't use the .NET installed on Linux itself. Under Proton, run the installer with the same prefix and Proton build as SPT's launcher (its Linux settings show both):
  `WINEPREFIX=/path/to/prefix PROTONPATH=/path/to/GE-Proton umu-run /path/to/installer.exe`

> [!NOTE]
> Tested on Wine 10, Wine 11 and GE-Proton 11 with umu, though not with the real game under Proton. Please report how it went on the [Issues tab](https://sp-mod.com/mod/2945/tcf-mod-manager#issues).

## Install
1. Extract `TCF-ModManager-<version>.zip` into your SPT folder as `<SPT root>\TCFModManager\`, as on Windows - see [Install](Install).
2. Start `TCFModManager.exe` in the game's prefix. Any of these work:
   - Wine: `WINEPREFIX=/path/to/prefix wine "/path/to/SPT/TCFModManager/TCFModManager.exe"`
   - Steam / Proton: `protontricks-launch --appid <the game's app id> TCFModManager.exe` (find the id with `protontricks -l`)
   - umu: `WINEPREFIX=/path/to/prefix PROTONPATH=/path/to/GE-Proton umu-run "/path/to/SPT/TCFModManager/TCFModManager.exe"`
   - Lutris / Bottles / Heroic: run the exe inside the same prefix the game uses.
3. In **Options**, set the SPT install folder as the prefix sees it - `Z:\home\you\...` for a folder on your Linux drive, or the prefix's own `C:\...` path. Proton also shows your home folder as `X:\`; either drive works.

> [!NOTE]
> Coming from a version older than 1.28.0-beta under Wine? Its built-in update can't run there - close the app and extract 1.28.0-beta over it by hand. From 1.28.0-beta on, App updates work.

## Play
SPT's Windows server can't run under Wine or Proton, so the app can't start the server for you. From version 2.0.3:

1. Start the server with `SPT.Server.desktop` and wait until it's ready.
2. Start the app in the game's prefix.
3. Press **Quick play**. It uses the server you started.

Close the server's window before you change mods.

## What works
Browsing, installing, updating, disabling, mod lists, configs, **Quick play** with SPT's Linux server, and [App updates](App-updates). Links open in your Linux browser.

## What doesn't
- **Update notifications and the tray.** Hidden under Wine - neither is reliable there. Closing the window quits the app. The Installed page still shows updates.
- **Comments inside the app.** Wine has no WebView2, so the Comments tab offers **Open comments on sp-mod** instead.
- **Some symbols and non-Latin titles** can show as boxes, depending on the fonts installed.
- **Starting or stopping the server.** Start it with `SPT.Server.desktop` and close its window to stop it - see **Play**. Mods can't be changed while it runs.
- **Finding a mod that stops the server.** That search has to start the server itself.

## If something is wrong
- **Under umu, the game doesn't start while the app is open.** umu waits for everything in the prefix to close. Close the app first, or start the game from the app.
- **SPT's launcher says you must install .NET.** Install it into the prefix the app runs in - see **You need**.
- **The server closes before it's ready.** Before 2.0.3 the app tries to start SPT's Windows server. Start `SPT.Server.desktop` yourself, then use **Open launcher** instead of **Quick play**.
- **The app closes as soon as it opens.** Check your Wine or Proton version - see **You need**.
- **Mods change while the game is running.** The app is in a different prefix from the game.
- Reporting a problem: the log's header names your Wine version, so include it - see [Reporting issues](Reporting-issues).
