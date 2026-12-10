using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// One mod needing another, as declared by the dependent itself, or as its sp-mod listing says (IsListed).
// IsByHand: the dependent is a hand install tied to its listing by a folder link or its GUID (OPEN-93).
public sealed record ModDependencyLink(InstalledMod Dependent, InstalledMod Dependency, bool IsSoft, bool IsListed = false, bool IsByHand = false);

// OPEN-91: a dependency sp-mod lists for an installed mod, and the scanned folders that provide it.
public sealed record ListedDependency(InstalledMod Dependent, IReadOnlyList<InstalledMod> Providers, string Name, bool ByHand = false);

//
// Who needs whom among the mods actually installed, built from what each mod declares in its own
// files ([BepInDependency] for client mods, "modDependencies" for server mods) rather than from the
// catalog. Built locally so it covers hand-installed mods that never match an sp-mod.com listing,
// and needs no network.
//
// OPEN-52 N28: a hard dependency nothing enabled on the mod's own side provides - not installed
// (DisabledProvider null), or installed only in a disabled folder.
public sealed record ModMissingDependency(string Identifier, InstalledMod? DisabledProvider);

public sealed class ModDependencyGraph
{
    private readonly Dictionary<InstalledMod, List<ModMissingDependency>> _missing = [];

    private readonly Dictionary<InstalledMod, List<ModDependencyLink>> _dependents = [];
    private readonly Dictionary<InstalledMod, List<ModDependencyLink>> _dependencies = [];
    private readonly Dictionary<InstalledMod, List<string>> _unresolved = [];

    private ModDependencyGraph() { }

    public static ModDependencyGraph Build(IEnumerable<InstalledMod> mods, IReadOnlyList<ListedDependency>? listed = null)
    {
        var all = mods.ToList();
        var graph = new ModDependencyGraph();

        // A client mod is identified by its [BepInPlugin] GUID, a server mod by its declared ModGuid
        // (SPT 4.x) or package name (SPT 3.x). Both can resolve more than one installed mod - the
        // same mod present in a container and in that container's ".disabled" sibling, or a mod
        // shipping both halves.
        var byIdentifier = new Dictionary<string, List<InstalledMod>>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in all)
        {
            foreach (var identifier in Identifiers(mod))
            {
                if (!byIdentifier.TryGetValue(identifier, out var matches))
                    byIdentifier[identifier] = matches = [];

                matches.Add(mod);
            }
        }

        var serverUnknown = all.Any(m => !m.IsDisabled && IdentityUnknown(m));

