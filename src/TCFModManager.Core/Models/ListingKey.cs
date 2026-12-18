namespace TCFModManager.Core.Models;

// An sp-mod listing: a mod or an addon. Their ids are separate counters, so addon 116 and mod 116 are
// different listings (OPEN-89).
public readonly record struct ListingKey(int Id, bool IsAddon)
{
    public static ListingKey Mod(int id) => new(id, false);

    public static ListingKey Addon(int id) => new(id, true);
}
