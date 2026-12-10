Turn a mod off for a run without uninstalling it. Nothing is deleted, and nothing is lost.

Disabling moves the mod into a `.disabled` copy of the folder SPT loads it from - `user\mods` becomes `user\mods.disabled`, `BepInEx\plugins` becomes `BepInEx\plugins.disabled`. SPT doesn't look in those folders, so the mod simply isn't loaded. Enabling moves it straight back where it came from.

Its own files travel with it, server configs included, and client settings in `BepInEx\config` are never touched - so switching a mod off and back on again loses no settings.

A mod that shares its folder with other mods (see [Installed](Installed#mods-that-share-a-folder)) moves only its own files. The other mods in the folder stay where they are.

**Addons.** Disabling a mod lists its enabled addons as well; **Disable these too** moves them with it. Enabling the mod later lists the addons that went with it - *disabled with* the mod - and **Enable these too** brings them back. An addon you disabled on its own is never offered. See [Addons](Addons#installed-addons).

**How to disable something**

- One mod, from its card, its List row, or its row in Groups view
- Several at once, with **Multi select** or Ctrl-click in any view
- A whole group, with its **enable all** / **disable all** / **invert** buttons

Disabled mods stay in the list with a red **DISABLED** tag, and the enabled or disabled filter pulls up either set on its own.

**You get a warning before you break something.** If disabling a mod would take away something another mod depends on - or if you enable a mod whose own dependencies are still switched off - the app lists what's affected and offers to carry those along. Dependencies are read from the mods themselves, so this works offline and covers mods you installed by hand that were never matched to a listing here. The dependencies listed on a mod's sp-mod page count too - plenty of authors only list them there - for mods this app installed and for hand-installed ones it can tie to their page (a confirmed version, **Link to sp-mod page**, or a GUID only one listing has). **Play** warns when a mod's listed dependency is turned off.

**Your profiles are checked first.** When a profile holds items, traders or skills from a mod you're disabling, the question names it and offers to clean it once the mod is off - see [Installed](Installed#profiles-are-checked-before-mods-go).

**Undo** puts the last change back.

**Updating or removing a disabled mod** doesn't need it enabled first. An update keeps it disabled. A removal takes it from where it is, and Undo puts it back disabled - see [Installed](Installed#removing-a-mod-can-be-undone). A mod with only part of it disabled comes out of an update whole and on.

> [!NOTE]
> Whether a mod is disabled is worked out purely from where it sits on disk. Move folders around by hand if you prefer - the app reads the result correctly on the next scan.
