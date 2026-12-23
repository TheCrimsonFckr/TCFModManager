namespace TCFModManager.Core.Models;

// A full mod version as returned by /mod/{modId}/versions.
public sealed class ModVersion
{
    public int Id { get; set; }
    public int? HubId { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? Link { get; set; }
    public long? ContentLength { get; set; }
    public string? SptVersionConstraint { get; set; }
    public int? Downloads { get; set; }

    // "compatible", "incompatible", or "unknown".
    public string? FikaCompatibility { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }

    // This version's immediate dependencies. Only populated when requested via include=dependencies.
    public List<ModVersionDependency>? Dependencies { get; set; }

    // The version's files, one per SPT range the author uploaded. Link and ContentLength above are the first one's.
    public List<ModVersionBuild>? Builds { get; set; }

    public ModVersion With(ModVersionBuild build)
    {
        var copy = (ModVersion)MemberwiseClone();
        copy.Link = build.Link;
        copy.ContentLength = build.ContentLength;
        return copy;
    }
}

// One file of a mod version.
public sealed class ModVersionBuild
{
    public int Id { get; set; }
    public string? Link { get; set; }
    public long? ContentLength { get; set; }
    public string? SptVersionConstraint { get; set; }
}

// One immediate dependency of a mod version, as returned by GET /mod/{modId}/versions?include=dependencies.
public sealed class ModVersionDependency
{
    public int Id { get; set; }
    public int ModId { get; set; }
    public string? ModGuid { get; set; }
    public string? ModName { get; set; }
    public string? VersionConstraint { get; set; }
    public bool IsOptional { get; set; }
}
