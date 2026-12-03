using System.Text.Json.Serialization;

namespace TCFModManager.Core.Models;

public enum ListConfigOffer
{
    Changed,
    Whole,
}

public enum ListConfigRoot
{
    BepInExConfig,
    Plugin,
    ServerMod,
}

public enum ListConfigFormat
{
    Cfg,
    Json,
}

public sealed class ListConfigValue
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Section { get; init; }

    public required string Key { get; init; }

    public required string Value { get; init; }
}

public sealed class ListConfigFile
{
    public required ListConfigRoot Root { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Folder { get; init; }

    public required string Path { get; init; }

    public required ListConfigFormat Format { get; init; }

    public required ListConfigOffer Offer { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModVersion { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsDocument { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ListConfigValue>? Values { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Content { get; init; }
}
