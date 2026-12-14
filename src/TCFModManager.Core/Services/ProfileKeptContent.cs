using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TCFModManager.Core.Services;

/// <summary>One mod's content a keeping clean put aside in a profile.</summary>
public sealed record KeptEntry(int Index, string Mod, IReadOnlyList<string> Guids, DateTimeOffset? Kept, int Skills, int Traders, int Builds, int Items);

/// <summary>What a put back added to a profile. Skills counts ones added or raised; Mails is the messages written.</summary>
public sealed record PutBackResult(int Skills, int Traders, int Builds, int Items, int Mails)
{
    public bool IsEmpty => Skills == 0 && Traders == 0 && Builds == 0 && Items == 0;
}

//
// OPEN-96: reads what ProfileCleaner kept under ProfileCleaner.KeptKey and puts it back - skills,
// traders and builds where they were, items by system mail with new ids for the player to collect.
//
public static class ProfileKeptContent
{
    public const string SystemDialogue = "59e7125688a45068a6249071";

    public const int SystemMessageType = 7;

    public const long MailStorageSeconds = 31_536_000;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IReadOnlyList<KeptEntry> Entries(string json)
    {
        try
        {
            return JsonNode.Parse(json)?[ProfileCleaner.KeptKey]?["entries"] is JsonArray entries ? [.. entries.Select(Describe).OfType<KeptEntry>()] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static IReadOnlyList<KeptEntry> ForMods(IReadOnlyList<KeptEntry> entries, IEnumerable<string> guids)
    {
        var wanted = guids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. entries.Where(e => e.Guids.Any(wanted.Contains))];
    }

    //
    // Puts back the entries at the given indexes and takes them off the profile. mailText gives the
    // message text for an entry's mod name. Null when the profile can't be read.
    //
    public static (string Json, PutBackResult Result)? PutBack(string json, IReadOnlyCollection<int> indexes, Func<string, string> mailText, DateTimeOffset now)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root[ProfileCleaner.KeptKey]?["entries"] is not JsonArray entries) return null;

            int skills = 0, traders = 0, builds = 0, items = 0, mails = 0;
            var chosen = indexes.Where(i => i >= 0 && i < entries.Count).Distinct().Order().ToList();
            foreach (var i in chosen)
            {
                if (entries[i] is not JsonObject entry) continue;

                skills += PutSkills(root, entry["skills"] as JsonObject);
                traders += PutTraders(root, entry["traders"] as JsonObject, entry["traderPurchases"] as JsonObject);
                builds += PutBuilds(root, entry["builds"] as JsonObject);

                var mailed = Mail(root, entry["items"] as JsonArray, mailText(Text(entry["mod"]) ?? ""), now);
                items += mailed;
                if (mailed > 0) mails++;
            }

            if (chosen.Count == 0) return (json, new(0, 0, 0, 0, 0));

            foreach (var i in chosen.AsEnumerable().Reverse()) entries.RemoveAt(i);
            if (entries.Count == 0) root.Remove(ProfileCleaner.KeptKey);

            var indented = json.AsSpan(0, Math.Min(256, json.Length)).Contains('\n');
            return (root.ToJsonString(indented ? Indented : Compact), new(skills, traders, builds, items, mails));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public static string NewId()
    {
        Span<byte> bytes = stackalloc byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        RandomNumberGenerator.Fill(bytes[4..]);
        return Convert.ToHexStringLower(bytes);
    }

    private static KeptEntry? Describe(JsonNode? node, int index)
    {
        if (node is not JsonObject entry) return null;

        static int Count(JsonNode? node) => node switch
        {
            JsonArray array => array.Count,
            JsonObject obj => obj.Sum(p => p.Value is JsonArray or JsonObject ? Count(p.Value) : 1),
            _ => 0,
        };

        var traderIds = (entry["traders"] as JsonObject ?? [])
            .SelectMany(side => side.Value as JsonObject ?? [])
            .Select(t => t.Key)
            .Concat((entry["traderPurchases"] as JsonObject ?? []).Select(t => t.Key))
            .Distinct(StringComparer.Ordinal)
            .Count();

        return new KeptEntry(
            index,
            Text(entry["mod"]) ?? "",
            [.. (entry["guids"] as JsonArray ?? []).Select(Text).OfType<string>()],
            DateTimeOffset.TryParse(Text(entry["kept"]), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var kept) ? kept : null,
            Count(entry["skills"]),
            traderIds,
            Count(entry["builds"]),
            (entry["items"] as JsonArray ?? []).Sum(a => (a as JsonArray)?.Count ?? 0));
    }

