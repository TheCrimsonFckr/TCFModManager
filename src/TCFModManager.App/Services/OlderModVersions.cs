using System.Net.Http;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Services;

//
// OPEN-86 M13: a mod's releases that run on the installed SPT from further back than the ten the
// catalog embeds, asked of sp-mod one mod at a time in the background and kept for three days.
// OPEN-100 P6: only while nothing else in the app is asking sp-mod.
//
public sealed class OlderModVersions
{
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);

    private const int SaveEvery = 25;

    private const int PerPage = 50;

    private readonly OlderModVersionsStore _store = new();
    private readonly Queue<Mod> _waiting = new();
    private readonly HashSet<int> _queued = [];

    private Dictionary<int, OlderModVersionsStore.Entry> _known = [];
    private string? _spt;
    private IReadOnlyList<Mod>? _lastLooked;
    private Task? _worker;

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
        AppLog.Info("Catalog", $"asking sp-mod for older releases of {_waiting.Count} mod(s) that show none for SPT {spt}");

        var asked = 0;
        var found = 0;

        while (_waiting.Count > 0 && string.Equals(spt, _spt, StringComparison.OrdinalIgnoreCase))
        {
            var mod = _waiting.Dequeue();

            try
            {
                var page = await SpModRateLimit.RetryingAsync(
                    async () =>
                    {
                        await AppServices.SpModApi.Traffic.WhenQuietAsync(Quiet);
                        return await SpModTraffic.BackgroundAsync(() =>
                            AppServices.SpModApi.GetModVersionsAsync(mod.Id.ToString(), new ModVersionsQuery { Sort = "-version", PerPage = PerPage }));
                    },
                    "OlderModVersions",
                    CancellationToken.None);

                var fitting = OlderModVersionsStore.Fitting(page.Data, spt);
                _known = new Dictionary<int, OlderModVersionsStore.Entry>(_known)
                {
                    [mod.Id] = new() { CheckedAt = DateTimeOffset.UtcNow, Fitting = fitting },
                };
                asked++;
                if (fitting.Count > 0) found++;
                if (asked % SaveEvery == 0) await SaveAsync(spt);
            }
            catch (SpModApiRateLimitedException ex) when (SpModRateLimit.WaitFor(ex) is null)
            {
                _waiting.Enqueue(mod);
                AppLog.Info("Catalog", $"older releases: {_waiting.Count} left to ask once sp-mod takes requests again ({ex.Message})");
                await SaveAsync(spt);
            }
            catch (Exception ex) when (ex is SpModApiException or HttpRequestException or TaskCanceledException)
            {
                AppLog.Warn("Catalog", $"couldn't ask for older releases of {mod.Name}: {ex.Message}");
            }

            await Task.Delay(Gap);
        }

        await SaveAsync(spt);

        AppLog.Info("Catalog", $"older releases: asked {asked} mod(s), {found} have one for SPT {spt}");
        if (found > 0) Found?.Invoke(this, EventArgs.Empty);
    }

    private Task SaveAsync(string spt)
    {
        if (!string.Equals(spt, _spt, StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;

        var snapshot = _known;
        return Task.Run(() => _store.Save(spt, snapshot));
    }
}
