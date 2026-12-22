using System.Globalization;
using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

// One mod or addon version, as sp-mod's dependency endpoints name it.
public sealed record DependencyQuestion(string Identifier, string Version, bool IsAddon)
{
    public string Pair => $"{Identifier}:{Version}";

    public static DependencyQuestion? For(InstallTarget target, string? version) =>
        string.IsNullOrWhiteSpace(version)
            ? null
            : new(string.IsNullOrWhiteSpace(target.Guid) ? target.Id.ToString(CultureInfo.InvariantCulture) : target.Guid, version, target.IsAddon);
}

public sealed record NeededMod(int ModId, string? Guid);

//
// What the mods in the download queue need, from sp-mod.
//
// NeededByAsync asks about the wanted version and up to 24 waiting behind it in one request, and
// answers those from it on their turn. It gives mod ids only. TreeAsync gives the versions, from a
// question about the wanted version alone.
//
public sealed class QueuedDependencies(TimeProvider? clock = null)
{
    internal const int BatchSize = 25;

    internal static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, Answer> _answers = new(StringComparer.OrdinalIgnoreCase);

    // Needs is null for a waiting version sp-mod left out of the answer. Tree is set when asked alone.
    private sealed record Answer(DateTimeOffset At, IReadOnlyList<NeededMod>? Needs, List<DependencyNode>? Tree);

    public async Task<IReadOnlyList<NeededMod>> NeededByAsync(
        ISpModListApi api, DependencyQuestion wanted, IEnumerable<DependencyQuestion> waiting, string sptVersion, CancellationToken ct)
    {
        DropExpired();

        if (_answers.GetValueOrDefault(Key(wanted, sptVersion))?.Needs is { } known) return known;

        List<DependencyQuestion> batch =
        [
            wanted,
            .. waiting
                .Where(q => q.IsAddon == wanted.IsAddon
                    && !string.Equals(q.Pair, wanted.Pair, StringComparison.OrdinalIgnoreCase)
                    && !_answers.ContainsKey(Key(q, sptVersion)))
                .DistinctBy(q => q.Pair, StringComparer.OrdinalIgnoreCase)
                .Take(BatchSize - 1),
        ];

        if (batch.Count == 1) return Needs(await TreeAsync(api, wanted, sptVersion, ct).ConfigureAwait(false));

        Dictionary<string, List<DependencyNode>> answer;
        try
        {
            answer = await AskAsync(api, batch, sptVersion, ct).ConfigureAwait(false);
        }
        catch (SpModApiException ex) when (IsRefusal(ex.StatusCode))
        {
            AppLog.Warn("Dependencies", $"sp-mod refused {batch.Count} mods in one question ({ex.Message}); asking about {wanted.Pair} alone");
            foreach (var question in batch.Skip(1)) _answers[Key(question, sptVersion)] = new Answer(_clock.GetUtcNow(), null, null);

            return Needs(await TreeAsync(api, wanted, sptVersion, ct).ConfigureAwait(false));
        }

        foreach (var question in batch)
        {
            var needs = answer.TryGetValue(question.Pair, out var nodes) ? Needs(nodes) : question == wanted ? [] : null;
            _answers[Key(question, sptVersion)] = new Answer(_clock.GetUtcNow(), needs, null);
        }

        AppLog.Debug("Dependencies", $"asked about {batch.Count} queued mod(s) at once, {batch.Count(q => _answers[Key(q, sptVersion)].Needs is { Count: > 0 })} need others");

        return _answers[Key(wanted, sptVersion)].Needs!;
    }

    public async Task<List<DependencyNode>> TreeAsync(ISpModListApi api, DependencyQuestion wanted, string sptVersion, CancellationToken ct)
    {
        DropExpired();

        var key = Key(wanted, sptVersion);
        if (_answers.GetValueOrDefault(key)?.Tree is { } known) return known;

        var tree = (await AskAsync(api, [wanted], sptVersion, ct).ConfigureAwait(false)).Values.FirstOrDefault() ?? [];
        _answers[key] = new Answer(_clock.GetUtcNow(), Needs(tree), tree);
        return tree;
    }

    // Every level of a resolved dependency tree as one sequence, depth first.
    public static IEnumerable<DependencyNode> Flatten(IEnumerable<DependencyNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Dependencies)) yield return child;
        }
    }

    private static IReadOnlyList<NeededMod> Needs(IEnumerable<DependencyNode> nodes) =>
        [.. Flatten(nodes).Select(n => new NeededMod(n.Id, n.Guid)).Distinct()];

    private static async Task<Dictionary<string, List<DependencyNode>>> AskAsync(
        ISpModListApi api, IReadOnlyList<DependencyQuestion> batch, string sptVersion, CancellationToken ct)
    {
        var pairs = string.Join(',', batch.Select(q => q.Pair));
        var answer = batch[0].IsAddon
            ? await api.AddonDependenciesAsync(pairs, sptVersion, ct).ConfigureAwait(false)
            : await api.ModDependenciesAsync(pairs, sptVersion, ct).ConfigureAwait(false);

        return new(answer, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsRefusal(HttpStatusCode status) =>
        (int)status is >= 400 and < 500 && !DownloadRetryPolicy.IsServerSide(status);

    private static string Key(DependencyQuestion question, string sptVersion) =>
        $"{(question.IsAddon ? "addon" : "mod")}|{sptVersion}|{question.Pair}";

    private void DropExpired()
    {
        var oldest = _clock.GetUtcNow() - KeptFor;
        foreach (var key in _answers.Where(a => a.Value.At < oldest).Select(a => a.Key).ToList()) _answers.Remove(key);
    }
}
