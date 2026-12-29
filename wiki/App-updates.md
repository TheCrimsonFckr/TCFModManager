The app has [its own page on sp-mod](https://sp-mod.com/mod/2945/tcf-mod-manager), the same as everything else you install through it. On launch it asks that page whether anything newer has been published. If there is, you get a banner and a badge on the **App update** item in the sidebar. That page is always there, with a **Check now** button, whether or not an update is waiting.

All of it goes through sp-mod: the check reads the public API, the download is the file the app's sp-mod page serves from its own Download button, and - exactly as with any other mod - **you're asked to open the mod page before anything is downloaded**.

**What the version number tells you.** The update page names the kind of change rather than leaving you to work it out:

| Change | Means |
| --- | --- |
| `x.x.`**`1`** | **Bug fix.** Fixes to how the current version already works. Nothing new to learn - safe to skip if nothing is broken for you. |
| `x.`**`1`**`.x` | **Feature update.** Something new, or something works differently. Worth reading the notes. |
| **`1`**`.x.x` | **Major update.** Significant changes. Read the notes and the mod page first. |

Closing the banner skips that release - it won't come back for that version, though anything published later will.

**Required updates.** Some releases matter for everyone, and their notes say **Required update**. The app asks for one of those as it opens: you update, or you close the app. If the update can't go in, you can carry on with the version you have, and the app asks again the next time it opens. When it can't check with sp-mod, it opens as normal. Versions before v2.1.0 only show the banner.

**Version history.** At the bottom of the update page, **Version history** lists the app's 5 newest versions on sp-mod, with yours marked **Installed**. Click one to read its notes, as published on sp-mod.

**How the swap works.** A running program can't overwrite itself, so this is done from outside it. The new release is downloaded into a hidden `.tcfmmUpdate\` folder next to the exe and checked before anything else happens. The app then starts a small script, closes itself, waits until it has fully exited, copies the new build in, and starts it again.

The copy only adds and replaces files - it never mirrors the folder - so `data\` is left exactly as it was. Your SPT path, install history and kept configs all survive an update.

> [!WARNING]
> **Coming from v1.31.1-beta or older?** You have to go through v1.37.1-beta, or your installed mods, lists, groups and notes won't carry over. From v2.1.0 the app notices this the first time it opens and changes nothing until you choose. Press **Get v1.37.1-beta**, and it installs that version and restarts in it. Then update again from its **App update** page.

> [!NOTE]
> **If anything goes wrong, the version you already have is left alone.** No write access, not enough disk space, a copy that doesn't complete - in every case the app comes back as it was. A bar at the top of the window says the update didn't go in, and this page says so until it has. The new build stays in `.tcfmmUpdate\payload\`, so you can try again or close the app and copy it over by hand.

> [!WARNING]
> If the app lives somewhere Windows won't let it write to - inside `Program Files`, typically - it tells you up front instead of trying, and points you at [the app's sp-mod page](https://sp-mod.com/mod/2945/tcf-mod-manager). Keeping it in your SPT folder avoids this entirely.

The app doesn't list *itself* on the Browse page, since installing it into `BepInEx\plugins` would just leave SPT trying to load a second copy of the manager. Nothing else about Browse changes.
