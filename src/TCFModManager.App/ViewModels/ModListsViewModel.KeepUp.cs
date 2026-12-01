using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;

namespace TCFModManager.App.ViewModels;

public partial class ModListsViewModel
{
    public bool SelectionIsKeptUp =>
        Selected?.List is { } list
        && AppServices.ServerMap.KeepUpWithServer
        && AppServices.ServerMap.List?.Id == list.Id
        && ServerAutoUpdater.AppliesHere(list);

    private void HookKeepUp() =>
        PropertyChangedEventManager.AddHandler(AppServices.ServerMap, OnServerMapChanged, string.Empty);

    private void OnServerMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ServerMapGateViewModel.KeepUpWithServer) or nameof(ServerMapGateViewModel.List))
            OnPropertyChanged(nameof(SelectionIsKeptUp));
    }

    [RelayCommand]
    private void TurnOffKeepUp() => AppServices.ServerMap.KeepUpWithServer = false;
}
