using System.IO;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

internal enum ListApplyEnd
{
    Completed,
    InstallInUse,
    NothingFetched,
    Stopped,
}

internal sealed record ListApplyOutcome(ListApplyEnd End, string Message, ModListApplyResult Result)
{
    public string? Refused { get; init; }
}

internal enum ListUndoEnd
{
    NothingToUndo,
    TurnedDown,
    Completed,
    Stopped,
}

// Profiles is what happened to the profiles afterwards, for the status line.
internal sealed record ListUndoOutcome(ListUndoEnd End, ModListApplyResult? Result = null, string? Profiles = null);

// OPEN-92 S3: applying a previewed list - the profile question, the apply and what follows it - for every page that applies one.
internal static class ListApplyRun
{
    private static readonly ConfigBaselineStore ConfigBaselines = new();

    // Null when the user turned the profile question down.
    public static async Task<ProfileCleanOffer?> AskAboutProfilesAsync(ModListPreview preview, Action<bool> checking, string? goAhead = null)
    {
        if (!preview.Plan.Disable.Any()) return ProfileCleanOffer.None;

        ProfileCleanOffer offer;
        checking(true);
        try
        {
            offer = await ProfileCleanOffer.ForListAsync(preview.Install.InstallPath, [.. preview.Plan.Disable], LinkedProfiles.OnOtherLists(preview.List));
        }
        finally
        {
            checking(false);
        }

        return offer.IsEmpty || ProfileItemsWarning.Confirm(offer, goAhead ?? Strings.ProfileItems_ApplyAnyway) ? offer : null;
    }

    public static bool InstallsWaitForSpt(ModListPreview preview) =>
        !ModListDownloadMode.For(preview.List).DownloadOnly
        && (preview.Plan.Install.Any() || preview.Plan.Update.Any())
        && ModInstallService.RunningBlockers(preview.Install.InstallPath).Count > 0;

    public static async Task<ListApplyOutcome> ApplyAsync(
        ModListPreview preview, ProfileCleanOffer offer, string shown, Action<string> say, Action<InstallGateHolder> waiting)
    {
        var mode = ModListDownloadMode.For(preview.List);
        var checking = new Progress<ModListCheckProgress>(p => say(CheckStatus(p, shown)));
        var result = await AppServices.ModListWorkflow.ApplyAsync(preview, ModListPrompts.Default, checking: checking, waiting: waiting);

        if (result.Stopped == ModListStop.InstallInUse && result.Moves.Count == 0)
            return new ListApplyOutcome(ListApplyEnd.InstallInUse, shown, result);

        if (result.Completed)
        {
            var message = Completed(result, mode);
            say(message);
            if (await offer.CleanAsync() is { } cleaned) say(message = message + " " + cleaned);
            if (await PutKeptBackAsync(preview, result) is { } keptBack) say(message = message + " " + keptBack);
            if (!mode.DownloadOnly && await ApplyConfigsAsync(preview.List) is { } configs) say(message = message + " " + configs);
            return new ListApplyOutcome(ListApplyEnd.Completed, message, result);
        }

        var undone = result.Moves.Count > 0 ? (await RevertMovesAsync(result.Moves, waiting)).Moved.Count : 0;
        var putBack = undone == 0 ? string.Empty : " " + Strings.ModLists_PutBack(undone);

        if (result is { Stopped: ModListStop.FetchFailed, Fetched: { Fetched.Count: 0, Cancelled: false } })
        {
            return new ListApplyOutcome(ListApplyEnd.NothingFetched, ModListProblems.Describe(result) + putBack, result)
            {
                Refused = string.Join(Environment.NewLine, result.Fetched.Failed.Select(f =>
                    Text(Strings.ModLists_FetchFailureFormat, f.ModName, f.Reason))),
            };
        }

        return new ListApplyOutcome(ListApplyEnd.Stopped, ModListProblems.Describe(result) + putBack + FailureDetail(result), result);
    }

