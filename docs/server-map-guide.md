# Server Map addon

**This addon is retired. You don't need it any more.** TCF Mod Manager 2.0.0 and later share a
server with other PCs by themselves, and the addon gets no more updates. Servers that still have it
keep working.

## Setting up a server

Nothing to download here. In TCF Mod Manager on the server's PC: **Options** → **Fika and servers** →
switch on **Share this server with other PCs**. The wiki has the rest:
[If you run the server](https://github.com/TheCrimsonFckr/TCFModManager/wiki/Server-Map-hosting).

## Moving off the addon

Once your players have TCF Mod Manager 2.0.0 or later:

1. In TCF Mod Manager on the server's PC, open **Installed** and remove **TCFMM Server Map**. If the
   server is running, the app offers to stop it first.
2. Start the server.
3. Switch on **Share this server with other PCs** in **Options** → **Fika and servers**.

**Keep `TCFModManager\data\ServerMap\`.** Your key, your list and who owns which profile are there,
and they all carry over.

If friends join over the internet, forward the sharing port as well as SPT's. It's SPT's port plus
one, 6970 unless you changed SPT's.

## Joining a server

Nothing to download. In TCF Mod Manager: **Options** → **Pages** → switch **Server map** on, then
**Options** → **Fika and servers** → **Server map connection**, fill in the address, port and key
the host sent you, and press **Connect**.
