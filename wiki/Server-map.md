An optional page - **off by default**, turned on in Options - that connects to a **shared SPT server** and shows what that server runs, so you can be ready before you launch rather than after a raid fails to load.

- **The host shares the server** from their own TCF Mod Manager: **Options - Fika and servers - Share this server with other PCs**. A player joining needs only this page. The Server Map addon does the same for a server that runs without the app open.
- **Nothing about your install is sent without asking.** Connecting asks the server who it is. The page asks once whether to **Share** this machine on the server's map; say no and nothing is sent. **Options - Server map connection** has the same answer as a switch, and the name the machine shows.
- **The server serves a list, never files.** Mods are still only ever downloaded from sp-mod.com. A server that could push files at you would break the one rule this app is built on, so there is no route for it to do so.
- **Certificates are pinned on first use.** SPT serves a self-signed certificate, so the app remembers the exact one your server presented and tells you if it ever changes - which is what a machine-in-the-middle would look like. Trust the new one or refuse it.
- **A shared key** guards everything but the handshake. The operator gives it to you; on the server's own machine the app finds it by itself.
- **LAN-only, for the operator.** On the server machine, **Options - Share this server with other PCs - Only answer this network** makes the server refuse every request from outside its own network - Tailscale peers still count as inside.

**Connecting fetches the list for you** and saves it as a read-only mod list, marked as coming from that server; it is fetched again on its own whenever the server's revision moves. **Fetch again** asks for it even when the revision hasn't moved, for a copy you have edited or deleted.

Saving is not applying. From there it is an ordinary list - **Open in Mod lists** previews it, then apply it or keep your own alongside it - and the Profile page's check compares against it before you launch. Switch on **Keep up with the server automatically** and the app applies it for you; see [Keep up with the server automatically?](Server-Map-joining#keep-up-with-the-server-automatically). Anything it needs you to decide shows under **Needs you** at the top of the page.

**The map** lists every machine that shares itself with the server: yours first, marked *This machine*, then the server, then whoever is in game or has the app open. Each card has one status line - up to date, or how many mods need something - and lists what needs doing one mod per row, with the same badges as the Mod lists preview. **All mods** groups the rest into on the list and not on the list. Right-click a card to copy its mod list or what's missing. When your own card is behind, **Review and install** takes you to the fix. Only machines running this app appear.

## If you run the server
[If you run the server](Server-Map-hosting) carries the operator guide - sharing, the key, the ports, and when you'd want the addon. The mod list half - capturing, pruning, publishing, and the one thing not to apply on the machine that hosts - is on [Mod lists](Mod-lists).

> [!WARNING]
> Client and server must be on the same SPT line: a 4.1 client cannot join a 4.0.13 server, and that is SPT's rule rather than this app's. A published list only ever reaches people already on your version.

The whole Server Map guide - sharing a server, publishing a list, joining and troubleshooting - starts at [Server Map guide](Server-Map-guide).
