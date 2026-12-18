namespace TCFModManager.Core.Models;

//
// An sp-mod listing the user ignored (OPEN-30). Kept in settings.json.
// Matched on the listing id and kind (OPEN-89 D13: an entry from before addons could be ignored is
// a mod); the name is only for the log.
//
public sealed class IgnoredMod
{
    public int Id { get; set; }

    public bool IsAddon { get; set; }

    public string? Name { get; set; }

    public DateTimeOffset IgnoredAt { get; set; }
}
