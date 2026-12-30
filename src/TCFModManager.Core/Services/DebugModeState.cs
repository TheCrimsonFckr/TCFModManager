using System.Globalization;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

// A list the app reads from sp-mod: what it holds, and the read running now, if there is one.
public sealed record DebugModeRead
{
    public required int Held { get; init; }

    public bool IsLoaded { get; init; }

    public bool IsReading { get; init; }

    // How far a read shown on screen has got. Null for the others.
    public int? Done { get; init; }

    public int? Total { get; init; }

    public TimeSpan? WaitingFor { get; init; }

    public DateTimeOffset? LastRead { get; init; }
}

public sealed record DebugModeDownload(string Name, string Version, string Status, double Progress, string? Message);

//
// What the app was doing when Debug mode was turned on, for the log (OPEN-104 D4).
//
public sealed record DebugModeState
{
    public const string Area = "DebugMode";

    internal const string TurnedOn = "turned on in Options";

    internal const int MaxDownloads = 30;

    public required string AppVersion { get; init; }

    public string? SptVersion { get; init; }

    public required string System { get; init; }

    public string? Wine { get; init; }

    public required DebugModeRead Catalog { get; init; }

    public required DebugModeRead Addons { get; init; }

    public bool QueuePaused { get; init; }

    public IReadOnlyList<DebugModeDownload> Downloads { get; init; } = [];

    public DateTimeOffset? SpModPausedUntil { get; init; }

    public bool SpModIsOff { get; init; }

    public required SpModRecentRequests Requests { get; init; }

    public IReadOnlyList<string> Lines()
    {
        var lines = new List<string>
        {
            $"{TurnedOn}: {SelfMod.Name} {AppVersion}, SPT {SptVersion ?? "not found"}, {System}{(Wine is { Length: > 0 } ? $", {Wine}" : "")}",
            $"mod catalog: {Text(Catalog)}",
            $"addons: {Text(Addons)}",
            $"sp-mod: {(SpModIsOff ? "requests switched off, " : "")}{(SpModPausedUntil is { } until ? $"paused until {Clock(until)}" : "not paused")}, {SpModRequestLog.Counts(Requests)}",
            $"downloads: {Downloads.Count} unfinished{(QueuePaused ? ", queue paused" : "")}",
        };

        lines.AddRange(Downloads.Take(MaxDownloads).Select(Text));
        if (Downloads.Count > MaxDownloads) lines.Add($"  and {Downloads.Count - MaxDownloads} more");
        return lines;
    }

    private static string Text(DebugModeRead read)
    {
        var doing = read switch
        {
            { IsReading: true, Done: { } done } => $"reading {done} of {read.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"}",
            { IsReading: true } => "reading now",
            { IsLoaded: false } => "not loaded",
            _ => "not reading",
        };

        if (read is { IsReading: true, WaitingFor: { } wait })
            doing += string.Create(CultureInfo.InvariantCulture, $", waiting {wait.TotalSeconds:0} s for sp-mod");

        return $"{read.Held} held, {doing}, last read {(read.LastRead is { } at ? Clock(at) : "never")}";
    }

    private static string Text(DebugModeDownload download)
    {
        var message = download.Message?.ReplaceLineEndings(" ").Trim();
        return string.Create(CultureInfo.InvariantCulture,
            $"  {download.Name} {download.Version}: {download.Status}, {download.Progress * 100:0}%{(message is { Length: > 0 } ? $", \"{message}\"" : "")}");
    }

    private static string Clock(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
