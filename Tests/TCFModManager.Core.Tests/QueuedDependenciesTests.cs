using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-100 B2: the download queue asks sp-mod about 25 mods at a time, and about one alone only when
// something it needs is missing.
public class QueuedDependenciesTests
{
    private const string Spt = "4.1.7";

    private sealed class FakeApi : ISpModListApi
    {
        public Dictionary<string, List<DependencyNode>> Trees { get; } = [];
        public List<string> Calls { get; } = [];
        public Func<string, Exception?>? Fail { get; set; }

        private Task<Dictionary<string, List<DependencyNode>>> Answer(string kind, string pairs)
        {
            Calls.Add($"{kind} {pairs}");
            if (Fail?.Invoke(pairs) is { } ex) throw ex;
            return Task.FromResult(pairs.Split(',').Where(Trees.ContainsKey).ToDictionary(p => p, p => Trees[p]));
        }

        public Task<Dictionary<string, List<DependencyNode>>> ModDependenciesAsync(string pairs, string sptVersion, CancellationToken ct) => Answer("mods", pairs);

        public Task<Dictionary<string, List<DependencyNode>>> AddonDependenciesAsync(string pairs, string sptVersion, CancellationToken ct) => Answer("addons", pairs);

        public Task<IReadOnlyDictionary<int, IReadOnlyList<SpModCandidateVersion>>> ModVersionsAsync(IReadOnlyList<int> modIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SpModCandidateVersion>> AllModVersionsAsync(int modId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<int, IReadOnlyList<SpModCandidateVersion>>> AddonVersionsAsync(IReadOnlyList<int> addonIds, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static DependencyQuestion Q(int id, bool addon = false) => new($"{id}", "1.0.0", addon);

    private static DependencyNode Node(int id, string? guid = null, params DependencyNode[] children) => new()
    {
        Id = id,
        Guid = guid,
        LatestCompatibleVersion = new DependencyVersionRef { Id = id * 10, Version = "2.0.0" },
        Dependencies = [.. children],
    };

    [Fact]
    public async Task AWholeQueueIsAskedAboutTwentyFiveAtATime()
    {
        var api = new FakeApi();
        var queue = Enumerable.Range(1, 60).Select(i => Q(i)).ToList();
        foreach (var q in queue) api.Trees[q.Pair] = [];
        var dependencies = new QueuedDependencies();

        for (var i = 0; i < queue.Count; i++)
            Assert.Empty(await dependencies.NeededByAsync(api, queue[i], queue.Skip(i + 1), Spt, default));

        Assert.Equal(3, api.Calls.Count);
        Assert.Equal([25, 25, 10], api.Calls.Select(c => c.Split(',').Length));
    }

    [Fact]
    public async Task ItNamesEveryLevelAndAsksForTheVersionsAlone()
    {
        var api = new FakeApi();
        api.Trees["1:1.0.0"] = [Node(7, "com.seven", Node(8))];
        api.Trees["2:1.0.0"] = [];
        var dependencies = new QueuedDependencies();

        var needed = await dependencies.NeededByAsync(api, Q(1), [Q(2)], Spt, default);
        Assert.Equal([new NeededMod(7, "com.seven"), new NeededMod(8, null)], needed);

        var tree = await dependencies.TreeAsync(api, Q(1), Spt, default);
        await dependencies.TreeAsync(api, Q(1), Spt, default);

        Assert.Equal(7, Assert.Single(tree).Id);
        Assert.Equal(["mods 1:1.0.0,2:1.0.0", "mods 1:1.0.0"], api.Calls);
    }

    [Fact]
    public async Task AModOnItsOwnIsAskedAboutOnce()
    {
        var api = new FakeApi();
        api.Trees["1:1.0.0"] = [Node(7)];
        var dependencies = new QueuedDependencies();

        await dependencies.NeededByAsync(api, Q(1), [], Spt, default);
        Assert.Single(await dependencies.TreeAsync(api, Q(1), Spt, default));

        Assert.Single(api.Calls);
    }

    [Fact]
    public async Task AWaitingVersionSpModLeftOutIsAskedAboutAgainOnItsOwnTurnOnly()
    {
        var api = new FakeApi();
        api.Trees["1:1.0.0"] = [];
        api.Trees["2:1.0.0"] = [];
        var dependencies = new QueuedDependencies();
        var unknown = new DependencyQuestion("3", "latest", false);

        await dependencies.NeededByAsync(api, Q(1), [unknown], Spt, default);
        await dependencies.NeededByAsync(api, Q(2), [unknown], Spt, default);
        Assert.Empty(await dependencies.NeededByAsync(api, unknown, [], Spt, default));

        Assert.Equal(["mods 1:1.0.0,3:latest", "mods 2:1.0.0", "mods 3:latest"], api.Calls);
    }

    [Fact]
    public async Task ModsAndAddonsAreAskedAboutSeparately()
    {
        var api = new FakeApi();
        api.Trees["1:1.0.0"] = [];
        var dependencies = new QueuedDependencies();

        await dependencies.NeededByAsync(api, Q(1, addon: true), [Q(1), Q(2)], Spt, default);
        await dependencies.NeededByAsync(api, Q(1), [], Spt, default);

        Assert.Equal(["addons 1:1.0.0", "mods 1:1.0.0"], api.Calls);
    }

    [Fact]
    public async Task ARefusedBatchFallsBackToTheOneWanted()
    {
        var api = new FakeApi
        {
            Fail = pairs => pairs.Contains(',') ? new SpModApiException(HttpStatusCode.BadRequest, "VALIDATION_FAILED", "no") : null,
        };
        api.Trees["1:1.0.0"] = [Node(7)];
        api.Trees["2:1.0.0"] = [];
        var dependencies = new QueuedDependencies();

        Assert.Single(await dependencies.NeededByAsync(api, Q(1), [Q(2)], Spt, default));
        Assert.Empty(await dependencies.NeededByAsync(api, Q(2), [], Spt, default));

        Assert.Equal(["mods 1:1.0.0,2:1.0.0", "mods 1:1.0.0", "mods 2:1.0.0"], api.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task AFailureThatMayPassIsLeftToTheCaller(HttpStatusCode status)
    {
        var api = new FakeApi { Fail = _ => new SpModApiException(status, null, "busy") };
        var dependencies = new QueuedDependencies();

        await Assert.ThrowsAsync<SpModApiException>(() => dependencies.NeededByAsync(api, Q(1), [Q(2)], Spt, default));
        Assert.Single(api.Calls);

        api.Fail = null;
        api.Trees["1:1.0.0"] = [Node(7)];
        Assert.Single(await dependencies.NeededByAsync(api, Q(1), [Q(2)], Spt, default));
    }

    [Fact]
    public async Task AnAnswerIsForOneSptAndDoesNotOutliveTheRun()
    {
        var api = new FakeApi();
        api.Trees["1:1.0.0"] = [];
        var clock = new Clock();
        var dependencies = new QueuedDependencies(clock);

        await dependencies.NeededByAsync(api, Q(1), [], Spt, default);
        await dependencies.NeededByAsync(api, Q(1), [], Spt, default);
        await dependencies.NeededByAsync(api, Q(1), [], "4.0.13", default);
        Assert.Equal(2, api.Calls.Count);

        clock.Now += QueuedDependencies.KeptFor + TimeSpan.FromSeconds(1);
        await dependencies.NeededByAsync(api, Q(1), [], Spt, default);
        Assert.Equal(3, api.Calls.Count);
    }

    [Fact]
    public void AModIsNamedByItsGuidWhenItHasOne()
    {
        Assert.Equal("com.a:1.2", DependencyQuestion.For(new InstallTarget(5, false, "A", "com.a", null, null), "1.2")!.Pair);
        Assert.Equal("5:1.2", DependencyQuestion.For(new InstallTarget(5, false, "A", " ", null, null), "1.2")!.Pair);
        Assert.Null(DependencyQuestion.For(new InstallTarget(5, false, "A", null, null, null), " "));
    }
}
