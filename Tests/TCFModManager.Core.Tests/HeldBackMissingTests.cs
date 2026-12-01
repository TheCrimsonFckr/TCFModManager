using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-83: naming the dependencies that hold back a missing_dependency update, as Manimal's Icebreaker and Lighthouse backports on 4.1.6.
public class HeldBackMissingTests
{
    private const int Icebreaker = 2866;
    private const int Lighthouse = 3022;
    private const int UnityToolkit = 1426;
    private const int CommonLib = 2310;

    private static string Updates(string blocked) => $$"""
        {"success":true,"data":{"spt_version":"4.1.6","updates":[],"blocked_updates":[{{blocked}}],"up_to_date":[],"incompatible_with_spt":[]} }
        """;

    private static string Missing(int modId, string name, string from, string to) => $$"""
        {"current_version":{"id":1,"mod_id":{{modId}},"name":"{{name}}","version":"{{from}}"},
         "latest_version":{"id":2,"version":"{{to}}","spt_versions":["4.1.6"]},
         "block_reason":"missing_dependency"}
        """;

    private static readonly string IcebreakerHeld = Missing(Icebreaker, "MANIMAL'S ICEBREAKER BACKPORT", "1.1.3", "1.2.5");
    private static readonly string LighthouseHeld = Missing(Lighthouse, "Manimal's 1.0 Lighthouse Rework Backport", "1.0.6", "1.0.8");

    private const string IcebreakerTree = """
        "2866:1.2.5":[
          {"id":902,"name":"BigBrain","latest_compatible_version":{"id":1,"version":"1.5.0"},"dependencies":[]},
          {"id":1426,"name":"UnityToolkit","latest_compatible_version":null,"dependencies":[]},
          {"id":2310,"name":"WTT - CommonLib","latest_compatible_version":null,"conflict":true,"dependencies":[]},
          {"id":3025,"name":"Manimal's 1.0 Interchange Expansion Backport","latest_compatible_version":{"id":3,"version":"1.0.10"},"dependencies":[
            {"id":1426,"name":"UnityToolkit","latest_compatible_version":null,"dependencies":[]},
            {"id":2310,"name":"WTT - CommonLib","latest_compatible_version":{"id":4,"version":"3.0.7"},"conflict":true,"dependencies":[]}]}]
        """;

    private const string LighthouseTree = """
        "3022:1.0.8":[
          {"id":1426,"name":"UnityToolkit","latest_compatible_version":null,"dependencies":[]},
          {"id":2310,"name":"WTT - CommonLib","latest_compatible_version":{"id":4,"version":"3.0.7"},"conflict":true,"dependencies":[]},
          {"id":2512,"name":"WTT - Content Backport","latest_compatible_version":{"id":5,"version":"2.0.7"},"dependencies":[
            {"id":2310,"name":"WTT - CommonLib","latest_compatible_version":{"id":4,"version":"3.0.7"},"conflict":true,"dependencies":[]}]}]
        """;

    private static string Trees(params string[] trees) => """{"success":true,"data":{""" + string.Join(',', trees) + "}}";

    private static bool IsDependencies(Uri uri) => uri.AbsolutePath.EndsWith("/mods/dependencies", StringComparison.Ordinal);

    private static (int, string?)[] Named(HeldBackUpdate held) => [.. held.Missing.Select(m => (m.ModId, m.Name))];

