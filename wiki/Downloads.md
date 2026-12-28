The install queue. Up to three items download at once while the ones already downloaded install one at a time, in the order they were queued; each resolves its dependencies and queues those alongside it, and a library installs before the mods that need it. A download that breaks off is tried again twice, carrying on from where it stopped when the server allows it. One that gets a server error - sp-mod, or the site the file is hosted on, not answering or turning requests away - is tried three more times over about 50 seconds, or after the wait the server asks for, up to a minute. While one site is failing, other downloads from it wait instead of failing too. Monitor-mode saves and app updates are retried the same way.

While anything is downloading or installing, a bar along the bottom of the window says what and how far the whole queue has got; click it to come here. It goes a few seconds after the queue finishes.

- Live progress per item
- **Cancel** on any individual item - cancelling a mod also cancels the dependencies it dragged in
- **Clear finished** to tidy up
- **Pause** - downloads under way stop where they are, and **Resume** carries them on from there; an install already under way finishes. It's also on the downloads bar. Closing the app keeps any unfinished downloads, and they come back paused next time, with the questions you already answered remembered. If a mod is being installed when you close, the app finishes that one first.
- **Unpacked size** - once an archive is in, its card shows how big it is unpacked, and the queue shows the total still to unpack.
- **Free space** - when the queue starts, it checks your SPT drive has room for about three times what it's about to download, plus 500 MB. If not, it pauses before anything starts and says how much it needs and how much is free; **Download anyway** goes ahead.
- Plain archive downloads, for when you'd rather install something by hand
- **Not for Fika:** on an install that runs Fika, a version sp-mod marks as not working with Fika is asked about before it downloads. **Cancel** (the default) leaves just that one out; **Install anyway** or **Download anyway** goes ahead.

## How an install actually runs
The archive is downloaded and extracted into a hidden scratch folder inside your SPT install (`.tcfmm-work\`, swept of stale runs each time), then moved into place.

When an archive holds more than one complete edition side by side (LiveRaid's `Single` and `Online`, say), you're asked which to install - the co-op one is ticked when Fika is installed, the solo one when it isn't - and updates and mod lists keep that edition until you **Change** it in the mod's update window.

SPT's, BepInEx's and the game's own files are never replaced. When a mod replaces a file you put there yourself - a hand-installed mod's, say - the original is kept and goes back if the mod is removed. The result line says what was left as it was.

When you're updating, the previous version is only removed **after** the new one has downloaded and extracted successfully - a failed or cancelled download can't leave you with neither. Once files start being placed, the operation runs to completion rather than tearing out a half-installed mod.

> [!WARNING]
> Nothing is placed while **T***** is running** from the install, and nothing the server reads while **the SPT server is running** - they hold the very files being replaced. A queued install still downloads, then waits with its card saying what it's waiting for, and installs as soon as they close. Removing, disabling, enabling, going back and the profile actions ask first instead: with only the server running they offer to stop it and carry on; the game you close yourself. An update with only BepInEx files doesn't wait for the server - see below.

## Updating while the server runs
An update with only `BepInEx` files - most client plugins - installs with the server running, since the server never reads them. One with files the server reads (anything under `user\mods`) waits for the server, and its card and the downloads bar offer **Restart server to install**. It asks first, because anyone in a raid is dropped. Once that install's downloads finish, the server stops, everything waiting installs - and anything you queue while it's down - and the server starts again the way the Server page's **Start** does, even if an install fails. A Fika headless client running from the same folder is closed with it and started again after. The game is never closed: while it runs from the folder, everything keeps waiting.

To have it happen by itself, set **When an update finds the server running** in Options, under Updates, to **Stop, install and start again by itself**. It then stops the server only when Fika says nobody is in a raid, asking again every minute. A server that can't say - no Fika, say - is waited for as before.

> [!NOTE]
> Before anything is queued, the app asks you to open the mod's page on sp-mod first - same as installing manually, and it keeps mod authors' page views and instructions in the loop.
