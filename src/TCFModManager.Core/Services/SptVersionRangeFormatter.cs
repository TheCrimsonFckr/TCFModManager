namespace TCFModManager.Core.Services;

public enum SptRangeShape
{
    // Every version.
    Any,

    // From alone: one release, or a whole line ("4.0.x").
    Only,

    // From and everything after it.
    AndLater,

    // Everything after From, not From itself.
    NewerThan,

    // Everything up to and including To.
    UpTo,

    // From to To, both included.
    Between,

    // After From, not From itself, up to and including To.
    AfterUpTo,
}

// One stretch of versions, for the app to put into words (RangeWording).
public sealed record SptRangePart(SptRangeShape Shape, string? From = null, string? To = null);

//
// Turns the SemVer range strings sp-mod.com puts on mod versions (spt_version_constraint) into the
// first and last releases they allow, for someone who doesn't know what "^" and "~" mean -
// "^4.0.13 <4.1.0" is 4.0.13 to 4.0.x. Null for anything it can't parse, so callers can fall back to
// showing the raw constraint.
//
public static class SptVersionRangeFormatter
{
    public static IReadOnlyList<SptRangePart>? Read(string? constraint) =>
        SptVersionRange.TryParse(constraint, out var bounds) ? Read(bounds) : null;

    // For callers that combined several constraints.
    public static IReadOnlyList<SptRangePart> Read(SptVersionBounds bounds) =>
        bounds.Alternatives is { } alternatives
            ? [.. alternatives.SelectMany(Read).Distinct()]
            : [Part(bounds)];

    private static SptRangePart Part(SptVersionBounds bounds)
    {
        var (min, minExclusive, maxExclusive, exact) = bounds;

        if (exact is not null && min == exact && maxExclusive == SptVersionRange.NextPatch(exact))
            return new(SptRangeShape.Only, $"{exact.Major}.{exact.Minor}.{exact.Build}");

        if (min is null) return new(SptRangeShape.UpTo, To: LastAllowed(maxExclusive!));

        // A bare "*" parses to "0.0.0 and up", which is every version.
        if (maxExclusive is null && !minExclusive && min == new Version(0, 0, 0, 0)) return new(SptRangeShape.Any);

        if (maxExclusive is null)
            return new(minExclusive ? SptRangeShape.NewerThan : SptRangeShape.AndLater, FormatVersion(min));

        var upper = LastAllowed(maxExclusive);

        // "4.0.0 - 4.0.x" is just "4.0.x", and "4.0.0 - 4.x" is just "4.x".
        if (!minExclusive && min.Build == 0)
        {
            if (maxExclusive == SptVersionRange.NextMinor(min)) return new(SptRangeShape.Only, upper);
            if (min.Minor == 0 && maxExclusive == SptVersionRange.NextMajor(min)) return new(SptRangeShape.Only, upper);
        }

        return new(minExclusive ? SptRangeShape.AfterUpTo : SptRangeShape.Between, FormatVersion(min), upper);
    }

    // The highest release an exclusive upper bound still allows - "<4.1.0" is "4.0.x", "<4.0.14" is
    // "4.0.13", "<5.0.0" is "4.x", "<1.2.0.5" is "1.2.0.4".
    private static string LastAllowed(Version maxExclusive) => maxExclusive switch
    {
        { Revision: > 1 } => $"{maxExclusive.Major}.{maxExclusive.Minor}.{maxExclusive.Build}.{maxExclusive.Revision - 1}",
        { Revision: 1 } => $"{maxExclusive.Major}.{maxExclusive.Minor}.{maxExclusive.Build}",
        { Build: > 0 } => $"{maxExclusive.Major}.{maxExclusive.Minor}.{maxExclusive.Build - 1}",
        { Minor: > 0 } => $"{maxExclusive.Major}.{maxExclusive.Minor - 1}.x",
        { Major: > 0 } => $"{maxExclusive.Major - 1}.x",
        _ => "0.0.0",
    };

    private static string FormatVersion(Version v) =>
        v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
}
