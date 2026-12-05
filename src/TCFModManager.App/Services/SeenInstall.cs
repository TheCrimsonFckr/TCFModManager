namespace TCFModManager.App.Services;

//
// OPEN-88 O10: whether the install looks different from the last time a page asked - the same
// InstallFingerprint the Installed page uses, plus anything the page adds (Diagnose adds its logs).
// The first ask always answers true.
//
internal sealed class SeenInstall
{
    private string? _seen;

    public async Task<bool> ChangedAsync(Func<string?, string>? extra = null)
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return true;

        var catalog = AppServices.ModCache.AllMods;
        var addons = AppServices.Addons.AllAddons;
        var sptVersion = AppServices.SptEnvironment.InstalledVersion;

        var now = await Task.Run(() => InstallFingerprint.Compute(installPath, catalog, addons, sptVersion) + (extra?.Invoke(installPath) ?? ""));
        if (now == _seen) return false;

        _seen = now;
        return true;
    }
}
