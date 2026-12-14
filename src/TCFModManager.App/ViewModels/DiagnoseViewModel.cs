using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

/// <summary>One finding on the Diagnose logs page, worded.</summary>
public sealed class LogFindingRow
{
    public LogFindingRow(LogFinding finding, SptProfileFixState profileFix = SptProfileFixState.NotFound,
        SptProfileFixKind profileFixKind = SptProfileFixKind.None)
    {
        Finding = finding;
        ProfileFix = profileFix;
        ProfileFixKind = profileFixKind;
        (Title, Body) = Word(finding);

        var mods = finding.Mod is null ? [] : new[] { finding.Mod }.Concat(finding.Others).ToList();
        ModText = mods.Count switch
        {
            0 => null,
            1 => LocalizationService.Text(Strings.Diagnose_ModFormat, mods[0].DisplayName),
            _ => LocalizationService.Text(Strings.Diagnose_ModsFormat, TextLists.Join([.. mods.Select(m => m.DisplayName)])),
        };

        CountText = finding.Count > 1 ? LocalizationService.Text(Strings.Diagnose_CountFormat, finding.Count) : null;

        // The line itself and a few under it - enough to recognise, not the whole stack.
        var sample = finding.Sample;
        SampleText = finding.Quote ?? string.Join("\n", new[] { sample.Message }.Concat(sample.More.Take(4)));
        WhereText = LocalizationService.Text(Strings.Diagnose_LineFormat, Path.GetFileName(sample.File), sample.Line);
    }

    public LogFinding Finding { get; }

    public string Title { get; }

    public string Body { get; }

    public string? ModText { get; }

    public string? CountText { get; }

    public string SampleText { get; }

    public string WhereText { get; }

    public string Glyph => Finding.Severity switch
    {
        LogSeverity.Critical => "ErrorCircle24",
        LogSeverity.Warning => "Warning24",
        _ => "Info24",
    };


    public bool HasMod => Finding.Mod is not null;

    public bool IsAboutPort => Finding.Kind == LogFindingKind.PortInUse;

    public bool IsAboutProfile => Finding.Kind is LogFindingKind.ProfileInvalid or LogFindingKind.ProfileClothingMissing
        or LogFindingKind.ProfileItemMissing or LogFindingKind.ProfileTraderMissing;

    // OPEN-52 N29: where SPT's own profile clean-up stands in this install's core.json.
    public SptProfileFixState ProfileFix { get; }

    public SptProfileFixKind ProfileFixKind { get; }

    private bool ProfileFixApplies => IsAboutProfile && ProfileFixKind == SptProfileFixKind.RemoveModItemsAndTraders;

    public bool OfferProfileFix => ProfileFixApplies && ProfileFix == SptProfileFixState.Off;

    public string? ProfileFixNote => ProfileFixApplies && ProfileFix == SptProfileFixState.On ? Strings.ProfileFix_AlreadyOn : null;

    public bool OfferProfileClean => IsAboutProfile || Finding.Kind == LogFindingKind.GameUnknownValue;

    // OPEN-54 N27: Find the broken mod, offered on the server gave up card.
    public bool OfferSearch => Finding.Kind == LogFindingKind.ServerStopped;

    private static string Arg(LogFinding f, int i) => i < f.Args.Count ? f.Args[i] : string.Empty;

