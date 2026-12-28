using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class ModListsViewModel
{
    //
    // Pins or unpins the mod on a Disable or Pinned row, then plans the same list again so the row
    // and the summary say what an apply would now do.
    //
    [RelayCommand]
    private async Task TogglePinAsync(ModListActionRowViewModel? row)
    {
        if (row is not { Action.Installed: { } installed } || _preview is not { } preview) return;
        if (!row.CanPin && !row.CanUnpin) return;

        await RunAsync(async () =>
        {
            AppServices.ModLists.SetPinned(ModListPlanner.PinKeys(installed), pinned: row.CanPin);

            RefreshPinLookup();
            for (var i = 0; i < Entries.Count; i++) Entries[i] = Row(Entries[i].Entry);

            // Dependencies already asked about are kept - planned again, not asked again.
            var replanned = preview.Dependencies is { } check
                ? ModListService.Replan(preview, check)
                : await _service.PreviewAsync(preview.List, asPlayer: preview.AsPlayer);

            if (replanned is null)
            {
                ClearPlan();
                StatusMessage = AppMessages.NoSptInstallFolder;
                return;
            }

            ShowPlan(replanned);

            StatusMessage = row.CanPin
                ? Text(Strings.ModLists_PinnedFormat, row.Name)
                : Text(Strings.ModLists_UnpinnedFormat, row.Name);
        });
    }

    private bool CanApply => !IsBusy && _preview is not null && !HasUnsavedChanges && _applyBlockers.Count == 0;

    private void WaitingForInstall(InstallGateHolder holder) => StatusMessage = ModInstallWording.Waiting(holder);

    //
    // Applies the previewed plan. The preview is reused rather than rebuilt, so what runs is what
    // was shown - a rescan in between would silently change it.
    //
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (_preview is not { } preview) return;

        RefusedNotice = null;
        var activeBefore = AppServices.ModLists.GetActiveListId();

        if (await ListApplyRun.AskAboutProfilesAsync(preview, CheckingProfiles) is not { } offer) return;

        if (await Task.Run(() => ListApplyRun.InstallsWaitForSpt(preview))) StatusMessage = Strings.ModLists_InstallsWaitForSpt;

        await RunAsync(async () =>
        {
            var outcome = await ListApplyRun.ApplyAsync(preview, offer, StatusMessage, m => StatusMessage = m, WaitingForInstall);

            switch (outcome.End)
            {
                case ListApplyEnd.InstallInUse:
                    SetApplyBlockers(outcome.Result.Running);
                    StatusMessage = PlanStatus(preview);
                    return;

                case ListApplyEnd.Completed:
                    ClearPlan();
                    Refresh(preview.List.Id);
                    ShowOutcome(WithDropped(outcome.Message), finished: true);
                    AfterListApplied(preview.List, activeBefore);
                    return;

                case ListApplyEnd.NothingFetched:
                    ShowOutcome(outcome.Message, outcome.Result, outcome.Refused);
                    return;

                default:
                    ClearPlan();
                    Refresh(preview.List.Id);
                    ShowOutcome(WithDropped(outcome.Message), outcome.Result.Stopped is ModListStop.FetchFailed or ModListStop.MovesRefused ? outcome.Result : null);
                    return;
            }
        });
    }

    // OPEN-92 D3/D4/Q12.
    private void AfterListApplied(ModList list, Guid? activeBefore)
    {
        if (list.Origin == ModListOrigin.Server) return;

        if (TakeNewProfileAfterApply(list.Id))
        {
            _ = AppServices.Play.NewProfileForListAsync(list.Id);
            return;
        }

        if (AppNavigation.TakePlayAfterApply(list.Id) is { } profileId)
        {
            AppServices.Play.PlayAfterApply(profileId);
            return;
        }

        if (activeBefore != list.Id) AppServices.Play.PickLinkedProfile(list.Id);
    }

    private string _shownBeforeCheck = string.Empty;

    private void CheckingProfiles(bool checking)
    {
        if (checking)
        {
            _shownBeforeCheck = StatusMessage;
            StatusMessage = Strings.ProfileItems_Checking;
            IsCheckingProfiles = true;
            return;
        }

        IsCheckingProfiles = false;
        StatusMessage = _shownBeforeCheck;
    }

    // OPEN-87 A-Q6: the server stopped for the apply, and started again once the list's downloads have installed.
    [RelayCommand(CanExecute = nameof(CanStopServerAndApply))]
    private async Task StopServerAndApplyAsync()
    {
        if (_preview is not { } preview || !ServerUpdateRun.AskForList()) return;

        var installPath = preview.Install.InstallPath;
        if (!await AppServices.ServerRun.HoldForListAsync(installPath))
        {
            if (AppServices.ServerRun.Note is { } note) StatusMessage = note;
            return;
        }

        try
        {
            SetApplyBlockers(await Task.Run(() => ApplyBlockers(preview)));
            if (_applyBlockers.Count == 0 && ReferenceEquals(preview, _preview)) await ApplyAsync();
        }
        finally
        {
            AppServices.ServerRun.ReleaseList();
        }
    }

    private bool CanStopServerAndApply => !IsBusy && _preview is not null && !HasUnsavedChanges && CanStopServerToApply;

    // Finished: nothing was left undone. Returned: the page has been refreshed since it was said.
    private sealed record ApplyOutcome(
        string Message, ModListApplyResult? Stopped, string? Refused, bool Finished, bool Returned = false);

    // What the last apply or undo said, kept through a refresh of the same list.
    private ApplyOutcome? _outcome;

    private ApplyOutcome? ShownOutcome => _outcome is { } outcome && outcome.Message == StatusMessage ? outcome : null;

    private void ShowOutcome(string message, ModListApplyResult? stopped = null, string? refused = null, bool finished = false) =>
        ShowOutcome(new ApplyOutcome(message, stopped, refused, finished));

    private void ShowOutcome(ApplyOutcome outcome)
    {
        _outcome = outcome;
        StatusMessage = outcome.Message;
        RefusedNotice = outcome.Refused;
        SetStoppedApply(outcome.Stopped);
    }

    private ModListApplyResult? _stoppedApply;

    // OPEN-44 R11: each mod an apply couldn't fetch and why, when it fetched none of them.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefusedNotice))]
    private string? _refusedNotice;

    public bool HasRefusedNotice => RefusedNotice is not null;

    public bool CanReportApply => _stoppedApply is not null;

    partial void OnStatusMessageChanged(string value) => SetStoppedApply(null);

    private void SetStoppedApply(ModListApplyResult? result)
    {
        if (ReferenceEquals(_stoppedApply, result)) return;

        _stoppedApply = result;
        OnPropertyChanged(nameof(CanReportApply));
        ReportApplyCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanReportApply))]
    private void ReportApply()
    {
        if (_stoppedApply is not { } result) return;

        ReportProblemWindow.Open(ProblemFacts.Context(ProblemSource.ModList, shown: StatusMessage, listResult: result));
    }

    //
    // Puts the install back the way it was before the last list was applied, then clears the undo
    // point. Normally moves mods without downloading anything, since the snapshot only names mods
    // that were installed at the time.
    //
    [RelayCommand(CanExecute = nameof(CanRevert))]
    private async Task RevertAsync()
    {
        await RunAsync(async () =>
        {
            var outcome = await ListApplyRun.UndoAsync(ModListPrompts.Default, CheckingProfiles);
            if (outcome.End == ListUndoEnd.TurnedDown) return;

            if (outcome.Result is not { } result)
            {
                Refresh();
                ShowOutcome(Strings.ModLists_NothingToUndo, finished: true);
                return;
            }

            string message;

            if (result.Completed)
            {
                message = Text(
                    Strings.ModLists_UndoneFormat,
                    result.Enabled.Moved.Count,
                    result.Disabled.Moved.Count);
                if (outcome.Profiles is { } profiles) message += " " + profiles;
            }
            else
            {
                if (result.Moves.Count > 0) await ListApplyRun.RevertMovesAsync(result.Moves, WaitingForInstall);
                message = Text(Strings.ModLists_UndoFailedFormat, ModListProblems.Describe(result));
            }

            ClearPlan();
            Refresh();
            ShowOutcome(message, finished: result.Completed);
        });
    }
}
