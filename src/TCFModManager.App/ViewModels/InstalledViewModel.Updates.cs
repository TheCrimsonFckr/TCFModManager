using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.ViewModels;

public partial class InstalledViewModel
{
    //
    // True when at least one selected mod could actually be updated. Deliberately stricter than
    // HasSelection: offering an enabled Update button that then reports "nothing to update" is
    // worse than a greyed-out one, and the reasons a mod is excluded are explained when it runs.
    //
    private bool HasUpdatableSelection() => SelectedCards().Any(IsUpdatable);

    private static bool IsUpdatable(InstalledModCardViewModel card) =>
        card is { UpdateAvailable: true, ModId: not null }
        && card.LatestPublishedVersion is not null;

    //
    // Updates every selected mod that has one waiting, in a single pass.
    //
    // The prompts are asked ONCE for the whole batch rather than once per mod - the same reasoning
    // as applying a mod list: per-mod modals over a long selection train people into turning the
    // gate off globally, which is strictly worse for them than one demanding prompt.
    //
    [RelayCommand(CanExecute = nameof(HasUpdatableSelection))]
    private Task UpdateSelectedAsync() => UpdateCardsAsync(SelectedCards());

    // OPEN-12 A2: the Update button on one card or List row, and the right-click menu's Update - the
    // same path as Update selected, for one mod.
    [RelayCommand]
    private Task UpdateOneAsync(InstalledModCardViewModel? mod) =>
        mod is null ? Task.CompletedTask : UpdateCardsAsync([mod]);

    // OPEN-64: the version still inside its wait, installed now.
    [RelayCommand]
    private Task UpdateAnywayAsync(InstalledModCardViewModel? mod) =>
        mod?.WaitingVersion is null ? Task.CompletedTask : UpdateCardsAsync([mod], anyway: true);

    private sealed record UpdateTarget(
        InstalledModCardViewModel Card,
        InstallTarget Target,
        string Version,
        string? DetailUrl,
        VersionLookup Resolve,
        long? TotalBytes = null,
        int? QueueBehindModId = null);

    private async Task UpdateCardsAsync(List<InstalledModCardViewModel> selected, bool anyway = false)
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        var targets = anyway
            ? selected.Where(c => c is { WaitingVersion: not null, ModId: not null }).ToList()
            : selected.Where(IsUpdatable).ToList();

        if (targets.Count == 0)
        {
            StatusMessage = DescribeNothingToUpdate(selected);
            return;
        }

        var partners = anyway ? new List<InstalledModCardViewModel>() : PartnersOf(targets);
        targets.AddRange(partners);

        // Resolved against the cached catalog before anything is asked, so a mod the catalog can no
        // longer identify is reported now rather than failing halfway through the batch.
        var resolved = new List<(InstalledModCardViewModel Card, Mod Mod, string Version)>();
        var unmatched = new List<string>();

        foreach (var card in targets.Where(c => !c.IsAddon))
        {
            var match = AppServices.ModCache.AllMods.FirstOrDefault(m => m.Id == card.ModId);
            // The card's own target: below a release sp-mod holds back, it is the newest one that
            // breaks nothing (OPEN-12 F11).
            var version = match is null
                ? null
                : anyway
                    ? card.WaitingVersion
                    : card.UpdateVersion ?? ModCardViewModel.PickDisplayVersion(match, AppServices.SptEnvironment.InstalledVersion)?.Version;

            if (match is null || version is null) unmatched.Add(card.DisplayTitle);
            else resolved.Add((card, match, version));
        }

        resolved = [.. resolved
            .GroupBy(r => r.Mod.Id)
            .Select(g => g.OrderByDescending(r => r.Card.IsAppManaged).First())];

        //
        // Any update whose version doesn't support the installed SPT - PickDisplayVersion falls back
        // to the newest when none does - is asked about once for the batch. Skipping leaves those out
        // and updates the rest; Cancel updates nothing.
        //
        var incompatible = resolved
            .Select(r => (r.Card, Version: r.Mod.Versions?.FirstOrDefault(v => v.Version == r.Version)))
            .Where(r => SptCompatibility.IsIncompatible(r.Version?.SptVersionConstraint))
            .ToList();

        var leftOut = string.Empty;
        var answer = SptCompatibility.AskBatch(
            [.. incompatible.Select(r => SptCompatibility.Line(r.Card.DisplayTitle, r.Version!.Version, r.Version.SptVersionConstraint))]);

