using System.Net.Http;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Services;

//
// OPEN-86 M13: a mod's releases that run on the installed SPT from further back than the ten the
// catalog embeds, asked of sp-mod in the background and kept for three days (see OlderReleaseLookup).
// OPEN-100 P6: only while nothing else in the app is asking sp-mod.
//
public sealed class OlderModVersions
{
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromHours(1);

    private readonly OlderModVersionsStore _store = new();
    private readonly Queue<Mod> _waiting = new();
    private readonly HashSet<int> _queued = [];

    private Dictionary<int, OlderModVersionsStore.Entry> _known = [];
    private string? _spt;
    private IReadOnlyList<Mod>? _lastLooked;
    private Task? _worker;
    private TaskCompletionSource _askAgain = new();

    // Raised on the UI thread once a run of asks found at least one older fitting release.
    public event EventHandler? Found;

    public IReadOnlyList<ModVersionSummary> VersionsOf(Mod mod)
    {
        var embedded = mod.Versions ?? [];
        if (!_known.TryGetValue(mod.Id, out var entry) || entry.Fitting.Count == 0) return embedded;

        var ids = embedded.Select(v => v.Id).ToHashSet();
        return [.. embedded, .. entry.Fitting.Where(v => ids.Add(v.Id))];
    }

    public void Look(IReadOnlyList<Mod> mods)
    {
        var spt = AppServices.SptEnvironment.InstalledVersion;
        if (string.IsNullOrWhiteSpace(spt)) return;

        if (!string.Equals(spt, _spt, StringComparison.OrdinalIgnoreCase))
        {
            _spt = spt;
            _known = _store.Load(spt, DateTimeOffset.UtcNow);
            _waiting.Clear();
            _queued.Clear();
            _lastLooked = null;
        }

        if (ReferenceEquals(mods, _lastLooked)) return;
        _lastLooked = mods;

        foreach (var mod in mods)
        {
            if (_known.ContainsKey(mod.Id) || _queued.Contains(mod.Id)) continue;
            if (!OlderModVersionsStore.MayHideOlder(mod, spt)) continue;

            _waiting.Enqueue(mod);
            _queued.Add(mod.Id);
        }

        if (_waiting.Count > 0 && _worker is not { IsCompleted: false }) _worker = AskAsync(spt);
    }

    private async Task AskAsync(string spt)
    {
        AppLog.Info("Catalog", $"asking sp-mod which of {_waiting.Count} mod(s) that show no release for SPT {spt} have an older one");

        var lookup = new OlderReleaseLookup(AppServices.SpModApi);
        var asked = 0;
        var found = 0;

        while (_waiting.Count > 0 && string.Equals(spt, _spt, StringComparison.OrdinalIgnoreCase))
        {
            var batch = new List<Mod>();
            while (batch.Count < OlderReleaseLookup.BatchSize && _waiting.TryDequeue(out var next)) batch.Add(next);

            DateTimeOffset? heldUntil = null;
            try
            {
                var filter = OlderReleaseLookup.FilterFor(spt, AppServices.SptCatalog.Releases);
                var having = await QuietlyAsync(() => lookup.HavingOneAsync([.. batch.Select(m => m.Id)], filter));

                asked += Learn(batch.Where(m => !having.Contains(m.Id)).ToDictionary(m => m.Id, _ => new List<ModVersionSummary>()));
                batch.RemoveAll(m => !having.Contains(m.Id));

                while (batch.Count > 0)
                {
                    var mod = batch[0];
                    await Task.Delay(Gap);
                    try
                    {
                        var fitting = await QuietlyAsync(() => lookup.FittingAsync(mod.Id, spt));
                        asked += Learn(new() { [mod.Id] = fitting });
                        if (fitting.Count > 0) found++;
                    }
                    catch (Exception ex) when (IsFailure(ex) && ex is not SpModApiRateLimitedException)
                    {
                        AppLog.Warn("Catalog", $"couldn't ask for older releases of {mod.Name}: {ex.Message}");
                    }

                    batch.RemoveAt(0);
                }
            }
            catch (SpModApiRateLimitedException ex)
            {
                foreach (var mod in batch) _waiting.Enqueue(mod);
                heldUntil = ex.Until ?? DateTimeOffset.UtcNow + AskAgainAfter;
                AppLog.Info("Catalog", $"older releases: {_waiting.Count} left to ask ({ex.Message})");
            }
            catch (Exception ex) when (IsFailure(ex))
            {
                AppLog.Warn("Catalog", $"couldn't ask for older releases of {batch.Count} mod(s): {ex.Message}");
            }

            await SaveAsync(spt);
            if (heldUntil is { } until) await WaitUntilAsync(until);
            else await Task.Delay(Gap);
        }

        AppLog.Info("Catalog", $"older releases: asked about {asked} mod(s), {found} have one for SPT {spt}");
        if (found > 0) Found?.Invoke(this, EventArgs.Empty);

        int Learn(Dictionary<int, List<ModVersionSummary>> answers)
        {
            var known = new Dictionary<int, OlderModVersionsStore.Entry>(_known);
            foreach (var (id, fitting) in answers) known[id] = new() { CheckedAt = DateTimeOffset.UtcNow, Fitting = fitting };
            _known = known;
            return answers.Count;
        }
    }

    private static bool IsFailure(Exception ex) => ex is SpModApiException or HttpRequestException or TaskCanceledException;

    private static Task<T> QuietlyAsync<T>(Func<Task<T>> ask) => SpModRateLimit.RetryingAsync(
        async () =>
        {
            await AppServices.SpModApi.Traffic.WhenQuietAsync(Quiet);
            return await SpModTraffic.BackgroundAsync(ask);
        },
        "OlderModVersions",
        CancellationToken.None);

    // Ends the wait below. Must be called on the UI thread.
    public void AskAgain()
    {
        _askAgain.TrySetResult();
        _askAgain = new();
    }

    // An hour at a time, as a press can end a pause early.
    private Task WaitUntilAsync(DateTimeOffset until)
    {
        var left = until - DateTimeOffset.UtcNow;
        return Task.WhenAny(_askAgain.Task, Task.Delay(left < Gap ? Gap : left > AskAgainAfter ? AskAgainAfter : left));
    }

    private Task SaveAsync(string spt)
    {
        if (!string.Equals(spt, _spt, StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;

        var snapshot = _known;
        return Task.Run(() => _store.Save(spt, snapshot));
    }
}
