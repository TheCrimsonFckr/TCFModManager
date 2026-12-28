Server Map lets an SPT server publish the mod list it expects players to be running, so TCF Mod
Manager can tell someone what they are missing **before** they launch instead of after a raid fails
to load. It also shows **who is on the server**: every machine that
agrees to report, whether it is in game, and whether it has what the list asks for.

Both halves are in TCF Mod Manager:

**Share this server with other PCs** > a switch in Options, for whoever runs the SPT server.

**The Server Map page** > for anyone joining that server.

## Three things it does not do
- It never sends mod files. The server publishes a *list*; mods still only ever download from
  sp-mod.com. There is no route for a server to push you a file.
- It never reports anything about your install without asking. Connecting asks the server who it
  is. Your machine only appears on the server's map after you press **Share**, and only on that
  server - switch it off in Options and it leaves the map straight away.
- It never blocks you playing. The check on the Profile page says what it found and leaves the launch
  buttons working.

Client and server must be on the same SPT line a 4.1 client cannot join a 4.0.13 server, and that
is SPT's rule, not this app's. So a published list only ever reaches people already on your version.

## What it does not do yet

Worth knowing so you are not looking for it:

- **Machines that do not run TCF Mod Manager never appear on the map.** Someone who installs mods
  by hand is invisible to it.
- **One server per install.** The app connects to one server at a time.
- **A server can't change your install by itself.** Applying its list is something you press, unless you
  switch on [Keep up with the server automatically](Server-Map-joining#keep-up-with-the-server-automatically).

## Pages

- [If you run the server](Server-Map-hosting)
- [If you are joining a server](Server-Map-joining)
- [When something is wrong](Server-Map-troubleshooting)

The **Server Map addon** isn't needed any more. If your server still has it, see [Stop using the Server Map addon?](Server-Map-hosting#stop-using-the-server-map-addon)
