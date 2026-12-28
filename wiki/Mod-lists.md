A **mod list** is a named set of mods and the versions of them you run. Capture what you have now, switch between sets, send one to a friend, or follow the one a server publishes. It records mods and versions, never files, so capturing is instant however big your install is.

**New list → From what's installed…** saves whatever is enabled right now, under a name you give it; **New list → Empty list…** starts one with nothing on it, for building a list by hand. Pick a list on the left and its name, **Preview** and a **⋯** menu sit at the top. **Preview** works out what applying it would do, and nothing moves until you press **Apply** - which takes Preview's place once a plan is showing, so the button is always the next step. The list you follow - your own active list, or the one a server sends you - opens straight into its plan, with **Check again** in Preview's place; when it already matches, you see its contents and a line saying so. The preview starts with coloured counts - *1 missing* in red, *2 incorrect versions* in amber, *1 disabled* in blue, *72 correct* in green, and grey for anything you have to fetch yourself, anything it would set aside and pinned mods. Every row below reads like the list itself - name, folder, version, scope - with a badge in the same colours and the icon the Installed page uses for that state. An incorrect version shows the move, *3.0.0 → 3.1.2*, and the Apply button says what it is about to do: *Install 1 mod*, *Install 2, update 1*, or *Update 1, downgrade 2* when the list names older versions than you have.

Every list's contents show the same badge on each row against this install - *Missing*, the version move, *Disabled*, *Correct* - with a line above counting them, so you can see where you stand before pressing anything.

**Saved lists**, on the left, sorts your lists into **Serving**, **Following**, **Your lists**, **Imported** and **From server**, newest first. Hover a list for its full detail. A yellow dot marks one that needs a look - changed since it was served, mods newer here than on it, Where it goes warnings, or this install not matching a list you follow - and its tooltip says which. A list gets its dot once you've opened it.