        if (answer == IncompatibleAnswer.Cancel)
        {
            StatusMessage = Strings.Installed_UpdateCancelled;
            return;
        }

        if (answer == IncompatibleAnswer.SkipThese)
        {
            var dropped = incompatible.Select(r => r.Card).ToHashSet();
            resolved.RemoveAll(r => dropped.Contains(r.Card));
            leftOut = Text(
                Strings.Install_IncompatibleLeftOutFormat,
                AppServices.SptEnvironment.InstalledVersion,
                TextLists.Join([.. incompatible.Select(r => r.Card.DisplayTitle)]));
        }

        resolved = [.. _dependencies.DependencyOrder(resolved, r => r.Card.Entries)];

        var versions = new VersionsTogether(AppServices.SpModApi, resolved.Select(r => r.Mod.Id));

        var updates = resolved
            .Select(r => new UpdateTarget(
                r.Card,
                InstallTarget.For(r.Mod),
                r.Version,
                r.Mod.DetailUrl,
                (waiting, ct) => versions.FindAsync(r.Mod.Id, r.Version, waiting, ct)))
            .ToList();

        //
        // OPEN-32 D2: an addon whose mod is updated in the same batch takes the newest version that
        // fits the version its mod is going to, and queues behind it.
        //
        var modTargets = resolved.ToDictionary(r => r.Mod.Id, r => r.Version);
        var noFitIds = new HashSet<int>();

        foreach (var card in targets.Where(c => c.IsAddon))
        {
            var addon = AppServices.Addons.ById(card.ModId!.Value);
            var withMod = card.ParentModId is { } parentId && modTargets.ContainsKey(parentId);

            var version = withMod
                ? NewestAddonUpdate(addon, card.InstalledVersion, modTargets[card.ParentModId!.Value])
                : addon?.Versions?.FirstOrDefault(v => string.Equals(
                    v.Version, anyway ? card.WaitingVersion : card.UpdateVersion ?? card.LatestPublishedVersion, StringComparison.OrdinalIgnoreCase));

            if (addon is null || (version is null && !withMod) || version is { Link: null })
            {
                unmatched.Add(card.DisplayTitle);
                continue;
            }

            if (version is null)
            {
                noFitIds.Add(card.ModId!.Value);
                continue;
            }

            var download = new ModVersion
            {
                Id = version.Id,
                Version = version.Version,
                Description = version.Description,
                Link = version.Link,
                ContentLength = version.ContentLength,
            };

            updates.Add(new UpdateTarget(
                card,
                InstallTarget.For(addon),
                version.Version!,
                addon.DetailUrl,
                (_, _) => Task.FromResult<ModVersion?>(download),
                version.ContentLength,
                withMod ? card.ParentModId : null));
        }

        //
        // OPEN-32 D7: every installed addon of a mod being updated, against the version that mod is
        // going to - asked about once for the whole batch. Addons already updating with it are left out.
        //
        var addonsInBatch = updates.Where(u => u.Target.IsAddon).Select(u => u.Target.Id).ToHashSet();
        var addonCards = new Dictionary<int, InstalledModCardViewModel>();
        var impacts = new List<AddonImpactItem>();

        if (resolved.Count > 0)
        {
            StatusMessage = Strings.AddonImpact_Checking;
            var check = new AddonImpactCheck();

            foreach (var (card, mod, version) in resolved)
            {
                var cards = AddonCardsOf(card).Where(c => c.ModId is { } id && !addonsInBatch.Contains(id)).ToList();
                foreach (var addonCard in cards) addonCards[addonCard.ModId!.Value] = addonCard;

                impacts.AddRange(await check.AssessAsync(AddonImpactCheck.From(cards), mod.Id, mod.Name ?? card.DisplayTitle, version));
            }

            StatusMessage = null;
        }

        // Follows Monitor mode's setting. A download places nothing, so the warning below is moot.
        var downloadOnly = AppServices.ModPageGate.DownloadOnlyFor(alternate: false);

        switch (AddonImpactCheck.Ask(impacts, willInstall: !downloadOnly))
        {
            case AddonImpactAnswer.Cancel:
                StatusMessage = Strings.AddonImpact_Cancelled;
                return;
            case AddonImpactAnswer.UpdateBoth:
                foreach (var impact in impacts)
                {
                    if (impact.Addon.Listing is not { } listing || AddonImpactCheck.Download(impact) is not { } download) continue;

                    updates.Add(new UpdateTarget(
                        addonCards[impact.Addon.AddonId],
                        InstallTarget.For(listing),
                        download.Version ?? string.Empty,
                        listing.DetailUrl,
                        (_, _) => Task.FromResult<ModVersion?>(download),
                        download.ContentLength,
                        impact.ModId));
                }

                break;
        }

