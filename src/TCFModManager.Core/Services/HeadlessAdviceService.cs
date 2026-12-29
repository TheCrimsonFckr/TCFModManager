using System.Globalization;
using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

public sealed record HeadlessAdviceResolved(HeadlessSubject Subject, HeadlessAdvice Advice, bool FromCache);

public sealed class HeadlessAdviceService
{
    public static readonly TimeSpan UnkeyedMaxAge = TimeSpan.FromDays(7);

    private readonly SpModApiClient _spModApi;
    private readonly HeadlessAdviceStore _store;
    private readonly TimeSpan _pause;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _cacheLock = new();
    private Dictionary<string, HeadlessAdviceStore.Cached>? _cache;

    public HeadlessAdviceService(
        SpModApiClient spModApi,
        HeadlessAdviceStore? store = null,
        TimeSpan? pauseBetweenFetches = null,
        Func<DateTimeOffset>? now = null)
    {
        _spModApi = spModApi;
        _store = store ?? new HeadlessAdviceStore();
        _pause = pauseBetweenFetches ?? TimeSpan.FromMilliseconds(150);
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public HeadlessAdvice? Known(HeadlessSubject subject)
    {
        lock (_cacheLock)
        {
            return Cache().TryGetValue(subject.Key, out var cached) && cached.ReaderVersion == HeadlessAdviceReader.Version
                ? cached.Advice
                : null;
        }
    }

    public async Task<IReadOnlyDictionary<HeadlessSubject, HeadlessAdvice>> ResolveAsync(
        IEnumerable<HeadlessSubject> subjects,
        IProgress<HeadlessAdviceResolved>? progress = null,
        CancellationToken ct = default)
    {
        var wanted = subjects.GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        var resolved = new Dictionary<HeadlessSubject, HeadlessAdvice>();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stale = new List<HeadlessSubject>();
            var fresh = new List<(HeadlessSubject Subject, HeadlessAdvice Advice)>();

            lock (_cacheLock)
            {
                var cache = Cache();
                foreach (var subject in wanted)
                {
                    if (cache.TryGetValue(subject.Key, out var cached) && IsFresh(cached, subject)) fresh.Add((subject, cached.Advice));
                    else stale.Add(subject);
                }
            }

            foreach (var (subject, advice) in fresh)
            {
                resolved[subject] = advice;
                progress?.Report(new(subject, advice, FromCache: true));
            }

            var changed = false;
            try
            {
                var (together, heldUp) = await ReadTogetherAsync(stale, ct).ConfigureAwait(false);
                if (heldUp is not null)
                {
                    var left = stale.RemoveAll(s => !together.ContainsKey(s.Key));
                    AppLog.Warn("HeadlessAdvice", $"stopped with {left} description(s) left to read: {heldUp.Message}");
                }

                for (var i = 0; i < stale.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();

                    var subject = stale[i];
                    var isRead = together.TryGetValue(subject.Key, out var text);
                    if (!isRead && i > 0 && _pause > TimeSpan.Zero) await Task.Delay(_pause, ct).ConfigureAwait(false);

                    HeadlessAdviceStore.Cached? fetched;
                    try
                    {
                        fetched = isRead ? Cached(text.Description, text.UpdatedAt) : await FetchAsync(subject, ct).ConfigureAwait(false);
                    }
                    catch (SpModApiRateLimitedException ex)
                    {
                        AppLog.Warn("HeadlessAdvice", $"stopped with {stale.Count - i} description(s) left to read: {ex.Message}");
                        break;
                    }

                    if (fetched is null) continue;

                    lock (_cacheLock) Cache()[subject.Key] = fetched;
                    changed = true;
                    resolved[subject] = fetched.Advice;
                    progress?.Report(new(subject, fetched.Advice, FromCache: false));
                }
            }
            finally
            {
                if (changed)
                {
                    Dictionary<string, HeadlessAdviceStore.Cached> snapshot;
                    lock (_cacheLock) snapshot = new(Cache(), StringComparer.OrdinalIgnoreCase);
                    _store.Save(snapshot);
                }
            }

            if (stale.Count > 0)
                AppLog.Info("HeadlessAdvice", $"{wanted.Count} subject(s): {wanted.Count - stale.Count} cached, {stale.Count} fetched or tried");

            return resolved;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Dictionary<string, HeadlessAdviceStore.Cached> Cache() => _cache ??= _store.Load();

    private bool IsFresh(HeadlessAdviceStore.Cached cached, HeadlessSubject subject)
    {
        if (cached.ReaderVersion != HeadlessAdviceReader.Version) return false;

        return subject.UpdatedAt is { } updatedAt
            ? cached.UpdatedAt is { } stored && stored >= updatedAt
            : _now() - cached.CheckedAt < UnkeyedMaxAge;
    }

    private const int BatchSize = 25;

    // The descriptions of several mods with one request for each batch. What it leaves out is read by itself.
    private async Task<(Dictionary<string, (string? Description, DateTimeOffset? UpdatedAt)> Read, Exception? HeldUp)> ReadTogetherAsync(
        IReadOnlyList<HeadlessSubject> subjects, CancellationToken ct)
    {
        var read = new Dictionary<string, (string? Description, DateTimeOffset? UpdatedAt)>(StringComparer.OrdinalIgnoreCase);
        var mods = subjects.Where(s => s.Kind == HeadlessSubjectKind.Mod).ToList();
        if (mods.Count < 2) return (read, null);

        foreach (var batch in mods.Chunk(BatchSize))
        {
            if (read.Count > 0 && _pause > TimeSpan.Zero) await Task.Delay(_pause, ct).ConfigureAwait(false);

            try
            {
                var page = await SpModRateLimit.RetryingAsync(() => _spModApi.GetModsAsync(new ModsQuery
                {
                    FilterId = string.Join(',', batch.Select(s => s.Id.ToString(CultureInfo.InvariantCulture))),
                    FilterIncludeLegacy = true,
                    Fields = DescriptionFields,
                    PerPage = BatchSize,
                }, ct), "HeadlessAdvice", ct, clock: _spModApi.Traffic.Clock).ConfigureAwait(false);

                foreach (var mod in page.Data) read[HeadlessSubject.ForMod(mod.Id).Key] = (mod.Description, mod.UpdatedAt);
            }
            catch (SpModApiRateLimitedException ex)
            {
                return (read, ex);
            }
            catch (Exception ex) when (ex is SpModApiException or HttpRequestException
                                           || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                AppLog.Warn("HeadlessAdvice", $"couldn't read {batch.Length} descriptions together: {ex.Message}");
                break;
            }
        }

        return (read, null);
    }

    private HeadlessAdviceStore.Cached Cached(string? description, DateTimeOffset? updatedAt)
    {
        var advice = HeadlessAdviceReader.Read(description);

        return new HeadlessAdviceStore.Cached
        {
            ReaderVersion = HeadlessAdviceReader.Version,
            UpdatedAt = updatedAt,
            CheckedAt = _now(),
            Verdict = advice.Verdict,
            Quotes = [.. advice.Quotes],
            OnlyThis = advice.OnlyThis,
        };
    }

    private async Task<HeadlessAdviceStore.Cached?> FetchAsync(HeadlessSubject subject, CancellationToken ct)
    {
        try
        {
            var (description, updatedAt) = await SpModRateLimit.RetryingAsync(
                () => DescriptionAsync(subject, ct), "HeadlessAdvice", ct, clock: _spModApi.Traffic.Clock).ConfigureAwait(false);
            return Cached(description, updatedAt);
        }
        catch (SpModApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            AppLog.Debug("HeadlessAdvice", $"{subject.Key} is not listed on sp-mod");
            return null;
        }
        catch (Exception ex) when (ex is (SpModApiException and not SpModApiRateLimitedException) or HttpRequestException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            AppLog.Warn("HeadlessAdvice", $"couldn't read the description of {subject.Key}: {ex.Message}");
            return null;
        }
    }

    private const string DescriptionFields = "id,description,updated_at";

    private async Task<(string? Description, DateTimeOffset? UpdatedAt)> DescriptionAsync(HeadlessSubject subject, CancellationToken ct)
    {
        const string fields = DescriptionFields;

        if (subject.Kind == HeadlessSubjectKind.Addon)
        {
            var addon = await _spModApi.GetAddonAsync(subject.Id.ToString(), fields: fields, ct: ct).ConfigureAwait(false);
            return (addon.Description, addon.UpdatedAt);
        }

        var mod = await _spModApi.GetModAsync(subject.Id.ToString(), fields: fields, ct: ct).ConfigureAwait(false);
        return (mod.Description, mod.UpdatedAt);
    }
}
