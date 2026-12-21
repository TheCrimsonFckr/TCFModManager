using System.Text.Json.Nodes;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public enum ProfileCleanerTestEnum
{
    Strength,
    Hacking,
}

public class ProfileCleanerTests : IDisposable
{
    private const string Gun = "6a0000000000000000000001";
    private const string Scope = "6a0000000000000000000002";
    private const string Ammo = "5447a9cd4bdc2dbd208b4567";
    private const string Trader = "6a00000000000000000000aa";
    private const string BaseTrader = "54cb50c76803fa8b248b4571";

    private readonly string _install = Path.Combine(Path.GetTempPath(), "TcfProfileClean_" + Guid.NewGuid());

    public void Dispose()
    {
        if (Directory.Exists(_install)) Directory.Delete(_install, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static readonly string Profile = """
        {"info":{"id":"p1","username":"user"},
         "characters":{
          "pmc":{
           "Info":{"Nickname":"Trapp"},
           "Skills":{"Common":[{"Id":"Strength","Progress":10.750},{"Id":"Hacking","Progress":250.5},{"Id":"SignalsIntelligence","Progress":1}]},
           "Stats":{"Eft":{"DeathCause":{"DamageType":"Bullet","Side":"Savage","Role":"ISBScout","WeaponId":"x"},"Victims":[{"Role":"ISBScout"}]}},
           "Inventory":{
            "items":[
             {"_id":"stash","_tpl":"@AMMO@"},
             {"_id":"gun1","_tpl":"@GUN@","parentId":"stash","slotId":"hideout"},
             {"_id":"mag1","_tpl":"@AMMO@","parentId":"gun1","slotId":"mod_magazine"},
             {"_id":"round1","_tpl":"@AMMO@","parentId":"mag1","slotId":"cartridges"},
             {"_id":"keep1","_tpl":"@AMMO@","parentId":"stash","slotId":"hideout"},
             {"_id":"scope1","_tpl":"@SCOPE@","parentId":"stash","slotId":"hideout"}
            ],
            "fastPanel":{"Item4":"gun1","Item5":"keep1"},
            "favoriteItems":["scope1","keep1"]
           },
           "InsuredItems":[{"tid":"@BASETRADER@","itemId":"gun1"},{"tid":"@BASETRADER@","itemId":"keep1"}],
           "TradersInfo":{"@BASETRADER@":{"unlocked":true},"@TRADER@":{"unlocked":true}},
           "WishList":{"@GUN@":1,"@AMMO@":2}
          },
          "scav":{
           "Skills":{"Common":[{"Id":"Hacking","Progress":5}]},
           "TradersInfo":{"@TRADER@":{}},
           "Inventory":{"items":[]}
          }
         },
         "userbuilds":{
          "weaponBuilds":[{"Id":"b1","Items":[{"_id":"r","_tpl":"@GUN@"}]},{"Id":"b2","Items":[{"_id":"r","_tpl":"@AMMO@"}]}],
          "equipmentBuilds":[],
          "magazineBuilds":[{"Id":"m1","Items":[{"TemplateId":"@SCOPE@","Count":30}]}]
         },
         "dialogues":{"d":{"messages":[
          {"_id":"m1","hasRewards":true,"rewardCollected":false,"items":{"stash":"s","data":[{"_id":"x","_tpl":"@GUN@"}]}},
          {"_id":"m2","hasRewards":true,"rewardCollected":false,"items":{"stash":"s","data":[{"_id":"y","_tpl":"@GUN@"},{"_id":"z","_tpl":"@AMMO@"}]}}
         ]}},
         "insurance":[{"traderId":"t","items":[{"_id":"i1","_tpl":"@GUN@"}]},{"traderId":"t","items":[{"_id":"i2","_tpl":"@AMMO@"}]}],
         "traderPurchases":{"@TRADER@":{},"@BASETRADER@":{}}}
        """.ReplaceLineEndings("").Replace("  ", "")
        .Replace("@GUN@", Gun).Replace("@SCOPE@", Scope).Replace("@AMMO@", Ammo).Replace("@BASETRADER@", BaseTrader).Replace("@TRADER@", Trader);

    private static ProfileCleanTargets Leaving(params string[] ids) => ProfileCleanTargets.For(
        [
            new PrepatchValue("com.cj.skillsextended", ProfileCleaner.SkillTypes, "Hacking"),
            new PrepatchValue("com.cj.skillsextended", ProfileCleaner.SkillTypes, "SignalsIntelligence"),
            new PrepatchValue("com.samc137.isbspecialforces", ProfileCleaner.WildSpawnType, "ISBScout"),
            new PrepatchValue("com.other", "BonusType", "Hacking"),
        ],
        ids);

    private static JsonObject Pmc(JsonNode root) => root["characters"]!["pmc"]!.AsObject();

    [Fact]
    public void Skills_and_the_bot_role_a_leaving_mod_adds_come_out_of_both_characters()
    {
        var (json, name, removed) = ProfileCleaner.Cleaned(Profile, Leaving())!.Value;
        var root = JsonNode.Parse(json)!;

        Assert.Equal("Trapp", name);
        Assert.Equal(["Strength"], Pmc(root)["Skills"]!["Common"]!.AsArray().Select(s => (string)s!["Id"]!));
        Assert.Empty(root["characters"]!["scav"]!["Skills"]!["Common"]!.AsArray());

        var death = Pmc(root)["Stats"]!["Eft"]!["DeathCause"]!.AsObject();
        Assert.True(death.ContainsKey("Role"));
        Assert.Null(death["Role"]);
        Assert.Equal("Bullet", (string)death["DamageType"]!);
        Assert.Equal("ISBScout", (string)Pmc(root)["Stats"]!["Eft"]!["Victims"]![0]!["Role"]!);

        Assert.Equal(
            [
                new ProfileCleanThing(ProfileCleanKind.Skill, "Hacking", 2),
                new ProfileCleanThing(ProfileCleanKind.Skill, "SignalsIntelligence", 1),
                new ProfileCleanThing(ProfileCleanKind.BotRole, "ISBScout", 1),
            ],
            removed);
    }

    [Fact]
    public void Leaving_items_go_with_everything_inside_them_and_what_pointed_at_them()
    {
        var (json, _, removed) = ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader))!.Value;
        var root = JsonNode.Parse(json)!;
        var inventory = Pmc(root)["Inventory"]!;

        Assert.Equal(["stash", "keep1"], inventory["items"]!.AsArray().Select(i => (string)i!["_id"]!));
        Assert.Equal(["Item5"], inventory["fastPanel"]!.AsObject().Select(p => p.Key));
        Assert.Equal(["keep1"], inventory["favoriteItems"]!.AsArray().Select(f => (string)f!));
        Assert.Equal(["keep1"], Pmc(root)["InsuredItems"]!.AsArray().Select(i => (string)i!["itemId"]!));
        Assert.Equal([Ammo], Pmc(root)["WishList"]!.AsObject().Select(w => w.Key));

        Assert.Equal([BaseTrader], Pmc(root)["TradersInfo"]!.AsObject().Select(t => t.Key));
        Assert.Empty(root["characters"]!["scav"]!["TradersInfo"]!.AsObject());
        Assert.Equal([BaseTrader], root["traderPurchases"]!.AsObject().Select(t => t.Key));

        Assert.Equal(["b2"], root["userbuilds"]!["weaponBuilds"]!.AsArray().Select(b => (string)b!["Id"]!));
        Assert.Empty(root["userbuilds"]!["magazineBuilds"]!.AsArray());

        var messages = root["dialogues"]!["d"]!["messages"]!.AsArray();
        Assert.Empty(messages[0]!["items"]!["data"]!.AsArray());
        Assert.False((bool)messages[0]!["hasRewards"]!);
        Assert.True((bool)messages[0]!["rewardCollected"]!);
        Assert.Equal(["z"], messages[1]!["items"]!["data"]!.AsArray().Select(i => (string)i!["_id"]!));
        Assert.True((bool)messages[1]!["hasRewards"]!);

        Assert.Equal(["i2"], root["insurance"]!.AsArray().Select(e => (string)e!["items"]![0]!["_id"]!));

        Assert.Contains(new ProfileCleanThing(ProfileCleanKind.Item, Gun, 5), removed);
        Assert.Contains(new ProfileCleanThing(ProfileCleanKind.Item, Scope, 2), removed);
        Assert.Contains(new ProfileCleanThing(ProfileCleanKind.Trader, Trader, 1), removed);
    }

