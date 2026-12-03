**If you are joining a server** - how do I...

- [Turn the Server map page on?](#turn-the-server-map-page-on)
- [Connect to a server?](#connect-to-a-server)
- [Fill in my own server's details?](#fill-in-my-own-servers-details)
- [Tell the app this machine is a headless?](#tell-the-app-this-machine-is-a-headless)
- [Get the server's mod list?](#get-the-servers-mod-list)
- [Install what the server expects?](#install-what-the-server-expects)
- [Keep up with the server automatically?](#keep-up-with-the-server-automatically)
- [Keep my own mods as well as the server's?](#keep-my-own-mods-as-well-as-the-servers)
- [Check I am ready before I play?](#check-i-am-ready-before-i-play)
- [Find one mod on a long list?](#find-one-mod-on-a-long-list)
- [Show up on the server's map?](#show-up-on-the-servers-map)
- [See who else is on the server?](#see-who-else-is-on-the-server)
- [Stop showing up on the map?](#stop-showing-up-on-the-map)
- [Stop using a server's list?](#stop-using-a-servers-list)

How do I?...

## Turn the Server map page on?

It is off by default, because without a server running the mod there is nothing for it to show.

**Options** → **Pages** → switch **Server map** on. The **Server map connection** settings, under
**Fika and servers**, only appear while it is on.

## Connect to a server?

**Options** → **Fika and servers** → open **Server map connection**:

1. **Server address** the same address you put in the SPT launcher. Not `0.0.0.0`: that is a bind
   address, not one you can dial.
2. **Port** 6969 unless the operator says otherwise.
3. **Shared key** paste what the operator sent you.
4. Press **Connect**.

The **Server map** page in the sidebar then shows the server's name, its SPT version, and whether it
publishes a list.

## Fill in my own server's details?

When the app is on the server machine? You do not. If a Server Map server is installed on this machine,
the app finds its key file andfills the box in for you every time you open Options or the Server map page,
so it appears the first time you start the server without restarting the app, and it follows the
key if you rotate it.

**Use this machine's key** is still there for the one case that needs it: if you have typed a
different server's key into the box, the app leaves it alone rather than overwriting it, and that
button puts your own back.

On any machine that is not running a server, no file is found and the box stays empty which is
correct. A key belongs to one server.

## Tell the app this machine is a headless?

**Options** → **What this machine is**, directly under the install folder. Two switches: whether
anybody plays here, and whether this machine runs a Fika headless client. A dedicated headless box is
the second without the first.

The app asks the question by itself when you set the install folder and find `FikaHeadlessManager.exe`
at the top of it. **Ask me later** stores nothing and brings it back; until it is answered the
machine is treated as an ordinary player.

Nothing on disk tells a headless install from a player's one, so this cannot be worked out for you: a
headless has `SPT.Server.exe`, BepInEx and a game client exactly like a player's. If your headless
manager lives somewhere else, or is named something else, point **Options** → **Fika headless
launcher** at it - it does not have to be inside the install folder.

This narrows a list a server served you, and on a dedicated headless your own lists too. Anywhere
else your own lists apply whole, and nothing here changes what you can install by hand. Both switches
on is a setup Fika doesn't use - a headless runs from its own copy of SPT - so Options warns and the
machine is treated as a player.

## Get the server's mod list?

You do not have to ask for it. Connecting fetches it, and it is fetched again on its own whenever the
server's revision moves. **Fetch again** on the **Server map** page asks for it even when the
revision has not moved, for a copy you have edited or deleted.

The list is saved here as a new mod list, under **Following** on the Mod lists page (**From server** once you stop following it). It
stays exactly as the server wrote it you cannot edit it. If you want a version of your own, use
**Make a copy**. **Refresh from server**, on the list itself, is the same re-ask from the page where
the list actually lives.

## Install what the server expects?

The easiest way: let the app do it - see [Keep up with the server automatically?](#keep-up-with-the-server-automatically).

The quick way by hand: when you are behind, press **Review and install** on the Profile page's check or on
your own card on the Server map page. It opens the server's list with the preview already done.

Or by hand, like any other list:

1. **Mod lists** → select the server's list under **Following**.
2. **Preview** to see exactly what would change.
3. **Apply** to queue the downloads.

The preview shows coloured counts at the top - *1 missing*, *2 incorrect versions*, *1 disabled*,
*72 correct* - and a badge on every row in the same colours. An incorrect version shows the move,
for example *3.0.0 → 3.1.2*. The Apply button says what it is about to do: *Install 1 mod*.

Everything comes from sp-mod.com as usual, and you only get the entries meant for this machine: a
player is never asked to install `fika-server`, and a headless is not sent the mods that only draw
things at a person. Whether this machine is a player, a headless, or both is answered under
**Options** → **What this machine is**.

## Keep up with the server automatically?

Switch on **Keep up with the server automatically** - on the **Server map** page, under the server's
list, or in **Options** → **Server map connection**. The app offers it once, the first time it fetches
the server's list.

With it on, every time the app connects, and every 5 minutes while it runs (in the tray too), it
brings this machine in line with the server's list by itself:

- it installs and updates what the list names for this machine;
- it turns off mods the list keeps off this machine. If the game is running, that waits until it is
  closed.
- it turns off mods it installed for the server once the server takes them off its list. Mods
  you installed yourself and pinned mods are left alone, and nothing is ever deleted.

It never turns back on a mod you turned off, and it waits while Find the broken mod is running.

A few changes wait for you instead. They are listed under **Needs you** at the top of the Server map
page, and everything else goes ahead:

| What | Your choice |
|---|---|
| The list's version is no longer on sp-mod | **Install** the newest instead |
| A version not marked for your SPT | **Install anyway** |
| Turning off a mod whose items are in your profiles | **Turn off** (shows the profile warning first) |
| The list names an older version than you have | **Move back** |
| A conflict the update caused | **Undo** puts the last automatic update back |

**Skip** leaves that change alone until the server's list changes.

A notification says when it changed something or when something needs you, and the Server map page
shows what the last update did. On the Mod lists page the server's list says **Kept up
automatically**, with **Keep up now** in place of Preview and Install.

It is not offered on the machine that runs the server, or on one that publishes the list.

If the server's list carries configs and you take them, keeping up applies them too, once the game and
server are closed. Settings you changed yourself are kept and listed under **Needs you** with **Use the
list's** or **Keep mine**. **Configs…** on the Server map page opens the list to choose how they're
taken. See [Configs in a list](Mod-lists#configs-in-a-list).

## Keep my own mods as well as the server's?

You do not have to choose. A server's list and one of your own can be **active at the same time**,
which is what the two separate tick marks on the Mod lists page mean.

Following a server does not drop the personal list you were already following, and applying a list
of your own will not sweep away the mods the server requires they are protected from your own list's
tidy-up.

It works the other way too: a list a server hands you never disables anything of yours, whatever its
author chose. The server says what you need, not what you may not have.

## Check I am ready before I play?

Open the **Profile** page. It checks automatically, and **Check again** re-runs it.

| What it says | What it means |
|---|---|
| **Ready to join** | your install matches the list, at the versions it names |
| **Your install doesn't match this server** | it names exactly which mods are outstanding |
| **This server's mod list has changed** | the server publishes a newer revision than you hold fetch it |
| **Couldn't check the server** | it did not answer; you are compared against your last fetched copy |

It names what is outstanding, with versions where a version is wrong: *SAIN (3.0.0 → 3.1.2)*.
**Review and install** takes you straight to the fix.

It never stops you launching. If it says you are three mods behind and you want to try anyway, the
buttons still work.

## Find one mod on a long list?

A served list can run to eighty mods. Above the list contents there is a **search box**, a **sort**
(A-Z, Z-A, Last added, Needs attention first) and **Server**, **Client** and **Headless** toggles that
show the entries going to any machine you tick.

Search matches the mod's name, the name the list stored, and the folder it installs into so you
can find something by the folder name if that is what you know it by.

The header reads "12 of 76 mods on this list" while a filter is on, so a filtered view is never
mistaken for a short list.

## Show up on the server's map?

The first time you connect to a server with the Server Map mod 0.2.0 or later, the Server map page
asks **Share this machine with the server?**

- **Share** - from then on this machine reports once a minute while TCF Mod Manager is running,
  including when it is only in the tray.
- **Don't share** - nothing is sent. The page remembers the answer.

What is shared: the machine's name, what it is (server, player, headless), whether the game is
running, and the mods installed on it with their versions. Everyone holding the server's key can see
it. You are asked once per server, and again if the server's certificate changes.

**Options** → **Server map connection** has the same answer as a switch, **Report this machine to
the server**, and **Name on the map** - leave it empty to use the computer's name.

## See who else is on the server?

The **Server map** page lists every machine that reports to the server: your own first, marked
*This machine*, then the server, then whoever is in game or has the app open.

- A chip by the name: **In game**, **App open**, or **Seen** some time ago. Hover it for the exact
  time.
- One status line in the usual colours: up to date with the list, or how many mods need something.
- What needs doing, one mod per row, with the same badges as the Mod lists preview. Five show, and
  **and N more** opens the rest.
- **All mods** groups everything into **Needs something**, **On the list** and **Not on the list**.
- Right-click a card for **Copy mod list** or **Copy what's missing**.

It refreshes every minute while the page is open, and anything you opened stays open. **Refresh** sends your own report first, so your
card always shows what you see on your own screen.

## Stop showing up on the map?

**Options** → **Server map connection** → switch **Report this machine to the server** off. The
machine leaves the map straight away. Switching the Server map page off stops the reports as well.

## Stop using a server's list?

Delete it on the Mod lists page, or apply one of your own. To stop connecting altogether, switch the
**Server map** toggle off in Options the page disappears from the sidebar and nothing is
contacted.
