using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.ViewModels;

// 
// Resolves the dependency tree of every installed mod that has one, and reports each dependency's
// status against what's actually on disk.
// 
public partial class DependenciesViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) =>
        LocalizationService.Text(format, values);

    private readonly SpModApiClient _spModApi;

    // How many identifier:version pairs go in one request. The endpoint takes many at once,
    // which is what keeps this to a couple of calls instead of one per installed mod.
    private const int BatchSize = 25;

    public DependenciesViewModel() : this(AppServices.SpModApi)
    {
    }

    public DependenciesViewModel(SpModApiClient spModApi)
    {
        _spModApi = spModApi;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _hasLoaded;

    public ObservableCollection<DependencyTreeViewModel> Trees { get; } = [];

    //
    // OPEN-12 F12 (R18): pick a newer SPT release and see which installed mods would come with you -
    // worked out from the catalog alone, nothing changed and nothing fetched but the release list.
    // The cards are the ones the last refresh scanned.
    //
    private List<InstalledModCardViewModel> _upgradeCards = [];

    public ObservableCollection<SptRelease> UpgradeTargets { get; } = [];

    [ObservableProperty]
    private SptRelease? _selectedUpgradeTarget;

    public ObservableCollection<SptUpgradeRowViewModel> UpgradeRows { get; } = [];

    [ObservableProperty]
    private string? _upgradeSummary;

    public bool HasUpgradeTargets => UpgradeTargets.Count > 0;

    partial void OnSelectedUpgradeTargetChanged(SptRelease? value) => BuildUpgradeReport();

    private async Task PrepareUpgradeCheckAsync(List<InstalledModCardViewModel> cards)
    {
        _upgradeCards = cards;

        try
        {
            await AppServices.SptCatalog.EnsureLoadedAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SpModApiException)
        {
            AppLog.Warn("Upgrade", $"couldn't load the SPT releases: {ex.Message}");
        }

        var previous = SelectedUpgradeTarget;
        UpgradeTargets.Clear();
        foreach (var release in SptReleases.NewerThan(AppServices.SptCatalog.Releases, AppServices.SptEnvironment.InstalledVersion))
            UpgradeTargets.Add(release);
        OnPropertyChanged(nameof(HasUpgradeTargets));

        var pick = UpgradeTargets.FirstOrDefault(r => previous is { } p && r.Label == p.Label);
        if (pick.Label is null && UpgradeTargets.Count > 0) pick = UpgradeTargets[0];

        if (UpgradeTargets.Count == 0)
        {
            SelectedUpgradeTarget = null;
            UpgradeRows.Clear();
            UpgradeSummary = AppServices.SptCatalog.Releases.Count == 0 ? Strings.Upgrade_Offline : Strings.Upgrade_NoNewer;
        }
        else if (SelectedUpgradeTarget is { } current && current.Label == pick.Label)
        {
            BuildUpgradeReport();
        }
        else
        {
            SelectedUpgradeTarget = pick;
        }
    }

    // The rows carry text of their own, so a language change rebuilds them.
    protected internal override void RefreshText()
    {
        base.RefreshText();
        BuildUpgradeReport();
    }

    private void BuildUpgradeReport()
    {
        UpgradeRows.Clear();
        if (SelectedUpgradeTarget is not { } target) return;

        // Addons go with their mod, so only mods are listed.
        var inputs = _upgradeCards
            .Where(c => !c.IsAddon)
            .Select(c => new SptUpgradeInput(c.DisplayTitle, c.ModId, c.InstalledVersion));

        var rows = SptUpgradeReport.Build(inputs, AppServices.ModCache.AllMods, target.Label);
        foreach (var row in rows) UpgradeRows.Add(new SptUpgradeRowViewModel(row));

        int Count(SptUpgradeStanding s) => rows.Count(r => r.Standing == s);
        UpgradeSummary = LocalizationService.Text(Strings.Upgrade_SummaryFormat,
            Count(SptUpgradeStanding.Ready), Count(SptUpgradeStanding.UpdateNeeded),
            Count(SptUpgradeStanding.NotYet), Count(SptUpgradeStanding.Unknown));
    }

    //
    // What clashes at load time (OPEN-11) - worked out from the install alone, with no network, so it
    // shows even when the dependency lookup can't run. Rechecked each time the page opens.
    //
    public ObservableCollection<ConflictItemViewModel> Conflicts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoConflicts))]
    private bool _conflictsChecked;

    public bool ShowNoConflicts => ConflictsChecked && Conflicts.Count == 0;

    //
    // Scans the install and lists its conflicts. Uses whatever catalog is already loaded for the
    // mods' names and doesn't wait for one - a hand-installed mod is still named by its folder.
    //
    [RelayCommand]
    private async Task RefreshConflictsAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return;

        try
        {
            var (cards, conflicts) = await ModConflicts.ScanAsync(installPath);
            var items = conflicts
                .Select(c => ConflictItemViewModel.From(c, cards, installPath))
                .OrderBy(c => c.Title, StringComparer.CurrentCulture)
                .ToList();
            ConflictItemViewModel.PlanKeeps(items, AppServices.InstallManifest.Snapshot());

            Conflicts.Clear();
            foreach (var item in items) Conflicts.Add(item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Conflicts", $"couldn't check for conflicts: {ex.Message}");
            Conflicts.Clear();
        }

        ConflictsChecked = true;
        OnPropertyChanged(nameof(ShowNoConflicts));
    }

    //
    // Keep this one (OPEN-11 D6): keeps the chosen copy and removes every other mod holding the same
    // plugin or server mod - through the normal Remove, so each goes into the install's holding folder
    // and Undo on the Installed page can put it back. A mod this app installed is removed by its
    // record; one installed by hand has just the clashing folder moved.
    //
    [RelayCommand]
    private async Task KeepConflictCopyAsync(ConflictMemberRow? keep)
    {
        if (keep is not { CanKeep: true }) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return;

        var others = keep.Removals;
        if (others.Count == 0) return;

        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.Remove)) return;

        var lines = others.SelectMany(o =>
            (o.Card.IsAppManaged ? o.Card.Entries : o.Entries).Select(e =>
                Text(Strings.Conflicts_KeepItemFormat, o.Card.DisplayTitle, Path.GetRelativePath(installPath, e.FolderPath))));

        var answer = AskWindow.Show(new AskRequest
        {
            Title = Text(Strings.Conflicts_KeepOneTitleFormat, keep.ModName),
            Lead = Text(Strings.Conflicts_KeepLeadFormat, keep.Location),
            Sections = [new(Strings.Conflicts_KeepRemovedHeading, [.. lines])],
            Detail = [InstalledViewModel.HeldSentence()],
            First = Strings.Conflicts_KeepButton,
            Default = AskChoice.Cancel,
        });
        if (answer != AskChoice.First) return;

        IsBusy = true;
        var removed = new List<string>();
        try
        {
            foreach (var (card, entries) in others)
            {
                try
                {
                    await InstallGate.RunAsync(InstallWork.Remove, card.DisplayTitle, async () =>
                    {
                        if (card is { IsAppManaged: true, ModId: { } id } && AppServices.InstallManifest.Snapshot().Find(id, card.IsAddon) is { } record)
                        {
                            await AppServices.ModInstall.UninstallAsync(installPath, record, ConfigAction.Keep);
                        }
                        else
                        {
                            var paths = entries.Select(e => e.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                            await ForegroundTask.Run(() => AppServices.ModInstall.RemoveHandInstalled(paths, installPath, card.DisplayTitle));
                        }
                    }, holder => StatusMessage = ModInstallWording.Waiting(holder));

                    removed.Add(card.DisplayTitle);
                    AppLog.Info("Conflicts", $"kept {keep.ModName} ({keep.Location}); removed {card.DisplayTitle}");
                }
                catch (ModInstallException ex)
                {
                    StatusMessage = Text(Strings.Conflicts_KeepFailedFormat, card.DisplayTitle, ModInstallProblems.Describe(ex));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    StatusMessage = Text(Strings.Conflicts_KeepFailedFormat, card.DisplayTitle, ex.Message);
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        if (removed.Count > 0)
            StatusMessage = Text(Strings.Conflicts_KeptFormat, keep.ModName, TextLists.Join(removed));

        await RefreshConflictsAsync();
    }

    [RelayCommand]
    private void OpenConflictFolder(ConflictMemberRow? row)
    {
        if (row is not null && !ModConflicts.OpenFolder(row.FullPath)) StatusMessage = Strings.Common_FolderOpenFailed;
    }

    // True when nothing installed declares a dependency - distinct from "not loaded yet".
    public bool IsEmpty => HasLoaded && Trees.Count == 0;

    [RelayCommand]
    private async Task RefreshFromSpModAsync()
    {
        if (AppServices.UpdateWatcher.ShouldReadForRescan())
        {
            IsBusy = true;
            StatusMessage = Strings.Common_CheckingSpMod;
            try
            {
                await AppServices.UpdateWatcher.RefreshForRescanAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        var sptVersion = AppServices.SptEnvironment.InstalledVersion;
        if (string.IsNullOrWhiteSpace(sptVersion))
        {
            StatusMessage = Strings.Dependencies_NoSptVersion;
            await RefreshConflictsAsync();
            return;
        }

        IsBusy = true;
        StatusMessage = Strings.Dependencies_Scanning;
        try
        {
            await AppServices.ModCache.EnsureLoadedAsync();

            // Before anything that needs the network, so conflicts show even when the lookup fails.
            await RefreshConflictsAsync();

            var catalog = AppServices.ModCache.AllMods;
            var addons = AppServices.Addons.AllAddons;
            var (scanned, installed) = await Task.Run(() =>
            {
                var found = InstalledScan.Run(installPath);
                return (found, InstalledModCardViewModel.BuildFrom(found, catalog, sptVersion, AppServices.InstallManifest.Snapshot().Mods, addons));
            });

            await PrepareUpgradeCheckAsync(installed);

            // OPEN-23 S0: sp-mod's held-back answer is the only place it gives a dependency's range,
            // so ask for it fresh rather than trusting whatever the Installed page last saw.
            var heldBack = await AppServices.HeldBack.RefreshAsync(
                installed
                    .Where(c => c is { IsAddon: false, ModId: > 0 } && !string.IsNullOrWhiteSpace(c.InstalledVersion))
                    .Select(c => (c.ModId!.Value, c.InstalledVersion!))
                    .DistinctBy(c => c.Item1)
                    .ToList(),
                sptVersion);

            BuildVersionReports(installed, sptVersion);

            // Only mods that matched the catalog can be asked about; a hand-installed mod we
            // couldn't identify has no identifier to query with.
            var queryable = installed
                .Where(m => m is { IsAddon: false, ModId: not null })
                .Select(m => (Card: m, Mod: AppServices.ModCache.AllMods.FirstOrDefault(c => c.Id == m.ModId)))
                .Where(x => x.Mod is not null)
                .Select(x => (x.Card, Mod: x.Mod!, Version: ResolveQueryVersion(x.Card, x.Mod!)))
                .Where(x => !string.IsNullOrWhiteSpace(x.Version))
                .ToList();

            if (queryable.Count == 0)
            {
                Trees.Clear();
                HasLoaded = true;
                OnPropertyChanged(nameof(IsEmpty));
                StatusMessage = Strings.Dependencies_NoneMatched;
                return;
            }

            StatusMessage = Strings.Dependencies_Resolving(queryable.Count);

            // Mods only: an addon's id comes from a separate sequence, and would take a dependency's
            // place whenever the two numbers happened to match.
            var installedByModId = installed
                .Where(m => m is { IsAddon: false, ModId: not null })
                .GroupBy(m => m.ModId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var trees = new List<DependencyTreeViewModel>();

            foreach (var batch in Chunk(queryable, BatchSize))
            {
                var pairs = string.Join(",", batch.Select(x => $"{Identifier(x.Mod)}:{x.Version}"));
                AppLog.Debug("Dependencies", $"resolving against SPT {sptVersion}: {pairs}");

                var resolved = await _spModApi.GetModDependenciesAsync(pairs, sptVersion!);

                foreach (var missing in batch.Where(x => !resolved.ContainsKey($"{Identifier(x.Mod)}:{x.Version}")))
                {
                    AppLog.Warn("Dependencies",
                        $"no tree returned for {Identifier(missing.Mod)}:{missing.Version} ({missing.Card.DisplayTitle})");
                }

                foreach (var (card, mod, version) in batch)
                {
                    var key = $"{Identifier(mod)}:{version}";
                    if (!resolved.TryGetValue(key, out var nodes) || nodes.Count == 0) continue;

                    var tree = new DependencyTreeViewModel
                    {
                        ModName = card.DisplayTitle,
                        ModVersion = version!,
                        Mod = mod,
                    };

                    foreach (var row in Flatten(nodes, 0, installedByModId, card, mod.Id, sptVersion)) tree.Rows.Add(row);

                    tree.Refresh();
                    trees.Add(tree);
                }
            }

            Trees.Clear();
            // Mods needing attention first, so the page opens on the problems.
            foreach (var tree in trees
                         .OrderByDescending(t => t.NeedsAttention)
                         .ThenBy(t => t.ModName, StringComparer.OrdinalIgnoreCase))
            {
                Trees.Add(tree);
            }

            HasLoaded = true;
            OnPropertyChanged(nameof(IsEmpty));

            var attention = Trees.Count(t => t.NeedsAttention);
            AppLog.Info("Dependencies",
                $"queried {queryable.Count} mod(s); {Trees.Count} have dependencies, {attention} need attention");
            StatusMessage = Trees.Count == 0
                ? Strings.Dependencies_NoneDeclared
                : attention == 0
                    ? Strings.Dependencies_AllSatisfied(Trees.Count)
                    : Strings.Dependencies_Attention(Trees.Count, Trees.Count, attention);
            if (heldBack.Failed)
                StatusMessage = string.Join(Strings.Common_SentenceSeparator, StatusMessage, ApiProblems.AndPaused(Strings.Dependencies_VersionsUnchecked));
        }
        catch (SpModApiRateLimitedException ex)
        {
            StatusMessage = ApiProblems.Describe(ex);
        }
        catch (SpModApiException ex)
        {
            StatusMessage = ApiProblems.Describe(ex);
        }
        catch (HttpRequestException ex)
        {
            StatusMessage = ApiProblems.Describe(ex);
        }
        catch (Exception ex)
        {
            AppLog.Error("Dependencies", "Resolve failed", ex);
            StatusMessage = Text(Strings.Dependencies_UnexpectedFormat, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- OPEN-23 S2: version conflicts across the whole install -------------------------------

    public ObservableCollection<VersionReportViewModel> VersionReports { get; } = [];

    public bool HasVersionReports => VersionReports.Count > 0;

    // R4: a server mod whose dependency is missing or the wrong version makes SPT load no server
    // mods at all. Null when nothing does.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallWideBanner))]
    private string? _installWideBanner;

    public bool HasInstallWideBanner => InstallWideBanner is not null;

    private void BuildVersionReports(IReadOnlyList<InstalledModCardViewModel> installed, string? sptVersion)
    {
        var result = DependencyVersions.Solve(installed, sptVersion);
        var catalog = AppServices.ModCache.AllMods;

        VersionReports.Clear();
        foreach (var report in result.Reports.Where(r => r.HasFileProblem || r.HasSpModWarning))
        {
            var dependencyCard = report.Dependency is null ? null : result.CardOf(report.Dependency);
            var catalogMod = report.Dependency?.ModId is { } id ? catalog.FirstOrDefault(m => m.Id == id) : null;
            var dependencyVersion = dependencyCard is { IsDisabled: false } ? dependencyCard.InstalledVersion : null;

            VersionReports.Add(new VersionReportViewModel
            {
                Report = report,
                DependencyName = report.Dependency?.Name ?? report.Identifier,
                InstalledVersion = dependencyVersion,
                CatalogMod = catalogMod,
                Rows = report.Requirements
                    .OrderBy(r => r.Standing == RequirementStanding.Met)
                    .ThenBy(r => r.Dependent.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(r =>
                    {
                        var dependentCard = result.CardOf(r.Dependent);
                        return new VersionRequirementRow
                        {
                            Requirement = r,
                            DependentName = r.Dependent.Name,
                            DependentVersion = dependentCard.InstalledVersion,
                            DependencyVersions = catalogMod?.Versions,
                            DependencyName = report.Dependency?.Name ?? report.Identifier,
                            DependencyModId = report.Dependency?.ModId,
                            DependencyInstalledVersion = dependencyVersion,
                            DependentUpdateVersion = dependentCard.UpdateAvailable == true ? dependentCard.UpdateVersion : null,
                            DependentCatalogMod = r.Dependent.ModId is { } did ? catalog.FirstOrDefault(m => m.Id == did) : null,
                            DependentCard = dependentCard,
                        };
                    })
                    .ToList(),
            });
        }

        InstallWideBanner = DependencyVersions.InstallWideText(result);
        OnPropertyChanged(nameof(HasVersionReports));

        if (result.Reports.Count > 0)
            AppLog.Info("Dependencies", $"version check: {result.Reports.Count} dependencies asked for, {VersionReports.Count} need attention, install-wide: {InstallWideBanner is not null}");
    }

    // R6: "I've checked, it works" on an amber (sp-mod only) row, for these two versions.
    [RelayCommand]
    private async Task AcceptWarningAsync(VersionRequirementRow? row)
    {
        if (row is not { CanAccept: true } || row.Requirement.Dependent.ModId is not { } dependentId || row.DependencyModId is not { } dependencyId) return;

        DependencyVersions.Accepted.Accept(AcceptedWarningStore.Key(dependentId, row.DependentVersion, dependencyId, row.DependencyInstalledVersion));
        AppLog.Info("Dependencies", $"accepted sp-mod's range for {row.DependentName} {row.DependentVersion} -> {row.DependencyName} {row.DependencyInstalledVersion}");
        await RefreshAsync();
    }

    // S3: queues the update of the mod asking for the dependency - a newer version may accept it.
    [RelayCommand]
    private void UpdateDependent(VersionRequirementRow? row)
    {
        if (row is not { CanUpdateDependent: true } || row.DependentCatalogMod is not { } mod || row.DependentUpdateVersion is not { } version) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        if (!ReadModPageConfirmationWindow.Confirm(mod.Name ?? row.DependentName, mod.DetailUrl))
        {
            StatusMessage = Text(Strings.Dependencies_CancelledFormat, row.DependentName);
            return;
        }

        AppServices.DownloadQueue.Enqueue(
            InstallTarget.For(mod), version, installPath, (waiting, ct) => _spModApi.FindModVersionAsync(mod.Id.ToString(), version, ct, waiting),
            downloadOnly: AppServices.ModPageGate.DownloadOnlyFor(false),
            attended: true);

        row.IsQueued = true;
        StatusMessage = Text(Strings.Dependencies_QueuedFormat, row.DependentName, version);
    }

    //
    // Switches a dependency to the version every installed mod's files accept - or, when none does,
    // to the one that fits the most (OPEN-23 S5), after naming the mods that version would stop.
    //
    [RelayCommand]
    private void SwitchVersion(VersionReportViewModel? report)
    {
        if (report?.CatalogMod is not { } mod || report.SwitchTarget is not { } version) return;

        if (report.IsBestFit && report.Report.BestFitBreaks.Count > 0)
        {
            var lines = report.Report.BestFitBreaks
                .Select(b => report.Rows.FirstOrDefault(r => ReferenceEquals(r.Requirement, b)) is { } row
                    ? Text(Strings.Dependencies_BestFitBreakItemFormat, row.Name, row.Detail)
                    : Text(Strings.Dependencies_BestFitBreakItemFormat, b.Dependent.Name, b.Range));

            if (AskWindow.Show(new AskRequest
                {
                    Title = Text(Strings.Dependencies_BestFitTitleFormat, report.DependencyName, version),
                    Lead = Text(Strings.Dependencies_BestFitLeadFormat, report.DependencyName, version),
                    Sections = [new(Strings.Dependencies_BestFitBreaksHeading, [.. lines])],
                    First = Strings.Dependencies_SwitchButton,
                    Default = AskChoice.Cancel,
                }) != AskChoice.First)
            {
                StatusMessage = Text(Strings.Dependencies_BestFitCancelledFormat, report.DependencyName);
                return;
            }
        }

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        if (!ReadModPageConfirmationWindow.Confirm(mod.Name ?? report.DependencyName, mod.DetailUrl))
        {
            StatusMessage = Text(Strings.Dependencies_CancelledFormat, report.DependencyName);
            return;
        }

        AppServices.DownloadQueue.Enqueue(
            InstallTarget.For(mod), version, installPath, (waiting, ct) => _spModApi.FindModVersionAsync(mod.Id.ToString(), version, ct, waiting),
            downloadOnly: AppServices.ModPageGate.DownloadOnlyFor(false),
            attended: true);

        StatusMessage = Text(Strings.Dependencies_QueuedFormat, report.DependencyName, version);
    }

    //
    // OPEN-23 S5: turns off the mod asking for a version it can't have, so it stops asking. Goes the
    // same way as Installed's disable - what else it reaches is asked about first, the profiles are
    // copied, the folders moved - and Installed picks the change up when it is next opened.
    //
    [RelayCommand]
    private async Task DisableDependentAsync(VersionRequirementRow? row)
    {
        if (row is not { CanDisable: true, DependentCard: { } card }) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.Disable)) return;

        var cards = _upgradeCards;
        var cardByEntry = new Dictionary<InstalledMod, InstalledModCardViewModel>(ReferenceEqualityComparer.Instance);
        foreach (var c in cards)
        foreach (var e in c.Entries)
            cardByEntry[e] = c;

        var scanned = cards.SelectMany(c => c.Entries).ToList();
        await AppServices.ListedDependencies.RefreshAsync(scanned);
        var graph = ModDependencyGraph.Build(scanned, AppServices.ListedDependencies.For(scanned));
        var targets = new List<InstalledModCardViewModel> { card };
        var affected = new List<(InstalledModCardViewModel Card, ModDisableImpactRow Row)>();

        foreach (var link in graph.DisableImpact(card.Entries))
        {
            if (!cardByEntry.TryGetValue(link.Dependent, out var reached) || targets.Contains(reached) || affected.Any(a => a.Card == reached)) continue;

            var neededName = cardByEntry.TryGetValue(link.Dependency, out var other) ? other.DisplayTitle : link.Dependency.Name;
            var detail = Text(
                link.IsSoft ? Strings.Installed_ImpactOptionallyUsesFormat
                : link.IsByHand ? Strings.Installed_ImpactNeedsByHandFormat
                : Strings.Installed_ImpactNeedsFormat,
                neededName);
            affected.Add((reached, new ModDisableImpactRow(reached.DisplayTitle, detail, link.IsSoft)));
        }

        if (affected.Count > 0)
        {
            switch (ModDisableConfirmationWindow.Confirm(true, [card.DisplayTitle], affected.Select(a => a.Row).ToList()))
            {
                case ModDisableChoice.Cancel:
                    return;
                case ModDisableChoice.ProceedWithCascade:
                    targets.AddRange(affected.Select(a => a.Card));
                    break;
            }
        }

        var entries = targets.SelectMany(c => c.Entries).Where(e => !e.IsDisabled).ToList();

        IsBusy = true;
        ModDisableOutcome outcome;
        try
        {
            outcome = await InstallGate.RunAsync(InstallWork.Disable, card.DisplayTitle, async () =>
            {
                await Task.Run(() => AppServices.ProfileBackups.BackupIfChanged(installPath, ProfileBackups.BeforeDisable,
                    string.Join(", ", targets.Select(t => t.DisplayTitle))));
                return ModDisableService.Apply(entries, true, installPath);
            }, holder => StatusMessage = ModInstallWording.Waiting(holder));
        }
        catch (ModInstallException ex)
        {
            StatusMessage = ModInstallProblems.Describe(ex);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        AppLog.Info("Dependencies", $"disabled {string.Join(", ", targets.Select(t => t.DisplayTitle))} from a version requirement row ({outcome.Failed.Count} failed)");

        await RefreshAsync();
        StatusMessage = outcome.Failed.Count == 0
            ? Text(Strings.Dependencies_DisabledFormat, card.DisplayTitle)
            : Text(Strings.Dependencies_DisableFailedFormat, card.DisplayTitle, ModMoveProblems.Reason(outcome.Failed[0]));
    }

    // Queues a missing or outdated dependency, behind the same read-the-mod-page gate Browse uses.
    [RelayCommand]
    private void Install(DependencyRow? row) => Queue(row, alternate: false);

    // The small button beside Install: the opposite of Monitor mode's setting, for this one mod.
    [RelayCommand]
    private void InstallAlternate(DependencyRow? row) => Queue(row, alternate: true);

    private void Queue(DependencyRow? row, bool alternate)
    {
        if (row?.CatalogMod is null || string.IsNullOrWhiteSpace(row.RequiredVersion)) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        var mod = row.CatalogMod;
        if (!ReadModPageConfirmationWindow.Confirm(mod.Name ?? row.Name, mod.DetailUrl))
        {
            StatusMessage = Text(Strings.Dependencies_CancelledFormat, row.Name);
            return;
        }

        var version = row.RequiredVersion!;

        // checkDependencies stays on: a dependency can have dependencies of its own.
        AppServices.DownloadQueue.Enqueue(
            InstallTarget.For(mod), version, installPath, (waiting, ct) => _spModApi.FindModVersionAsync(mod.Id.ToString(), version, ct, waiting),
            downloadOnly: AppServices.ModPageGate.DownloadOnlyFor(alternate),
            attended: true);

        row.IsQueued = true;
        StatusMessage = Text(Strings.Dependencies_QueuedFormat, row.Name, version);
    }

    // The endpoint wants a version that matches a published one exactly. The manifest holds
    // that string verbatim for anything this app installed; otherwise the closest published version
    // to what's on disk is used, since a scanned version often carries an extra ".0".
    private static string? ResolveQueryVersion(InstalledModCardViewModel card, Mod mod)
    {
        var published = mod.Versions ?? [];

        var exact = published.FirstOrDefault(v =>
            string.Equals(v.Version, card.InstalledVersion, StringComparison.OrdinalIgnoreCase));
        if (exact?.Version is not null) return exact.Version;

        var equivalent = published.FirstOrDefault(v => ModVersionComparer.SameNumbers(card.InstalledVersion, v.Version));
        if (equivalent?.Version is not null) return equivalent.Version;

        return ModCardViewModel.LatestVersion(mod)?.Version;
    }

    // The endpoint accepts a GUID or a numeric id; GUID is preferred when the mod has one.
    private static string Identifier(Mod mod) =>
        string.IsNullOrWhiteSpace(mod.Guid) ? mod.Id.ToString() : mod.Guid!;

    //
    // Walks a resolved tree depth-first into indented rows, tagging each with its status against
    // what's installed. <paramref name="dependent"/> is the installed mod whose dependencies these
    // nodes are (null when that mod isn't installed, deeper in the tree), and
    // <paramref name="dependentModId"/> its sp-mod id: OPEN-23 S0 checks each dependency against the
    // range the dependent's own files declare, and against any range sp-mod gives for the pair in its
    // held-back answer.
    //
    private static IEnumerable<DependencyRow> Flatten(
        IEnumerable<DependencyNode> nodes,
        int depth,
        IReadOnlyDictionary<int, InstalledModCardViewModel> installedByModId,
        InstalledModCardViewModel? dependent,
        int? dependentModId,
        string? sptVersion)
    {
        foreach (var node in nodes)
        {
            installedByModId.TryGetValue(node.Id, out var installed);

            var required = node.LatestCompatibleVersion?.Version;
            var catalogMod = AppServices.ModCache.AllMods.FirstOrDefault(m => m.Id == node.Id);

            var filesMiss = dependent is not null && installed is not null
                ? DeclaredVersionCheck.FindMiss(dependent.Entries, installed.Entries)
                : null;

            var held = AppServices.HeldBack.For(node.Id, sptVersion);
            var blocker = held?.Blockers.FirstOrDefault(b => b.ModId == dependentModId);

            // R6: an accepted pair is no longer amber here either.
            var spModConstraint = blocker?.Constraint;
            if (spModConstraint is not null && dependentModId is { } did && installed is not null
                && DependencyVersions.IsAccepted(did, dependent?.InstalledVersion, node.Id, installed.InstalledVersion))
                spModConstraint = null;

            // A disabled dependency is on disk but isn't loaded, so anything needing it is as
            // broken as if it were missing - shown as its own state rather than as "installed".
            var status = DependencyStatusResolver.Resolve(
                installed?.InstalledVersion, required, installed?.IsDisabled == true,
                installed?.InstalledVersionFromFiles == true, filesMiss, spModConstraint);

            yield return new DependencyRow
            {
                Name = node.Name ?? node.Guid ?? Strings.Dependencies_UnknownName,
                Depth = depth,
                Status = status,
                InstalledVersion = installed?.InstalledVersion,
                RequiredVersion = required,
                CatalogMod = catalogMod,
                FilesMiss = filesMiss,
                HeldVersion = blocker is null ? null : held!.Version,
                SpModConstraint = blocker?.Constraint,
            };

            foreach (var child in Flatten(node.Dependencies, depth + 1, installedByModId, installed, node.Id, sptVersion))
                yield return child;
        }
    }

    private static IEnumerable<List<T>> Chunk<T>(List<T> source, int size)
    {
        for (var i = 0; i < source.Count; i += size)
            yield return source.GetRange(i, Math.Min(size, source.Count - i));
    }
}