    private static (string Title, string Body) Word(LogFinding f)
    {
        string T(string format, params object?[] values) => LocalizationService.Text(format, values);

        var fromMod = f.Mod is null ? string.Empty : " " + Strings.Diagnose_FromModCode;

        return f.Kind switch
        {
            LogFindingKind.ProfileInvalid => (Strings.Diagnose_Title_ProfileInvalid, T(Strings.Diagnose_Body_ProfileInvalid, Arg(f, 0))),
            LogFindingKind.ProfileClothingMissing => (Strings.Diagnose_Title_ProfileClothingMissing, T(Strings.Diagnose_Body_ProfileClothingMissing, Arg(f, 0))),
            LogFindingKind.ProfileItemMissing => (Strings.Diagnose_Title_ProfileItemMissing, T(Strings.Diagnose_Body_ProfileItemMissing, Arg(f, 0))),
            LogFindingKind.ProfileTraderMissing => (Strings.Diagnose_Title_ProfileTraderMissing, T(Strings.Diagnose_Body_ProfileTraderMissing, Arg(f, 0))),
            LogFindingKind.RaidResultsLost => (Strings.Diagnose_Title_RaidResultsLost, T(Strings.Diagnose_Body_RaidResultsLost, Arg(f, 0))),
            LogFindingKind.PortInUse => (Strings.Diagnose_Title_PortInUse, T(Strings.Diagnose_Body_PortInUse, Arg(f, 0))),
            LogFindingKind.PluginMissingDependency => (Strings.Diagnose_Title_PluginMissingDependency, T(Strings.Diagnose_Body_PluginMissingDependency, Arg(f, 0), Arg(f, 1))),
            LogFindingKind.PluginIncompatible => (Strings.Diagnose_Title_PluginIncompatible, T(Strings.Diagnose_Body_PluginIncompatible, Arg(f, 0), Arg(f, 1))),
            LogFindingKind.PluginDependencyNotLoaded => (Strings.Diagnose_Title_PluginDependencyNotLoaded, T(Strings.Diagnose_Body_PluginDependencyNotLoaded, Arg(f, 0))),
            LogFindingKind.PluginDuplicate => (Strings.Diagnose_Title_PluginDuplicate, T(Strings.Diagnose_Body_PluginDuplicate, Arg(f, 0))),
            LogFindingKind.PluginLoadError => (Strings.Diagnose_Title_PluginLoadError, T(Strings.Diagnose_Body_PluginLoadError, Arg(f, 0), Arg(f, 1))),
            LogFindingKind.ServerModNotLoaded => (Strings.Diagnose_Title_ServerModNotLoaded, Strings.Diagnose_Body_ServerModNotLoaded),
            LogFindingKind.ModLoaderProblem => (Strings.Diagnose_Title_ModLoaderProblem, Arg(f, 0)),
            LogFindingKind.RequestFailed => (Strings.Diagnose_Title_RequestFailed, T(Strings.Diagnose_Body_RequestFailedFormat, Arg(f, 0), Arg(f, 1)) + fromMod),
            LogFindingKind.ScheduledTaskFailed => (Strings.Diagnose_Title_ScheduledTaskFailed, T(Strings.Diagnose_Body_ScheduledTaskFailedFormat, Arg(f, 0), Arg(f, 1)) + fromMod),
            LogFindingKind.ModReportedError => (Strings.Diagnose_Title_ModReportedError, Arg(f, 0)),
            LogFindingKind.BundleClash => (Strings.Diagnose_Title_BundleClash, T(Strings.Diagnose_Body_BundleClash, Arg(f, 0))),
            LogFindingKind.BundleMissingDependency => (Strings.Diagnose_Title_BundleMissingDependency, T(Strings.Diagnose_Body_BundleMissingDependency, Arg(f, 0))),
            LogFindingKind.GameUnknownValue => (Strings.Diagnose_Title_GameUnknownValue,
                T(Strings.Diagnose_Body_GameUnknownValueFormat, Arg(f, 0), Arg(f, 1), Arg(f, 2)) + " " + (f.Mod, Arg(f, 3)) switch
                {
                    ({ } mod, "off") => T(Strings.Diagnose_Body_GameUnknownValueOffFormat, mod.DisplayName),
                    ({ } mod, _) => T(Strings.Diagnose_Body_GameUnknownValueOnFormat, mod.DisplayName),
                    _ => T(Strings.Diagnose_Body_GameUnknownValueNoModFormat, Arg(f, 1)),
                }),
            LogFindingKind.FikaProblem => Enum.TryParse<FikaProblem>(Arg(f, 0), out var fika) ? fika switch
            {
                FikaProblem.RequiredModsMissing => (Strings.Diagnose_Title_FikaRequiredModsMissing, T(Strings.Diagnose_Body_FikaRequiredModsMissingFormat, Arg(f, 1), Arg(f, 2))),
                FikaProblem.ModsNotVerified => (Strings.Diagnose_Title_FikaModsNotVerified, Strings.Diagnose_Body_FikaModsNotVerified),
                FikaProblem.ServerModMissing => (Strings.Diagnose_Title_FikaServerModMissing, Strings.Diagnose_Body_FikaServerModMissing),
                FikaProblem.ServerTooOld => (Strings.Diagnose_Title_FikaServerTooOld, T(Strings.Diagnose_Body_FikaServerTooOldFormat, Arg(f, 1), Arg(f, 2))),
                FikaProblem.FikaVersionDiffers => (Strings.Diagnose_Title_FikaVersionDiffers, T(Strings.Diagnose_Body_FikaVersionDiffersFormat, Arg(f, 1), Arg(f, 2))),
                FikaProblem.EftVersionDiffers => (Strings.Diagnose_Title_FikaEftVersionDiffers, T(Strings.Diagnose_Body_FikaEftVersionDiffersFormat, Arg(f, 1), Arg(f, 2))),
                _ => (Strings.Diagnose_Title_FikaAltered, Strings.Diagnose_Body_FikaAltered),
            } : (Strings.Diagnose_Title_ModReportedError, Arg(f, 0)),
            LogFindingKind.ServerStopped => (Strings.Diagnose_Title_ServerStopped, Arg(f, 0) switch
            {
                LogDiagnoser.StopNeedsNewerSpt => T(Strings.Diagnose_Body_ServerStoppedNewerSptFormat, Arg(f, 1))
                    + (f.Mod is { } newer ? " " + T(Strings.Diagnose_Body_ServerStoppedNewerSptModFormat, newer.DisplayName) : string.Empty),
                LogDiagnoser.StopMissingRequirement => T(Strings.Diagnose_Body_ServerStoppedRequirementFormat, Arg(f, 1))
                    + (f.Mod is { } needs ? " " + T(Strings.Diagnose_Body_ServerStoppedRequirementModFormat, needs.DisplayName) : string.Empty),
                _ => T(Strings.Diagnose_Body_ServerStoppedFormat, Arg(f, 1))
                    + (f.Mod is { } named ? " " + T(Strings.Diagnose_Body_ServerStoppedModFormat, named.DisplayName) : string.Empty),
            }),
            _ => (Strings.Diagnose_Title_PluginLoggedErrors, Arg(f, 0)),
        };
    }
}

