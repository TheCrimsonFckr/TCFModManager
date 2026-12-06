namespace TCFModManager.Core.Services;

public enum RaidState
{
    None,
    Running,

    // The server didn't answer one of the two questions: no Fika, an error or a timeout.
    Unknown,
}

//
// OPEN-87 A-Q2 and spike S1: whether anyone is in a raid on this server, before it is stopped by itself.
// A raid is running when /fika/presence/get lists anyone in a raid, or /fika/headless/get a headless
// hosting one. No raid needs both answers.
//
public static class FikaRaids
{
    public const int InRaid = 1;

    public static RaidState From(IReadOnlyList<FikaPresence>? players, IReadOnlyDictionary<string, int>? headlesses)
    {
        if (players?.Any(p => p.Activity == InRaid) == true) return RaidState.Running;
        if (headlesses?.Values.Any(state => state == FikaHeadless.InRaid) == true) return RaidState.Running;
        return players is null || headlesses is null ? RaidState.Unknown : RaidState.None;
    }

    public static async Task<RaidState> AskAsync(SptLauncherApi api, CancellationToken ct = default)
    {
        var players = await TryAsync(() => api.FikaPresenceAsync(ct), "presence").ConfigureAwait(false);
        var headlesses = await TryAsync(() => api.FikaHeadlessesAsync(ct), "headlesses").ConfigureAwait(false);
        return From(players, headlesses);
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T>> ask, string what) where T : class
    {
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidDataException)
        {
            AppLog.Debug("Launch", $"the server didn't answer for {what}: {ex.Message}");
            return null;
        }
    }
}
