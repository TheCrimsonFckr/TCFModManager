using TCFModManager.App.Localization;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed record SptPill(string Text, bool OnOtherLine);

public sealed record SptPillSet(IReadOnlyList<SptPill> Latest, string? More, IReadOnlyList<SptPill> All)
{
    public static readonly SptPillSet Empty = new([], null, []);

    public static SptPillSet Build(
        IEnumerable<string?> constraints,
        IReadOnlyList<(int Major, int Minor)>? selectedLines,
        IReadOnlyList<SptRelease>? releases,
        string? installedSptVersion)
    {
        if (releases is not { Count: > 0 }) return Empty;

        var constraintList = constraints.ToList();
        var supported = SptReleases.Supported(constraintList, releases);
        var lines = selectedLines is { Count: > 0 } ? selectedLines : SptReleases.Lines(supported);

        var installed = SptProfileVersion.Read(installedSptVersion) is { } text && Version.TryParse(text, out var parsed)
            ? parsed
            : null;

        SptPill Pill(SptRelease release) => new(
            LocalizationService.Text(Strings.Browse_SptPlainFormat, release.Label),
            installed is not null && (release.Major != installed.Major || release.Minor != installed.Minor));

        var latest = lines
            .Select(line => SptReleases.NewestSupportedOnLine(constraintList, releases, line.Major, line.Minor))
            .Where(release => release is not null)
            .Select(release => Pill(release!.Value))
            .ToList();

        var all = supported
            .Where(release => lines.Contains((release.Major, release.Minor)))
            .Select(Pill)
            .ToList();

        var more = all.Count - latest.Count;
        return new SptPillSet(latest, more > 0 ? LocalizationService.Text(Strings.Browse_SptMoreFormat, more) : null, all);
    }
}
