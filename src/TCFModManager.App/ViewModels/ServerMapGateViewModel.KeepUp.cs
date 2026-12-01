using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed partial class ServerMapGateViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersKeepUp))]
    private bool _keepUpWithServer;

    private bool _keepUpOffered;

    public bool CanKeepUp => List is { } list && ServerAutoUpdater.AppliesHere(list);

    public bool OffersKeepUp => CanKeepUp && !KeepUpWithServer && !_keepUpOffered;

    partial void OnListChanged(ModList? value)
    {
        OnPropertyChanged(nameof(CanKeepUp));
        OnPropertyChanged(nameof(OffersKeepUp));
    }

    partial void OnKeepUpWithServerChanged(bool value)
    {
        if (!_loaded) return;

        _keepUpOffered = true;

        var settings = _settings.Load();
        settings.ServerMap.KeepUpWithServer = value;
        settings.ServerMap.KeepUpOffered = true;
        _settings.Save(settings);

        AppLog.Info("ServerMap", value ? "keep up with the server: on" : "keep up with the server: off");

        if (value)
        {
            AppServices.ServerAutoUpdate.ForgetFailures();
            _ = AppServices.ServerAutoUpdate.RunAsync(List);
        }
    }

    [RelayCommand]
    private void TurnOnKeepUp() => KeepUpWithServer = true;

    [RelayCommand]
    private void DismissKeepUpOffer()
    {
        _keepUpOffered = true;

        var settings = _settings.Load();
        settings.ServerMap.KeepUpOffered = true;
        _settings.Save(settings);

        OnPropertyChanged(nameof(OffersKeepUp));
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ReconnectAsync()
    {
        AppServices.ServerAutoUpdate.ForgetFailures();
        await ConnectAsync();
    }
}
