using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;

namespace TCFModManager.App.ViewModels;

public partial class ModListsViewModel
{
    public bool SelectionIsKeptUp => ServerAutoUpdater.KeepsUp(Selected?.List);

    public bool ShowPreviewButton => ShowPreviewStep && !SelectionIsKeptUp;

    public bool ShowApplyButton => StepIsApply && !SelectionIsKeptUp;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(ShowPreviewStep) or nameof(StepIsApply) or nameof(SelectionIsKeptUp))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowPreviewButton)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowApplyButton)));
        }
    }

    [RelayCommand]
    private async Task KeepUpNowAsync()
    {
        if (Selected?.List is not { } list) return;
        if (AppServices.ServerMap.List is { } served && served.Id == list.Id) list = served;

        ClearPlan();
        await AppServices.ServerAutoUpdate.RunNowAsync(list);
        Refresh(list.Id);
        if (AppServices.ServerAutoUpdate is { IsRunning: false, IsUndoing: false, Summary: { } summary }) ShowOutcome(summary);
    }

    private void HookKeepUp() =>
        PropertyChangedEventManager.AddHandler(AppServices.ServerMap, OnServerMapChanged, string.Empty);

    private void OnServerMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ServerMapGateViewModel.KeepUpWithServer) or nameof(ServerMapGateViewModel.List))
            OnPropertyChanged(nameof(SelectionIsKeptUp));

        if (e.PropertyName == nameof(ServerMapGateViewModel.List)
            && !IsBusy
            && AppServices.ServerMap.List is { } served
            && Selected?.List is { } shown
            && shown.Id == served.Id
            && shown.Revision != served.Revision)
        {
            Refresh(served.Id);
        }
    }

    [RelayCommand]
    private void TurnOffKeepUp() => AppServices.ServerMap.KeepUpWithServer = false;
}
