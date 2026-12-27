using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TCFModManager.Core.Services;

public enum ProfileCleanKind
{
    Skill,
    BotRole,
    Item,
    Trader,
}

/// <summary>One thing taken out of a profile: a skill, a bot role in its cause of death, an item (counting every copy) or a trader.</summary>
public sealed record ProfileCleanThing(ProfileCleanKind Kind, string Value, int Count);

/// <summary>What a clean takes out: skills and bot roles by name, items and traders by id.</summary>
public sealed record ProfileCleanTargets(Func<string, bool> Skill, Func<string, bool> BotRole, IReadOnlySet<string> Ids)
{
    public static ProfileCleanTargets For(IEnumerable<PrepatchValue> values, IEnumerable<string> ids)
    {
        var list = values.ToList();
        var skills = list.Where(v => v.EnumType == ProfileCleaner.SkillTypes).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var roles = list.Where(v => v.EnumType == ProfileCleaner.WildSpawnType).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        return new(skills.Contains, roles.Contains, ids.ToHashSet(StringComparer.Ordinal));
    }

    // Anything SPT itself doesn't have and no staying mod adds.
    public static ProfileCleanTargets Unknown(IReadOnlySet<string> knownSkills, IReadOnlySet<string> knownRoles) =>
        new(s => !knownSkills.Contains(s), r => !knownRoles.Contains(r), new HashSet<string>(StringComparer.Ordinal));

    // OPEN-103 S10: the targets less anything a server mod still turned on carries or adds. turnedOn: the
    // GUIDs of those mods. removed: folders of mods that went, which can still hold files left behind.
    public ProfileCleanTargets WithoutWhatStays(
        string installPath, IReadOnlyCollection<string> turnedOn, IReadOnlyCollection<string> removed, IEnumerable<string>? shippedFiles = null)
    {
        var carried = ProfileModItems.CarriedNow(installPath, Ids, removed, shippedFiles);
        var on = turnedOn.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = ServerPrepatches.Values(installPath).Where(v => on.Contains(v.Guid)).ToList();
        var skills = added.Where(v => v.EnumType == ProfileCleaner.SkillTypes).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var roles = added.Where(v => v.EnumType == ProfileCleaner.WildSpawnType).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);

        return new(
            s => Skill(s) && !skills.Contains(s),
            r => BotRole(r) && !roles.Contains(r),
            Ids.Where(id => !carried.Contains(id)).ToHashSet(StringComparer.Ordinal));
    }
}

/// <summary>One profile file and what a clean would take out of it.</summary>
public sealed record ProfileCleanPlan(string ProfilePath, string ProfileName, IReadOnlyList<ProfileCleanThing> Things);

public enum ProfileCleanFailure
{
    BackupFailed,
    Unreadable,
    WriteFailed,
}

/// <summary>A leaving mod a keeping clean files what it takes out under: by its item and trader ids, and its skills.</summary>
public sealed record KeptMod(string Name, IReadOnlyList<string> Guids, IReadOnlySet<string> Ids, IReadOnlySet<string> Skills);

/// <summary>A clean that keeps what it takes out in the profile, one entry per leaving mod.</summary>
public sealed record ProfileKeep(IReadOnlyList<KeptMod> Mods, DateTimeOffset When);

/// <summary>A clean's outcome: the profiles changed, or why none were.</summary>
public sealed record ProfileCleanResult(IReadOnlyList<ProfileCleanPlan> Cleaned, ProfileCleanFailure? Failure = null, string? FailedProfile = null);

//
// OPEN-60: takes out of SPT profiles what mods that are leaving (or gone) put there - the skills and
// cause-of-death bot roles their enum prepatches add (C1), and their items and traders (C5).
// Profiles are only written after a backup of all of them, and all of them or none (C2).
// OPEN-96: with a ProfileKeep, what goes is kept in the profile under KeptKey, for putting back.
//
public static class ProfileCleaner
{
    public const string SkillTypes = "SkillTypes";
    public const string WildSpawnType = "WildSpawnType";

    public const string KeptKey = "tcfmmKeptContent";

    private static readonly string[] Sides = ["pmc", "scav"];

