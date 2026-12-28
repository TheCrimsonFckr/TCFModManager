using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// OPEN-103 S20: the retired Server Map addon, on this machine's server or on the one it connects to.
public partial class AppUpdateViewModel
{
    [ObservableProperty]
    private InstalledServerMapMod? _serverMapInstalled;

    private bool _serverMapHooked;

    private ServerMapAddonNotice? AddonNotice => ServerMapAddonNotice.For(
        ServerMapInstalled,
        AppServices.ServerMap.IsConnected ? AppServices.ServerMap.Probe?.Hello : null);

    public bool ShowAddon => AddonNotice is not null;

    public bool IsAddonHere => AddonNotice?.IsHere == true;

    public bool IsAddonConnected => AddonNotice?.IsHere == false;

    public string AddonVersion => AddonNotice?.Version ?? Strings.Common_Unknown;

    public string AddonMessage => IsAddonHere
        ? Text(Strings.AppUpdate_AddonRetiredHereFormat, Strings.Nav_Installed, Strings.Sharing_Title, Strings.Nav_Options)
        : Strings.AppUpdate_AddonRetiredConnected;

    public bool AddonPartsDiffer => AddonNotice?.PartsDiffer == true;

    public string AddonPartsMessage =>
        Text(Strings.AppUpdate_AddonPartsFormat, AddonNotice?.StubVersion, AddonNotice?.Version, Strings.Options_ServerMapLanOnly);

    public bool ShowUpdateBadge => UpdateAvailable || AddonPartsDiffer;

    [RelayCommand]
    private void OpenAddonHelp()
    {
        try
        {
            Process.Start(new ProcessStartInfo(SelfMod.RemoveAddonUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("AppUpdate", $"couldn't open {SelfMod.RemoveAddonUrl}: {ex.Message}");
        }
    }

    public void RefreshServerMapInstall()
    {
        HookServerMap();
        ServerMapInstalled = ServerMapModVersions.FindInstalled(AppServices.SptEnvironment.InstallPath);
    }

    partial void OnServerMapInstalledChanged(InstalledServerMapMod? value) => NotifyServerMap();

    //
    // Subscribed on first use, not in the constructor: this object is built before the Server Map
    // connection in AppServices.
    //
    private void HookServerMap()
    {
        if (_serverMapHooked) return;
        _serverMapHooked = true;

        AppServices.ServerMap.PropertyChanged += OnServerMapConnectionChanged;

        AppServices.SptEnvironment.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SptEnvironmentViewModel.InstallPath)) RefreshServerMapInstall();
        };
    }

    private void OnServerMapConnectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ServerMapGateViewModel.Probe) or nameof(ServerMapGateViewModel.IsConnected))
            NotifyServerMap();
    }

    private void NotifyServerMap()
    {
        OnPropertyChanged(nameof(ShowAddon));
        OnPropertyChanged(nameof(IsAddonHere));
        OnPropertyChanged(nameof(IsAddonConnected));
        OnPropertyChanged(nameof(AddonVersion));
        OnPropertyChanged(nameof(AddonMessage));
        OnPropertyChanged(nameof(AddonPartsDiffer));
        OnPropertyChanged(nameof(AddonPartsMessage));
        OnPropertyChanged(nameof(ShowUpdateBadge));
        OnPropertyChanged(nameof(BadgeSeverity));
    }
}
