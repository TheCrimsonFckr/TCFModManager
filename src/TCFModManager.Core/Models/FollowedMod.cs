namespace TCFModManager.Core.Models;

//
// An sp-mod mod or addon the user follows (OPEN-87 Part D). Kept in settings.json, keyed on
// (Id, IsAddon) - a mod and an addon can share a number.
//
// LastSeenVersion is the newest release known for it: for a mod, the newest that works with this
// install's SPT, or none when it has no such release yet; for an addon, its newest. A newer one
// than that is news (D-Q3), announced once. Gone is set when sp-mod no longer has it (D-Q9): it
// stays listed and is never checked again.
//
public sealed class FollowedMod
{
    public int Id { get; set; }

    public bool IsAddon { get; set; }

    public string? Name { get; set; }

    public DateTimeOffset FollowedAt { get; set; }

    public string? LastSeenVersion { get; set; }

    public bool Gone { get; set; }
}