    private static int PutSkills(JsonObject root, JsonObject? kept)
    {
        var count = 0;
        foreach (var (side, value) in kept ?? [])
        {
            if (value is not JsonArray keptSkills || Character(root, side) is not { } character) continue;

            var common = Array(Object(character, "Skills"), "Common");
            foreach (var skill in keptSkills.OfType<JsonObject>())
            {
                var id = Text(skill["Id"]);
                var have = common.OfType<JsonObject>().FirstOrDefault(s => Text(s["Id"]) == id);
                if (have is null)
                {
                    common.Add(skill.DeepClone());
                    count++;
                }
                else if (Number(skill["Progress"]) > Number(have["Progress"]))
                {
                    common[common.IndexOf(have)] = skill.DeepClone();
                    count++;
                }
            }
        }

        return count;
    }

    private static int PutTraders(JsonObject root, JsonObject? kept, JsonObject? purchases)
    {
        var back = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (side, value) in kept ?? [])
        {
            if (value is not JsonObject keptTraders || Character(root, side) is not { } character) continue;

            var info = Object(character, "TradersInfo");
            foreach (var (trader, data) in keptTraders)
            {
                if (info.ContainsKey(trader)) continue;
                info[trader] = data?.DeepClone();
                back.Add(trader);
            }
        }

        if (purchases is { Count: > 0 })
        {
            var into = Object(root, "traderPurchases");
            foreach (var (trader, data) in purchases)
            {
                if (into.ContainsKey(trader)) continue;
                into[trader] = data?.DeepClone();
                back.Add(trader);
            }
        }

        return back.Count;
    }

    private static int PutBuilds(JsonObject root, JsonObject? kept)
    {
        var count = 0;
        foreach (var (kind, value) in kept ?? [])
        {
            if (value is not JsonArray keptBuilds) continue;

            var list = Array(Object(root, "userbuilds"), kind);
            foreach (var build in keptBuilds.OfType<JsonObject>())
            {
                var id = Text(build["Id"]);
                if (id is not null && list.OfType<JsonObject>().Any(b => Text(b["Id"]) == id)) continue;

                var copy = build.DeepClone().AsObject();
                if (copy["Items"] is JsonArray buildItems && buildItems.OfType<JsonObject>().Any(i => i.ContainsKey("_id")))
                {
                    var map = Renumber(buildItems);
                    if (Text(copy["Root"]) is { } rootId && map.TryGetValue(rootId, out var newRoot)) copy["Root"] = newRoot;
                }

                list.Add((JsonNode)copy);
                count++;
            }
        }

        return count;
    }

    private static int Mail(JsonObject root, JsonArray? assemblies, string text, DateTimeOffset now)
    {
        if (assemblies is null) return 0;

        var stash = NewId();
        var data = new JsonArray();
        foreach (var assembly in assemblies.OfType<JsonArray>())
        {
            var copy = assembly.DeepClone().AsArray();
            if (copy.Count == 0 || copy[0] is not JsonObject top) continue;

            Renumber(copy);
            top["parentId"] = stash;
            top["slotId"] = "main";
            top.Remove("location");
            foreach (var item in copy.ToList())
            {
                copy.Remove(item);
                data.Add(item);
            }
        }

        if (data.Count == 0) return 0;

        var dialogue = Object(Object(root, "dialogues"), SystemDialogue);
        dialogue.TryAdd("_id", SystemDialogue);
        dialogue.TryAdd("type", SystemMessageType);
        dialogue.TryAdd("pinned", false);
        Array(dialogue, "messages").Add((JsonNode)new JsonObject
        {
            ["_id"] = NewId(),
            ["uid"] = SystemDialogue,
            ["type"] = SystemMessageType,
            ["dt"] = now.ToUnixTimeSeconds(),
            ["text"] = text,
            ["hasRewards"] = true,
            ["rewardCollected"] = false,
            ["maxStorageTime"] = MailStorageSeconds,
            ["items"] = new JsonObject { ["stash"] = stash, ["data"] = data },
        });
        dialogue["new"] = (int)Number(dialogue["new"]) + 1;
        dialogue["attachmentsNew"] = (int)Number(dialogue["attachmentsNew"]) + 1;
        return data.Count;
    }

    private static Dictionary<string, string> Renumber(JsonArray items)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items.OfType<JsonObject>())
        {
            if (Text(item["_id"]) is { } id) map[id] = NewId();
        }

        foreach (var item in items.OfType<JsonObject>())
        {
            if (Text(item["_id"]) is { } id) item["_id"] = map[id];
            if (Text(item["parentId"]) is { } parent && map.TryGetValue(parent, out var newParent)) item["parentId"] = newParent;
        }

        return map;
    }

    private static JsonObject? Character(JsonObject root, string side) => root["characters"]?[side] as JsonObject;

    private static JsonObject Object(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject child) return child;
        child = [];
        parent[key] = child;
        return child;
    }

    private static JsonArray Array(JsonObject parent, string key)
    {
        if (parent[key] is JsonArray list) return list;
        list = [];
        parent[key] = list;
        return list;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static double Number(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<double>(out var d) => d,
        JsonValue value when value.TryGetValue<long>(out var l) => l,
        JsonValue value when value.TryGetValue<int>(out var i) => i,
        _ => 0,
    };
}
