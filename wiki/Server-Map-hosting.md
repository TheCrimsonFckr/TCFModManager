**If you run the server** - how do I...

- [Share my server with other PCs?](#share-my-server-with-other-pcs)
- [Find my server's key?](#find-my-servers-key)
- [Change my server's key?](#change-my-servers-key)
- [Publish a mod list to my server?](#publish-a-mod-list-to-my-server)
- [Stop a server mod being sent to my players?](#stop-a-server-mod-being-sent-to-my-players)
- [Serve a Fika headless only what it needs?](#serve-a-fika-headless-only-what-it-needs)
- [Update the list my server is serving?](#update-the-list-my-server-is-serving)
- [Let people connect from outside my network?](#let-people-connect-from-outside-my-network)
- [Keep it to my own network?](#keep-it-to-my-own-network)
- [See who is on my server?](#see-who-is-on-my-server)
- [Stop using the Server Map addon?](#stop-using-the-server-map-addon)

## Share my server with other PCs?

On the PC the server runs on, **Options** → **Fika and servers** → switch on **Share this server with other PCs**.

- **The first time, Windows asks** whether to allow TCF Mod Manager on your network. Allow it. If you said no, put it right in Windows Security → **Firewall & network protection** → **Allow an app through firewall**.
- **It shares while the app is open**, the tray included, and while this install's server is running. The line under the switch says which of those it's waiting for.
- **Send your players three things:** the server's address, its port, and the key shown in the same place. The address and port are the ones they already use in the SPT launcher; their app finds the sharing port by itself.
- **Players need TCF Mod Manager v2.0.0 or later.** Older versions can't find a server shared this way.

The app shares on SPT's port plus one, 6970 unless you changed SPT's. If something else uses that port, type another under **Sharing port** and tell your players: they enter it in the third box of **Server map connection**.

A server shared for the first time starts with **Only answer this network** on. Switch it off for friends over the internet.

## Find my server's key?

Every route except the handshake needs a shared key, so a stranger who finds your port cannot read
your list. It's shown on the server's PC in **Options** → **Fika and servers** → **Share this server
with other PCs**, and made the first time you switch sharing on.

It is in a text file in the app's data folder:

```
<...>\TCFModManager\data\ServerMap\servermap-key.txt
```

24 characters in six groups of four. Send it to your players along with the address and port. It is
compared with dashes, spaces and case ignored, so it does not matter how they paste it.

The key is generated **once**. After that it is left alone: restarting the server does not change it,
and neither does an update. The file is the key: whatever is in it is what the server expects.

**If TCF Mod Manager is on the same machine as the server**, you never need to open this file: the
app reads it and fills the key in on its own. See "How do I fill in my own server's details".

## Change my server's key?

**Options** → **Fika and servers** → **Share this server with other PCs** → **Generate a new key**, on
the PC running the server.

Everyone holding the old key stops being able to see what your server publishes the moment you press
it, so only do this if a key has gone somewhere it should not have and send the new one out
afterwards.

The server picks the change up on its own. **It does not need restarting.**

## Publish a mod list to my server?

1. Get the server's install the way you want it, then on **Mod lists** press **New list** and choose
   **From what's installed…** to make a list of what is there. (Or pick an existing list.)
2. Check the scopes see the next question. This is the step people skip and regret.
3. With the list selected, open its **⋯** menu and choose **Publish to this server**.

To send mod configs with the list, see [Configs in a list](Mod-lists#configs-in-a-list).

That writes the list into `TCFModManager\data\ServerMap\` on this machine. Nothing is installed,
enabled or disabled; no files on the game folder change.

The list is re-read whenever its file changes, so **publishing again takes effect without
restarting the server**.

The published list moves under **Serving** on the Mod lists page, so among a dozen personal lists
you can see which one other people are being handed.

From then on that list is **served, not applied**, on this machine. Its **Preview** shows mods newer
here than on the list and what the machines on the Map will get that they don't now - added, removed,
version and scope changes - and **Serve** sends it. Nothing on this install changes, so the list
never touches the server's own mods.

If you also play from the server's folder, **Apply as a player** takes the list's player mods the way
someone joining would, setting aside nothing the list doesn't name. If a headless runs from the
server's folder and nobody plays there, the button is **Apply on this headless** instead - see
[Serve a Fika headless only what it needs?](#serve-a-fika-headless-only-what-it-needs). Want a list of the whole server
box as well? Keep it as a second list of your own - a list is a manifest, so it costs nothing.

## Stop a server mod being sent to my players?

Mark it **Server only**.

The problem: your server needs `fika-server` and other mods living in `user\mods`, and they don't
belong on a player's machine. But
if you leave them off your list entirely, applying your own list on the server switches them off.

So every entry on a list has a **scope**, named after the machines that get the mod. What is in the
name gets it; what is not, does not.

| Scope | Who installs it |
|---|---|
| **Server + Client + Headless** | everything. A mod with both halves, by default |
| **Server + Client** | the server and the players, but not the headless |
| **Server + Headless** | the server and the headless, but not the players |
| **Client + Headless** | every machine running the game. A plugin, by default |
| **Client only** | players only. HUD tweaks, sound packs, anything drawn at a person |
| **Headless only** | the headless box alone |
| **Server only** | the server's own mods. `fika-server`, SVM |

A **Server only** entry is not fetched by a player, not counted as missing, and never appears in
their "you are behind" list.

Scope is worked out for you when you capture a list, from where the mod's files actually live. To
change one: select the list, find the row, and use its **Server**, **Client** and **Headless**
toggles. If the mod's sp-mod
page says it doesn't belong on a headless, or the list says it belongs somewhere else, the row says
so and offers the change - see [Where it goes](Mod-lists#where-it-goes). Then **Save**, **Preview**
and **Serve**.

The same three toggles above the list show the entries that go to any machine you tick.

## Serve a Fika headless only what it needs?

A headless runs the game but nobody sits at it. It needs the mods that decide how a raid goes - bots,
items, weapons, locations - and has no use for the ones that draw things at a player. Served a
player's list it installs a pile of HUD tweaks and sound packs it will never show anyone.

One list still covers everybody. The machine reading it takes the entries scoped to it.

- **Capture gives every plugin to the headless** (`Client + Headless`) and you take away what it does
  not need. Nothing on disk separates a bot overhaul from a HUD widget, so the guess goes the safe
  way: a headless carrying a spare mod costs nothing anyone can see, while one missing an item or bot
  mod is felt by everybody in the raid it is hosting.
- **A headless that also runs the server** (started from the server's own SPT folder) takes
  everything naming the server or the headless. **One on its own machine** takes only what names the
  headless, plus a server mod when something it runs needs it or its sp-mod page says the headless
  does. **Server + Client** is how you say the server and the players need this and the headless
  does not.
- **Sharing the server's install?** Select the list you serve on **Mod lists** and press **Apply on
  this headless**. It switches off the mods only players need and leaves alone anything the list
  doesn't name. It shows once **What this machine is** says a headless runs there and nobody plays.
- **Mods go whole.** A machine gets both halves of a mod or neither, and a mod the list keeps off a
  machine is set aside there.
- **The headless machine has to know what it is.** On that machine: **Options** → **What this
  machine is**. The app asks by itself when you set the install folder and it finds
  `FikaHeadlessManager.exe`; until somebody answers, the machine is treated as an ordinary player,
  which installs more rather than less.

Lists written before this keep meaning what they meant: **Client** used to mean "not the server",
because the server and a player were the only two machines a list could describe, so an entry written
then is read as **Client + Headless** now.

## Update the list my server is serving?

Edit the list, **Save** it, then **Preview** and **Serve**. That is all - the server picks up the
new file on its own. Preview shows what the machines on the Map will get that they don't now, and
**Serve** stays off while there is nothing new to send.

**The list you publish stays yours to edit.** A copy of it coming back off your own server never
replaces the original, so hosting and playing on one machine does not turn your own list read-only.

**Publishing moves the revision when what you published has changed.** That number is what tells
connected players their copy is stale: they see "the server is publishing revision 4; you have
revision 3" on their Profile page. Republishing an unchanged list changes nothing, so the number still
means something when it does move.

If somebody's copy looks stale anyway, they can press **Refresh from server** on the list itself,
which asks again whether or not the revision has moved.

## Let people connect from outside my network?

1. In **Options** → **Share this server with other PCs**, switch **Only answer this network** off.
2. Forward the **sharing port** (TCP **6970** unless you changed it) to the server's PC, as you did
   for SPT's own port.

If you are setting up SPT's port from scratch, in `SPT_Data/configs/http.json`:

- `ip` → `0.0.0.0`
- `backendIp` → your machine's LAN address
- allow TCP **6969** inbound, and forward it if you want people outside your network

Then give people your external address, the port, and the key.

## Keep it to my own network?

If only people at home - or on your Tailscale - ever play, turn on **Only answer this network** in
**Options** → **Share this server with other PCs** on the server machine. It starts on for a server
shared for the first time.

From then on every request from outside the server's own network is refused, even the
handshake, and the player sees *This server only answers machines on its own network*. It takes
effect straight away; no restart.

What counts as your network:

- the server machine itself
- the private ranges a router hands out - `192.168.x.x`, `10.x.x.x`, `172.16-31.x.x`
- **Tailscale** peers (`100.64.0.0/10`), so a group on Tailscale still gets in. ZeroTier uses
  private ranges already.

It only covers Server Map. Whether people can join the SPT server itself is still `http.json` and
your router.

The switch writes `TCFModManager\data\ServerMap\servermap.json`; `{ "lanOnly": true }` there by
hand does the same. If that file can't be read, every switch in it counts as on until it's put right.

## See who is on my server?

The **Server map** page on any machine connected to your server - yours included - lists every
machine that reports to it, with that machine first and your server next. 

Your server's own row comes from **TCF Mod Manager on the server machine**: connect it to your own
server and press **Share** like anyone else. The row shows what the app installed and keeps
a record of.

Each machine is asked once before it reports anything, so a player who says no simply is not on the
map. Machines that do not run TCF Mod Manager never appear.

The list lives in `TCFModManager\data\ServerMap\clients.json`. A machine not heard from for 30 days
is forgotten on its own.

## Stop using the Server Map addon?

The Server Map addon did the host's half before the app could, and it isn't updated any more. Players
can still connect to a server that has it. While it's there it does the sharing, and the app stays out
of the way.

Once your players have TCF Mod Manager v2.0.0 or later:

1. On **Installed**, on the server's PC, remove the Server Map addon - its folder is
   `TCFMM.ServerMap`. If the server is running, the app offers to stop it first.
2. Start the server.
3. Switch on [Share this server with other PCs](#share-my-server-with-other-pcs) in **Options**.

That leaves `TCFModManager\ServerMap\payload\` behind. It does nothing without the mod, so delete it
if you like.

**Keep `TCFModManager\data\ServerMap\`.** Your key, your list, the machines on the map and who owns
which profile are there, and they all carry over.

If friends join over the internet, forward the sharing port as well as SPT's - see
[Let people connect from outside my network?](#let-people-connect-from-outside-my-network) The addon
answered on SPT's own port.