//
// OPEN-12 F8: the Diagnose logs page - LogDiagnoser over this install's logs, one card per finding,
// and a redacted report to paste where help is asked for. Read when the page is shown and on Read the
// logs again; nothing here changes any file.
//
public sealed partial class DiagnoseViewModel : LocalizedViewModel
{
    public ObservableCollection<LogFindingRow> Findings { get; } = [];

    // OPEN-54 N27: the search card at the top of the page.
    public Services.BrokenModFinder Search => AppServices.BrokenModFinder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _serverLine;

    [ObservableProperty]
    private string? _gameLine;

    [ObservableProperty]
    private string? _gameErrorsLine;

    [ObservableProperty]
    private string? _launcherNote;

    [ObservableProperty]
    private string? _otherErrorsText;

    // The server's last run logged a problem, so the search card is worth showing.
    [ObservableProperty]
    private bool _serverHasProblems;

    private LogDiagnosis? _last;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = Strings.Diagnose_NoInstall;
            return;
        }

        IsBusy = true;
        StatusMessage = Strings.Diagnose_Reading;
        try
        {
            var clock = Stopwatch.StartNew();
            _last = await Task.Run(() =>
            {
                var mods = LogModLocator.Build(InstalledScan.Run(installPath), installPath);
                return LogDiagnoser.Diagnose(LogFiles.Find(installPath), mods, FikaMessages.Read(installPath));
            });

            AppLog.Info("Diagnose", $"{_last.Findings.Count} finding(s), {_last.OtherErrors} other error(s), in {clock.ElapsedMilliseconds}ms: "
                + string.Join("; ", _last.Findings.Select(f => $"{f.Kind} {f.Mod?.Name ?? "-"} x{f.Count}")));

            Show(_last);
            Search.CheckAgainstServer(installPath);
        }
        catch (Exception ex)
        {
            // Never out of the page's Loaded handler: a log this page can't make sense of says so.
            AppLog.Warn("Diagnose", $"couldn't read the logs: {ex}");
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Show(LogDiagnosis diagnosis)
    {
        Findings.Clear();
        var installPath = AppServices.SptEnvironment.InstallPath;
        var profileFix = ProfileFixActions.StateFor(installPath);
        var profileFixKind = ProfileFixActions.KindFor(installPath);
        foreach (var finding in diagnosis.Findings) Findings.Add(new LogFindingRow(finding, profileFix, profileFixKind));

        StatusMessage = diagnosis.Findings.Count == 0
            ? Strings.Diagnose_NothingFound
            : Strings.Diagnose_Found(diagnosis.Findings.Count, diagnosis.Findings.Count);

        var files = diagnosis.Files;
        ServerLine = files.Server is { } server
            ? LocalizationService.Text(Strings.Diagnose_ServerRunFormat, Path.GetFileName(server),
                (diagnosis.ServerRunStartedAt is { } started ? ClockText.DateAndTime(started) : "?"))
            : Strings.Diagnose_ServerLogNone;
        GameLine = files.BepInEx is null ? Strings.Diagnose_BepInExNone : Strings.Diagnose_BepInExFormat;
        GameErrorsLine = files.GameErrors is { } errors
            ? LocalizationService.Text(Strings.Diagnose_GameErrorsFormat, Path.GetFileName(Path.GetDirectoryName(errors)))
            : null;
        LauncherNote = files.LauncherClearsGameLogs ? Strings.Diagnose_LauncherClears : null;
        OtherErrorsText = diagnosis.OtherErrors > 0 ? Strings.Diagnose_OtherErrors(diagnosis.OtherErrors, diagnosis.OtherErrors) : null;
        ServerHasProblems = diagnosis.Findings.Any(f => f.Sample.Log == LogKind.Server)
            || diagnosis.Unexplained.Any(e => e.Log == LogKind.Server);
    }

    [RelayCommand]
    private void ShowMod(LogFindingRow? row)
    {
        if (row?.Finding.Mod is not { } mod) return;
        AppNavigation.ShowInInstalled(mod.Name);
    }

    [RelayCommand]
    private void OpenModFolder(LogFindingRow? row)
    {
        if (row?.Finding.Mod is not { } mod) return;
        Start("explorer.exe", File.Exists(mod.FolderPath) ? $"/select,\"{mod.FolderPath}\"" : $"\"{mod.FolderPath}\"");
    }

    [RelayCommand]
    private void OpenLog(LogFindingRow? row)
    {
        if (row is null) return;
        Start("notepad.exe", $"\"{row.Finding.Sample.File}\"");
    }

    [RelayCommand]
    private void FindBrokenMod()
    {
        if (Search.StartCommand.CanExecute(null)) Search.StartCommand.Execute(null);
    }

    [RelayCommand]
    private void GoToPlay() => AppNavigation.Navigate(typeof(ServerPage));

    [RelayCommand]
    private void OpenProfileBackups() => AppNavigation.Navigate(typeof(OptionsPage));

    [RelayCommand]
    private void TurnOnProfileFixes()
    {
        if (ProfileFixActions.AskAndTurnOn(AppServices.SptEnvironment.InstallPath) is not { } said) return;

        StatusMessage = said;
        if (_last is not null)
        {
            Show(_last);
            StatusMessage = said;
        }
    }

    //
    // OPEN-60 C6: profiles holding skills or bot roles that neither SPT nor a mod still installed and
    // turned on adds - offered to clean, each profile ticked, after a backup of all of them.
    //
    [RelayCommand]
    private async Task CleanProfilesAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.CleanProfiles)) return;

        IsBusy = true;
        StatusMessage = Strings.ProfileItems_Checking;
        ProfileCleanOffer? offer;
        try
        {
            offer = await ProfileCleanOffer.ForWhatIsGoneAsync(installPath);
        }
        finally
        {
            IsBusy = false;
        }

        if (offer is null)
        {
            StatusMessage = Strings.ProfileClean_CantCheck;
            return;
        }

        if (offer.Picks.Count == 0)
        {
            StatusMessage = Strings.ProfileClean_NothingFound;
            return;
        }

        StatusMessage = null;
        if (AskWindow.Show(new AskRequest
            {
                Title = Strings.ProfileClean_Title,
                Warning = Strings.ProfileClean_FoundWarning,
                Lead = Strings.ProfileClean_Lead,
                Picks = offer.PickList,
                Detail = offer.Notes,
                First = Strings.ProfileClean_Clean,
                Default = AskChoice.Cancel,
            }) != AskChoice.First)
        {
            return;
        }

        if (ModInstallService.RunningBlockers(installPath) is { Count: > 0 } started)
        {
            StatusMessage = ModInstallProblems.InstallInUse(started, ModInstallAction.CleanProfiles);
            return;
        }

        IsBusy = true;
        try
        {
            StatusMessage = await offer.CleanAsync() ?? Strings.ProfileClean_NoneTicked;
        }
        finally
        {
            IsBusy = false;
        }
    }

    //
    // OPEN-96: what profile cleans kept, offered back whatever mod it came from.
    //
    [RelayCommand]
    private async Task PutBackKeptContentAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.PutBackProfiles)) return;

        IsBusy = true;
        StatusMessage = Strings.ProfileItems_Checking;
        ProfileKeptOffer offer;
        try
        {
            offer = await ProfileKeptOffer.AllAsync();
        }
        finally
        {
            IsBusy = false;
        }

        if (offer.IsEmpty)
        {
            StatusMessage = Strings.ProfileKept_NothingFound;
            return;
        }

        StatusMessage = null;
        IsBusy = true;
        try
        {
            StatusMessage = await offer.OfferAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    //
    // OPEN-73: the server's, the game's and BepInEx's logs to the Recycle Bin, then read again.
    //
    [RelayCommand]
    private async Task PurgeLogsAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        if (Search.IsRunning)
        {
            StatusMessage = Strings.Diagnose_PurgeSearching;
            return;
        }

        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.PurgeLogs)) return;

        var plan = await Task.Run(() => LogPurge.Plan(installPath));
        if (plan.IsEmpty)
        {
            StatusMessage = Strings.Diagnose_PurgeNothing;
            return;
        }

        if (AskWindow.Show(new AskRequest
            {
                Title = Strings.Diagnose_PurgeAskTitle,
                Lead = Strings.Diagnose_PurgeAskLead(plan.Files, plan.Files, DownloadQueueItemViewModel.Size(plan.Bytes)),
                First = Strings.Diagnose_PurgeAskButton,
                Default = AskChoice.Cancel,
            }) != AskChoice.First)
        {
            return;
        }

        if (ModInstallService.RunningBlockers(installPath) is { Count: > 0 } started)
        {
            StatusMessage = ModInstallProblems.InstallInUse(started, ModInstallAction.PurgeLogs);
            return;
        }

        IsBusy = true;
        StatusMessage = Strings.Diagnose_Purging;
        IReadOnlyList<string> left;
        try
        {
            left = await Task.Run(() => RecycleBin.Send(plan.Paths));
        }
        finally
        {
            IsBusy = false;
        }

        AppLog.Info("Diagnose", $"purged {plan.Paths.Count - left.Count} of {plan.Paths.Count} log path(s), {plan.Files} file(s), {plan.Bytes} bytes");

        await RefreshAsync();
        StatusMessage = left.Count == 0 ? Strings.Diagnose_Purged : Strings.Diagnose_PurgedSomeLeft(left.Count, left.Count);
    }

    private void Start(string program, string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void CopyReport()
    {
        if (_last is null) return;

        try
        {
            Clipboard.SetText(BuildReport(_last));
            StatusMessage = Strings.Diagnose_Copied;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            StatusMessage = ex.Message;
        }
    }

    //
    // What was found and the lines behind it, then the errors no check knew - never whole logs, and
    // never a profile. Redacted last, over the whole text (LogRedactor).
    //
    private static string BuildReport(LogDiagnosis diagnosis)
    {
        string T(string format, params object?[] values) => LocalizationService.Text(format, values);

        var files = diagnosis.Files;
        var text = new StringBuilder();
        text.AppendLine(T(Strings.Diagnose_ReportHeader,
            SelfMod.Name + " " + AppVersion.Current, AppServices.SptEnvironment.InstalledVersion ?? "?"));
        text.AppendLine(T(Strings.Diagnose_ReportServerFormat,
            Path.GetFileName(files.Server) ?? "-", diagnosis.ServerRunStartedAt?.ToString("s") ?? "-"));
        text.AppendLine(T(Strings.Diagnose_ReportGameFormat,
            files.BepInEx is null ? "-" : Path.GetFileName(files.BepInEx),
            Path.GetFileName(Path.GetDirectoryName(files.GameErrors)) ?? "-"));
        text.AppendLine();

        foreach (var finding in diagnosis.Findings)
        {
            var row = new LogFindingRow(finding);
            text.Append('[').Append(finding.Severity).Append("] ").Append(row.Title);
            if (finding.Count > 1) text.Append(" (x").Append(finding.Count).Append(')');
            text.AppendLine();
            if (row.ModText is { } mod) text.Append("  ").AppendLine(mod);
            text.Append("  ").AppendLine(row.Body);
            text.Append("  ").Append(row.WhereText).AppendLine(":");
            foreach (var line in row.SampleText.Split('\n')) text.Append("    ").AppendLine(line);
            text.AppendLine();
        }

        if (diagnosis.Unexplained.Count > 0)
        {
            text.AppendLine(T(Strings.Diagnose_ReportOtherFormat, diagnosis.OtherErrors));
            foreach (var entry in diagnosis.Unexplained)
            {
                text.Append("  ").Append(Path.GetFileName(entry.File)).Append(':').Append(entry.Line)
                    .Append(" [").Append(entry.Level).Append("][").Append(entry.Source).Append("] ").AppendLine(entry.Message);
                foreach (var line in entry.More.Take(4)) text.Append("    ").AppendLine(line);
            }
        }

        var redacted = LogRedactor.Redact(
            text.ToString(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.UserName);

        return redacted;
    }
}
