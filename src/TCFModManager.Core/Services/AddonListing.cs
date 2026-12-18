using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// OPEN-89 D4: what Browse's filters mean for an addon card. An addon is judged on its own values
// where it has them (search, dates, ads, installed, ignored, followed) and on its mod's where it
// doesn't (SPT version, category, Fika - ModPasses). A filter only a mod can meet (Featured only,
// Has addons, Has dependencies) hides addons altogether. A detached addon, or one whose mod isn't in
// the catalog, has no mod to ask and shows whenever it matches on its own (D6).
//
public sealed record AddonListingCriteria
{
    public string? Query { get; init; }

    public bool TitleOnly { get; init; }

    public DateTime? PublishedFrom { get; init; }

    public DateTime? PublishedUntil { get; init; }

    public DateTime? UpdatedFrom { get; init; }

    public DateTime? UpdatedUntil { get; init; }

    public bool HideAds { get; init; }

    public bool HideInstalled { get; init; }

    public bool IgnoredOnly { get; init; }

    public bool FollowedOnly { get; init; }

    public bool ByFollowedAuthorsOnly { get; init; }

    // A mod-only filter is on.
    public bool HidesAddons { get; init; }

    // The mod-level filters, asked of the addon's mod.
    public Func<Mod, bool> ModPasses { get; init; } = _ => true;

    public Func<int, bool> IsInstalled { get; init; } = _ => false;

    public Func<ListingKey, bool> IsIgnored { get; init; } = _ => false;

    public Func<int, bool> IsFollowed { get; init; } = _ => false;

    public Func<Addon, bool> IsByFollowedAuthor { get; init; } = _ => false;
}

public static class AddonListing
{
    public static List<Addon> Filter(IEnumerable<Addon> addons, IReadOnlyDictionary<int, Mod> mods, AddonListingCriteria criteria)
    {
        if (criteria.HidesAddons) return [];

        return [.. addons.Where(a => Passes(a, ModOf(a, mods), criteria))];
    }

    // The addon's mod, or null when it is detached or its mod isn't in the catalog.
    public static Mod? ModOf(Addon addon, IReadOnlyDictionary<int, Mod> mods) =>
        addon.IsDetached != true && addon.ModId is { } id && mods.TryGetValue(id, out var mod) ? mod : null;

    public static DateTimeOffset? PublishedDate(Addon addon) => addon.PublishedAt ?? addon.CreatedAt;

    // When the addon last changed: the listing's own date, or its newest release when it has none.
    public static DateTimeOffset? UpdatedDate(Addon addon) =>
        addon.UpdatedAt ?? addon.Versions?.Select(v => v.PublishedAt).Where(d => d is not null).DefaultIfEmpty(null).Max() ?? PublishedDate(addon);

    private static bool Passes(Addon addon, Mod? mod, AddonListingCriteria c)
    {
        if (!AddonSearch.IsMatch(addon, c.Query, c.TitleOnly)) return false;
        if (!DateRangeFilter.Contains(PublishedDate(addon), c.PublishedFrom, c.PublishedUntil)) return false;
        if (!DateRangeFilter.Contains(UpdatedDate(addon), c.UpdatedFrom, c.UpdatedUntil)) return false;
        if (c.HideAds && addon.ContainsAds == true) return false;
        if (c.HideInstalled && c.IsInstalled(addon.Id)) return false;

        var ignored = c.IsIgnored(ListingKey.Addon(addon.Id)) || (mod is not null && c.IsIgnored(ListingKey.Mod(mod.Id)));
        if (ignored != c.IgnoredOnly) return false;

        if (c.FollowedOnly && !c.IsFollowed(addon.Id)) return false;
        if (c.ByFollowedAuthorsOnly && !c.IsByFollowedAuthor(addon)) return false;

        return mod is null || c.ModPasses(mod);
    }
}
