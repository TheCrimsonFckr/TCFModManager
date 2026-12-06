using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed record ServerStartAgain(bool Started, bool Up, string? Problem);

//
// OPEN-87 A-Q5: the server started again after a stop, install and start run, as Start server starts
// it - with or without its window as Options say, waited for, and said on this page.
//
public partial class PlayViewModel
{
    public async Task<ServerStartAgain> StartServerAgainAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        var settings = new SettingsService().Load();

        var exe = await Task.Run(() => SptLaunchService.Describe(installPath, SptLaunchTarget.Server).ExePath);
        var ports = SptServerReadiness.PortsFor(exe)
            .Where(p => !SptServerReadiness.IsListening(new HashSet<int> { p }))
            .ToHashSet();
        _portsBeforeStart = ports;

        Start(SptLaunchTarget.Server, settings.HideServerWindow);
        if (HasError) return new ServerStartAgain(false, false, Message);

        if (settings.HideServerWindow) ShowServerLog = true;
        await WaitForServerAsync(openLauncher: false);

        var up = ports.Count > 0 && SptServerReadiness.IsListening(ports);
        return new ServerStartAgain(true, up, HasError ? Message : null);
    }
}
