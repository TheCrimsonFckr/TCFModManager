using System.Net.Http;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Services;

//
// OPEN-91: the dependencies sp-mod lists for installed mods, cached per mod version
// (ListedDependencyStore) and handed to ModDependencyGraph.Build as ListedDependency rows.
// OPEN-93: hand installs too, tied to sp-mod by a record, a folder link or a GUID only one listing carries.
//
public sealed class ListedDependencies
{
    private const int BatchSize = 25;

    private readonly ListedDependencyStore _store = new();
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly object _lock = new();

    private Dictionary<string, ListedDependencyStore.Entry>? _lists;

    private Dictionary<string, ListedDependencyStore.Entry> Lists => _lists ??= _store.Load();

    public IReadOnlyList<ListedDependency> For(IReadOnlyCollection<InstalledMod> scanned, IReadOnlyList<InstalledModRecord> records)
    {
        Dictionary<string, ListedDependencyStore.Entry> lists;
        lock (_lock) lists = new(Lists, StringComparer.OrdinalIgnoreCase);

        return ListedDependencyLinks.Map(scanned, Dependents(scanned, records, Catalog()), lists);
    }

    public IReadOnlyList<ListedDependency> For(IReadOnlyCollection<InstalledMod> scanned) =>
        For(scanned, AppServices.InstallManifest.Snapshot().Mods);

    //
    // Asks sp-mod about the installed mod versions with no list yet, or whose listing changed since
    // theirs was read. Learned when something new was stored; Check says whether sp-mod
    // answered about them all.
    //
    public async Task<(bool Learned, SpModCheck Check)> RefreshAsync(IReadOnlyCollection<InstalledMod> scanned)
    {
        var sptVersion = AppServices.SptEnvironment.InstalledVersion;
        if (string.IsNullOrWhiteSpace(sptVersion)) return (false, SpModCheck.Answered);

        await _refreshing.WaitAsync();
        try
        {
            await AppServices.ModCache.EnsureLoadedAsync();

            var catalog = Catalog();

            Dictionary<string, ListedDependencyStore.Entry> known;
            lock (_lock) known = new(Lists, StringComparer.OrdinalIgnoreCase);

            var due = new List<(string Key, string Pair)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dependent in Dependents(scanned, AppServices.InstallManifest.Snapshot().Mods, catalog))
            {
                if (dependent.Version is not { } installed || !catalog.TryGetValue(dependent.ModId, out var mod)) continue;

                var key = ListedDependencyStore.Key(dependent.ModId, installed);
                if (!seen.Add(key)) continue;
                if (known.TryGetValue(key, out var held) && (mod.UpdatedAt is not { } updated || held.CheckedAt >= updated)) continue;

                if (QueryVersion(mod, installed) is not { } version) continue;
                due.Add((key, $"{Identifier(mod)}:{version}"));
            }

            if (due.Count == 0) return (false, SpModCheck.Answered);

            var learned = new Dictionary<string, ListedDependencyStore.Entry>(StringComparer.OrdinalIgnoreCase);
            var check = SpModCheck.Answered;

            foreach (var batch in due.Chunk(BatchSize))
            {
                Dictionary<string, List<DependencyNode>> answer;
                try
                {
                    answer = new(
                        await AppServices.SpModApi.GetModDependenciesAsync(string.Join(",", batch.Select(b => b.Pair)), sptVersion),
                        StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SpModApiException)
                {
                    AppLog.Warn("Dependencies", $"couldn't read sp-mod's dependency lists for {batch.Length} mod(s): {ex.Message}");
                    check = new SpModCheck(true, ex is SpModApiRateLimitedException rate ? SpModRateLimit.WaitFor(rate) : null);
                    break;
                }

                var checkedAt = DateTimeOffset.UtcNow;
                foreach (var (key, pair) in batch)
                {
                    learned[key] = new ListedDependencyStore.Entry
                    {
                        CheckedAt = checkedAt,
                        Dependencies = answer.TryGetValue(pair, out var nodes)
                            ? [.. nodes
                                .Where(n => n.Id > 0)
                                .Select(n => new ListedDependencyStore.Dependency { ModId = n.Id, Guid = n.Guid, Name = n.Name })]
                            : [],
                    };
                }
            }

            if (learned.Count == 0) return (false, check);

            Dictionary<string, ListedDependencyStore.Entry> snapshot;
            lock (_lock)
            {
                foreach (var (key, entry) in learned) Lists[key] = entry;
                snapshot = new(Lists, StringComparer.OrdinalIgnoreCase);
            }

            await Task.Run(() => _store.Save(snapshot));

            AppLog.Info("Dependencies",
                $"read sp-mod's dependency lists for {learned.Count} mod version(s), {learned.Values.Count(e => e.Dependencies.Count > 0)} list some");

            return (true, check);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SpModApiException)
        {
            AppLog.Warn("Dependencies", $"couldn't read sp-mod's dependency lists: {ex.Message}");
            return (false, new SpModCheck(true, null));
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private static Dictionary<int, Mod> Catalog() =>
        AppServices.ModCache.AllMods
            .GroupBy(m => m.Id)
            .ToDictionary(g => g.Key, g => g.First());

    //
    // OPEN-93 D3: a hand install whose files give no version is asked about as the newest release for
    // this SPT, the version its card already assumes.
    //
    private static IReadOnlyList<ListedDependent> Dependents(
        IReadOnlyCollection<InstalledMod> scanned, IReadOnlyList<InstalledModRecord> records, Dictionary<int, Mod> catalog)
    {
        var guidOwners = catalog.Values
            .Where(m => !string.IsNullOrWhiteSpace(m.Guid))
            .GroupBy(m => m.Guid!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(m => m.Id).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

        var sptVersion = AppServices.SptEnvironment.InstalledVersion;

        return
        [
            .. ListedDependencyLinks.Dependents(scanned, records, AppServices.ModLinks.Load(), guidOwners)
                .Select(d => d is { ByHand: true, Version: null } && catalog.TryGetValue(d.ModId, out var mod)
                    ? d with { Version = ModCardViewModel.PickDisplayVersion(mod, sptVersion)?.Version }
                    : d),
        ];
    }

    private static string? QueryVersion(Mod mod, string installed)
    {
        var published = mod.Versions ?? [];

        var exact = published.FirstOrDefault(v => string.Equals(v.Version, installed, StringComparison.OrdinalIgnoreCase));
        if (exact?.Version is not null) return exact.Version;

        var equivalent = published.FirstOrDefault(v => ModVersionComparer.SameNumbers(installed, v.Version));
        if (equivalent?.Version is not null) return equivalent.Version;

        return ModCardViewModel.LatestVersion(mod)?.Version;
    }

    private static string Identifier(Mod mod) =>
        string.IsNullOrWhiteSpace(mod.Guid) ? mod.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : mod.Guid!;
}
