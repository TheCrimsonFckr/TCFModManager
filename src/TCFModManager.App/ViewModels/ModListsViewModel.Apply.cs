using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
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

    private Task<ModDisableOutcome> RevertMovesAsync(IReadOnlyList<ModMove> moves) =>
        InstallGate.RunAsync(
            InstallWork.Undo,
            null,
            () => Task.FromResult(ModDisableService.Revert(moves, AppServices.SptEnvironment.InstallPath)),
            WaitingForInstall);

    //
    // Applies the previewed plan. The preview is reused rather than rebuilt, so what runs is what
    // was shown - a rescan in between would silently change it.
    //
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (_preview is not { } preview) return;

        RefusedNotice = null;

        var offer = ProfileCleanOffer.None;
        if (preview.Plan.Disable.Any())
        {
            var shown = StatusMessage;
            StatusMessage = Strings.ProfileItems_Checking;
            IsCheckingProfiles = true;
            offer = await ProfileCleanOffer.ForListAsync(preview.Install.InstallPath, [.. preview.Plan.Disable], LinkedProfiles.OnOtherLists(preview.List));
            IsCheckingProfiles = false;
            StatusMessage = shown;
            if (!offer.IsEmpty && !ProfileItemsWarning.Confirm(offer, Strings.ProfileItems_ApplyAnyway)) return;
        }

        if (await Task.Run(() => InstallsWaitForSpt(preview))) StatusMessage = Strings.ModLists_InstallsWaitForSpt;

        await RunAsync(async () =>
        {
            var shown = StatusMessage;
            var checking = new Progress<ModListCheckProgress>(p => StatusMessage = CheckStatus(p, shown));
            var result = await _service.ApplyAsync(preview, ModListPrompts.Default, checking: checking, waiting: WaitingForInstall);

            // SPT started between the last check and the click: nothing was changed, so the plan
            // stays up with Apply greyed out until it is closed again.
            if (result.Stopped == ModListStop.InstallInUse && result.Moves.Count == 0)
            {
                SetApplyBlockers(result.Running);
                StatusMessage = PlanStatus(preview);
                return;
            }

            if (result.Completed)
            {
                StatusMessage = Completed(result, ModListDownloadMode.For(preview.List));
                if (await offer.CleanAsync() is { } cleaned) StatusMessage = StatusMessage + " " + cleaned;
                if (result.Enabled.Moved.Count > 0
                    && await (await ProfileKeptOffer.ForModsAsync(
                        preview.Plan.Enable.Select(a => a.Installed?.Guid),
                        preview.Plan.Enable.SelectMany(a => a.Installed?.Folders ?? []))).OfferAsync() is { } keptBack)
                {
                    StatusMessage = StatusMessage + " " + keptBack;
                }
                if (!ModListDownloadMode.For(preview.List).DownloadOnly && await ApplyListConfigsCoreAsync(preview.List) is { } configs)
                    StatusMessage = StatusMessage + " " + configs;
                ClearPlan();
                Refresh(preview.List.Id);
                return;
            }

            //
            // An apply that stopped part way has, at most, enabled some mods - nothing is ever
            // disabled unless every download worked. Putting those back leaves the install exactly
            // as it was found rather than in a state nobody asked for.
            //
            var undone = 0;

            if (result.Moves.Count > 0)
            {
                undone = (await RevertMovesAsync(result.Moves)).Moved.Count;
            }

            var putBack = undone switch
            {
                0 => string.Empty,
                _ => " " + Strings.ModLists_PutBack(undone),
            };

            // OPEN-44 R11: nothing fetched - the plan stays up with each reason on it.
            if (result is { Stopped: ModListStop.FetchFailed, Fetched: { Fetched.Count: 0, Cancelled: false } })
            {
                StatusMessage = ModListProblems.Describe(result) + putBack;
                RefusedNotice = string.Join(Environment.NewLine, result.Fetched.Failed.Select(f =>
                    Text(Strings.ModLists_FetchFailureFormat, f.ModName, f.Reason)));
                SetStoppedApply(result);
                return;
            }

            StatusMessage = ModListProblems.Describe(result) + putBack + FailureDetail(result);

            ClearPlan();
            Refresh(preview.List.Id);

            if (result.Stopped is ModListStop.FetchFailed or ModListStop.MovesRefused) SetStoppedApply(result);
        });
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

    private static string CheckStatus(ModListCheckProgress progress, string shown) =>
        progress.Wait is { } wait
            ? Text(Strings.ModLists_SpModWaitFormat, Text(Strings.Downloads_TimeSecondsFormat, Math.Ceiling(wait.TotalSeconds)))
            : progress.Done < progress.Total
                ? Text(Strings.ModLists_CheckingVersionsFormat, progress.Done, progress.Total)
                : shown;

    private static string Completed(ModListApplyResult result, ModListDownloadMode mode)
    {
        var parts = new List<string>();
        void Count(int n, string format) { if (n > 0) parts.Add(Text(format, n)); }

        Count(result.Fetched.Fetched.Count, Strings.ModLists_CountDownloadedFormat);
        Count(result.Enabled.Moved.Count, Strings.ModLists_CountEnabledFormat);
        Count(result.Disabled.Moved.Count, Strings.ModLists_CountDisabledFormat);

        var message = parts.Count == 0
            ? Strings.ModLists_AppliedNothing
            : Text(Strings.ModLists_AppliedFormat, string.Join(Strings.Common_ListSeparator, parts));

        // Whole sentences appended to a whole sentence, rather than clauses glued to one.
        if (mode.DownloadOnly && result.Fetched.Fetched.Count > 0)
        {
            var folder = DownloadFolders.Resolve(new SettingsService().Load().Monitor.DownloadFolder);
            if (mode.Subfolder is { } subfolder) folder = Path.Combine(folder, DownloadFolders.SafeName(subfolder));

            message += " " + Text(Strings.ModLists_AppliedDownloadOnlyFormat, folder);
        }

        var manual = result.Manual.Count;
        if (manual > 0)
        {
            message += " " + Strings.ModLists_AppliedManual(manual);
        }

        var failedMoves = result.Enabled.Failed.Count + result.Disabled.Failed.Count;
        if (failedMoves > 0)
        {
            message += " " + Strings.ModLists_AppliedMovesFailed(failedMoves);
        }

        return message;
    }

    private static string FailureDetail(ModListApplyResult result) =>
        result.Fetched.Failed.Count == 0
            ? string.Empty
            : " " + string.Join(
                Strings.Common_ClauseSeparator,
                result.Fetched.Failed.Take(3).Select(f => Text(Strings.ModLists_FetchFailureFormat, f.ModName, f.Reason)));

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
            var result = await _service.RevertAsync(ModListPrompts.Default);

            if (result is null)
            {
                StatusMessage = Strings.ModLists_NothingToUndo;
                Refresh();
                return;
            }

            if (result.Completed)
            {
                StatusMessage = Text(
                    Strings.ModLists_UndoneFormat,
                    result.Enabled.Moved.Count,
                    result.Disabled.Moved.Count);
            }
            else
            {
                if (result.Moves.Count > 0) await RevertMovesAsync(result.Moves);
                StatusMessage = Text(Strings.ModLists_UndoFailedFormat, ModListProblems.Describe(result));
            }

            ClearPlan();
            Refresh();
        });
    }
}
