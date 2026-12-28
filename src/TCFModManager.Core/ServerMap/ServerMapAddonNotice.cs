namespace TCFModManager.Core.ServerMap;

public sealed record ServerMapAddonNotice
{
    // False when it is on the server this machine connects to.
    public required bool IsHere { get; init; }

    public string? Version { get; init; }

    public string? StubVersion { get; init; }

    public bool PartsDiffer { get; init; }

    public static ServerMapAddonNotice? For(InstalledServerMapMod? installed, ServerHello? connected)
    {
        if (installed is { Runs: true })
        {
            return new ServerMapAddonNotice
            {
                IsHere = true,
                Version = installed.PayloadVersion,
                StubVersion = installed.StubVersion,
                PartsDiffer = installed.StubBehindPayload,
            };
        }

        return connected is { IsApp: false }
            ? new ServerMapAddonNotice { IsHere = false, Version = ServerMapModVersions.PublishedAs(connected.ModVersion) }
            : null;
    }
}
