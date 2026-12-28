namespace TCFModManager.Core.Services;

//
// This app's own listing on sp-mod.com. It is a real, published mod page like any other - the
// self-updater downloads from it through the same public API and the same download link a person
// clicking "Download" on that page would get, and Browse hides it purely so the manager doesn't
// list itself among the mods it manages.
//
// Kept as one set of constants so the updater and the Browse filter can never drift apart.
//
public static class SelfMod
{
    // The sp-mod.com mod id. Everything else here is derivable from the API given this.
    public const string ModId = "2945";

    // The mod's GUID on sp-mod.com. Not used for the update check (which goes by id) - it's here so
    // anything matching installed mods against the catalog can recognise this listing as "us".
    public const string Guid = "com.tcf.tcfmodmanager";

    public const string Name = "TCF Mod Manager";

    // Fallback only. The live Mod.DetailUrl from the API is preferred wherever one is available,
    // so a slug change on sp-mod.com doesn't leave the app pointing at a dead link.
    public const string ModPageUrl = "https://sp-mod.com/mod/2945/tcf-mod-manager";

    // The full guide. The wiki is the one place it is kept; the sp-mod page only covers installing.
    public const string WikiUrl = "https://github.com/TheCrimsonFckr/TCFModManager/wiki";

    public const string RemoveAddonUrl = WikiUrl + "/Server-Map-hosting#stop-using-the-server-map-addon";

    public const string CodePasteUrl = "https://codepaste.sp-mod.com/";

    // A channel in the SPT Discord, from the title bar's Discord button (OPEN-76 R4).
    public const string DiscordUrl = "https://discord.com/channels/875684761291599922/1585234985684566046";
}