    // OPEN-103 R10: Undo last apply, asking about profiles as an apply does.
    public static async Task<ListUndoOutcome> UndoAsync(ModListPrompts prompts, Action<bool> checking)
    {
        if (await AppServices.ModListWorkflow.PreviewRevertAsync() is not { } preview) return new ListUndoOutcome(ListUndoEnd.NothingToUndo);

        var refused = await Task.Run(() => ModInstallService.RunningBlockers(preview.Install.InstallPath).Count > 0);
        var offer = refused ? ProfileCleanOffer.None : await AskAboutProfilesAsync(preview, checking, Strings.ProfileItems_UndoAnyway);
        if (offer is null) return new ListUndoOutcome(ListUndoEnd.TurnedDown);

        var result = await AppServices.ModListWorkflow.RevertAsync(preview, prompts);
        if (!result.Completed) return new ListUndoOutcome(ListUndoEnd.Stopped, result);

        var profiles = new[] { await offer.CleanAsync(), await PutKeptBackAsync(preview, result) }.OfType<string>().ToList();
        return new ListUndoOutcome(ListUndoEnd.Completed, result, profiles.Count == 0 ? null : string.Join(" ", profiles));
    }

    private static async Task<string?> PutKeptBackAsync(ModListPreview preview, ModListApplyResult result) =>
        result.Enabled.Moved.Count == 0
            ? null
            : await (await ProfileKeptOffer.ForModsAsync(
                preview.Plan.Enable.Select(a => a.Installed?.Guid),
                preview.Plan.Enable.SelectMany(a => a.Installed?.Folders ?? []))).OfferAsync();

    public static Task<ModDisableOutcome> RevertMovesAsync(IReadOnlyList<ModMove> moves, Action<InstallGateHolder> waiting) =>
        InstallGate.RunAsync(
            InstallWork.Undo,
            null,
            () => Task.FromResult(ModDisableService.Revert(moves, AppServices.SptEnvironment.InstallPath)),
            waiting);

    public static async Task<string?> ApplyConfigsAsync(ModList list)
    {
        if (list.IsEditable || !list.HasConfigs) return null;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return null;

        if (ModInstallService.RunningBlockers(installPath).Count > 0) return Strings.ModLists_ConfigsWaitForSpt;

        var data = AppServices.ListConfigs.Load();
        var state = AppServices.ListConfigs.For(data, list.Id);
        if (!state.Taking) return null;

        var result = await Task.Run(() =>
        {
            var plan = ListConfigApplier.Plan(
                installPath, list, state, ModListService.MachineScope, InstalledScan.Run(installPath), ConfigBaselines);
            return ListConfigApplier.Apply(
                installPath, plan, state, AppServices.ListConfigs.OriginalsDirectory(list.Id), DateTimeOffset.Now);
        });

        AppServices.ListConfigs.Save(data);

        AppLog.Info("ListConfigs", $"\"{list.Name}\": wrote {result.Written.Count} config file(s), {result.Failed.Count} failed");
        foreach (var (action, failure) in result.Failed) AppLog.Warn("ListConfigs", $"{action.FullPath}: {failure}");

        if (result.Failed.Count > 0) return Text(Strings.ModLists_ConfigsFailedFormat, result.Written.Count, result.Failed.Count);
        return result.Written.Count > 0 ? Text(Strings.ModLists_ConfigsAppliedFormat, result.Written.Count) : null;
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

        if (mode.DownloadOnly && result.Fetched.Fetched.Count > 0)
        {
            var folder = DownloadFolders.Resolve(new SettingsService().Load().Monitor.DownloadFolder);
            if (mode.Subfolder is { } subfolder) folder = Path.Combine(folder, DownloadFolders.SafeName(subfolder));

            message += " " + Text(Strings.ModLists_AppliedDownloadOnlyFormat, folder);
        }

        var manual = result.Manual.Count;
        if (manual > 0) message += " " + Strings.ModLists_AppliedManual(manual);

        var failedMoves = result.Enabled.Failed.Count + result.Disabled.Failed.Count;
        if (failedMoves > 0) message += " " + Strings.ModLists_AppliedMovesFailed(failedMoves);

        return message;
    }

    private static string FailureDetail(ModListApplyResult result) =>
        result.Fetched.Failed.Count == 0
            ? string.Empty
            : " " + string.Join(
                Strings.Common_ClauseSeparator,
                result.Fetched.Failed.Take(3).Select(f => Text(Strings.ModLists_FetchFailureFormat, f.ModName, f.Reason)));

    private static string Text(string format, params object?[] values) => LocalizationService.Text(format, values);
}
