namespace TCFModManager.Core.ServerMap;

//
// Where a server is and what certificate it is expected to present.
//
// The address is a user setting, never read from the install's own config: on a Fika install
// SPT_Data/Server/configs/http.json is stale, because Fika overrides the binding at runtime from
// its own fika.jsonc - and the value it writes there is 0.0.0.0, a bind address rather than one a
// client can dial. The same address the user already types into the SPT launcher is the honest
// source, so that is what the Options page asks for.
//
public sealed record ServerMapEndpoint(
    string Host,
    int Port,
    string? PinnedThumbprint = null,
    string? SharedKey = null,
    int? AppPort = null)
{
    public const int DefaultPort = 6969;

    // The header every route except the handshake is gated on. See ServerMapKey on the server side.
    public const string KeyHeaderName = "X-ServerMap-Key";

    // Where the host's TCF Mod Manager answers: SPT's port plus one, unless the host picked another.
    public int SharingPort => AppPort ?? DefaultSharingPort(Port);

    public static int DefaultSharingPort(int sptPort) => sptPort < 65535 ? sptPort + 1 : sptPort - 1;

    public bool HasPin => !string.IsNullOrWhiteSpace(PinnedThumbprint);

    public bool HasKey => !string.IsNullOrWhiteSpace(SharedKey);

    //
    // https://host:port, with an IPv6 literal bracketed. UriBuilder does not do that for you:
    // given "::1" it produces "https://::1:6969", which does not parse.
    //
    public bool TryGetBaseUri(out Uri uri) => TryGetUri(Port, out uri);

    public bool TryGetSharingUri(out Uri uri) => TryGetUri(SharingPort, out uri);

    private bool TryGetUri(int port, out Uri uri)
    {
        uri = null!;

        if (string.IsNullOrWhiteSpace(Host)) return false;
        if (port is <= 0 or > 65535) return false;

        var host = Host.Trim();

        if (host.Contains(':') && !host.StartsWith('[')) host = $"[{host}]";

        return Uri.TryCreate($"https://{host}:{port}", UriKind.Absolute, out uri!);
    }
}
