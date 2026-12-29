using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Help;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed partial class ReportProblemViewModel : LocalizedViewModel
{
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(30);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DateTimeOffset _crashedAt;
    private ProblemContext _context;
    private IReadOnlyList<ProblemMod>? _mods;
    private ProblemReport _report;
    private string? _link;
    private string? _linkFor;

    public ReportProblemViewModel(ProblemContext context, DateTimeOffset? crashedAt = null)
    {
        _context = context;
        _crashedAt = crashedAt ?? DateTimeOffset.Now;
        _report = ProblemReport.Build(context);
        _ = ReadLogAsync();
    }

    // The report has no log yet, so it can't be copied or sent.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    [NotifyCanExecuteChangedFor(nameof(CopyReportCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenIssuesCommand))]
    private bool _isReadingLog = true;

    [ObservableProperty]
    private bool _includeMods;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenIssuesCommand))]
    private bool _isUploading;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _hasError;

    public string WindowTitle =>
        _context.Source is ProblemSource.Crash or ProblemSource.PreviousCrash ? Strings.App_CrashTitle : Strings.ReportProblem_Title;

    public string? Warning => _context.Source switch
    {
        ProblemSource.Crash => Strings.ReportProblem_CrashWarning,
        ProblemSource.PreviousCrash => LocalizationService.Text(
            Strings.ReportProblem_PreviousCrashWarningFormat,
            ClockText.DateAndTime(_crashedAt.LocalDateTime)),
        _ => null,
    };

    public string? WarningDetail => _context.Source switch
    {
        ProblemSource.Crash => _context.Exception?.Message,
        ProblemSource.PreviousCrash => MessageLine(_context.ExceptionText),
        _ => null,
    };

    public string ReportTitle => _report.Title;

    public bool HasTitle => _report.Title.Length > 0;

    public string Text => IsReadingLog ? Strings.ReportProblem_ReadingLog : _report.Body(null);

    // Only from Help: the other reports have the error already.
    public bool ShowsDebugModeHint => _context is { Source: ProblemSource.Help, Setup.DebugMode: false };

    public string StepOne => LocalizationService.Text(Strings.ReportProblem_Step1Format, AppVersion.Current);

    public string StepTwo => HasTitle ? Strings.ReportProblem_Step2 : Strings.ReportProblem_Step2Own;

    // Through the dispatcher itself: a crash report opens inside the exception handler, where an await
    // isn't sure to come back to the UI thread.
    private async Task ReadLogAsync()
    {
        var log = await Task.Run(() => ProblemFacts.Log(_context.Source)).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            try
            {
                _context = _context with { Log = log };
                Rebuild();
            }
            catch (Exception ex)
            {
                AppLog.Error("Report", "couldn't put the log in the report", ex);
            }

            IsReadingLog = false;
        });
    }

    partial void OnIncludeModsChanged(bool value)
    {
        if (value) _mods ??= ProblemFacts.InstalledMods();

        Rebuild();
        OnPropertyChanged(nameof(Text));
    }

    private void Rebuild() => _report = ProblemReport.Build(_context with { InstalledMods = IncludeMods ? _mods : null });

    [RelayCommand]
    private void CopyTitle() => Copy(_report.Title, Strings.ReportProblem_TitleCopied);

    private bool CanCopyReport() => !IsReadingLog;

    [RelayCommand(CanExecute = nameof(CanCopyReport))]
    private void CopyReport() => Copy(_report.Body(null), Strings.ReportProblem_Copied);

    private bool CanOpenIssues() => !IsUploading && !IsReadingLog;

    [RelayCommand(CanExecute = nameof(CanOpenIssues))]
    private async Task OpenIssuesAsync()
    {
        IsUploading = true;
        HasError = false;
        StatusMessage = Strings.ReportProblem_Uploading;

        try
        {
            var logs = _report.LogsText;
            string? failure = null;

            if (_linkFor != logs)
            {
                using var http = new HttpClient { Timeout = UploadTimeout };
                using var client = new CodePasteClient(http);
                var result = await client.UploadAsync(logs);

                if (result.Succeeded)
                {
                    _link = result.Link;
                    _linkFor = logs;
                    AppLog.Info("Report", "log uploaded to codepaste");
                }
                else
                {
                    failure = ProblemReportProblems.Describe(result);
                    AppLog.Warn("Report", $"codepaste upload failed: {result.Failure} {result.ServerMessage}");
                }
            }

            var body = _linkFor == logs ? _report.Body(_link) : _report.Body(null);
            if (!Copy(body, failure ?? Strings.ReportProblem_Opened)) return;

            HasError = failure is not null;
            MarkupActions.OpenInBrowser(HelpCatalog.IssuesUrl);
        }
        finally
        {
            IsUploading = false;
        }
    }

    private static string? MessageLine(string? exceptionText)
    {
        var first = exceptionText?.TrimStart().Split('\n', 2)[0].Trim();
        if (string.IsNullOrEmpty(first)) return null;

        var colon = first.IndexOf(": ", StringComparison.Ordinal);
        return colon >= 0 ? first[(colon + 2)..] : first;
    }

    private bool Copy(string text, string done)
    {
        try
        {
            Clipboard.SetText(text.Replace("\n", Environment.NewLine));
            HasError = false;
            StatusMessage = done;
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            HasError = true;
            StatusMessage = ex.Message;
            return false;
        }
    }
}
