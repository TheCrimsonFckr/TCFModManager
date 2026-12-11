using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed partial class ServerMapGateViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersKeepUp))]
    [NotifyPropertyChangedFor(nameof(ShowsListStatus))]
    [NotifyPropertyChangedFor(nameof(ShowsOpenInModLists))]
    [NotifyPropertyChangedFor(nameof(OffersHeadlessRestart))]
    private bool _keepUpWithServer;

    [ObservableProperty]
    private bool _restartHeadlessToFinish;

    // OPEN-81 Q7: only where this install runs a Fika headless.
    public bool OffersHeadlessRestart =>
        CanKeepUp && KeepUpWithServer && _settings.Load().Roles.HasFlag(InstallRoles.Headless);

    private bool _keepUpOffered;

    public bool CanKeepUp => List is { } list && ServerAutoUpdater.AppliesHere(list);

    public bool OffersKeepUp => CanKeepUp && !KeepUpWithServer && !_keepUpOffered;

    partial void OnListChanged(ModList? value)
    {
        foreach (var card in Machines) card.UseList(value);

        OnPropertyChanged(nameof(CanKeepUp));
        OnPropertyChanged(nameof(OffersKeepUp));
        OnPropertyChanged(nameof(OffersHeadlessRestart));
    }

    partial void OnRestartHeadlessToFinishChanged(bool value)
    {
        if (!_loaded) return;

        var settings = _settings.Load();
        settings.ServerMap.RestartHeadlessToFinish = value;
        _settings.Save(settings);

        AppLog.Info("ServerMap", value ? "restart the headless to finish: on" : "restart the headless to finish: off");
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

    public async Task KeepUpPollAsync()
    {
        if (IsBusy) return;

        var endpoint = new ServerMapEndpoint(
            HostInput?.Trim() ?? string.Empty,
            int.TryParse(PortInput?.Trim(), out var port) ? port : 0,
            PinnedThumbprint,
            KeyInput?.Trim());

        using var client = ServerMapClient.TryCreate(endpoint);
        if (client is null) return;

        var probe = await client.HelloAsync();

        if (probe.Found && probe.PinnedOnThisConnection && !string.IsNullOrWhiteSpace(probe.ActualThumbprint))
            SavePin(probe.ActualThumbprint);

        Probe = probe;

        if (probe.Hello is not { } hello)
        {
            AppLog.Debug("ServerMap", $"keep up: {endpoint.Host}:{endpoint.Port} - {probe.Problem}");
            return;
        }

        await SyncListAsync(client, endpoint, hello, cancellationToken: default);
        await AppServices.ServerAutoUpdate.RunAsync(List);
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ReconnectAsync()
    {
        AppServices.ServerAutoUpdate.ForgetFailures();
        await ConnectAsync();
    }
}
