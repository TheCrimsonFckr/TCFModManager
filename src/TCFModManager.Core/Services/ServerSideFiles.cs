namespace TCFModManager.Core.Services;

//
// OPEN-87 A-Q7: whether files an install places or removes are any of the SPT server's business.
// Everything under BepInEx\ is the game's alone; anything else (user\mods, SPT\user\mods, SPT_Data,
// files at the top of the install) may be read by the server.
//
public static class ServerSideFiles
{
    private const string ClientRoot = "BepInEx/";

    public static bool Touched(IEnumerable<string> installRelativePaths) =>
        installRelativePaths.Any(path => !IsClientOnly(path));

    public static bool IsClientOnly(string installRelativePath)
    {
        var path = installRelativePath.Replace('\\', '/').TrimStart('/');
        return path.StartsWith(ClientRoot, StringComparison.OrdinalIgnoreCase);
    }
}