        var disableOverridden = AddonImpactCheck.AskOverridden(impacts, willInstall: !downloadOnly);

        var noFit = noFitIds.Count(id => !impacts.Any(i => i.IsAffected && i.Addon.AddonId == id));

        if (updates.Count == 0)
        {
            var nothing = unmatched.Count > 0
                ? Text(Strings.Installed_UpdateNotInCatalogFormat, TextLists.Join(unmatched))
                : DescribeSkipped(selected, unmatched, noFit).Trim();
            StatusMessage = (leftOut.Length, nothing.Length) switch
            {
                (0, _) => nothing,
                (_, 0) => leftOut,
                _ => Sentences(leftOut, nothing),
            };
            return;
        }

        //
        // One warning covering every hand-installed mod in the batch, for the same reason the
        // single-mod path warns at all: there is no record of which files the current version
        // placed, so the new one goes on top of it.
        //
        var handInstalled = updates.Where(u => !u.Card.IsAppManaged).Select(u => u.Card.DisplayTitle).ToList();
        if (!downloadOnly && handInstalled.Count > 0 && AskWindow.Show(new AskRequest
            {
                Title = Strings.Installed_UpdateNotOursTitle(handInstalled.Count, handInstalled.Count),
                Lead = Strings.Installed_UpdateNotOursLead(handInstalled.Count),
                Sections = [new(null, handInstalled)],
                Detail = [Strings.Installed_UpdateNotOursDetail(handInstalled.Count)],
                First = Strings.Installed_UpdateAnyway,
            }) != AskChoice.First)
        {
            StatusMessage = Strings.Installed_UpdateCancelled;
            return;
        }

        // The same gate a single install goes through, asked once for the batch. ConfirmAll honours
        // the Options switch that turns the gate off.
        var links = updates.Select(u => new ModPageLink(u.Card.DisplayTitle, u.DetailUrl)).ToList();
        if (!ReadModPageConfirmationWindow.ConfirmAll(links))
        {
            StatusMessage = Strings.Installed_UpdateCancelledUnread;
            return;
        }

        if (!downloadOnly) AppServices.AddonFollowUps.DisableAfterUpdate(impacts, disableOverridden);

        var queuedMods = new Dictionary<int, DownloadQueueItemViewModel>();

        foreach (var update in updates)
        {
            var item = AppServices.DownloadQueue.Enqueue(
                update.Target, update.Version, installPath, update.Resolve,
                dependencyOf: update.QueueBehindModId is { } modId ? queuedMods[modId] : null,
                totalBytes: update.TotalBytes,
                downloadOnly: downloadOnly);

            if (!update.Target.IsAddon) queuedMods[update.Target.Id] = item;
        }

        foreach (var update in updates.Where(u => !u.Target.IsAddon && u.Card.UpdatesTogetherWith.Count > 0))
        {
            queuedMods[update.Target.Id].UpdatesWith = update.Card.UpdatesTogetherWith
                .Select(p => p.ModId)
                .Where(queuedMods.ContainsKey)
                .ToHashSet();
        }

        var queued = Strings.Installed_UpdateQueued(updates.Count);
        var summary = queued + DescribeSkipped(selected, unmatched, noFit);
        var added = partners.Where(p => p.ModId is { } id && queuedMods.ContainsKey(id)).Select(p => p.DisplayTitle).ToList();
        if (added.Count > 0) summary = Sentences(summary, Text(Strings.Installed_UpdateTogetherAddedFormat, TextLists.Join(added)));
        StatusMessage = leftOut.Length == 0 ? summary : Sentences(summary, leftOut);

