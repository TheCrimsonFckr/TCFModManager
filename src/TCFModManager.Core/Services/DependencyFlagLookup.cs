using System.Globalization;
using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

//
// Whether each mod's newest release has dependencies, for the badge on its card (OPEN-102 S3). Mods
// asked about within a moment of each other go to sp-mod together, one batch after another.
//
public sealed class DependencyFlagLookup(SpModApiClient api, Func<Task<string?>> sptVersion)
{
    private const int BatchSize = 25;

    // How long a card waits for others to ask with it.
    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(200);

    // From one request's start to the next, as the catalog's pages.
    private static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(400);

    private readonly Lock _lock = new();
    private readonly Queue<Question> _waiting = new();
    private readonly Dictionary<(int ModId, string? Version), Question> _asked = [];

    // Mods in the catalog that are no longer on sp-mod.
    private readonly HashSet<(int ModId, string? Version)> _gone = [];

    private bool _running;

    private long? _lastAsked;

    private sealed class Question(int modId, string? version)
    {
        public int ModId { get; } = modId;

        public (int, string?) Key { get; } = (modId, version);

        // Null when the listing doesn't say which release is the newest.
        public string? Pair { get; } = string.IsNullOrWhiteSpace(version) ? null : $"{modId}:{version}";

        public TaskCompletionSource<bool?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // Null when sp-mod couldn't be asked.
    public Task<bool?> AskAsync(Mod mod)
    {
        if (mod.Versions is { Count: 0 }) return Task.FromResult<bool?>(false);

        lock (_lock)
        {
            var question = new Question(mod.Id, mod.Versions?[0].Version);
            if (_gone.Contains(question.Key)) return Task.FromResult<bool?>(null);
            if (!_asked.TryAdd(question.Key, question)) return _asked[question.Key].Answer.Task;

            _waiting.Enqueue(question);

            if (!_running)
            {
                _running = true;
                using (ExecutionContext.SuppressFlow()) _ = Task.Run(RunAsync);
            }

            return question.Answer.Task;
        }
    }

    // The installed SPT when sp-mod has published it, otherwise the newest one it has: sp-mod refuses
    // any other, and the version doesn't change which dependencies a release has.
    public static string? PublishedSpt(string? installed, IReadOnlyList<SptRelease> releases) =>
        releases.Count == 0 || releases.Any(r => string.Equals(r.Label, installed, StringComparison.OrdinalIgnoreCase))
            ? installed
            : releases.MaxBy(r => r.Value).Label;

    private async Task RunAsync()
    {
        await Task.Delay(Gather, api.Traffic.Clock).ConfigureAwait(false);

        while (true)
        {
            var batch = new List<Question>();
            lock (_lock)
            {
                while (batch.Count < BatchSize && _waiting.TryDequeue(out var next)) batch.Add(next);
                if (batch.Count == 0)
                {
                    _running = false;
                    return;
                }
            }

            try
            {
                await AnswerAsync(batch).ConfigureAwait(false);
            }
            catch (SpModApiRateLimitedException ex)
            {
                lock (_lock)
                {
                    batch.AddRange(_waiting);
                    _waiting.Clear();
                }

                AppLog.Write(ex.NotSent ? LogLevel.Debug : LogLevel.Warn, "Dependencies", $"{Unanswered(batch)} badge(s) not checked: {ex.Message}");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Dependencies", $"{Unanswered(batch)} badge(s) not checked: {ex.GetType().Name}: {ex.Message}");
            }

            foreach (var question in batch) Settle(question, null);
        }
    }

    private async Task AnswerAsync(List<Question> batch)
    {
        var alone = new List<Question>(batch);
        var pairs = batch.Select(q => q.Pair).OfType<string>().ToList();

        if (pairs.Count > 0 && await sptVersion().ConfigureAwait(false) is { Length: > 0 } spt)
        {
            var answer = await PacedAsync(() => api.GetModDependenciesAsync(string.Join(',', pairs), spt)).ConfigureAwait(false);

            alone.RemoveAll(question =>
            {
                if (question.Pair is null || !answer.TryGetValue(question.Pair, out var dependencies)) return false;
                Settle(question, dependencies.Count > 0);
                return true;
            });

            AppLog.Info("Dependencies", $"asked about {pairs.Count} badge(s), {answer.Values.Count(d => d.Count > 0)} with dependencies, {alone.Count} to ask alone");
        }

        // sp-mod leaves out of a batch a version it can't place, such as 1.0.0+310, and a mod it no longer has.
        foreach (var question in alone)
        {
            try
            {
                var versions = await PacedAsync(() => api.GetModVersionsAsync(
                    question.ModId.ToString(CultureInfo.InvariantCulture),
                    new ModVersionsQuery { Include = "dependencies", Sort = "-version", PerPage = 1 })).ConfigureAwait(false);

                Settle(question, versions.Data.FirstOrDefault()?.Dependencies?.Count > 0);
            }
            catch (SpModApiException ex) when (ex is not SpModApiRateLimitedException)
            {
                if (ex.StatusCode == HttpStatusCode.NotFound) lock (_lock) _gone.Add(question.Key);

                AppLog.Warn("Dependencies", $"badge for mod {question.ModId} not checked: {ex.Message}");
                Settle(question, null);
            }
        }
    }

    private static int Unanswered(List<Question> batch) => batch.Count(q => !q.Answer.Task.IsCompleted);

    private async Task<T> PacedAsync<T>(Func<Task<T>> ask)
    {
        var clock = api.Traffic.Clock;
        if (_lastAsked is { } last && Spacing - clock.GetElapsedTime(last) is var rest && rest > TimeSpan.Zero)
            await Task.Delay(rest, clock).ConfigureAwait(false);

        _lastAsked = clock.GetTimestamp();
        return await SpModTraffic.AutomaticAsync(() =>
            SpModRateLimit.RetryingAsync(ask, "Dependencies", CancellationToken.None, clock: clock)).ConfigureAwait(false);
    }

    // The first answer stands.
    private void Settle(Question question, bool? hasDependencies)
    {
        lock (_lock)
            if (_asked.TryGetValue(question.Key, out var asked) && asked == question) _asked.Remove(question.Key);

        question.Answer.TrySetResult(hasDependencies);
    }
}
