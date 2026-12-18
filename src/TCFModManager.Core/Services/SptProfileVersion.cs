namespace TCFModManager.Core.Services;

public static class SptProfileVersion
{
    public static string? Read(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return null;

        var text = saved.Trim();
        var space = text.IndexOf(' ');
        if (space > 0) text = text[..space];

        return SemanticVersion.TryParse(text, out var v) ? $"{v.Value.Major}.{v.Value.Minor}.{v.Value.Patch}" : null;
    }

    public static bool IsOlderThan(string? profileVersion, string? serverVersion)
    {
        if (!SemanticVersion.TryParse(profileVersion, out var profile) || !SemanticVersion.TryParse(serverVersion, out var server)) return false;

        return (profile.Value.Major, profile.Value.Minor, profile.Value.Patch).CompareTo((server.Value.Major, server.Value.Minor, server.Value.Patch)) < 0;
    }
}
