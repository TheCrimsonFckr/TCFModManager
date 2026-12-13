namespace TCFModManager.Core.Models;

//
// OPEN-12 F11: an update sp-mod holds back because installing it would break another installed mod -
// CommonLib 3.0.6, say, while Black and Blue needs CommonLib ~2.0.24. Read from the blocked_updates
// list of GET /mods/updates. The App words it (HeldBackUpdates.Describe); Core only carries the facts.
//
// Version is the release held back. Only that release is: when the card would offer a different
// one, nothing is held.
//
public sealed record HeldBackUpdate(int ModId, string Version, string? Reason, IReadOnlyList<HeldBackBlocker> Blockers)
{
    public string? Name { get; init; }

    //
    // OPEN-58: the other held-back updates this one can go with - sp-mod confirmed each member's
    // update is fine once the others have theirs. Empty when it can't go with anything.
    //
    public IReadOnlyList<HeldBackPartner> Together { get; init; } = [];

    //
    // OPEN-83: for a MissingReason entry, the dependencies in the held release's tree with no release
    // that fits both their constraint and this SPT. Empty when none were found or the tree couldn't be read.
    //
    public IReadOnlyList<HeldBackMissing> Missing { get; init; } = [];

    // sp-mod's block_reason when the conflict is further down a dependency chain, with no blocking mod
    // of its own to name.
    public const string ChainReason = "chain_dependency_conflict";

    // sp-mod's block_reason when a dependency of the held release has no release for this SPT.
    public const string MissingReason = "missing_dependency";

    public bool Holds(string? version) =>
        version is not null && string.Equals(version.Trim(), Version.Trim(), StringComparison.OrdinalIgnoreCase);

    // Null for an entry that names no mod or no version - there is nothing to hold back then.
    public static HeldBackUpdate? From(ModBlockedUpdateEntry entry)
    {
        if (entry.CurrentVersion is not { ModId: > 0 } current) return null;
        if (entry.LatestVersion?.Version is not { Length: > 0 } version) return null;

        var blockers = entry.BlockingMods
            .Select(b => new HeldBackBlocker(b.ModId, b.ModName, b.Constraint))
            .ToList();

        return new HeldBackUpdate(current.ModId, version, entry.BlockReason, blockers) { Name = current.Name };
    }
}

// An installed mod the update would break, and the version range of the held mod it needs.
public sealed record HeldBackBlocker(int ModId, string? Name, string? Constraint);

// Another held-back update to install with this one, at the release sp-mod holds back.
public sealed record HeldBackPartner(int ModId, string? Name, string Version);

// A dependency of the held release with no release that fits.
public sealed record HeldBackMissing(int ModId, string? Name)
{
    //
    // OPEN-94: its newest release and the one SPT release that is tagged for, when the tag is a bare
    // SPT version earlier on the installed SPT's line - CommonLib 3.0.8 tagged "4.1.3" on 4.1.6. Null
    // otherwise.
    //
    public string? PinnedVersion { get; init; }

    public string? PinnedSpt { get; init; }
}
