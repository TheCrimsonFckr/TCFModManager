using TCFModManager.Core.Services;

namespace TCFModManager.Core.Tests;

// The parts of a range written the way the app's English RangeWording writes them.
internal static class RangeText
{
    public static string? Of(string? constraint) =>
        SptVersionRangeFormatter.Read(constraint) is { } parts ? Of(parts) : null;

    public static string Of(SptVersionBounds bounds) => Of(SptVersionRangeFormatter.Read(bounds));

    private static string Of(IReadOnlyList<SptRangePart> parts) => string.Join(", ", parts.Select(p => p.Shape switch
    {
        SptRangeShape.Any => "any version",
        SptRangeShape.AndLater => $"{p.From}+",
        SptRangeShape.NewerThan => $"newer than {p.From}",
        SptRangeShape.UpTo => $"up to {p.To}",
        SptRangeShape.Between => $"{p.From} - {p.To}",
        SptRangeShape.AfterUpTo => $"after {p.From}, up to {p.To}",
        _ => p.From,
    }));
}
