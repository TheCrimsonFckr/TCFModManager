using Microsoft.Win32;

namespace TCFModManager.Core.Services;

// What the server and the game need from Wine before this app starts them. Does nothing on Windows.
public static class WineLaunch
{
    private const string GlobalOverrides = @"Software\Wine\DllOverrides";
    private const string GameOverrides = @"Software\Wine\AppDefaults\EscapeFromTarkov.exe\DllOverrides";
    private const string Winhttp = "winhttp";

    private static readonly string[] DotnetRootNames = ["DOTNET_ROOT", "DOTNET_ROOT_X64"];

    /// <summary>Takes a DOTNET_ROOT that points into Linux out of this app, so what it starts looks for .NET in the prefix.</summary>
    public static void DropHostDotnetRoot()
    {
        if (!WineHost.IsWine) return;

        foreach (var name in DotnetRootNames)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!IsHostPath(value)) continue;

            Environment.SetEnvironmentVariable(name, null);
            AppLog.Info("Wine", $"ignoring {name}={value}: it is a Linux folder");
        }
    }

    /// <summary>Has Wine load the game folder's winhttp.dll, which is what starts BepInEx, unless the prefix already says how.</summary>
    public static void LetBepInExLoad(string? gameRoot)
    {
        if (!OperatingSystem.IsWindows() || !WineHost.IsWine) return;
        if (string.IsNullOrWhiteSpace(gameRoot) || !File.Exists(Path.Combine(gameRoot, "winhttp.dll"))) return;
        if (OverridesWinhttp(Environment.GetEnvironmentVariable("WINEDLLOVERRIDES"))) return;

        try
        {
            if (HasWinhttp(GlobalOverrides) || HasWinhttp(GameOverrides)) return;

            using var key = Registry.CurrentUser.CreateSubKey(GameOverrides);
            key.SetValue(Winhttp, "native,builtin");
            AppLog.Info("Wine", "set winhttp to native,builtin for EscapeFromTarkov.exe in this prefix, so BepInEx loads");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn("Wine", $"couldn't set winhttp for EscapeFromTarkov.exe: {ex.Message}");
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static bool HasWinhttp(string path)
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key?.GetValueNames().Any(IsWinhttp) == true;
        }
    }

    public static bool IsHostPath(string? value) => value is ['/', ..];

    /// <summary>Whether a WINEDLLOVERRIDES value ("winhttp=n,b;a,b=d") already says how winhttp loads.</summary>
    public static bool OverridesWinhttp(string? overrides) =>
        overrides is not null
        && overrides.Split(';').Any(entry => entry.Split('=')[0].Split(',').Any(IsWinhttp));

    private static bool IsWinhttp(string name)
    {
        var bare = name.Trim().TrimStart('*');
        return bare.Equals(Winhttp, StringComparison.OrdinalIgnoreCase)
            || bare.Equals(Winhttp + ".dll", StringComparison.OrdinalIgnoreCase);
    }
}