**Apply** downloads what the list names and you do not have, enables what you have but had switched off, and moves anything the list does not name into the disabled folder. A mod is always installed, enabled or set aside whole, both halves together. **Nothing is ever deleted.** If Apply can't fetch anything at all, the plan stays up with a red **Nothing was installed** bar naming each mod and why. Setting a mod aside is the same move the Installed page's disable button makes, and it is near-instant however large the mod is. When a profile holds something from a mod the list would set aside, Apply asks first and offers to clean the profile once the list is applied - see [Installed](Installed#profiles-are-checked-before-mods-go).

**Pin** the mods you want kept whatever list you apply - a HUD, a sound pack, the quality-of-life mods that don't belong on any one list. A pinned mod is never set aside: Preview lists it as **Pinned** instead, with a button to unpin it. Pin from that Preview row, or with **Pin** on the mod's opened card on the Installed page. A pinned mod shows a pin under its disable button on Installed, beside its name in any list's contents, and on its Browse card. Pins belong to your install and never travel with a list you share.

**Lists that follow updates.** When the downloads finish, each of your own lists that names a mod you just updated moves to the version now installed and goes up one revision, and the download card says which lists moved (*Also updated in 2 lists: Fika night (rev 5, served)*). The list you serve goes out to the Server map again straight away. Entries with no version stay that way; a dependency the update brought in joins the list with its parent's *who it's for*. Going back to an older version, Undo or downloading the same version again changes no list. If the list is open on Mod lists with unsaved edits, they are kept and the same versions move in them too. Turn it off with **Mod lists follow updates** in Options, under Updates.

**Your own list behind your install.** With **Mod lists follow updates** off, or for a mod updated outside the app, your list still names the old version. On the list you follow or the one you publish, Preview doesn't roll it back: the row reads *Newer here*, Apply leaves it alone, and a bar offers **Refresh versions**, which takes only those newer versions onto the list. Then **Save** (and **Serve** it again, for the list you serve). Any other list downgrades it, and the Apply button says so.

**Also needed.** Preview asks sp-mod what the mods on the list need, and lists any the list doesn't name under **Also needed**, with what needs each one - to install, to enable, or to keep on when the list would otherwise set it aside. Ticked ones go with the apply; untick any you don't want. They are not added to the list itself unless you tick **Also add the ticked ones to this list** (your own lists only). One already installed at another version is left as it is - the Dependencies and Conflicts page judges versions. An addon's own mod is offered here too when the list doesn't name it, at the newest version every listed addon accepts. On a served list, a mod the list puts on another machine reads *Needed here by …*, and one the server already runs as a server-only mod (APBS for PBT, say) is met there and not offered. If sp-mod can't be reached, Preview says so and you can still apply.

**Undo last apply** (bottom left) takes back what the last apply did: mods it installed or turned on are turned off, mods it turned off come back on, and mods it moved to another version go back to the one you had. Mods you've installed since stay on, and so do pinned ones. If a profile holds something from a mod it would turn off, it asks first, as Apply does. There is one undo point, kept up to date for you: applying a list replaces it, and using it clears it.

> [!WARNING]
> The disable half needs the game and the server closed - BepInEx holds the files it has loaded open. Preview says so before you apply. With only the server running, **Stop the server, apply and start it again** under that warning asks first, stops the server, applies the list, and starts the server again once the list's downloads have installed.

## Editing a list
The pencil next to a list's name renames it (Enter saves, Esc cancels). Everything else you do to the list as a whole - export, copy, publish, refresh, stop following, delete - is in its **⋯** menu.

Each mod on a list is a card: its author, downloads and category, its sp-mod summary and badges, with folder, version and remove at the top right and its scope toggles at the bottom right. **Compact**, above the list, switches to one short row per mod - easier to scan on a long list - and **Cards** switches back. The choice is remembered.

Above the mods sit a search box, a sort - A-Z, Z-A, **Last added** (newest first; entries added before v1.29 come after, by name) and **Needs attention first** (warnings, then hints, then mods not correct here) - and the filter toggles: **Server**, **Client** and **Headless** show the entries that go to any machine you tick, and **Needs attention** only the rows the sort puts first - a warning or hint, or not correct here.

Changing what's on it is three steps, and they are separate on purpose:

1. **Add mods**, a row's scope toggles and the **X** on a row change the list on screen only.
2. **Save**, on the bar that appears above the mods while there are changes, writes the list. **Discard** throws the changes away. No downloads, nothing moved - the only thing Save changes is what the list says.
3. **Apply** is the only thing on this page that touches your game folder.

**Add mods** offers what is installed here *and* the whole sp-mod catalog, so a list can name a mod this machine has never had. The installed tab filters by your groups from the Installed page and sorts by name or most recently installed; the sp-mod.com tab filters by category and to your SPT version, and sorts by downloads, last update or name. Mods already on the list are hidden unless you untick that. A mod added from the catalog is left unlocked - it means "the newest published version", because a version nobody here has run is not a version anybody has tested. **Refresh versions** re-reads the versions of every mod on the list that is installed here, for after an update round has moved a dozen of them.

Preview and Apply are switched off while there are unsaved changes, and the page says why: they work off the stored list, and running them against something the panel no longer agrees with is the one genuinely confusing state this page can reach.

## Sharing a list
**Export** (in the list's **⋯** menu) writes a `.tcfmodlist` file. Send it to whoever you like; **New list → Import a file…** reads it back.

What travels is a manifest - "install mod 2426 at version 5" - and never mod files. The receiving app downloads from sp-mod.com exactly as it would for any other install, which is faster than anything a person could serve you, costs the sender no bandwidth, raises no redistribution question, and keeps the mod author's download count honest.

- **A list you imported is read-only**, and so is one a server served you - a short *Read only* notice above its mods says so (hover it for more). **Make a copy** on that notice (or in **⋯**) turns it into one of your own, pointing back at where it came from.
- **Mods the catalog cannot resolve** - GitHub-only mods, hand-built things - are listed by name rather than quietly dropped, so you know what to go and fetch yourself.
- **A locked version that has since been withdrawn** asks rather than failing: it offers the nearest version and lets you untick anything you would rather skip.

## Configs in a list
A list can carry mod configs as well as mods. On your own list, the settings button beside a mod's **Server / Client / Headless** tags opens its configs:

- Tick the config files to send. Each goes as the whole file, and players choose how to take it. A file that looks like it holds a path, a web address or a password starts unticked.
- Documents a server mod keeps in a folder of its own, such as SAIN's presets, go as whole files.
- Save the list to keep them. The mod shows a **Configs** badge. The settings button only shows for mods that have a config file on your install. **Refresh configs** captures the files again from your install. **Offer configs** off keeps them on the list but out of anything you publish or export.
- Publishing or exporting shows what goes out first. A list can carry at most 1 MB of configs.

Configs go to players only, never to a headless. A server mod's configs go too. On a player that doesn't run that mod's server half, they're kept with the list for playing offline later, not applied.

On a list someone else made, imported or served to you, **Configs from this list** shows above its mods, folded away with **Take configs from this list** on its header; open it for the rest:

- **Take configs from this list** turns them on or off. Turning it off asks whether to keep the settings or put your originals back.
- By default each mod's configs are merged into yours: only the settings the list changed from the mod's defaults are set. Your keybinds, colours and other settings stay, and so does any setting you've changed yourself since the list set it (**Use the list's** takes the list's value). Each mod has two ticks, under **Merge changes** and **Replace file**. Untick one to free the other; replacing makes that mod's files match the list's.
- **Apply configs** applies them now, and applying the list does it after its installs. The game and server need to be closed.
- Your own file is copied aside the first time a list changes it. **Put my originals back** restores it and stops taking the list's configs. That also undoes changes you've made to the file since, so a copy of it goes in `data\configBackups\` first.

## Importing a list from sp-mod
sp-mod has Mod Lists of its own, and **New list → Import from sp-mod** brings one in by its address. Paste the link - a private list's share link works too - press **Read list**, and see everything on it before anything is saved. **Find lists on sp-mod** opens the site's lists page, where you can search and filter by SPT version; copy a list's address, come back, and the box fills itself.

The review sorts the list into what each entry is, with a tick on every row:

- **Parent mods missing** - an addon on the list whose mod isn't. An addon does nothing without its mod, so these are ticked for you.
- **Mods** and **Addons** - what the list holds, at the version its page shows.
- **Dependencies to add** - mods the list needs but doesn't name, with what needs each one. One with no version for the SPT is shown but can't be added. When the mods that need one disagree on its version, it says which wants what.
- **No version for your SPT** - see below.

A list on sp-mod doesn't store versions: its page shows each mod's newest version for the list's SPT, or the newest outright when it names none. If that isn't the SPT you run, switch on **Use versions for SPT x** and every mod moves to its newest version for yours, each addon to the newest that fits its mod. Anything with nothing published for your SPT goes under **No version for your SPT**, unticked.

**Create list** stores it as an imported list - read-only, like any list you didn't write - and applying it only adds: it installs and enables what it names and sets nothing aside. **Refresh from sp-mod** (in **⋯**) reads the page again and shows what was added, removed or changed before updating, keeping the rows you unticked last time; importing the same list again does the same. **Open on sp-mod** opens its page. sp-mod's page doesn't say which machines a mod is for, so an imported list's entries start as **Not checked yet**. Once you apply it, each one takes the scope its installed files show, the same way a captured list's do, and a refresh keeps it.

## Who each mod is for
Every entry names the machines it is for. It is worked out for you at capture time from where the mod's files actually live, and shown on every row. Change it with the **Server**, **Client** and **Headless** toggles on the right of the row - any combination, and one always stays on. The same toggles above the list show the entries that go to any machine you tick.

| Scope | Who gets it |
| --- | --- |
| Server + Client + Headless | Everything. A mod with both halves, by default |
| Server + Client | The server and the players; not the headless |
| Server + Headless | The server and the headless; not the players |
| Client + Headless | Every machine running the game. A plugin, by default |
| Client only | Players only - HUD tweaks, sound packs, anything drawn at a person |
| Headless only | The headless box alone |
| Server only | The server's own mods - `fika-server` and friends |

What is in the name gets it; what is not, does not. Nothing on disk separates a bot overhaul from a HUD widget - both are a DLL in `BepInEx\plugins` - so a capture gives every plugin to the headless and you take away what it does not need. That direction is deliberate: a headless carrying a spare mod costs nothing anyone can see, while one missing an item or bot mod is felt by everybody in the raid it is hosting.

### Where it goes
Rows get a **Where it goes:** line when something about the list says a mod belongs somewhere else:

- **A Fika sync addon on sp-mod** for a mod on the list, and not on the list - **Add it** puts it on at the mod's scope, without the server.
- **An addon sent to machines its mod isn't** - widen the mod, or narrow the addon.
- **A dependency left off a machine** where something that needs it loads. A server-only dependency is met by the server, so it never asks.
- **Nothing that needs this goes to the headless** - a library can come off it.
- **Nothing to load there** - a server-only mod sent to clients, or a plugin sent only to the server.
- **Bots carry this mod's items** - an item mod taken off the headless, which spawns the bots.
- **What another mod's page says about this one**, and **the headless needs only the sync**.

The most important one shows on the row with its fix; the others are in its tooltip. Nothing changes until you press the button and save, and **Keep** hides the line on that list. Dependencies are asked of sp-mod in the background for lists you can edit, so those lines can arrive a moment later.

#### Headless advice
Many mod authors say on their sp-mod page whether a mod belongs on a Fika headless - VRAM Cleaner's install steps say *Don't install onto a fika headless client*. The page reads each mod's description and shows what it says, quoting the author:

- **Keep off headless** - the page says not to put it on a headless, and this entry still sends it there. **Make it Client only** (or **Server + Client** for a mod with a server half) beside the scope does what the page says.
- **Headless needs it** - a badge when the page says the headless needs it. If you've taken the headless off that entry, it shows as a warning with a button to put it back.
- Anything else the page says about a headless is in the row's tooltip.
- **Keep** beside a Keep off headless hint hides it for that list on this PC, if you want the headless to have the mod anyway. It comes back if the mod's page changes its advice.
- An addon uses its own sp-mod page first, and its mod's page when its own says nothing about a headless; the tooltip says which.

Nothing changes until you press the button and save. The **Needs attention** toggle above the list shows the rows with something to act on, and a capture tells you how many there are. Descriptions are read once and remembered, and read again when the mod's page changes. On a list you can't edit, the advice shows without the buttons.

**What a headless takes.** A headless that also runs the server - the headless started from the server's own SPT folder - takes everything naming the server or the headless. A headless on its own machine takes only what names the headless, plus a **Server + Client** or **Server only** mod when something it runs needs it or its sp-mod page says the headless does. **Server + Client** is how you say the server and the players need this and the headless does not.

> [!NOTE]
> Scope narrows a list a server served you, and on a dedicated headless your own lists too. Anywhere else **your own lists describe your own install and apply whole** - which matters if you host and play on the same machine, see below.

## If you run the server
Publish on the PC the server runs on, with its server shared - see [Share my server with other PCs?](Server-Map-hosting#share-my-server-with-other-pcs). The steps here are the mod list half.

1. **Capture the list on the machine the server runs on**, so the server's own mods are in it and scoped `Server only` for you.
2. **Prune it for the people receiving it.** Take the headless off anything it does not need; leave the players everything they do.
3. **Publish to this server** (in the list's **⋯** menu) makes it the list the server serves. It moves under **Serving** in Saved lists.
4. **Edit, Save, Preview, Serve** to hand out a new version. On the server machine the served list is served, never applied: **Preview** shows mods newer here than on the list and what the machines on the Map will get that they don't now - added, removed, version and scope changes - and **Serve** sends it. Nothing on this install changes. The revision moves only when what you serve actually changed.

On the joining side, a served list is stored read-only and marked as coming from that server. **Refresh from server** (in **⋯**) asks for it again whether or not the revision has moved - for a copy you doubt - and names what came back. It installs nothing; applying is still a separate step.

> [!NOTE]
> The list you serve never touches the server's own mods. If you also play from the server's folder (the plays-here switch under **What this machine is** in Options), **Apply as a player** takes the list's player mods the way someone joining would - it sets aside nothing the list doesn't name. If the server shares its install with a headless and nobody plays there, the button is **Apply on this headless**: it switches off the mods only players need, installs or switches on what the server and the headless need, and leaves the rest alone.

Want a list of the whole server box as well? Keep it as a second list of your own and apply it as usual - lists are cheap, a manifest rather than a copy of anything.

## Following a server and your own list at once
Both can be active, and both sit under **Following**. Following a server does not cost you the personal list you were already following, and applying a list of your own will not sweep away what the server requires - the mods it asks for are spared.

A list a server hands you **never disables a mod it doesn't name**, whatever its author chose. An operator writing a list is describing their install; applying that verbatim on your machine would set aside mods the server has never heard of and has no opinion about. A mod the list names and keeps off this machine is set aside, though - except a server-only mod on a player, which may be their own solo server.

## Profiles and lists
Give a profile a **playlist** - the mod list it is played with - and the app keeps the two together: handy when one install holds a heavily modded profile and a lighter one, or a profile for each server you play.

- **Set it** on the Profile page: **Playlist**, under the profile picker - on the Play card, or on Profile stats when the Play card is off - lists your own lists (not one a server sends you), and **No playlist** clears it. Or pick **New profile with this playlist** in a list's **⋯** menu here: the list is applied first, then New profile opens on the Play card, and the profile it makes gets the list as its playlist. Under a list's name, *Playlist of …* names the profiles it belongs to.
- **Play** a profile whose playlist isn't what's installed and the app asks *Apply {list} first?*, with how many mods it would turn on, turn off and download. **Apply and play** turns them on and off right there - stopping the server first and starting it again if it's running - and then plays. A list that needs downloads opens here on its preview instead, and Play carries on once you apply it. **Play anyway** plays as things are. Quick play and the desktop shortcut ask the same.
- **Apply a list** here and the Play card switches to the profile you last played with it, else its first.
- **Left alone while another list is in use.** A profile whose playlist is another list is never warned about, cleaned or offered put-back, and Diagnose doesn't flag it: its items belong to mods on its own playlist.
- **The first time** you play a profile with no playlist while one of your lists is in use, and you have at least two, the app offers to make that list its playlist. **Play without a playlist** doesn't ask about that profile again; tick *Don't offer this for any other profile* to stop the offer altogether.

Playlists are for profiles on this PC. The app offers to apply one first only when you play from the Play card: the headless's profile and games started from SPT's launcher aren't covered.

**Players who connect** to your Server Map server see each profile's playlist, when your server is shared from the app: with **Play on the connected server** on, open the profile picker on the Profile page and it's under each profile that has one. Only you, on the server's PC, can change it. With **Hide other machines' profiles** on, they see it only for their own.

> [!WARNING]
> On SPT 4.0 and 4.1 up to 4.1.6, SPT's own clean-up in core.json (`removeModItemsFromProfile`, `removeInvalidTradersFromProfile`) runs over every profile each time the server starts, so starting the server with another list deletes a profile's items from mods that list doesn't have. Leave it off - the Play card warns while it's on. With it off, SPT only skips loading such a profile for that run and leaves the file as it was.