    [Fact]
    public async Task OneMissingAtTheTop_IsNamed()
    {
        var handler = new RoutingHandler(uri => IsDependencies(uri) ? Trees(LighthouseTree) : Updates(LighthouseHeld));
        using var client = new SpModApiClient(new HttpClient(handler));

        var check = await new UpdateCheckService(client).FindUpdatedModsAsync([(Lighthouse, "1.0.6")], "4.1.6");

        var held = Assert.Single(check.HeldBack);
        Assert.Equal(HeldBackUpdate.MissingReason, held.Reason);
        Assert.Equal([(UnityToolkit, "UnityToolkit")], Named(held));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new Dictionary<int, string> { [Lighthouse] = "1.0.8" }, RoutingHandler.Mods(handler.Requests.Single(IsDependencies)));
    }

    [Fact]
    public async Task OneMissingADependencyDown_IsNamed()
    {
        const string tree = """
            "3022:1.0.8":[
              {"id":3025,"name":"Manimal's 1.0 Interchange Expansion Backport","latest_compatible_version":{"id":3,"version":"1.0.10"},"dependencies":[
                {"id":1426,"name":"UnityToolkit","latest_compatible_version":null,"dependencies":[]}]}]
            """;
        var handler = new RoutingHandler(uri => IsDependencies(uri) ? Trees(tree) : Updates(LighthouseHeld));
        using var client = new SpModApiClient(new HttpClient(handler));

        var check = await new UpdateCheckService(client).FindUpdatedModsAsync([(Lighthouse, "1.0.6")], "4.1.6");

        Assert.Equal([(UnityToolkit, "UnityToolkit")], Named(Assert.Single(check.HeldBack)));
    }

    [Fact]
    public async Task TheSameDependencyTwice_IsNamedOnce()
    {
        var handler = new RoutingHandler(uri => IsDependencies(uri) ? Trees(IcebreakerTree) : Updates(IcebreakerHeld));
        using var client = new SpModApiClient(new HttpClient(handler));

        var check = await new UpdateCheckService(client).FindUpdatedModsAsync([(Icebreaker, "1.1.3")], "4.1.6");

        Assert.Equal([(UnityToolkit, "UnityToolkit"), (CommonLib, "WTT - CommonLib")], Named(Assert.Single(check.HeldBack)));
    }

    [Fact]
    public async Task TreesFetchedForGrouping_AreReused()
    {
        var handler = new RoutingHandler(uri => IsDependencies(uri)
            ? Trees(IcebreakerTree, LighthouseTree)
            : Updates(IcebreakerHeld + "," + LighthouseHeld));
        using var client = new SpModApiClient(new HttpClient(handler));

        var check = await new UpdateCheckService(client).FindUpdatedModsAsync([(Icebreaker, "1.1.3"), (Lighthouse, "1.0.6")], "4.1.6");

        Assert.Equal([(UnityToolkit, "UnityToolkit"), (CommonLib, "WTT - CommonLib")], Named(check.HeldBack.Single(h => h.ModId == Icebreaker)));
        Assert.Equal([(UnityToolkit, "UnityToolkit")], Named(check.HeldBack.Single(h => h.ModId == Lighthouse)));
        Assert.All(check.HeldBack, h => Assert.Empty(h.Together));
        Assert.Single(handler.Requests, IsDependencies);
    }

    [Fact]
    public async Task AFailedTreeCall_LeavesItUnnamed()
    {
        var handler = new RoutingHandler(uri => IsDependencies(uri) ? throw new HttpRequestException("offline") : Updates(IcebreakerHeld));
        using var client = new SpModApiClient(new HttpClient(handler));

        var check = await new UpdateCheckService(client).FindUpdatedModsAsync([(Icebreaker, "1.1.3")], "4.1.6");

        var held = Assert.Single(check.HeldBack);
        Assert.Equal(HeldBackUpdate.MissingReason, held.Reason);
        Assert.Empty(held.Missing);
    }

    [Fact]
    public async Task OtherReasons_FetchNoTree()
    {
        const string chained = """
            {"current_version":{"id":1,"mod_id":1700,"name":"Uses CommonLib","version":"1.0.0"},
             "latest_version":{"id":2,"version":"2.0.0","spt_versions":["4.1.6"]},
             "block_reason":"chain_dependency_conflict"}
            """;
        var handler = new RoutingHandler(_ => Updates(chained));
        using var client = new SpModApiClient(new HttpClient(handler));

        var check = await new UpdateCheckService(client).FindUpdatedModsAsync([(1700, "1.0.0")], "4.1.6");

        Assert.Empty(Assert.Single(check.HeldBack).Missing);
        Assert.Single(handler.Requests);
    }
}