        foreach (var mod in all)
        {
            var own = Identifiers(mod).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var declared in mod.Dependencies)
            {
                var mayBeMissing = !declared.IsSoft && !own.Contains(declared.Identifier)
                    && !(mod.Target == InstalledModTarget.Server && serverUnknown);

                if (!byIdentifier.TryGetValue(declared.Identifier, out var matches))
                {
                    graph.AddUnresolved(mod, declared.Identifier);
                    if (mayBeMissing) graph.AddMissing(mod, new ModMissingDependency(declared.Identifier, null));
                    continue;
                }

                // A server mod's ModDependencies can only be met by a server mod, and a plugin's
                // [BepInDependency] only by a plugin - SPT and BepInEx each check their own side. That
                // matters now server mods carry GUIDs: SPT 4.x mods often give both halves one, and
                // some plugins depend on a GUID that only the other side declares.
                var sameSide = matches.Where(m => m.Target == mod.Target).ToList();
                if (sameSide.Count == 0)
                {
                    graph.AddUnresolved(mod, declared.Identifier);
                    if (mayBeMissing) graph.AddMissing(mod, new ModMissingDependency(declared.Identifier, null));
                    continue;
                }

                var providers = sameSide.Where(m => !ReferenceEquals(m, mod)).ToList();
                if (mayBeMissing && providers.Count > 0 && providers.All(m => m.IsDisabled))
                    graph.AddMissing(mod, new ModMissingDependency(declared.Identifier, providers[0]));

                foreach (var dependency in sameSide)
                {
                    if (ReferenceEquals(dependency, mod)) continue;

                    var link = new ModDependencyLink(mod, dependency, declared.IsSoft);
                    List(graph._dependencies, mod).Add(link);
                    List(graph._dependents, dependency).Add(link);
                }
            }
        }

        if (listed is { Count: > 0 }) graph.AddListed(all, listed);

        return graph;
    }

    private void AddListed(List<InstalledMod> all, IReadOnlyList<ListedDependency> listed)
    {
        var present = new HashSet<InstalledMod>(all, ReferenceEqualityComparer.Instance);

        foreach (var item in listed)
        {
            if (!present.Contains(item.Dependent)) continue;

            var providers = item.Providers
                .Where(p => present.Contains(p) && !ReferenceEquals(p, item.Dependent))
                .Distinct()
                .ToList();
            if (providers.Count == 0) continue;

            foreach (var provider in providers)
            {
                if (DependenciesOf(item.Dependent).Any(l => ReferenceEquals(l.Dependency, provider))) continue;

                var link = new ModDependencyLink(item.Dependent, provider, IsSoft: false, IsListed: true, IsByHand: item.ByHand);
                List(_dependencies, item.Dependent).Add(link);
                List(_dependents, provider).Add(link);
            }

            if (!item.Dependent.IsDisabled && providers.All(p => p.IsDisabled))
                AddMissing(item.Dependent, new ModMissingDependency(item.Name, providers[0]));
        }
    }

    // Mods that declare a dependency on <paramref name="mod"/>, whatever their own state.
    public IReadOnlyList<ModDependencyLink> DependentsOf(InstalledMod mod) =>
        _dependents.TryGetValue(mod, out var links) ? links : [];

    // What <paramref name="mod"/> declares it needs, limited to what's actually installed.
    public IReadOnlyList<ModDependencyLink> DependenciesOf(InstalledMod mod) =>
        _dependencies.TryGetValue(mod, out var links) ? links : [];

    //
    // <paramref name="items"/> put so each comes after what it needs among them, hard or soft - the
    // order a batch of updates installs in. Otherwise they stay in the order given.
    //
    public IReadOnlyList<T> DependencyOrder<T>(IReadOnlyList<T> items, Func<T, IEnumerable<InstalledMod>> entries)
    {
        var owner = new Dictionary<InstalledMod, int>();
        for (var i = 0; i < items.Count; i++)
            foreach (var entry in entries(items[i])) owner.TryAdd(entry, i);

        return DependencyOrdering.Order(items, i => entries(items[i])
            .SelectMany(DependenciesOf)
            .Select(link => owner.TryGetValue(link.Dependency, out var j) ? j : -1)
            .Where(j => j >= 0));
    }

    // Identifiers a mod declares that nothing installed provides.
    public IReadOnlyList<string> UnresolvedOf(InstalledMod mod) =>
        _unresolved.TryGetValue(mod, out var identifiers) ? identifiers : [];

    public IReadOnlyList<ModMissingDependency> MissingOf(InstalledMod mod) =>
        _missing.TryGetValue(mod, out var missing) ? missing : [];

    private static readonly string[] SptOwnPrefixes = ["com.spt.", "com.sp-tarkov.", "com.aki."];

    //
    // What an enabled mod's enabled folders declare they cannot run without and the install does not
    // provide. loadedPluginGuids (InstalledModScanner.LoadedPluginGuids) meets a plugin's needs too -
    // SPT's own plugins and API DLLs kept in subfolders, which the scan leaves out.
    //
    public IReadOnlyList<ModMissingDependency> MissingFor(IEnumerable<InstalledMod> entries, IReadOnlySet<string> loadedPluginGuids) =>
        entries
            .Where(e => !e.IsDisabled)
            .SelectMany(e => MissingOf(e).Select(m => (e.Target, Missing: m)))
            .Where(x => !(x.Target == InstalledModTarget.Client && loadedPluginGuids.Contains(x.Missing.Identifier))
                && !SptOwnPrefixes.Any(p => x.Missing.Identifier.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            .Select(x => x.Missing)
            .GroupBy(m => m.Identifier, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

    //
    // Every currently-enabled mod that would lose a dependency if <paramref name="roots"/> were
    // disabled, following the chain outward - a mod broken by a root, then whatever that mod
    // breaks in turn. The roots themselves are never included.
    //
    public IReadOnlyList<ModDependencyLink> DisableImpact(IEnumerable<InstalledMod> roots) =>
        Walk(roots, from => DependentsOf(from).Where(link => !link.Dependent.IsDisabled), link => link.Dependent);

    //
    // Every currently-disabled mod that <paramref name="roots"/> need in order to work once
    // enabled, following the chain inward. The roots themselves are never included.
    //
    public IReadOnlyList<ModDependencyLink> EnableRequirements(IEnumerable<InstalledMod> roots) =>
        Walk(roots, from => DependenciesOf(from).Where(link => link.Dependency.IsDisabled), link => link.Dependency);

    //
    // Breadth-first walk out from the roots, one link per mod reached - the first one that reached
    // it, with a hard link always preferred over a soft one for the same mod so the caller can word
    // the warning by the worst consequence.
    //
    private static List<ModDependencyLink> Walk(
        IEnumerable<InstalledMod> roots,
        Func<InstalledMod, IEnumerable<ModDependencyLink>> edges,
        Func<ModDependencyLink, InstalledMod> other)
    {
        var seen = new HashSet<InstalledMod>(roots);
        var queue = new Queue<InstalledMod>(seen);
        var reached = new List<ModDependencyLink>();

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();

            foreach (var link in edges(current))
            {
                var next = other(link);

                if (!seen.Add(next))
                {
                    var existing = reached.FindIndex(r => ReferenceEquals(other(r), next));
                    if (existing >= 0 && reached[existing].IsSoft && !link.IsSoft) reached[existing] = link;
                    continue;
                }

                reached.Add(link);
                queue.Enqueue(next);
            }
        }

        return reached;
    }

    //
    // Every name something else could declare a dependency on this mod by. All of a folder's plugin
    // GUIDs count, not just its primary one: a mod shipping an API assembly alongside its own plugin
    // is most often depended on by that API's GUID, and matching only the primary would report the
    // dependency as unresolved and leave the dependant out of the disable cascade - while the mod
    // providing it is sitting right there installed.
    //
    // The names other mods' declared dependencies can use for this one: its plugin GUIDs, and for a
    // server mod its folder name (an SPT 3.x package name). Shared with DeclaredVersionCheck.
    public static IEnumerable<string> Identifiers(InstalledMod mod)
    {
        foreach (var guid in mod.AllGuids) yield return guid;
        if (mod.Target == InstalledModTarget.Server && !string.IsNullOrWhiteSpace(mod.Name)) yield return mod.Name;
    }

    private static List<ModDependencyLink> List(Dictionary<InstalledMod, List<ModDependencyLink>> map, InstalledMod key)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        return list;
    }

    private static bool IdentityUnknown(InstalledMod mod) =>
        mod.Target == InstalledModTarget.Server && mod.AllGuids.Count == 0 && (mod.FileVersion is not null || mod.Version is null);

    private void AddMissing(InstalledMod mod, ModMissingDependency missing)
    {
        if (!_missing.TryGetValue(mod, out var list)) _missing[mod] = list = [];
        if (!list.Any(m => string.Equals(m.Identifier, missing.Identifier, StringComparison.OrdinalIgnoreCase))) list.Add(missing);
    }

    private void AddUnresolved(InstalledMod mod, string identifier)
    {
        if (!_unresolved.TryGetValue(mod, out var list)) _unresolved[mod] = list = [];
        if (!list.Contains(identifier, StringComparer.OrdinalIgnoreCase)) list.Add(identifier);
    }
}
