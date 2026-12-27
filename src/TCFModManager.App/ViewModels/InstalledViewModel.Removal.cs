using System.IO;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class InstalledViewModel
{
    private Task Gated(InstallWork work, string? name, Func<Task> body) =>
        InstallGate.RunAsync(work, name, body, holder => StatusMessage = ModInstallWording.Waiting(holder));

    private Task<T> Gated<T>(InstallWork work, string? name, Func<Task<T>> body) =>
        InstallGate.RunAsync(work, name, body, holder => StatusMessage = ModInstallWording.Waiting(holder));

    /// <summary>Removes a mod from the install: the manifest-precise ModInstallService.UninstallAsync path
    /// for anything IsAppManaged, or RemoveHandInstalled (move the mod's whole folder into holding) otherwise. Both paths
    /// confirm first.</summary>
    [RelayCommand]
    private async Task RemoveAsync(InstalledModCardViewModel? mod)
    {
        if (mod is null) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        // OPEN-49 Q2: a mod on disk twice, once live and once disabled, is sorted out first.
        if (mod.HasDuplicateFolders)
        {
            StatusMessage = Text(Strings.Installed_RemoveTwiceFormat, mod.DisplayTitle);
            return;
        }

        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.Remove)) return;

        if (AskRemoveAddons(mod) is not { } addons) return;
        var batch = addons.Count > 0 ? RemovalBatch.For(BatchLeadOf(mod)) : null;

        StatusMessage = Strings.ProfileItems_Checking;
        IsCheckingProfiles = true;
        var leaving = addons.Count > 0
            ? [mod, .. AddonCardsOf(mod).Where(a => addons.Any(r => r.ModId == a.ModId && r.IsAddon == a.IsAddon))]
            : new List<InstalledModCardViewModel> { mod };
        var offer = await ProfileCleanOffer.ForCardsAsync(leaving, removing: true);
        IsCheckingProfiles = false;
        StatusMessage = null;
        var listPicks = ListPicksFor(leaving);

        if (mod.IsAppManaged && mod.ModId is { } modId)
        {
            var manifest = AppServices.InstallManifest.Snapshot();
            var record = manifest.Find(modId, mod.IsAddon);
            if (record is null)
            {
                StatusMessage = Text(Strings.Installed_RemoveNoRecordFormat, mod.DisplayTitle);
                return;
            }

            //
            // Counted with the mod's own entry in hand, so a mod that keeps settings somewhere
            // unconventional - or whose presets this app never installed - is counted the same way the
            // removal itself will treat them.
            //
            var options = new ModConfigOptionsStore().Effective();

            var cards = _all;
            var going = GoingWith(mod);

            var (configs, leftovers, leftoverConfigs) = await Task.Run(() =>
            {
                var own = ModConfigFiles.InRecord(record, options)
                    .Concat(ModConfigFiles.UserDataOnDisk(installPath, record, options, manifest.Mods))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var left = LeftoversOf(cards, going, record, addons, installPath);
                return (own, left, ModInstallService.FindLegacyConfigs(installPath, left.Select(l => l.FullPath)));
            });

            //
            // A record made before v1.19.0 doesn't say which install it came from (D17). When the app
            // doesn't sit inside this install either, nothing proves it belongs here - so the install
            // is named before anything happens.
            //
            var detail = new List<string> { leftovers.Count > 0 ? Strings.Installed_RemoveAppKeepsFolder : Strings.Installed_RemoveAppKeeps };
            if (record.InstallPath is null && !InstallStamp.AppIsInside(installPath))
                detail.Add(Text(Strings.Installed_RemoveNoInstallStampFormat, installPath));

            if (ConfirmRemoval(
                    mod,
                    Text(Strings.Installed_RemoveAppLeadFormat, mod.DisplayTitle),
                    LeftoverSections(mod, leftovers),
                    detail,
                    configs.Count + leftoverConfigs.Count,
                    offer,
                    listPicks) is not { } configAction)
            {
                return;
            }

            if (leftovers.Count > 0) batch ??= RemovalBatch.For(record.Name);

            IsBusy = true;
            try
            {
                await Gated(InstallWork.Remove, mod.DisplayTitle, async () =>
                {
                    var removedAddons = await RemoveAddonsAsync(addons, installPath, batch);
                    var result = await AppServices.ModInstall.UninstallAsync(installPath, record, configAction, batch: batch);
                    var (leftoverKept, taken) = await ForegroundTask.Run(() => RemoveLeftovers(record.Name, leftovers, installPath, configAction, batch));
                    var shown = taken.Count == 0
                        ? result
                        : result with { FoldersLeft = [.. result.FoldersLeft.Where(f => !taken.Contains(f.Folder, StringComparer.OrdinalIgnoreCase))] };
                    StatusMessage = WithRemovedAddons(
                        DescribeRemoval(mod.DisplayTitle, result.FailedFiles.Count, result.ConfigsKept + leftoverKept.Count,
                            result.ConfigsFolder ?? leftoverKept.Folder, shown),
                        removedAddons);
                    if (await offer.CleanAsync() is { } cleaned) StatusMessage = Sentences(StatusMessage, cleaned);
                    if (TakeOffLists(leaving, listPicks) is { } listsTaken) StatusMessage = Sentences(StatusMessage, listsTaken);
                    ModRemoved?.Invoke(this, EventArgs.Empty);
                });
            }
            catch (ModInstallException ex)
            {
                // SPT or its server is running - the message names what to close.
                StatusMessage = ModInstallProblems.Describe(ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Remove", $"{mod.Name}: {ex.Message}");
                StatusMessage = Text(Strings.Installed_RemoveFailedFormat, mod.DisplayTitle, ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }
        else
        {
            var paths = HandRemovalPaths(mod, installPath);
            if (paths.Count == 0)
            {
                StatusMessage = Text(Strings.Installed_RemoveNoFolderFormat, mod.DisplayTitle);
                return;
            }

            //
            // Every folder is checked before the user is asked and before anything moves, so a mod
            // with one acceptable folder and one refused one is left whole rather than half removed.
            //
            foreach (var path in paths)
            {
                if (InstallPathGuard.CheckRemovableFolder(installPath, path) is { } refusal)
                {
                    StatusMessage = ModInstallProblems.RemovalRefused(path, refusal);
                    return;
                }
            }

            var configs = await Task.Run(() => ModInstallService.FindLegacyConfigs(installPath, paths));
            if (ConfirmRemoval(
                    mod,
                    Text(Strings.Installed_RemoveHandLeadFormat, mod.DisplayTitle),
                    [new(null, [.. HandRemovalShown(mod, paths)])],
                    [],
                    configs.Count,
                    offer,
                    listPicks) is not { } configAction)
            {
                return;
            }

            IsBusy = true;
            try
            {
                await Gated(InstallWork.Remove, mod.DisplayTitle, async () =>
                {
                    // Checked before the configs move, so SPT running can't leave them moved out of a mod
                    // whose folder then stays put.
                    ModInstallService.EnsureInstallNotInUse(ModInstallAction.Remove, installPath);

                    var removedAddons = await RemoveAddonsAsync(addons, installPath, batch);

                    var (kept, held) = await ForegroundTask.Run(() =>
                    {
                        var configsKept = configAction == ConfigAction.Keep && configs.Count > 0
                            ? ModInstallService.KeepLegacyConfigs(installPath, configs, mod.Name)
                            : new KeptConfigs(0, null);

                        var folder = RemoveByHand(mod, paths, installPath, configsKept.Folder, batch);

                        // A manually-confirmed version record would otherwise dangle, pointing at a mod
                        // that's no longer on disk.
                        if (mod.IsManualOverride && mod.ModId is { } overriddenModId)
                            AppServices.InstallManifest.ClearManualVersion(overriddenModId, mod.IsAddon);

                        return (configsKept, folder);
                    });

                    StatusMessage = WithRemovedAddons(
                        DescribeRemoval(mod.DisplayTitle, failedFiles: 0, kept.Count, kept.Folder, held: held is not null), removedAddons);
                    if (await offer.CleanAsync() is { } cleaned) StatusMessage = Sentences(StatusMessage, cleaned);
                    if (TakeOffLists(leaving, listPicks) is { } listsTaken) StatusMessage = Sentences(StatusMessage, listsTaken);
                    ModRemoved?.Invoke(this, EventArgs.Empty);
                });
            }
            catch (ModInstallException ex)
            {
                StatusMessage = ModInstallProblems.Describe(ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusMessage = Text(Strings.Installed_RemoveFailedFormat, mod.DisplayTitle, ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        var shown = StatusMessage;
        await ScanAsync();
        StatusMessage = shown;
    }

    private static AskPicks? ListPicksFor(IEnumerable<InstalledModCardViewModel> leaving)
    {
        var candidates = leaving.Select(ModListCandidates.From).ToList();

        var picks = AppServices.ModLists.Load().Lists
            .Where(l => l is { IsEditable: true, IsSnapshot: false }
                && candidates.Any(c => ModListMembership.EntriesNaming(l, c).Count > 0))
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(l => new AskPick { Text = l.Name, Tag = l.Id })
            .ToList();

        return picks.Count == 0 ? null : new AskPicks(Strings.Installed_RemoveFromListsHeading, Strings.Installed_RemoveFromListsExplain, picks);
    }

    private static string? TakeOffLists(IEnumerable<InstalledModCardViewModel> removed, AskPicks? picks)
    {
        if (picks is null) return null;

        var candidates = removed.Select(ModListCandidates.From).ToList();
        var taken = new List<string>();

        foreach (var pick in picks.Items.Where(p => p.IsChecked))
        {
            if (pick.Tag is not Guid id || AppServices.ModLists.Find(id) is not { IsEditable: true } list) continue;

            var going = candidates.SelectMany(c => ModListMembership.EntriesNaming(list, c)).ToHashSet();
            if (going.Count == 0) continue;

            AppServices.ModLists.ReplaceEntries(list.Id, list.Entries.Where(e => !going.Contains(e)));
            taken.Add(list.Name);
        }

        return taken.Count == 0 ? null : Text(Strings.Installed_TakenOffListsFormat, TextLists.Join(taken));
    }

    internal async Task<bool> RemoveAddonAsync(int addonId)
    {
        if (_all.FirstOrDefault(c => c is { IsAddon: true } && c.ModId == addonId) is not { } card) return false;

        await RemoveAsync(card);
        return true;
    }

    //
    // Removes every ticked mod after ONE question - the same reasoning as Update selected: a
    // question per mod over a long selection trains people to stop reading. Their config files are
    // always kept (LegacyConfigs), the safe half of the single removal's choice, and every removal can
    // be undone from the holding folder as usual. Mods sp-mod marks as changing the profile are named
    // in the question (OPEN-12 F17). A mod on disk twice, once live and once disabled, is left out
    // and named (OPEN-49 Q2).
    //
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task RemoveSelectedAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        var selected = SelectedCards();
        var targets = selected.Where(m => !m.HasDuplicateFolders).ToList();
        var leftTwice = selected.Where(m => m.HasDuplicateFolders).Select(m => m.DisplayTitle).ToList();

        if (targets.Count == 0)
        {
            StatusMessage = Text(Strings.Installed_RemoveSelectedAllTwiceFormat, TextLists.Join(leftTwice));
            return;
        }

        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.Remove)) return;

        var unselectedAddons = targets
            .SelectMany(AddonCardsOf)
            .Where(a => !a.HasDuplicateFolders && !selected.Contains(a))
            .Distinct()
            .ToList();

        var records = AppServices.InstallManifest.Snapshot();
        var cardless = targets
            .Select(t => (Parent: t, Records: CardlessAddonRecordsOf(t, records)))
            .Where(p => p.Records.Count > 0)
            .ToDictionary(p => p.Parent, p => p.Records);

        if (unselectedAddons.Count > 0 || cardless.Count > 0)
        {
            var answer = AskWindow.Show(new AskRequest
            {
                Title = Strings.Installed_RemoveSelectedAddonsTitle,
                Lead = Strings.Installed_RemoveSelectedAddonsLead,
                Sections = [new(null, [.. unselectedAddons.Select(a => a.DisplayTitle), .. CardlessNames(cardless)])],
                First = Strings.Installed_RemoveAddonsToo,
                Second = Strings.Installed_RemoveSelectedOnly,
            });

            if (answer == AskChoice.Cancel)
            {
                StatusMessage = Strings.Installed_RemoveSelectedCancelled;
                return;
            }

            if (answer == AskChoice.First) targets.AddRange(unselectedAddons);
            else cardless.Clear();
        }

        var leftovers = await SelectedLeftoversAsync(targets, cardless, records, installPath);
        var batched = cardless.Keys.Concat(leftovers.Keys).ToHashSet();

        StatusMessage = Strings.ProfileItems_Checking;
        IsCheckingProfiles = true;
        var offer = await ProfileCleanOffer.ForCardsAsync(targets, removing: true);
        var losses = offer.Losses;
        IsCheckingProfiles = false;
        StatusMessage = null;

        var holding = losses.Select(l => l.ModName).ToHashSet(StringComparer.Ordinal);
        var profileMods = targets.Where(t => !holding.Contains(t.DisplayTitle) && ChangesProfile(t)).Select(t => t.DisplayTitle).ToList();

        var sections = new List<AskSection> { new(null, [.. targets.Select(t => t.DisplayTitle), .. CardlessNames(cardless)]) };
        if (leftovers.Count > 0)
        {
            sections.Add(new(Strings.Installed_RemoveSelectedLeftoversHeading,
            [
                .. leftovers.Select(p => Text(Strings.Installed_RemoveSelectedLeftoverLineFormat,
                    p.Key.DisplayTitle,
                    string.Join(Strings.Common_ListSeparator, p.Value.Folders.SelectMany(l => LeftoverLines(l, p.Value.Folders.Count > 1))))),
            ]));
        }
        sections.AddRange(offer.Sections);
        if (profileMods.Count > 0) sections.Add(new(Strings.Installed_RemoveSelectedProfileHeading, profileMods));
        if (leftTwice.Count > 0) sections.Add(new(Strings.Installed_RemoveSelectedTwiceHeading, leftTwice));

        var listPicks = ListPicksFor(targets);

        var detail = new List<string>();
        if (profileMods.Count > 0 || losses.Count > 0) detail.Add(Strings.Installed_ProfileUndoMany);
        detail.AddRange(offer.Notes);
        detail.Add(HeldSentence());

        var confirmed = AskWindow.Show(new AskRequest
        {
            Title = Strings.Installed_RemoveSelectedTitle,
            Warning = offer.Warning ?? (profileMods.Count > 0 ? Strings.Installed_RemoveSelectedProfileWarning : null),
            Lead = Strings.Installed_RemoveSelectedLead,
            Sections = sections,
            Picks = offer.PickList,
            MorePicks = listPicks,
            Detail = detail,
            Footnote = Text(Strings.Installed_RemoveSelectedConfigsKeptFormat, AppPaths.LegacyConfigsDirectory),
            First = Strings.Installed_Remove,
            Danger = AskChoice.First,
        }) == AskChoice.First;

        if (!confirmed)
        {
            StatusMessage = Strings.Installed_RemoveSelectedCancelled;
            return;
        }

        var removed = 0;
        var failed = new List<string>();

        IsBusy = true;
        try
        {
            await Gated(InstallWork.Remove, null, async () =>
            {
                var manifest = AppServices.InstallManifest.Snapshot();

                foreach (var (mod, batch) in RemovalOrder(targets, batched))
                {
                    try
                    {
                        foreach (var addon in cardless.GetValueOrDefault(mod) ?? [])
                        {
                            var result = await AppServices.ModInstall.UninstallAsync(installPath, addon, ConfigAction.Keep, batch: batch);
                            if (result.FailedFiles.Count == 0) removed++;
                            else failed.Add(addon.Name);
                        }

                        if (await RemoveOneQuietlyAsync(mod, installPath, manifest, batch))
                        {
                            removed++;
                            if (leftovers.TryGetValue(mod, out var left))
                                await ForegroundTask.Run(() => RemoveLeftovers(left.RecordName, left.Folders, installPath, ConfigAction.Keep, batch));
                        }
                        else
                        {
                            failed.Add(mod.DisplayTitle);
                        }
                    }
                    catch (ModInstallException ex)
                    {
                        AppLog.Warn("Remove", $"{mod.Name}: {ModInstallProblems.Describe(ex)}");
                        failed.Add(mod.DisplayTitle);

                        // SPT started part way through: nothing after this would go either.
                        if (ex.Reason == ModInstallFailure.InstallInUse)
                        {
                            failed.AddRange(RemovalOrder(targets, batched).Select(o => o.Card).SkipWhile(t => t != mod).Skip(1).Select(t => t.DisplayTitle));
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        AppLog.Warn("Remove", $"{mod.Name}: {ex.Message}");
                        failed.Add(mod.DisplayTitle);
                    }
                }
            });
        }
        finally
        {
            IsBusy = false;
        }

        var cleaned = removed > 0 ? await offer.CleanAsync() : null;
        var listsTaken = TakeOffLists(targets.Where(t => !failed.Contains(t.DisplayTitle)), listPicks);
        if (removed > 0) ModRemoved?.Invoke(this, EventArgs.Empty);

        await ScanAsync();

        var message = Text(Strings.Installed_RemovedSelectedFormat, removed, targets.Count + cardless.Values.Sum(r => r.Count));
        if (failed.Count > 0) message = Sentences(message, Text(Strings.Installed_RemoveSelectedFailedFormat, TextLists.Join(failed)));
        if (cleaned is not null) message = Sentences(message, cleaned);
        if (listsTaken is not null) message = Sentences(message, listsTaken);
        StatusMessage = message;
    }

    //
    // One mod of a Remove selected, with no question of its own: the app-managed path through its
    // record, or a hand-installed mod's folders moved whole into the holding folder - configs kept
    // either way. False when there was nothing it could act on (no record, no folder, a refused
    // folder); throws what the single removal would have shown.
    //
    private async Task<bool> RemoveOneQuietlyAsync(
        InstalledModCardViewModel mod, string installPath, ModInstallManifest manifest, RemovalBatch? batch = null)
    {
        if (mod.IsAppManaged && mod.ModId is { } modId)
        {
            if (manifest.Find(modId, mod.IsAddon) is not { } record)
            {
                AppLog.Warn("Remove", $"{mod.Name}: no install record");
                return false;
            }

            var result = await AppServices.ModInstall.UninstallAsync(installPath, record, ConfigAction.Keep, batch: batch);
            return result.FailedFiles.Count == 0;
        }

        var paths = HandRemovalPaths(mod, installPath);
        if (paths.Count == 0) return false;

        foreach (var path in paths)
        {
            if (InstallPathGuard.CheckRemovableFolder(installPath, path) is { } refusal)
            {
                AppLog.Warn("Remove", $"{mod.Name}: {path} refused ({refusal})");
                return false;
            }
        }

        return await ForegroundTask.Run(() =>
        {
            ModInstallService.EnsureInstallNotInUse(ModInstallAction.Remove, installPath);

            var configs = ModInstallService.FindLegacyConfigs(installPath, paths);
            var kept = configs.Count > 0
                ? ModInstallService.KeepLegacyConfigs(installPath, configs, mod.Name)
                : new KeptConfigs(0, null);

            RemoveByHand(mod, paths, installPath, kept.Folder, batch);

            if (mod.IsManualOverride && mod.ModId is { } overriddenModId)
                AppServices.InstallManifest.ClearManualVersion(overriddenModId, mod.IsAddon);

            return true;
        });
    }

    //
    // The order a Remove selected goes in (OPEN-31 R2): each mod after its own addons, all in one
    // batch so one Undo puts them back together; anything else alone, in the order given.
    //
    private static List<(InstalledModCardViewModel Card, RemovalBatch? Batch)> RemovalOrder(
        IReadOnlyList<InstalledModCardViewModel> targets, IReadOnlySet<InstalledModCardViewModel> batched)
    {
        var order = new List<(InstalledModCardViewModel, RemovalBatch?)>();
        var placed = new HashSet<InstalledModCardViewModel>();

        foreach (var parent in targets.Where(t => t is { IsAddon: false, ModId: not null }))
        {
            var addons = targets.Where(t => t.IsAddon && t.ParentModId == parent.ModId && !placed.Contains(t)).ToList();
            if (addons.Count == 0 && !batched.Contains(parent)) continue;

            var batch = RemovalBatch.For(BatchLeadOf(parent));
            foreach (var addon in addons) order.Add((addon, batch));
            order.Add((parent, batch));

            placed.UnionWith(addons);
            placed.Add(parent);
        }

        order.AddRange(targets.Where(t => !placed.Contains(t)).Select(t => (t, (RemovalBatch?)null)));
        return order;
    }

    //
    // A hand-installed mod sharing a folder with others (OPEN-28 R6) gives up only its own files;
    // any folder of its own goes whole, as before. Kept configs travel with the first removal only.
    //
    private static string? RemoveByHand(
        InstalledModCardViewModel mod, IReadOnlyList<string> paths, string installPath, string? configsFolder,
        RemovalBatch? batch = null)
    {
        var shares = mod.Entries.Where(e => e.IsShare).ToList();
        if (shares.Count == 0)
            return AppServices.ModInstall.RemoveHandInstalled(paths, installPath, mod.Name, configsFolder, batch);

        string? held = null;

        foreach (var share in shares)
        {
            held = AppServices.ModInstall.RemoveHandInstalledShare(share, installPath, mod.Name, configsFolder, batch) ?? held;
            configsFolder = null;
        }

        var rest = paths.Where(p => !shares.Any(s => IsSamePath(s.FolderPath, p))).ToList();
        if (rest.Count > 0)
            held = AppServices.ModInstall.RemoveHandInstalled(rest, installPath, mod.Name, configsFolder, batch) ?? held;

        return held;
    }

    private static List<string> HandRemovalPaths(InstalledModCardViewModel mod, string installPath)
    {
        var paths = new List<string>();

        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && !paths.Any(p => IsSamePath(p, path))) paths.Add(path);
        }

        Add(mod.ClientFolderPath);
        Add(mod.ServerFolderPath);
        foreach (var entry in mod.Entries.Where(e => !e.IsShare)) Add(entry.FolderPath);

        foreach (var server in mod.Entries.Where(e => e.Target == InstalledModTarget.Server))
        {
            if (Path.GetDirectoryName(Path.GetDirectoryName(server.FolderPath)) is not { } user) continue;

            foreach (var guid in server.AllGuids)
            {
                var prepatch = Path.Combine(user, "patchers", guid);
                if (Directory.Exists(prepatch) && InstallPathGuard.CheckRemovableFolder(installPath, prepatch) is null) Add(prepatch);
            }
        }

        return paths;
    }

    // The addon cards whose parent is this mod's card (OPEN-31).
    private List<InstalledModCardViewModel> AddonCardsOf(InstalledModCardViewModel mod) =>
        mod is { IsAddon: false, ModId: { } id }
            ? [.. _all.Where(c => c.IsAddon && c.ParentModId == id).OrderBy(c => c.DisplayTitle, StringComparer.OrdinalIgnoreCase)]
            : [];

    //
    // OPEN-31 R2: asks whether a mod's installed addons go with it, Yes by default. Returns the
    // install records of the addons to remove (empty when there are none or the answer is No), or
    // null when the user cancelled. Disabled addons go too (OPEN-49 Q4); one on disk twice is named
    // but stays.
    //
    private List<InstalledModRecord>? AskRemoveAddons(InstalledModCardViewModel mod)
    {
        var cards = AddonCardsOf(mod);
        var live = cards.Where(c => !c.HasDuplicateFolders).ToList();
        var manifest = AppServices.InstallManifest.Snapshot();
        var uncarded = CardlessAddonRecordsOf(mod, manifest);
        if (live.Count == 0 && uncarded.Count == 0) return [];

        var twice = cards.Where(c => c.HasDuplicateFolders).ToList();

        var sections = new List<AskSection> { new(null, [.. Names(live), .. uncarded.Select(r => r.Name)]) };
        if (twice.Count > 0) sections.Add(new(Strings.Installed_RemoveAddonsTwiceHeading, Names(twice)));

        var answer = AskWindow.Show(new AskRequest
        {
            Title = Text(Strings.Installed_RemoveTitleFormat, mod.DisplayTitle),
            Lead = Text(Strings.Installed_RemoveAddonsLeadFormat, mod.DisplayTitle),
            Sections = sections,
            First = Strings.Installed_RemoveAddonsToo,
            Second = Strings.Installed_RemoveModOnly,
        });

        if (answer == AskChoice.Cancel) return null;
        if (answer == AskChoice.Second) return [];

        return
        [
            .. live
                .Select(c => c.ModId is { } id ? manifest.Find(id, isAddon: true) : null)
                .OfType<InstalledModRecord>()
                .Where(r => r.IsAppManaged),
            .. uncarded,
        ];

        static List<string> Names(IEnumerable<InstalledModCardViewModel> cards) => [.. cards.Select(c => c.DisplayTitle)];
    }

    private static IEnumerable<string> CardlessNames(Dictionary<InstalledModCardViewModel, List<InstalledModRecord>> cardless) =>
        cardless.Values.SelectMany(r => r).Select(r => r.Name);

    private List<InstalledModRecord> CardlessAddonRecordsOf(InstalledModCardViewModel mod, ModInstallManifest manifest)
    {
        if (mod is not { IsAddon: false, ModId: { } parentId }) return [];

        var carded = _all.Where(c => c is { IsAddon: true, ModId: not null }).Select(c => c.ModId!.Value).ToHashSet();

        return
        [
            .. manifest.Mods
                .Where(r => r is { IsAddon: true, IsAppManaged: true }
                    && !carded.Contains(r.ModId)
                    && AppServices.Addons.ById(r.ModId)?.ModId == parentId)
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    // Removes a mod's addons ahead of the mod itself, in the same batch. Returns the names removed.
    private static async Task<List<string>> RemoveAddonsAsync(
        IReadOnlyList<InstalledModRecord> addons, string installPath, RemovalBatch? batch)
    {
        var removed = new List<string>();

        foreach (var addon in addons)
        {
            await AppServices.ModInstall.UninstallAsync(installPath, addon, ConfigAction.Keep, batch: batch);
            removed.Add(addon.Name);
        }

        return removed;
    }

    private static string WithRemovedAddons(string status, IReadOnlyList<string> removed) =>
        removed.Count == 0
            ? status
            : Sentences(status, Text(Strings.Installed_RemovedAddonsFormat, string.Join(Strings.Common_ListSeparator, removed)));

    // What a hand removal will take, as the confirmation lists it: a shared folder's own files rather
    // than the folder they sit in.
    private static IEnumerable<string> HandRemovalShown(InstalledModCardViewModel mod, IEnumerable<string> paths)
    {
        var shares = mod.Entries.Where(e => e.IsShare).ToList();

        return shares
            .SelectMany(s => s.OwnedFiles!.Select(f => Path.Combine(s.FolderPath, f.Replace('/', Path.DirectorySeparatorChar))))
            .Concat(paths.Where(p => !shares.Any(s => IsSamePath(s.FolderPath, p))));
    }

    private static string BatchLeadOf(InstalledModCardViewModel mod) =>
        mod is { IsAppManaged: true, ModId: { } id } && AppServices.InstallManifest.Snapshot().Find(id, mod.IsAddon) is { } record
            ? record.Name
            : mod.Name;

    private HashSet<InstalledModCardViewModel> GoingWith(InstalledModCardViewModel mod) => [.. AddonCardsOf(mod), mod];

    private static List<LeftoverFolder> LeftoversOf(
        IReadOnlyList<InstalledModCardViewModel> cards, IReadOnlySet<InstalledModCardViewModel> going,
        InstalledModRecord record, IReadOnlyList<InstalledModRecord> addons, string installPath) =>
    [
        .. AppServices.ModInstall.LeftoversOf(installPath, record, addons)
            .Where(l => !cards.Any(c => !going.Contains(c) && c.Entries.Any(e => IsSamePath(e.FolderPath, l.FullPath)))),
    ];

    private async Task<Dictionary<InstalledModCardViewModel, (string RecordName, List<LeftoverFolder> Folders)>> SelectedLeftoversAsync(
        IReadOnlyList<InstalledModCardViewModel> targets,
        Dictionary<InstalledModCardViewModel, List<InstalledModRecord>> cardless,
        ModInstallManifest manifest,
        string installPath)
    {
        var addonsGoing = targets
            .Where(t => t is { IsAddon: true, ModId: not null })
            .Select(t => manifest.Find(t.ModId!.Value, isAddon: true))
            .OfType<InstalledModRecord>()
            .Concat(cardless.Values.SelectMany(r => r))
            .ToList();

        var cards = _all;
        var managed = targets
            .Where(t => t is { IsAppManaged: true, ModId: not null })
            .Select(t => (Card: t, Going: GoingWith(t)))
            .ToList();

        return await Task.Run(() =>
        {
            var found = new Dictionary<InstalledModCardViewModel, (string, List<LeftoverFolder>)>();

            foreach (var (card, going) in managed)
            {
                if (manifest.Find(card.ModId!.Value, card.IsAddon) is not { } record) continue;

                var folders = LeftoversOf(cards, going, record, addonsGoing, installPath);
                if (folders.Count > 0) found[card] = (record.Name, folders);
            }

            return found;
        });
    }

    private static IReadOnlyList<AskSection> LeftoverSections(InstalledModCardViewModel mod, IReadOnlyList<LeftoverFolder> leftovers) =>
        leftovers.Count == 0
            ? []
            : [new(Text(Strings.Installed_RemoveLeftoversHeadingFormat, mod.DisplayTitle), [.. leftovers.SelectMany(l => LeftoverLines(l, leftovers.Count > 1))])];

    private static IEnumerable<string> LeftoverLines(LeftoverFolder leftover, bool named)
    {
        var prefix = named ? Path.GetFileName(leftover.Folder) + "\\" : "";

        return leftover.Files
            .GroupBy(f => f.Split('/')[0], StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.First().Contains('/') ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().Contains('/')
                ? prefix + Strings.Installed_RemoveLeftoverFolder(g.Count(), g.Key, g.Count())
                : prefix + g.Key);
    }

    private static (KeptConfigs Kept, List<string> Taken) RemoveLeftovers(
        string modName, IReadOnlyList<LeftoverFolder> leftovers, string installPath, ConfigAction configAction, RemovalBatch? batch)
    {
        var none = (new KeptConfigs(0, null), new List<string>());
        if (leftovers.Count == 0) return none;

        var owned = AppServices.InstallManifest.Snapshot().Mods.SelectMany(m => m.Files).ToList();
        var still = leftovers
            .Where(l => Directory.Exists(l.FullPath)
                && InstallPathGuard.CheckModFolder(installPath, l.FullPath) is null
                && !owned.Any(f => f.StartsWith(DisabledModPaths.ToEnabledRelativePath(l.Folder) + "/", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (still.Count == 0) return none;

        var paths = still.Select(l => l.FullPath).ToList();
        var configs = configAction == ConfigAction.Keep ? ModInstallService.FindLegacyConfigs(installPath, paths) : new List<string>();
        var kept = configs.Count > 0 ? ModInstallService.KeepLegacyConfigs(installPath, configs, modName) : new KeptConfigs(0, null);

        try
        {
            AppServices.ModInstall.RemoveHandInstalled(paths, installPath, modName, kept.Folder, batch);
            return (kept, [.. still.Select(l => l.Folder)]);
        }
        catch (Exception ex) when (ex is ModInstallException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Remove", $"{modName}: left {string.Join(", ", still.Select(l => l.Folder))}: {ex.Message}");
            return (kept, []);
        }
    }

    private static bool IsSamePath(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    //
    // OPEN-12 F17: a mod whose sp-mod page carries the profile notice ("may make permanent changes to
    // your profile, and may not be removable without starting a new profile" - traders, SVM, Skills
    // Extended) says so first in its removal question. Read from the cached catalog; an addon (no such
    // field) or a mod not in the catalog is never flagged.
    //
    private static bool ChangesProfile(InstalledModCardViewModel mod) =>
        !mod.IsAddon
        && mod.ModId is { } id
        && AppServices.ModCache.AllMods.FirstOrDefault(m => m.Id == id) is { ShowsProfileBindingNotice: true };

    /// <summary>Confirms a removal and, when the mod has config files of its own, asks what should happen to
    /// them in the same window. Returns null when the user backed out.</summary>
    private static ConfigAction? ConfirmRemoval(
        InstalledModCardViewModel mod, string lead, IReadOnlyList<AskSection> sections, IReadOnlyList<string> detail, int configCount,
        ProfileCleanOffer offer, AskPicks? listPicks)
    {
        var losses = offer.Losses;
        var profile = losses.Count > 0 || ChangesProfile(mod);
        sections = [.. sections, .. offer.Sections];
        var hasConfigs = configCount > 0;

        var lines = new List<string>();
        if (profile) lines.Add(Strings.Installed_ProfileUndoOne);
        lines.AddRange(offer.Notes);
        lines.AddRange(detail);
        if (hasConfigs) lines.Add(Strings.Installed_RemoveConfigCount(configCount, mod.DisplayTitle, configCount));
        if (mod.IsDisabled) lines.Add(Text(Strings.Installed_RemoveDisabledNoteFormat, mod.DisplayTitle));
        else if (mod.IsMixedState) lines.Add(Text(Strings.Installed_RemovePartDisabledNoteFormat, mod.DisplayTitle));
        lines.Add(HeldSentence());
        if (!mod.IsDisabled) lines.Add(Strings.Installed_RemoveDisableTip);

        var answer = AskWindow.Show(new AskRequest
        {
            Title = Text(Strings.Installed_RemoveTitleFormat, mod.DisplayTitle),
            Warning = offer.Warning ?? (profile ? Text(Strings.Installed_ProfileWarningFormat, mod.DisplayTitle) : null),
            Lead = lead,
            Sections = sections,
            Picks = offer.PickList,
            MorePicks = listPicks,
            Detail = lines,
            Footnote = hasConfigs ? Text(Strings.Installed_RemoveConfigsGoFormat, AppPaths.LegacyConfigsDirectory) : null,
            First = hasConfigs ? Strings.Installed_RemoveKeepConfigs : Strings.Installed_Remove,
            Second = hasConfigs ? Strings.Installed_RemoveEverything : null,
            Danger = hasConfigs ? AskChoice.Second : AskChoice.First,
        });

        return answer switch
        {
            AskChoice.First => ConfigAction.Keep,
            AskChoice.Second => ConfigAction.Delete,
            _ => null,
        };
    }

    //
    // What a removal did, in order of what the user most needs to know: whether it went, what it left
    // in place and why, what it put back, where configs went, and that it can be undone.
    //
    private static string DescribeRemoval(
        string modName, int failedFiles, int configsKept, string? configsFolder, UninstallResult? result = null, bool held = false)
    {
        var parts = new List<string>
        {
            failedFiles == 0
                ? Text(Strings.Installed_RemovedFormat, modName)
                : Strings.Installed_RemovedFailed(failedFiles, modName, failedFiles),
        };

        if (result is not null)
        {
            if (result.KeptChanged.Count > 0)
                parts.Add(Strings.Installed_RemovedKeptChanged(result.KeptChanged.Count, result.KeptChanged.Count));
            if (result.KeptOwned.Count > 0)
                parts.Add(Strings.Installed_RemovedKeptOwned(result.KeptOwned.Count, result.KeptOwned.Count));
            if (result.RefusedFiles is { Count: > 0 } refused)
                parts.Add(Strings.Installed_RemovedRefused(refused.Count, refused.Count));
            if (result.OriginalsRestored > 0)
                parts.Add(Strings.Installed_RemovedRestored(result.OriginalsRestored, result.OriginalsRestored));

            // A folder that had to stay for files the mod didn't install - otherwise it looks like a
            // mod still installed, with nothing saying why.
            foreach (var left in result.FoldersLeft)
                parts.Add(Strings.Installed_RemovedFolderLeft(left.Files, left.Files, left.Folder.Replace('/', '\\')));
        }

        if (configsKept > 0 && configsFolder is not null)
            parts.Add(Strings.Installed_RemovedConfigsKept(configsKept, configsKept, configsFolder));

        if (held || result?.HoldingFolder is not null)
            parts.Add(Strings.Installed_RemovedUndoHint);

        return string.Join(Strings.Common_SentenceSeparator, parts);
    }

    //
    // The sentence the removal confirmation ends with: how long removed files are kept, from the
    // Keep removed mods setting (D27).
    //
    internal static string HeldSentence() => new SettingsService().Load().RemovedModsRetention switch
    {
        RemovedModsRetention.DeleteStraightAway => Strings.Installed_RemoveNoUndo,
        RemovedModsRetention.UntilCleared => Strings.Installed_RemoveUndoUntilCleared,
        var days => Text(Strings.Installed_RemoveUndoForFormat, OptionsViewModel.RetentionLabel(days)),
    };
}