    private static readonly DateTimeOffset When = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static readonly ProfileKeep Keep = new(
        [
            new KeptMod("Gun mod", ["com.gun"], new HashSet<string> { Gun, Scope }, new HashSet<string>()),
            new KeptMod("Skills mod", ["com.cj.skillsextended"], new HashSet<string> { Trader }, new HashSet<string> { "Hacking" }),
        ],
        When);

    private static JsonArray KeptEntries(JsonNode root) => root[ProfileCleaner.KeptKey]!["entries"]!.AsArray();

    private static JsonObject KeptFor(JsonNode root, string mod) => KeptEntries(root).Single(e => (string)e!["mod"]! == mod)!.AsObject();

    private static List<List<string>> Assemblies(JsonObject entry) =>
        entry["items"]!.AsArray().Select(a => a!.AsArray().Select(i => (string)i!["_id"]!).ToList()).ToList();

    [Fact]
    public void A_clean_without_keep_keeps_nothing()
    {
        var (json, _, _) = ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader))!.Value;

        Assert.Null(JsonNode.Parse(json)![ProfileCleaner.KeptKey]);
    }

    [Fact]
    public void A_keeping_clean_takes_out_the_same_as_a_plain_one()
    {
        var (plain, _, plainRemoved) = ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader))!.Value;
        var (json, _, removed) = ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader), Keep)!.Value;
        var root = JsonNode.Parse(json)!.AsObject();

        Assert.Equal(plainRemoved, removed);
        root.Remove(ProfileCleaner.KeptKey);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(plain), root));
    }

    [Fact]
    public void What_goes_is_kept_under_the_mod_it_belongs_to()
    {
        var (json, _, _) = ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader), Keep)!.Value;
        var root = JsonNode.Parse(json)!;

        Assert.Equal(1, (int)root[ProfileCleaner.KeptKey]!["version"]!);
        Assert.Equal(["Gun mod", "Skills mod", ""], KeptEntries(root).Select(e => (string)e!["mod"]!));

        var gun = KeptFor(root, "Gun mod");
        Assert.Equal(["com.gun"], gun["guids"]!.AsArray().Select(g => (string)g!));
        Assert.Equal([Gun, Scope], gun["ids"]!.AsArray().Select(g => (string)g!));
        Assert.Equal("2026-12-14T09:00:00.0000000Z", (string)gun["kept"]!);
        Assert.Equal(["b1"], gun["builds"]!["weaponBuilds"]!.AsArray().Select(b => (string)b!["Id"]!));
        Assert.Equal(["m1"], gun["builds"]!["magazineBuilds"]!.AsArray().Select(b => (string)b!["Id"]!));
        var assemblies = Assemblies(gun);
        Assert.Equal(5, assemblies.Count);
        Assert.Contains(["gun1", "mag1", "round1"], assemblies);
        Assert.Contains(["scope1"], assemblies);
        Assert.Contains(["x"], assemblies);
        Assert.Contains(["y"], assemblies);
        Assert.Contains(["i1"], assemblies);
        Assert.Null(gun["skills"]);

        var skills = KeptFor(root, "Skills mod");
        Assert.Equal(["Hacking"], skills["skills"]!["pmc"]!.AsArray().Select(k => (string)k!["Id"]!));
        Assert.Equal(250.5, (double)skills["skills"]!["pmc"]![0]!["Progress"]!);
        Assert.Equal(["Hacking"], skills["skills"]!["scav"]!.AsArray().Select(k => (string)k!["Id"]!));
        Assert.True((bool)skills["traders"]!["pmc"]![Trader]!["unlocked"]!);
        Assert.NotNull(skills["traders"]!["scav"]![Trader]);
        Assert.NotNull(skills["traderPurchases"]![Trader]);
        Assert.Null(skills["items"]);

        var unclaimed = KeptFor(root, "");
        Assert.Empty(unclaimed["guids"]!.AsArray());
        Assert.Equal(["SignalsIntelligence"], unclaimed["skills"]!["pmc"]!.AsArray().Select(k => (string)k!["Id"]!));
    }

    [Fact]
    public void A_second_clean_adds_entries_and_leaves_the_kept_ones_alone()
    {
        var (first, _, _) = ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader), Keep)!.Value;
        var withNewGun = JsonNode.Parse(first)!.AsObject();
        Pmc(withNewGun)["Inventory"]!["items"]!.AsArray().Add((JsonNode)new JsonObject { ["_id"] = "gun2", ["_tpl"] = Gun, ["parentId"] = "stash", ["slotId"] = "hideout" });

        var (second, _, removed) = ProfileCleaner.Cleaned(withNewGun.ToJsonString(), Leaving(Gun), Keep)!.Value;
        var entries = KeptEntries(JsonNode.Parse(second)!);

        Assert.Equal([new ProfileCleanThing(ProfileCleanKind.Item, Gun, 1)], removed);
        Assert.Equal(4, entries.Count);
        Assert.Equal(5, Assemblies(entries[0]!.AsObject()).Count);
        Assert.Equal("Gun mod", (string)entries[3]!["mod"]!);
        Assert.Equal([["gun2"]], Assemblies(entries[3]!.AsObject()));
    }

    [Fact]
    public void Nothing_to_take_out_adds_no_kept_entry()
    {
        var (first, _, _) = ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader), Keep)!.Value;

        var (again, _, removed) = ProfileCleaner.Cleaned(first, Leaving(Gun, Scope, Trader), Keep)!.Value;

        Assert.Empty(removed);
        Assert.Same(first, again);
    }

    private static string KeptProfile() => ProfileCleaner.Cleaned(Profile, Leaving(Gun, Scope, Trader), Keep)!.Value.Json;

    private static (JsonObject Root, PutBackResult Result) PutBack(string json, params int[] indexes)
    {
        var (back, result) = ProfileKeptContent.PutBack(json, indexes, mod => $"Kept while {mod} was off", When)!.Value;
        return (JsonNode.Parse(back)!.AsObject(), result);
    }

    [Fact]
    public void Kept_entries_say_what_they_hold_and_are_found_by_guid()
    {
        var entries = ProfileKeptContent.Entries(KeptProfile());

        Assert.Equal(
            [
                new KeptEntry(0, "Gun mod", ["com.gun"], When, 0, 0, 2, 7),
                new KeptEntry(1, "Skills mod", ["com.cj.skillsextended"], When, 2, 1, 0, 0),
                new KeptEntry(2, "", [], When, 1, 0, 0, 0),
            ],
            entries,
            (a, b) => a.Index == b.Index && a.Mod == b.Mod && a.Guids.SequenceEqual(b.Guids) && a.Kept == b.Kept
                && a.Skills == b.Skills && a.Traders == b.Traders && a.Builds == b.Builds && a.Items == b.Items);
        Assert.Equal([0], ProfileKeptContent.ForMods(entries, ["COM.GUN"]).Select(e => e.Index));
        Assert.Empty(ProfileKeptContent.Entries(Profile));
    }

    [Fact]
    public void Items_come_back_by_one_system_mail_with_new_ids_and_their_links_kept()
    {
        var (root, result) = PutBack(KeptProfile(), 0);

        Assert.Equal(new PutBackResult(0, 0, 2, 7, 1), result);
        var dialogue = root["dialogues"]![ProfileKeptContent.SystemDialogue]!;
        Assert.Equal(7, (int)dialogue["type"]!);
        Assert.Equal(1, (int)dialogue["new"]!);
        Assert.Equal(1, (int)dialogue["attachmentsNew"]!);

        var message = dialogue["messages"]!.AsArray().Single()!;
        Assert.Equal("Kept while Gun mod was off", (string)message["text"]!);
        Assert.Equal(ProfileKeptContent.SystemDialogue, (string)message["uid"]!);
        Assert.Equal(When.ToUnixTimeSeconds(), (long)message["dt"]!);
        Assert.Equal(31_536_000, (long)message["maxStorageTime"]!);
        Assert.True((bool)message["hasRewards"]!);
        Assert.False((bool)message["rewardCollected"]!);

        var stash = (string)message["items"]!["stash"]!;
        var data = message["items"]!["data"]!.AsArray().Select(i => i!.AsObject()).ToList();
        Assert.Equal(7, data.Count);
        var ids = data.Select(i => (string)i["_id"]!).ToList();
        Assert.Equal(7, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{24}$", id));
        Assert.DoesNotContain("gun1", ids);

        var roots = data.Where(i => (string)i["parentId"]! == stash).ToList();
        Assert.Equal(5, roots.Count);
        Assert.All(roots, r => Assert.Equal("main", (string)r["slotId"]!));
        var gun = roots.Single(r => (string)r["_tpl"]! == Gun && data.Any(i => (string?)i["parentId"] == (string)r["_id"]!));
        var mag = data.Single(i => (string?)i["parentId"] == (string)gun["_id"]!);
        Assert.Equal("mod_magazine", (string)mag["slotId"]!);
        Assert.Equal("cartridges", (string)data.Single(i => (string?)i["parentId"] == (string)mag["_id"]!)["slotId"]!);

        var weaponBuilds = root["userbuilds"]!["weaponBuilds"]!.AsArray();
        Assert.Equal(["b2", "b1"], weaponBuilds.Select(b => (string)b!["Id"]!));
        Assert.NotEqual("r", (string)weaponBuilds[1]!["Items"]![0]!["_id"]!);
        Assert.Equal(["m1"], root["userbuilds"]!["magazineBuilds"]!.AsArray().Select(b => (string)b!["Id"]!));

        Assert.Equal(["Skills mod", ""], root[ProfileCleaner.KeptKey]!["entries"]!.AsArray().Select(e => (string)e!["mod"]!));
    }

    [Fact]
    public void Skills_keep_the_higher_progress_and_traders_come_back_where_they_are_missing()
    {
        var kept = JsonNode.Parse(KeptProfile())!.AsObject();
        Pmc(kept)["Skills"]!["Common"]!.AsArray().Add((JsonNode)new JsonObject { ["Id"] = "Hacking", ["Progress"] = 300 });

        var (root, result) = PutBack(kept.ToJsonString(), 1);

        Assert.Equal(new PutBackResult(1, 1, 0, 0, 0), result);
        var pmcHacking = Pmc(root)["Skills"]!["Common"]!.AsArray().Where(s => (string)s!["Id"]! == "Hacking").ToList();
        Assert.Equal(300, (double)pmcHacking.Single()!["Progress"]!);
        Assert.Equal(5, (double)root["characters"]!["scav"]!["Skills"]!["Common"]![0]!["Progress"]!);
        Assert.True((bool)Pmc(root)["TradersInfo"]![Trader]!["unlocked"]!);
        Assert.NotNull(root["characters"]!["scav"]!["TradersInfo"]![Trader]);
        Assert.NotNull(root["traderPurchases"]![Trader]);
        Assert.Null(root["dialogues"]![ProfileKeptContent.SystemDialogue]);
    }

    [Fact]
    public void A_lower_kept_skill_is_raised_and_putting_everything_back_takes_the_key_away()
    {
        var kept = JsonNode.Parse(KeptProfile())!.AsObject();
        Pmc(kept)["Skills"]!["Common"]!.AsArray().Add((JsonNode)new JsonObject { ["Id"] = "Hacking", ["Progress"] = 3 });

        var (root, result) = PutBack(kept.ToJsonString(), 0, 1, 2);

        Assert.Equal(new PutBackResult(3, 1, 2, 7, 1), result);
        Assert.Equal(250.5, (double)Pmc(root)["Skills"]!["Common"]!.AsArray().Single(s => (string)s!["Id"]! == "Hacking")!["Progress"]!);
        Assert.Null(root[ProfileCleaner.KeptKey]);
    }

    [Fact]
    public void A_profile_with_nothing_to_take_out_comes_back_as_it_was()
    {
        var targets = ProfileCleanTargets.For([new PrepatchValue("g", ProfileCleaner.SkillTypes, "Lockpicking")], ["6b0000000000000000000009"]);

        var (json, _, removed) = ProfileCleaner.Cleaned(Profile, targets)!.Value;

        Assert.Empty(removed);
        Assert.Same(Profile, json);
    }

    [Fact]
    public void The_rest_of_the_profile_is_written_as_it_was()
    {
        var (json, _, _) = ProfileCleaner.Cleaned(Profile, Leaving())!.Value;

        Assert.DoesNotContain('\n', json);
        Assert.Contains("\"Progress\":10.750", json);
        Assert.Contains("\"Role\":null", json);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(Profile)!["dialogues"], JsonNode.Parse(json)!["dialogues"]));
    }

    [Fact]
    public void Values_nothing_knows_any_more_are_found_without_naming_a_mod()
    {
        var targets = ProfileCleanTargets.Unknown(new HashSet<string> { "Strength", "SignalsIntelligence" }, new HashSet<string> { "assault" });

        var (_, _, removed) = ProfileCleaner.Cleaned(Profile, targets)!.Value;

        Assert.Equal(
            [new ProfileCleanThing(ProfileCleanKind.Skill, "Hacking", 2), new ProfileCleanThing(ProfileCleanKind.BotRole, "ISBScout", 1)],
            removed);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"characters":{}}""")]
    [InlineData("""{"info":{},"a":1,"a":2}""")]
    public void Something_that_isnt_a_profile_is_left_alone(string json)
    {
        Assert.Null(ProfileCleaner.Cleaned(json, Leaving(Gun)));
    }

    [Fact]
    public void Only_values_of_kinds_it_knows_are_cleaned()
    {
        Assert.True(ProfileCleaner.CanClean(ProfileCleaner.SkillTypes));
        Assert.True(ProfileCleaner.CanClean(ProfileCleaner.WildSpawnType));
        Assert.False(ProfileCleaner.CanClean("BonusType"));
        Assert.False(ProfileCleaner.CanClean("HideoutAreas"));
    }

    private string MakeInstall(params (string File, string Json)[] profiles)
    {
        var server = Path.Combine(_install, "SPT_Runtime");
        Directory.CreateDirectory(Path.Combine(server, "user", "profiles"));
        File.WriteAllText(Path.Combine(server, "SPT.Server.exe"), "");
        foreach (var (file, json) in profiles) File.WriteAllText(Path.Combine(server, "user", "profiles", file), json);
        return Path.Combine(server, "user", "profiles");
    }

    [Fact]
    public void Plan_lists_only_profiles_with_something_to_take_out_and_Clean_backs_up_first()
    {
        var other = Profile.Replace("Hacking", "Strength").Replace("SignalsIntelligence", "Vitality").Replace("ISBScout", "assault").Replace("Trapp", "Other");
        var folder = MakeInstall(("a.json", Profile), ("b.json", other));
        var backups = new ProfileBackups(Path.Combine(_install, "backups"));

        var plans = ProfileCleaner.Plan(_install, Leaving());
        var plan = Assert.Single(plans);
        Assert.Equal(("Trapp", Path.Combine(folder, "a.json")), (plan.ProfileName, plan.ProfilePath));

        var result = ProfileCleaner.Clean(_install, plans, Leaving(), backups);

        Assert.Null(result.Failure);
        Assert.Single(result.Cleaned);
        Assert.DoesNotContain("Hacking", File.ReadAllText(Path.Combine(folder, "a.json")));
        Assert.Equal(other, File.ReadAllText(Path.Combine(folder, "b.json")));

        var backup = Assert.Single(backups.List(_install));
        Assert.Equal(ProfileBackups.BeforeClean, backup.Reason);
    }

    [Fact]
    public void Plan_and_Find_leave_out_skipped_profiles()
    {
        MakeInstall(("a.json", Profile), ("b.json", KeptProfile()));
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A", "b" };

        Assert.Empty(ProfileCleaner.Plan(_install, Leaving(), skip));
        Assert.Empty(ProfileKeptContent.Find(_install, entries => entries, skip));
        Assert.NotEmpty(ProfileCleaner.Plan(_install, Leaving()));
    }

    [Fact]
    public void Kept_profiles_are_found_by_mod_and_put_back_after_a_backup()
    {
        var folder = MakeInstall(("a.json", KeptProfile()), ("b.json", Profile.Replace("Trapp", "Other")));
        var backups = new ProfileBackups(Path.Combine(_install, "backups"));

        var found = ProfileKeptContent.Find(_install, entries => ProfileKeptContent.ForMods(entries, ["com.gun"]));
        var profile = Assert.Single(found);
        Assert.Equal(("Trapp", Path.Combine(folder, "a.json")), (profile.ProfileName, profile.ProfilePath));
        Assert.Equal(["Gun mod"], profile.Entries.Select(e => e.Mod));
        Assert.Empty(ProfileKeptContent.Find(_install, entries => ProfileKeptContent.ForMods(entries, ["com.nothing"])));

        var result = ProfileKeptContent.PutBack(_install, found, mod => $"Kept while {mod} was off", backups, When);

        Assert.Null(result.Failure);
        Assert.Equal(new PutBackResult(0, 0, 2, 7, 1), Assert.Single(result.Done).Result);
        Assert.Contains("Kept while Gun mod was off", File.ReadAllText(Path.Combine(folder, "a.json")));
        Assert.Equal(["Skills mod", ""], ProfileKeptContent.Entries(File.ReadAllText(Path.Combine(folder, "a.json"))).Select(e => e.Mod));
        Assert.Equal(ProfileBackups.BeforePutBack, Assert.Single(backups.List(_install)).Reason);
    }

    [Fact]
    public void A_profile_that_cant_be_read_stops_the_clean_before_anything_is_written()
    {
        var folder = MakeInstall(("a.json", Profile), ("b.json", Profile.Replace("Trapp", "Second")));
        var plans = ProfileCleaner.Plan(_install, Leaving());
        Assert.Equal(2, plans.Count);

        File.WriteAllText(Path.Combine(folder, "b.json"), "{ broken");

        var result = ProfileCleaner.Clean(_install, plans, Leaving(), new ProfileBackups(Path.Combine(_install, "backups")));

        Assert.Equal(ProfileCleanFailure.Unreadable, result.Failure);
        Assert.Equal("Second", result.FailedProfile);
        Assert.Empty(result.Cleaned);
        Assert.Equal(Profile, File.ReadAllText(Path.Combine(folder, "a.json")));
    }

    [Fact]
    public void Prepatch_values_carry_their_enum_type()
    {
        var patchers = Path.Combine(_install, "SPT_Runtime", "user", "patchers", "com.cj.skillsextended");
        Directory.CreateDirectory(patchers);
        Directory.CreateDirectory(Path.Combine(_install, "SPT_Runtime", "user", "mods"));
        File.WriteAllText(Path.Combine(patchers, "EnumExtensions.json"), """
            [ { "enumType": "SPTarkov.Server.Core.Models.Enums.SkillTypes", "constantName": "Hacking", "constantValue": 200 },
              { "enumType": "SPTarkov.Server.Core.Models.Eft.Common.WildSpawnType", "constantName": "ISBScout", "constantValue": 13711 } ]
            """);

        Assert.Equal(
            [
                new PrepatchValue("com.cj.skillsextended", ProfileCleaner.SkillTypes, "Hacking"),
                new PrepatchValue("com.cj.skillsextended", ProfileCleaner.WildSpawnType, "ISBScout"),
            ],
            ServerPrepatches.Values(_install));
    }

    [Fact]
    public void An_enums_names_are_read_from_the_assemblys_metadata()
    {
        var names = ServerEnums.NamesIn(typeof(ProfileCleanerTestEnum).Assembly.Location, typeof(ProfileCleanerTestEnum).FullName!);

        Assert.Equal(new HashSet<string> { "Strength", "Hacking" }, names);
        Assert.Null(ServerEnums.NamesIn(typeof(ProfileCleanerTestEnum).Assembly.Location, "No.Such.Enum"));
        Assert.Null(ServerEnums.Names(_install, ServerEnums.SkillTypes));
    }
}