        AppLog.Info("Installed", $"queued {updates.Count} update(s) from a selection of {selected.Count}");
    }

    //
    // OPEN-32 D11, after an install's rescan: disables the addons left with no fitting version by the
    // update that just landed, then offers back any disabled that way that fit their mod again.
    //
    private async Task FollowUpAddonFitAsync()
    {
        var due = AppServices.AddonFollowUps.TakeDue(
            modId => _all.FirstOrDefault(c => c is { IsAddon: false } && c.ModId == modId)?.InstalledVersion);
        foreach (var kept in due.Where(d => d.Keep)) AppServices.InstallManifest.SetFitOverride(kept.AddonId, kept.ModVersion);
        var dueIds = due.Where(d => !d.Keep).Select(d => d.AddonId).ToHashSet();

        var toDisable = _all.Where(c => c is { IsAddon: true, IsDisabled: false, ModId: { } id } && dueIds.Contains(id)).ToList();
        if (toDisable.Count > 0 && await ApplyDisableAsync(toDisable, disable: true, confirm: false) is not null)
        {
            AppServices.InstallManifest.SetDisabledForFit(toDisable.Select(c => c.ModId!.Value), true);
            StatusMessage = Text(Strings.AddonFit_DisabledFormat, TextLists.Join([.. toDisable.Select(c => c.DisplayTitle)]));
        }

        var flagged = AppServices.InstallManifest.Snapshot().Mods
            .Where(r => r is { IsAddon: true, DisabledForFit: true })
            .Select(r => r.ModId)
            .ToHashSet();
        if (flagged.Count == 0) return;

        var fitting = _all.Where(c => c is { IsAddon: true, IsDisabled: true, FitsParent: true, ModId: { } id } && flagged.Contains(id)).ToList();
        if (fitting.Count == 0) return;

        var lines = fitting.Select(c => Text(
            Strings.AddonImpact_NoVersionLineFormat, c.DisplayTitle, c.InstalledVersion, c.ParentModName, c.ParentInstalledVersion));

        var answer = AskWindow.Show(new AskRequest
        {
            Title = Strings.AddonFit_EnableAgainTitle,
            Lead = Strings.AddonFit_EnableAgainLead,
            Sections = [new(null, [.. lines])],
            First = Strings.AddonFit_EnableThem,
            Second = Strings.AddonFit_LeaveDisabled,
            Cancel = null,
        });

        AppServices.InstallManifest.SetDisabledForFit(fitting.Select(c => c.ModId!.Value), false);
        if (answer == AskChoice.First) await ApplyDisableAsync(fitting, disable: false, confirm: false);
    }

    //
    // OPEN-58: the other cards a held-back update has to go with, when they're not already in the
    // batch. Only ones still offering that same release.
    //
    private List<InstalledModCardViewModel> PartnersOf(IReadOnlyList<InstalledModCardViewModel> targets)
    {
        var inBatch = targets.Where(c => !c.IsAddon && c.ModId is not null).Select(c => c.ModId!.Value).ToHashSet();

        return [.. targets
            .SelectMany(c => c.UpdatesTogetherWith)
            .Where(p => !inBatch.Contains(p.ModId))
            .Select(p => _all.FirstOrDefault(c => c is { IsAddon: false } && c.ModId == p.ModId
                && IsUpdatable(c) && c.HeldBack?.Held.Holds(p.Version) == true))
            .OfType<InstalledModCardViewModel>()
            .Distinct()];
    }

    // As the addon card picks its update (BuildAddonCard), against the version its mod is going to.
    private static AddonVersionSummary? NewestAddonUpdate(Addon? addon, string? installedVersion, string modVersion)
    {
        var newest = NewestFittingVersion.Newest(addon?.Versions ?? [], v => v.PublishedAt, v => v.Version)
            .FirstOrDefault(v => AddonFit.Accepts(v.ModVersionConstraint, modVersion, AppServices.SptEnvironment.InstalledVersion));

        return newest is not null && ModVersionComparer.IsUpdateAvailable(installedVersion, newest.Version) == true
            ? newest
            : null;
    }

    // Why a selection that looked updatable produced nothing.
    private static string DescribeNothingToUpdate(IReadOnlyList<InstalledModCardViewModel> selected) =>
        selected.Count == 0 ? Strings.Installed_NothingSelected : Strings.Installed_NoUpdatesAvailable;

    private static string DescribeSkipped(
        IReadOnlyList<InstalledModCardViewModel> selected,
        IReadOnlyList<string> unmatched,
        int addonsWithNoFit)
    {
        var parts = new List<string>();

        var noUpdate = selected.Count(c => c.UpdateAvailable != true);

        if (noUpdate > 0) parts.Add(Strings.Installed_SkippedUpToDate(noUpdate));
        if (addonsWithNoFit > 0) parts.Add(Strings.Installed_SkippedAddonNoFit(addonsWithNoFit));
        if (unmatched.Count > 0) parts.Add(Strings.Installed_SkippedNotFound(unmatched.Count));

        return parts.Count == 0
            ? string.Empty
            : Text(Strings.Installed_SkippedFormat, string.Join(Strings.Common_ListSeparator, parts));
    }
}
