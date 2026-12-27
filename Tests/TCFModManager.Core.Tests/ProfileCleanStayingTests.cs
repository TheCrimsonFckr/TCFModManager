using System.Text.Json.Nodes;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-103 S10: a clean after mods were turned off or removed only takes out what none of the mods
// still turned on has. Every test plans the clean for both mods first, as the question does.
//
public class ProfileCleanStayingTests : IDisposable
{
    private const string BaseItem = "5447a9cd4bdc2dbd208b4567";
    private const string GunId = "6a0000000000000000000001";
    private const string ArmourId = "6a0000000000000000000002";
    private const string SharedId = "6a0000000000000000000003";
    private const string TraderId = "6a00000000000000000000aa";

    private readonly string _install = Path.Combine(Path.GetTempPath(), "TcfCleanStaying_" + Guid.NewGuid());
    private readonly string _server;
    private readonly string _profile;

    public ProfileCleanStayingTests()
    {
        _server = Path.Combine(_install, "SPT_Runtime");
        _profile = Path.Combine(_server, "user", "profiles", "p1.json");
        Write(Path.Combine(_server, "SPT.Server.exe"), "");
        Write(Path.Combine(_server, "SPT_Data", "database", "templates", "items.json"), $$"""{ "{{BaseItem}}": {} }""");
        Write(_profile, $$"""
            {
              "info": { "id": "p1", "username": "user" },
              "characters": {
                "pmc": {
                  "Info": { "Nickname": "Trapp" },
                  "Skills": { "Common": [ { "Id": "Hacking" }, { "Id": "Lockpicking" } ] },
                  "Stats": { "Eft": { "DeathCause": { "Role": "ArmourBoss" } } },
                  "Inventory": { "items": [
                    { "_id": "i1", "_tpl": "{{BaseItem}}" }, { "_id": "i2", "_tpl": "{{GunId}}" },
                    { "_id": "i3", "_tpl": "{{ArmourId}}" }, { "_id": "i4", "_tpl": "{{SharedId}}" } ] },
                  "TradersInfo": { "{{TraderId}}": {} }
                }
              }
            }
            """);

        Mod("Guns", "com.test.guns", GunId, SharedId, TraderId);
        Mod("Armour", "com.test.armour", ArmourId, SharedId);
        Patch("com.test.guns", (ProfileCleaner.SkillTypes, "Hacking"));
        Patch("com.test.armour", (ProfileCleaner.SkillTypes, "Lockpicking"), (ProfileCleaner.WildSpawnType, "ArmourBoss"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_install)) Directory.Delete(_install, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Folder(string name) => Path.Combine(_server, "user", "mods", name);

    private void Mod(string name, string guid, params string[] ids)
    {
        Write(Path.Combine(Folder(name), "package.json"), $$"""{ "name": "{{guid}}" }""");
        Write(Path.Combine(Folder(name), "db", "items.json"), "[" + string.Join(",", ids.Select(i => $"\"{i}\"")) + "]");
    }

    private void Patch(string guid, params (string Type, string Name)[] values) =>
        Write(Path.Combine(_server, "user", "patchers", guid, "enums.json"),
            "[" + string.Join(",", values.Select(v => $$"""{ "enumType": "{{v.Type}}", "constantName": "{{v.Name}}" }""")) + "]");

    private InstalledMod Installed(string name) =>
        new() { Name = name, Target = InstalledModTarget.Server, FolderPath = Folder(name) };

    private ProfileCleanTargets PlannedForBoth()
    {
        var losses = ProfileModItems.Check(_install, [("Guns", [Folder("Guns")]), ("Armour", [Folder("Armour")])]);
        return ProfileCleanTargets.For(ServerPrepatches.Values(_install), losses.SelectMany(l => l.Things).Select(t => t.Id));
    }

    private (string[] Items, string[] Skills, string? Role, string[] Traders) After(ProfileCleanTargets targets)
    {
        var pmc = JsonNode.Parse(ProfileCleaner.Cleaned(File.ReadAllText(_profile), targets)!.Value.Json)!["characters"]!["pmc"]!;
        return (
            [.. pmc["Inventory"]!["items"]!.AsArray().Select(i => (string)i!["_tpl"]!)],
            [.. pmc["Skills"]!["Common"]!.AsArray().Select(s => (string)s!["Id"]!)],
            (string?)pmc["Stats"]!["Eft"]!["DeathCause"]!["Role"],
            [.. pmc["TradersInfo"]!.AsObject().Select(t => t.Key)]);
    }

    [Fact]
    public void WhenOneOfTwoModsCouldNotMove_OnlyTheOtherIsCleaned()
    {
        var targets = PlannedForBoth();
        Write(Path.Combine(_server, "user", "mods.disabled", "Armour", "in-the-way.txt"), "");

        var outcome = ModDisableService.Apply([Installed("Guns"), Installed("Armour")], disable: true, _install);
        Assert.Equal("Armour", Assert.Single(outcome.Failed).ModName);

        var after = After(targets.WithoutWhatStays(_install, turnedOn: ["com.test.armour"], removed: []));

        Assert.Equal([BaseItem, ArmourId, SharedId], after.Items);
        Assert.Equal(["Lockpicking"], after.Skills);
        Assert.Equal("ArmourBoss", after.Role);
        Assert.Empty(after.Traders);
    }

    [Fact]
    public void WhenBothMoved_BothAreCleaned()
    {
        var targets = PlannedForBoth();
        Assert.Empty(ModDisableService.Apply([Installed("Guns"), Installed("Armour")], disable: true, _install).Failed);

        var after = After(targets.WithoutWhatStays(_install, turnedOn: [], removed: []));

        Assert.Equal([BaseItem], after.Items);
        Assert.Empty(after.Skills);
        Assert.Null(after.Role);
        Assert.Empty(after.Traders);
    }

    [Fact]
    public void WhenNeitherMoved_NothingIsCleaned()
    {
        var targets = PlannedForBoth().WithoutWhatStays(_install, turnedOn: ["com.test.guns", "com.test.armour"], removed: []);

        Assert.Empty(ProfileCleaner.Plan(_install, targets));
    }

    [Fact]
    public void ARemovedModsLeftoverFilesDontCount()
    {
        var targets = PlannedForBoth();
        File.Delete(Path.Combine(Folder("Guns"), "package.json"));
        File.Delete(Path.Combine(Folder("Guns"), "db", "items.json"));
        Write(Path.Combine(Folder("Guns"), "logs", "seen.log"), GunId);

        var after = After(targets.WithoutWhatStays(_install, turnedOn: ["com.test.armour"], removed: [Folder("Guns")]));

        Assert.DoesNotContain(GunId, after.Items);
        Assert.Contains(SharedId, after.Items);
    }

    [Fact]
    public void DataAnotherModWroteDoesNotKeepAnItemInTheProfile()
    {
        var targets = PlannedForBoth();
        Assert.Empty(ModDisableService.Apply([Installed("Guns"), Installed("Armour")], disable: true, _install).Failed);
        Write(Path.Combine(Folder("Flea"), "config.json"), "{}");
        Write(Path.Combine(Folder("Flea"), "data", "prices.json"), $"[\"{GunId}\"]");

        var after = After(targets.WithoutWhatStays(
            _install, turnedOn: [], removed: [], shippedFiles: ["SPT_Runtime/user/mods/Flea/config.json"]));

        Assert.Equal([BaseItem], after.Items);
    }
}
