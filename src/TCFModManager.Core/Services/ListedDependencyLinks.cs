using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// OPEN-91: turns the cached sp-mod dependency lists into ListedDependency rows for a scan. The
// dependent is a mod this app installed, found by its manifest record's folders. A provider is the
// dependency's own record's folders, or failing that any scanned folder carrying the GUID sp-mod gives.
//
public static class ListedDependencyLinks
{
    public static IReadOnlyList<ListedDependency> Map(
        IReadOnlyCollection<InstalledMod> scanned,
        IReadOnlyList<InstalledModRecord> records,
        IReadOnlyDictionary<string, ListedDependencyStore.Entry> lists)
    {
        if (scanned.Count == 0 || records.Count == 0 || lists.Count == 0) return [];

        var byName = scanned
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var mods = records.Where(r => !r.IsAddon).ToList();
        var byModId = mods.GroupBy(r => r.ModId).ToDictionary(g => g.Key, g => g.ToList());

        List<InstalledMod> EntriesOf(InstalledModRecord record) =>
            [.. InstalledModFolders.Resolve(record)
                .SelectMany(f => byName.TryGetValue(f, out var found) ? found : [])
                .Distinct()];

        var result = new List<ListedDependency>();

        foreach (var record in mods.Where(r => r.IsAppManaged))
        {
            if (!lists.TryGetValue(ListedDependencyStore.Key(record.ModId, record.Version), out var list)
                || list.Dependencies.Count == 0)
            {
                continue;
            }

            var dependents = EntriesOf(record);
            if (dependents.Count == 0) continue;

            foreach (var dependency in list.Dependencies)
            {
                if (dependency.ModId == record.ModId) continue;

                var providers = byModId.TryGetValue(dependency.ModId, out var owners)
                    ? owners.SelectMany(EntriesOf).Distinct().ToList()
                    : [];

                if (providers.Count == 0 && !string.IsNullOrWhiteSpace(dependency.Guid))
                {
                    providers = scanned
                        .Where(m => m.AllGuids.Any(g => string.Equals(g, dependency.Guid, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }

                providers.RemoveAll(dependents.Contains);
                if (providers.Count == 0) continue;

                var name = dependency.Name ?? dependency.Guid
                    ?? dependency.ModId.ToString(System.Globalization.CultureInfo.InvariantCulture);

                foreach (var dependent in dependents) result.Add(new ListedDependency(dependent, providers, name));
            }
        }

        return result;
    }
}
