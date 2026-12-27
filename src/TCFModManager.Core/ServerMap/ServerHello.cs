namespace TCFModManager.Core.ServerMap;

//
// The Server Map handshake, returned by GET /tcfservermap/hello.
//
// Answered without the shared key, because it is asked before the user has entered one. It is also
// what decides whether the Server Map page appears at all, so it has to be cheap and safe to poll.
//
// Lives beside the client rather than in Core/Models with the sp-mod DTOs (D4). The Server Map is
// meant to be a feature that owns its own files with a short, listed set of touch points on the
// rest of the app; a wire type shared with nothing else has no business being in the common bag.
//
public sealed class ServerHello
{
    //
    // Wire format version. A server speaking a protocol this build does not know is refused rather
    // than guessed at - a handshake that parses is not the same as one that means what we think.
    //
    public int Protocol { get; set; }

    public string? ModVersion { get; set; }

    // Null from a TCF Mod Manager host when the key was missing or wrong.
    public string? ServerName { get; set; }

    public string? SptVersion { get; set; }

    public bool RequiresKey { get; set; }

    // Whether the server publishes a mod list at all. False means the map works but there is
    // nothing to compare an install against.
    public bool HasList { get; set; }

    //
    // The published list's revision, carried on the handshake on purpose: the cheap probe the app
    // already makes to decide whether to show the nav item also answers "is there anything newer
    // than what I hold", so the list itself is only fetched when this moves.
    //
    public int? ListRevision { get; set; }

    //
    // The list's name and size, carried on the handshake so the page can say what is published
    // before anyone decides whether to fetch it. Null on a server that publishes nothing.
    //
    public string? ListName { get; set; }

    public int? ListEntryCount { get; set; }

    public List<string> Capabilities { get; set; } = [];

    // The host's TCF Mod Manager answered, not the Server Map addon (OPEN-101).
    public bool IsApp => Supports("app");

    public bool Supports(string capability) =>
        Capabilities.Contains(capability, StringComparer.OrdinalIgnoreCase);
}