    public static bool CanClean(string enumType) => enumType is SkillTypes or WildSpawnType;

    // Every profile in the install with something to take out.
    public static IReadOnlyList<ProfileCleanPlan> Plan(string? installPath, ProfileCleanTargets targets, IReadOnlySet<string>? skip = null)
    {
        if (ProfileBackups.ProfilesFolder(installPath) is not { } folder) return [];

        var plans = new List<ProfileCleanPlan>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (skip.Skips(file)) continue;
                try
                {
                    if (Cleaned(File.ReadAllText(file), targets) is { Removed.Count: > 0 } cleaned)
                        plans.Add(new ProfileCleanPlan(file, cleaned.Name, cleaned.Removed));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Debug("Profiles", $"couldn't read profile {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Profiles", $"couldn't list {folder}: {ex.Message}");
        }

        return plans;
    }

    // Backs up every profile, then cleans the chosen ones - all or none.
    public static ProfileCleanResult Clean(string installPath, IReadOnlyList<ProfileCleanPlan> chosen, ProfileCleanTargets targets, ProfileBackups backups,
        ProfileKeep? keep = null)
    {
        if (chosen.Count == 0) return new([]);
        if (!backups.EnsureBackupBefore(installPath, ProfileBackups.BeforeClean, string.Join(", ", chosen.Select(c => c.ProfileName)))) return new([], ProfileCleanFailure.BackupFailed);

        var work = new List<(ProfileCleanPlan Plan, string Before, string After, IReadOnlyList<ProfileCleanThing> Removed)>();
        foreach (var plan in chosen)
        {
            string before;
            try
            {
                before = File.ReadAllText(plan.ProfilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Profiles", $"couldn't read {plan.ProfilePath} to clean it: {ex.Message}");
                return new([], ProfileCleanFailure.Unreadable, plan.ProfileName);
            }

            if (Cleaned(before, targets, keep) is not { } cleaned)
                return new([], ProfileCleanFailure.Unreadable, plan.ProfileName);
            if (cleaned.Removed.Count > 0) work.Add((plan, before, cleaned.Json, cleaned.Removed));
        }

        var written = new List<(ProfileCleanPlan Plan, string Before)>();
        foreach (var (plan, before, after, _) in work)
        {
            try
            {
                SafeFile.WriteText(plan.ProfilePath, after);
                written.Add((plan, before));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Profiles", $"couldn't write {plan.ProfilePath}: {ex.Message} - putting back the {written.Count} already cleaned");
                foreach (var (done, original) in written)
                {
                    try { SafeFile.WriteText(done.ProfilePath, original); }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                    {
                        AppLog.Warn("Profiles", $"couldn't put back {done.ProfilePath}: {again.Message}");
                    }
                }

                return new([], ProfileCleanFailure.WriteFailed, plan.ProfileName);
            }
        }

        foreach (var (plan, _, _, removed) in work)
            AppLog.Info("Profiles", $"{(keep is null ? "cleaned" : "cleaned and kept")} {plan.ProfileName} ({Path.GetFileName(plan.ProfilePath)}): "
                + string.Join(", ", removed.Select(r => $"{r.Kind} {r.Value}" + (r.Count > 1 ? $" x{r.Count}" : ""))));

        return new([.. work.Select(w => w.Plan with { Things = w.Removed })]);
    }

    // The profile with the targets taken out, its display name, and what went. Null when it isn't a profile that can be read.
    public static (string Json, string Name, IReadOnlyList<ProfileCleanThing> Removed)? Cleaned(string json, ProfileCleanTargets targets,
        ProfileKeep? keep = null)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject { } root && root["info"] is JsonObject ? Take(json, root, targets, keep) : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            AppLog.Debug("Profiles", $"couldn't read a profile: {ex.Message}");
            return null;
        }
    }

    private static (string Json, string Name, IReadOnlyList<ProfileCleanThing> Removed) Take(string json, JsonObject root, ProfileCleanTargets targets,
        ProfileKeep? keep)
    {
        var kept = keep is null ? null : new Kept(keep);
        var keptBefore = root[KeptKey];
        if (keptBefore is not null) root.Remove(KeptKey);

        var removed = new Dictionary<(ProfileCleanKind, string), int>();
        void Count(ProfileCleanKind kind, string value, int by = 1) => removed[(kind, value)] = removed.GetValueOrDefault((kind, value)) + by;

        var characters = root["characters"] as JsonObject;
        foreach (var side in Sides)
        {
            if (characters?[side] is not JsonObject character) continue;

            if (Get(Get(character, "Skills"), "Common") is JsonArray skills)
            {
                foreach (var skill in skills.ToList())
                {
                    if (Text(Get(skill, "Id")) is { } id && targets.Skill(id))
                    {
                        kept?.Skill(side, id, skill!.DeepClone());
                        skills.Remove(skill);
                        Count(ProfileCleanKind.Skill, id);
                    }
                }
            }

            if (Get(Get(Get(character, "Stats"), "Eft"), "DeathCause") is JsonObject death && Text(death["Role"]) is { } role && targets.BotRole(role))
            {
                death["Role"] = null;
                Count(ProfileCleanKind.BotRole, role);
            }

            if (character["TradersInfo"] is JsonObject traders)
            {
                foreach (var trader in traders.Select(t => t.Key).Where(targets.Ids.Contains).ToList())
                {
                    kept?.Trader(side, trader, traders[trader]?.DeepClone());
                    traders.Remove(trader);
                    if (!removed.ContainsKey((ProfileCleanKind.Trader, trader))) Count(ProfileCleanKind.Trader, trader);
                }
            }

            if (character["WishList"] is JsonObject wishes)
            {
                foreach (var wish in wishes.Select(w => w.Key).Where(targets.Ids.Contains).ToList()) wishes.Remove(wish);
            }
        }

        if (root["traderPurchases"] is JsonObject purchases)
        {
            foreach (var trader in purchases.Select(p => p.Key).Where(targets.Ids.Contains).ToList())
            {
                kept?.Purchase(trader, purchases[trader]?.DeepClone());
                purchases.Remove(trader);
                if (!removed.ContainsKey((ProfileCleanKind.Trader, trader))) Count(ProfileCleanKind.Trader, trader);
            }
        }

        if (targets.Ids.Count > 0)
        {
            RemoveBuilds(root["userbuilds"] as JsonObject, targets.Ids, Count, kept);

            var goneIds = new HashSet<string>(StringComparer.Ordinal);
            var emptied = new HashSet<JsonArray>(ReferenceEqualityComparer.Instance);
            RemoveItems(root, targets.Ids, goneIds, emptied, Count, kept);

            foreach (var side in Sides)
            {
                if (characters?[side] is not JsonObject character) continue;
                Unlink(character, goneIds);
            }

            SettleMessages(root["dialogues"] as JsonObject, emptied);
            SettleInsurance(root["insurance"] as JsonArray, emptied);
        }

        if (keptBefore is not null) root[KeptKey] = keptBefore;

        var name = DisplayName(root);
        if (removed.Count == 0) return (json, name, []);

        kept?.AddTo(root);

        var options = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = IsIndented(json),
        };

        IReadOnlyList<ProfileCleanThing> things = [.. removed.Select(r => new ProfileCleanThing(r.Key.Item1, r.Key.Item2, r.Value))
            .OrderBy(t => t.Kind).ThenBy(t => t.Value, StringComparer.Ordinal)];
        return (root.ToJsonString(options), name, things);
    }

    // A build holding a leaving item goes whole.
    private static void RemoveBuilds(JsonObject? builds, IReadOnlySet<string> ids, Action<ProfileCleanKind, string, int> count, Kept? kept)
    {
        if (builds is null) return;

        foreach (var (kind, key) in new[] { ("weaponBuilds", "_tpl"), ("equipmentBuilds", "_tpl"), ("magazineBuilds", "TemplateId") })
        {
            if (builds[kind] is not JsonArray list) continue;
            foreach (var build in list.ToList())
            {
                var hits = (Get(build, "Items") as JsonArray ?? [])
                    .Select(i => Text(Get(i, key)))
                    .OfType<string>()
                    .Where(ids.Contains)
                    .ToList();
                if (hits.Count == 0) continue;

                if (build is not null) kept?.Build(kind, hits[0], build.DeepClone());
                list.Remove(build);
                foreach (var tpl in hits) count(ProfileCleanKind.Item, tpl, 1);
            }
        }
    }

    //
    // Every list of items anywhere in the profile (inventory, mail, insurance, hideout slots): an item
    // whose _tpl is leaving goes, with everything inside or attached to it.
    //
    private static void RemoveItems(JsonNode? node, IReadOnlySet<string> ids, HashSet<string> goneIds, HashSet<JsonArray> emptied,
        Action<ProfileCleanKind, string, int> count, Kept? kept)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (_, value) in obj.ToList()) RemoveItems(value, ids, goneIds, emptied, count, kept);
                break;

            case JsonArray array:
                if (array.Any(e => e is JsonObject o && o["_tpl"] is JsonValue && o["_id"] is JsonValue))
                {
                    var gone = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var item in array.OfType<JsonObject>())
                    {
                        if (Text(item["_tpl"]) is { } tpl && ids.Contains(tpl) && Text(item["_id"]) is { } id)
                        {
                            gone.Add(id);
                            count(ProfileCleanKind.Item, tpl, 1);
                        }
                    }

                    if (gone.Count > 0)
                    {
                        bool grew;
                        do
                        {
                            grew = false;
                            foreach (var item in array.OfType<JsonObject>())
                            {
                                if (Text(item["parentId"]) is { } parent && gone.Contains(parent) && Text(item["_id"]) is { } child && gone.Add(child))
                                    grew = true;
                            }
                        }
                        while (grew);

                        var going = array.OfType<JsonObject>().Where(i => Text(i["_id"]) is { } id && gone.Contains(id)).ToList();
                        if (kept is not null) KeepAssemblies(going, gone, kept);
                        foreach (var item in going) array.Remove(item);

                        goneIds.UnionWith(gone);
                        if (array.Count == 0) emptied.Add(array);
                    }
                }

                foreach (var element in array.ToList()) RemoveItems(element, ids, goneIds, emptied, count, kept);
                break;
        }
    }

    // Each top item that goes, with everything inside or on it, root first.
    private static void KeepAssemblies(IReadOnlyList<JsonObject> going, HashSet<string> gone, Kept kept)
    {
        foreach (var top in going.Where(i => !(Text(i["parentId"]) is { } parent && gone.Contains(parent))))
        {
            var members = new HashSet<string>(StringComparer.Ordinal) { Text(top["_id"])! };
            var assembly = new JsonArray { top.DeepClone() };
            bool grew;
            do
            {
                grew = false;
                foreach (var item in going)
                {
                    if (Text(item["parentId"]) is { } parent && members.Contains(parent) && Text(item["_id"]) is { } id && members.Add(id))
                    {
                        assembly.Add(item.DeepClone());
                        grew = true;
                    }
                }
            }
            while (grew);

            kept.Item(Text(top["_tpl"]), assembly);
        }
    }

    // What a keeping clean took out, gathered per mod as it goes. What no mod claims goes to an entry with no mod.
    private sealed class Kept(ProfileKeep keep)
    {
        private readonly Dictionary<int, JsonObject> _entries = [];

        private JsonObject Entry(int mod)
        {
            if (_entries.TryGetValue(mod, out var entry)) return entry;

            var named = mod >= 0 ? keep.Mods[mod] : null;
            entry = new JsonObject
            {
                ["mod"] = named?.Name ?? "",
                ["guids"] = Strings(named?.Guids ?? []),
                ["ids"] = Strings(named is null ? [] : named.Ids.Order(StringComparer.Ordinal)),
                ["kept"] = keep.When.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            };
            _entries[mod] = entry;
            return entry;
        }

        private int ByIds(string? id)
        {
            if (id is null) return -1;
            for (var i = 0; i < keep.Mods.Count; i++)
                if (keep.Mods[i].Ids.Contains(id)) return i;
            return -1;
        }

        private int BySkill(string name)
        {
            for (var i = 0; i < keep.Mods.Count; i++)
                if (keep.Mods[i].Skills.Contains(name)) return i;
            return -1;
        }

        private static JsonObject Child(JsonObject parent, string key)
        {
            if (parent[key] is JsonObject child) return child;
            child = [];
            parent[key] = child;
            return child;
        }

        private static JsonArray List(JsonObject parent, string key)
        {
            if (parent[key] is JsonArray list) return list;
            list = [];
            parent[key] = list;
            return list;
        }

        private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);

        public void Skill(string side, string name, JsonNode skill) => List(Child(Entry(BySkill(name)), "skills"), side).Add(skill);

        public void Trader(string side, string trader, JsonNode? info) => Child(Child(Entry(ByIds(trader)), "traders"), side)[trader] = info;

        public void Purchase(string trader, JsonNode? purchases) => Child(Entry(ByIds(trader)), "traderPurchases")[trader] = purchases;

        public void Build(string kind, string hit, JsonNode build) => List(Child(Entry(ByIds(hit)), "builds"), kind).Add(build);

        public void Item(string? tpl, JsonArray assembly) => List(Entry(ByIds(tpl)), "items").Add((JsonNode)assembly);

        public void AddTo(JsonObject root)
        {
            if (_entries.Count == 0) return;

            if (root[KeptKey] is not JsonObject store)
            {
                store = new JsonObject { ["version"] = 1 };
                root[KeptKey] = store;
            }

            var entries = List(store, "entries");
            foreach (var (_, entry) in _entries.OrderBy(e => e.Key < 0 ? int.MaxValue : e.Key))
                entries.Add((JsonNode)entry);
        }
    }

    // What pointed at an item that went: insurance on it, a quick slot, a favourite.
    private static void Unlink(JsonObject character, HashSet<string> goneIds)
    {
        if (goneIds.Count == 0) return;

        if (character["InsuredItems"] is JsonArray insured)
        {
            foreach (var entry in insured.ToList())
                if (Text(Get(entry, "itemId")) is { } id && goneIds.Contains(id)) insured.Remove(entry);
        }

        if (character["Inventory"] is not JsonObject inventory) return;

        if (inventory["fastPanel"] is JsonObject panel)
        {
            foreach (var slot in panel.Where(s => Text(s.Value) is { } id && goneIds.Contains(id)).Select(s => s.Key).ToList()) panel.Remove(slot);
        }

        if (inventory["favoriteItems"] is JsonArray favourites)
        {
            foreach (var favourite in favourites.ToList())
                if ((Text(favourite) ?? Text(Get(favourite, "_id"))) is { } id && goneIds.Contains(id)) favourites.Remove(favourite);
        }
    }

    // A message whose attachments all went has nothing left to collect.
    private static void SettleMessages(JsonObject? dialogues, HashSet<JsonArray> emptied)
    {
        if (dialogues is null || emptied.Count == 0) return;

        foreach (var (_, dialogue) in dialogues)
        {
            if (Get(dialogue, "messages") is not JsonArray messages) continue;
            foreach (var message in messages.OfType<JsonObject>())
            {
                if (Get(message["items"], "data") is not JsonArray data || !emptied.Contains(data)) continue;
                if (message.ContainsKey("hasRewards")) message["hasRewards"] = false;
                if (message.ContainsKey("rewardCollected")) message["rewardCollected"] = true;
            }
        }
    }

    // Insurance due back with nothing left in it is dropped.
    private static void SettleInsurance(JsonArray? insurance, HashSet<JsonArray> emptied)
    {
        if (insurance is null || emptied.Count == 0) return;

        foreach (var entry in insurance.ToList())
            if (Get(entry, "items") is JsonArray items && emptied.Contains(items)) insurance.Remove(entry);
    }

    internal static string DisplayName(JsonObject root)
    {
        var nickname = Text(Get(Get(Get(root["characters"], "pmc"), "Info"), "Nickname"));
        return string.IsNullOrEmpty(nickname) ? Text(Get(root["info"], "username")) ?? string.Empty : nickname;
    }

    private static JsonNode? Get(JsonNode? node, string key) => node is JsonObject obj ? obj[key] : null;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool IsIndented(string json) => json.AsSpan(0, Math.Min(256, json.Length)).Contains('\n');
}
