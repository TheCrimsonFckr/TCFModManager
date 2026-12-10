using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// OPEN-93: an installed mod tied to its sp-mod listing, and the scanned folders that are it.
public sealed record ListedDependent(int ModId, string? Version, IReadOnlyList<InstalledMod> Entries, bool ByHand);

//
// OPEN-91: turns the cached sp-mod dependency lists into ListedDependency rows for a scan.
//
// OPEN-93: a dependent is any manifest record, app-installed or not, found by its folders. After
// those, a hand install with no record counts when a folder link or a GUID only one listing carries
// ties it to sp-mod. A provider is the dependency's own dependent, or failing that any scanned
// folder carrying the GUID sp-mod gives.
//
public static class ListedDependencyLinks
{
    public static IReadOnlyList<ListedDependent> Dependents(
        IReadOnlyCollection<InstalledMod> scanned,
        IReadOnlyList<InstalledModRecord> records,
        ModLinks? links = null,
        IReadOnlyDictionary<string, int>? guidOwners = null)
    {
        if (scanned.Count == 0) return [];

        var byName = scanned
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var result = new List<ListedDependent>();
        var claimed = new HashSet<InstalledMod>(ReferenceEqualityComparer.Instance);
        var covered = new HashSet<int>();

        foreach (var record in records.Where(r => !r.IsAddon))
        {
            List<InstalledMod> entries =
            [
                .. InstalledModFolders.Resolve(record)
                    .SelectMany(f => byName.TryGetValue(f, out var found) ? found : [])
                    .Distinct(),
            ];
            if (entries.Count == 0) continue;

            claimed.UnionWith(entries);
            covered.Add(record.ModId);
            result.Add(new ListedDependent(record.ModId, record.Version, entries, ByHand: false));
        }

        var byHand = new Dictionary<int, List<InstalledMod>>();

        foreach (var mod in scanned)
        {
            if (mod.IsShare || claimed.Contains(mod)) continue;
            if (OwnerOf(mod, links, guidOwners) is not { } id || covered.Contains(id)) continue;

            if (!byHand.TryGetValue(id, out var entries)) byHand[id] = entries = [];
            entries.Add(mod);
        }

        foreach (var (id, entries) in byHand)
            result.Add(new ListedDependent(id, VersionOf(entries), entries, ByHand: true));

        return result;
    }

    public static IReadOnlyList<ListedDependency> Map(
        IReadOnlyCollection<InstalledMod> scanned,
        IReadOnlyList<ListedDependent> dependents,
        IReadOnlyDictionary<string, ListedDependencyStore.Entry> lists)
    {
        if (scanned.Count == 0 || dependents.Count == 0 || lists.Count == 0) return [];

        var byModId = dependents
            .GroupBy(d => d.ModId)
            .ToDictionary(g => g.Key, g => g.SelectMany(d => d.Entries).Distinct().ToList());

        var result = new List<ListedDependency>();

        foreach (var dependent in dependents)
        {
            if (string.IsNullOrWhiteSpace(dependent.Version)
                || !lists.TryGetValue(ListedDependencyStore.Key(dependent.ModId, dependent.Version), out var list)
                || list.Dependencies.Count == 0)
            {
                continue;
            }

            foreach (var dependency in list.Dependencies)
            {
                if (dependency.ModId == dependent.ModId) continue;

                List<InstalledMod> providers = byModId.TryGetValue(dependency.ModId, out var owned) ? [.. owned] : [];

                if (providers.Count == 0 && !string.IsNullOrWhiteSpace(dependency.Guid))
                {
                    providers = scanned
                        .Where(m => m.AllGuids.Any(g => string.Equals(g, dependency.Guid, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }

                providers.RemoveAll(dependent.Entries.Contains);
                if (providers.Count == 0) continue;

                var name = dependency.Name ?? dependency.Guid
                    ?? dependency.ModId.ToString(System.Globalization.CultureInfo.InvariantCulture);

                foreach (var entry in dependent.Entries)
                    result.Add(new ListedDependency(entry, providers, name, dependent.ByHand));
            }
        }

        return result;
    }

    private static int? OwnerOf(InstalledMod mod, ModLinks? links, IReadOnlyDictionary<string, int>? guidOwners)
    {
        if (links is not null && links.Folders.TryGetValue(mod.Name, out var link))
            return link.IsAddon ? null : link.ModId;

        if (guidOwners is null) return null;

        var owners = mod.AllGuids
            .Select(g => guidOwners.TryGetValue(g, out var id) ? id : (int?)null)
            .OfType<int>()
            .Distinct()
            .ToList();

        return owners.Count == 1 ? owners[0] : null;
    }

    private static string? VersionOf(List<InstalledMod> entries) =>
        entries
            .OrderBy(m => m.Target == InstalledModTarget.Client ? 0 : 1)
            .Select(m => m.Version)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
