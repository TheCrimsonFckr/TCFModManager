using System.IO;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

internal sealed class ConfigJsonContexts
{
    private readonly string? _installPath;

    private readonly IReadOnlyList<InstalledModRecord> _records;

    private readonly IReadOnlyDictionary<string, string> _profileNames;

    private readonly ConfigBaselineStore _baselines = new();

    private ConfigJsonContexts(string? installPath, IReadOnlyList<InstalledModRecord> records, IReadOnlyDictionary<string, string> profileNames)
    {
        _installPath = installPath;
        _records = records;
        _profileNames = profileNames;
    }

    public static ConfigJsonContexts Empty { get; } = new(null, [], new Dictionary<string, string>());

    public static ConfigJsonContexts Build(string installPath, IReadOnlyList<InstalledModRecord> records)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var profile in SptLocalProfiles.Read(installPath))
        {
            if (profile.ProfileId.Length == 0 || names.ContainsKey(profile.ProfileId)) continue;

            var name = profile.Nickname.Length > 0 ? profile.Nickname : profile.Username;
            if (name.Length > 0) names[profile.ProfileId] = name;
        }

        return new ConfigJsonContexts(installPath, records, names);
    }

    public JsonConfigContext? For(ConfigEntryViewModel entry, string text)
    {
        if (entry.Entry.Format != ModConfigFormat.Json) return null;

        var shipped = _installPath is null ? null : _baselines.ReadShipped(_installPath, entry.FullPath, _records);
        var schemaPath = JsonConfigSchema.Locate(entry.FullPath, text, Boundary(entry));

        return new JsonConfigContext
        {
            Shipped = shipped,
            Schema = schemaPath is null ? null : JsonConfigSchema.Load(schemaPath),
            KeyLabels = _profileNames,
        };
    }

    private static string Boundary(ConfigEntryViewModel entry)
    {
        var own = Path.GetDirectoryName(entry.FullPath) ?? entry.FullPath;
        if (entry.Entry.ModName is not { } modName) return own;

        for (var dir = own; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (string.Equals(Path.GetFileName(dir), modName, StringComparison.OrdinalIgnoreCase)) return dir;
        }

        return own;
    }
}
