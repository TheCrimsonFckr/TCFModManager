using System.Windows;
using TCFModManager.App.Localization;
using TCFModManager.App.ViewModels;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// OPEN-84 Q1/Q2: asks which edition of an archive that holds several to install, once it is
// extracted and before anything is placed. Cancelling cancels the queue item.
//
public static class EditionPrompt
{
    private const string Group = "edition";

    public static async Task<string?> AskAsync(DownloadQueueItemViewModel item, EditionQuestion question, CancellationToken ct)
    {
        var fika = await Task.Run(() => FikaInstall.IsPresent(InstalledScan.Run(item.InstallPath)), ct).ConfigureAwait(false);
        var preselected = ArchiveLayout.PreselectEdition(question.Editions, fika, question.Current);

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return null;

        return await dispatcher.InvokeAsync(() => Ask(item, question, preselected, fika, ct));
    }

    private static string? Ask(DownloadQueueItemViewModel item, EditionQuestion question, string? preselected, bool fika, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;

        var picks = question.Editions
            .Select(e => new AskPick
            {
                Text = e,
                Detail = string.Equals(e, question.Current, StringComparison.OrdinalIgnoreCase) ? Strings.Edition_InstalledNow : null,
                IsChecked = string.Equals(e, preselected, StringComparison.Ordinal),
                Group = Group,
                Tag = e,
            })
            .ToList();

        var explain = question.Current is null && preselected is not null
            ? LocalizationService.Text(fika ? Strings.Edition_PickedForFikaFormat : Strings.Edition_PickedForSoloFormat, preselected)
            : null;

        var version = question.Version ?? string.Empty;

        var request = new AskRequest
        {
            Title = Strings.Edition_AskTitle,
            Warning = question.Missing is { } missing ? LocalizationService.Text(Strings.Edition_GoneWarningFormat, missing) : null,
            Lead = question.Current is { } current
                ? LocalizationService.Text(Strings.Edition_ChangeLeadFormat, question.ModName, version, current)
                : LocalizationService.Text(Strings.Edition_AskLeadFormat, question.ModName, version),
            Picks = new AskPicks(Strings.Edition_PicksHeading, explain, picks),
            Footnote = Strings.Edition_Footnote,
            First = Strings.Edition_Install,
        };

        while (true)
        {
            if (AskWindow.Show(request) != AskChoice.First) break;
            if (picks.FirstOrDefault(p => p.IsChecked)?.Tag is string picked) return picked;
        }

        AppLog.Info("Install", $"{question.ModName} {version}: no edition picked; cancelled");
        if (item.CanCancel) item.CancelCommand.Execute(null);
        return null;
    }
}
