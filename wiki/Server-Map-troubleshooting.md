**When something is wrong**

- [The server does not have a published playlist](#the-server-does-not-have-a-published-playlist)
- [This server's certificate has changed](#this-servers-certificate-has-changed)
- [It says the key was rejected](#it-says-the-key-was-rejected)
- [My headless installed a pile of player mods](#my-headless-installed-a-pile-of-player-mods)
- [The map says the server mod needs updating](#the-map-says-the-server-mod-needs-updating)
- [My machine is not on the map](#my-machine-is-not-on-the-map)
- [It says the server only answers its own network](#it-says-the-server-only-answers-its-own-network)
- [It says the server is up but isn't shared](#it-says-the-server-is-up-but-isnt-shared)
- [Nothing answers at all](#nothing-answers-at-all)

## The server does not have a published playlist

The server is shared but is not publishing anything. Either the operator has not published
one yet, or the file did not land in `TCFModManager\data\ServerMap\`. Operators: check the file is
there, and that there is either exactly one `.tcfmodlist` in the folder or one named
`published.tcfmodlist` - several files with no preferred name is ambiguous, so the server serves
nothing rather than guessing.

## This server's certificate has changed

SPT serves a self-signed certificate, so the app remembers the exact one your server presented the
first time and checks it every time after. A change means one of three things:

- the operator reinstalled or moved the server, and it generated a new certificate - normal
- you are connecting to a different machine than you think
- someone is sitting between you and the server

The app shows both fingerprints and will not connect until you decide. Ask the operator whether they
expected it. If yes, **Trust the new certificate**. If you are not sure, do not.

**Forget this certificate** clears what is remembered, so the next connection starts fresh.

## It says the key was rejected

Keys are compared ignoring dashes, spaces and case, so a formatting difference is not the cause. Ask
the operator to re-read `servermap-key.txt` - it is regenerated only if the file is deleted, so a
mismatch usually means you have an old one.

## My headless installed a pile of player mods

It is reading as an ordinary player, which is what an unanswered machine is treated as. On that
machine: **Options** → **What this machine is**. If the app never asked, it did not find
`FikaHeadlessManager.exe` at the top of the install folder - point **Options** → **Fika headless
launcher** at the one you have.

Operators: check the list too. A row still scoped **Client + Headless** goes to the headless by
design - that is the capture default, and pruning it is the operator's job.

If the headless runs from the server's own install, select the list you serve on **Mod lists** there
and press **Apply on this headless**. A HUD mod left on can stop every raid from starting, with a
`NullReferenceException` naming it in `BepInEx\LogOutput.log`.

## The map says the server mod needs updating

The server is running an old version of the Server Map addon, which publishes a list but has no map.
Everything else - the list, the pre-launch check, Review and install - works as before. The addon
isn't needed any more: the host can
[remove it and share from the app](Server-Map-hosting#stop-using-the-server-map-addon).

## My machine is not on the map

Work through these:

1. Did you press **Share**? Check **Options** → **Server map connection** → **Report this machine
   to the server**.
2. Is the Server map page switched on? Reports stop when it is off.
3. Has this machine connected since the server's certificate changed? A new certificate is asked
   about again.
4. Press **Refresh** on the Server map page - it reports first, then reads the map.

## It says the server only answers its own network

The operator has turned on **Only answer this network**, and your machine is outside it. Either
ask them to turn it off, or join their network - Tailscale is the usual way.

If you **are** on the same network and still see it, the server may have an old Server Map addon that
can't see who is asking and refuses everyone. The host can
[remove it and share from the app](Server-Map-hosting#stop-using-the-server-map-addon).

## It says the server is up but isn't shared

SPT's server answered, and nothing is sharing it. On the host's PC:

1. Is **TCF Mod Manager open**, in the tray at least?
2. Is **Options** → **Share this server with other PCs** on, and does the line under it say *Sharing on port …*? If it names a problem, fix that first.
3. Did Windows Firewall get a no? Allow TCF Mod Manager in Windows Security → **Firewall & network protection** → **Allow an app through firewall**.
4. Joining over the internet? The sharing port has to be forwarded as well as SPT's, and **Only answer this network** has to be off.
5. Did the host pick another sharing port? Type it in the third box of **Server map connection**.

## Nothing answers at all

Work outwards:

1. Can you join the server in SPT at all? If not, sort that out first.
2. Is the address the one you use in the SPT launcher, and not `0.0.0.0`?
3. Is the server running, and is TCF Mod Manager open on the host's PC?
