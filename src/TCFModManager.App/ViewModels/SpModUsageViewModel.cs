using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.ViewModels;

//
// OPEN-102 S5: the requests this connection has sent to sp-mod in the last 24 hours and the
// last minute (OPEN-107 Q8 and Q12), in the title bar and on Options, and the question asked before going on past SpModBudget.AsksFrom.
//
public sealed partial class SpModUsageViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) => LocalizationService.Text(format, values);

    private static SpModUsage Usage => AppServices.SpModApi.Traffic.Usage;

    private readonly SettingsService _settings = new();
    private readonly DispatcherTimer _every = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };

    // Runs while there are requests in the last minute, as they leave it without anything else happening.
    private readonly DispatcherTimer _everySecond = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly bool _loaded;

    private SpModNeighbours? _neighbours;
    private int _refreshIsDue;
    private bool _followsAnotherCopy;

    // Whether the copies of the app on this network add up their requests. The same for every copy on this PC (OPEN-107 Q14).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetworkLine))]
    private bool _addsNetwork;

    public SpModUsageViewModel()
    {
        var settings = _settings.Load();
        _addsNetwork = settings.AddNetworkRequests
            ?? (settings.ServerMap.ShareFromApp || settings.ServerMap is { ShowPage: true, IsConfigured: true });
        _loaded = true;
    }

    // Every copy of the app on this PC keeps its count in one folder, as they share a connection.
    public static SpModUsage OnThisPc()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new SpModUsage(
            string.IsNullOrEmpty(folder)
                ? Path.Combine(AppPaths.DataDirectory, "spModRequests")
                : Path.Combine(folder, "TCFModManager", "spModRequests"),
            AppPaths.DataDirectory,
            ownFolder: AppPaths.DataDirectory);
    }

    // Must be called on the UI thread, once.
    public void Start()
    {
        AppServices.SpModApi.Traffic.AskToCarryOn = AskToCarryOnAsync;
        Usage.Changed += (_, _) => RefreshSoon();
        _every.Tick += (_, _) =>
        {
            FollowNetworkChoice();
            Refresh();
        };
        _every.Start();
        _everySecond.Tick += (_, _) => RefreshMinute();
        if (Usage.NetworkChoice is null && AddsNetwork) Usage.ChooseNetwork(true);
        FollowNetworkChoice();
        ShareOnTheNetwork();
        Refresh();
        AppLog.Info("Http", $"{Usage.Total} API request(s) to sp-mod in the last 24 hours, {Usage.ThisPc} from this PC{(IsOff ? "; requests are switched off" : "")}");
    }

    public void Stop()
    {
        _every.Stop();
        _everySecond.Stop();
        _neighbours?.Dispose();
        Usage.Save();
    }

    //
    // Whether requests are switched off for this copy of the app (OPEN-107 Q13). The switch is there
    // with Debug mode on, and for anyone while they are off.
    //
    public bool IsOff { get; private set; }

    public bool ShowsSwitch => IsOff || AppLog.MinimumLevel <= LogLevel.Debug;

    public bool SendsRequests
    {
        get => !IsOff;
        set
        {
            if (value == !IsOff) return;

            Usage.SwitchOff(!value);
            Refresh();
            AppLog.Info("Http", $"requests to sp-mod switched {(IsOff ? "off" : "on")} in Options, for this copy of the app");
        }
    }

    public string ClickLine => IsOff ? Strings.Usage_ToolTipOff : Strings.Usage_ToolTipClick;

    public int Sent => Usage.Total;

    public string Ticker => string.Join(" / ", Sent.ToString("N0"), SpModBudget.Stops.ToString("N0"));

    public bool IsHigh => Sent is >= SpModBudget.AutomaticStops and < SpModBudget.AsksFrom;

    public bool IsVeryHigh => Sent >= SpModBudget.AsksFrom;

    public int SentThisMinute { get; private set; }

    // With every other copy known of on the connection.
    public int CountedThisMinute { get; private set; }

    public string MinuteTicker => Text(Strings.Usage_MinuteTickerFormat, CountedThisMinute, SpModMinute.Waits);

    public string DayTicker => Text(Strings.Usage_DayTickerFormat, Sent, SpModBudget.Stops);

    public string MinuteLine => Text(Strings.Usage_MinuteLineFormat, CountedThisMinute, SpModMinute.Waits);

    // Whether the app's automatic requests wait, and whether all of them do.
    public bool IsMinuteHigh => CountedThisMinute is >= SpModMinute.AutomaticWaits and < SpModMinute.Waits;

    public bool IsMinuteFull => CountedThisMinute >= SpModMinute.Waits;

    public string HourLine => Text(Strings.Usage_HourFormat, Usage.LastHour);

    public string MinuteCount => string.Join(" / ", CountedThisMinute.ToString("N0"), SpModMinute.Waits.ToString("N0"));

    public string HourCount => Usage.LastHour.ToString("N0");

    public bool IsSharing => AddsNetwork && _neighbours is not null;

    public string? SplitLine => AddsNetwork && Usage.NetworkCopies > 0
        ? Text(Strings.Usage_SplitFormat, Usage.ThisPc, Usage.Network)
        : null;

    public string OptionsHint => Text(Strings.Options_UsageHintFormat, SpModBudget.Stops);

    public string? NetworkLine =>
        !AddsNetwork ? null
        : _neighbours is null ? Text(Strings.Options_UsageNetworkFailedFormat, SpModNeighbours.Port)
        : Usage.NetworkCopies == 0 ? Strings.Options_UsageNetworkNone
        : Text(Strings.Options_UsageNetworkHeardFormat, Usage.NetworkCopies, Usage.Network);

    partial void OnAddsNetworkChanged(bool value)
    {
        if (!_loaded) return;

        if (!_followsAnotherCopy)
        {
            var settings = _settings.Load();
            settings.AddNetworkRequests = value;
            _settings.Save(settings);
            Usage.ChooseNetwork(value);
        }

        AppLog.Info("Http", $"adding up requests on this network switched {(value ? "on" : "off")}{(_followsAnotherCopy ? ", as chosen in another copy of the app on this PC" : "")}");

        ShareOnTheNetwork();
        Refresh();
    }

    private void FollowNetworkChoice()
    {
        if (Usage.NetworkChoice is not { } chosen || chosen == AddsNetwork) return;

        _followsAnotherCopy = true;
        try
        {
            AddsNetwork = chosen;
        }
        finally
        {
            _followsAnotherCopy = false;
        }
    }

    private void ShareOnTheNetwork()
    {
        Usage.CountsNetwork = AddsNetwork;

        if (AddsNetwork)
        {
            _neighbours ??= SpModNeighbours.Start(Usage);
            return;
        }

        _neighbours?.Dispose();
        _neighbours = null;
    }

    private void RefreshSoon()
    {
        if (Interlocked.Exchange(ref _refreshIsDue, 1) == 1) return;
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _refreshIsDue = 0;
            Refresh();
        });
    }

    // Must be called on the UI thread.
    public void Refresh()
    {
        var wasOff = IsOff;
        IsOff = Usage.IsOff;
        CountTheMinute();
        OnPropertyChanged(string.Empty);

        if (wasOff && !IsOff) AppServices.OlderVersions.AskAgain();
    }

    private void RefreshMinute()
    {
        if (!CountTheMinute()) return;

        OnPropertyChanged(nameof(SentThisMinute));
        OnPropertyChanged(nameof(CountedThisMinute));
        OnPropertyChanged(nameof(MinuteTicker));
        OnPropertyChanged(nameof(MinuteLine));
        OnPropertyChanged(nameof(MinuteCount));
        OnPropertyChanged(nameof(IsMinuteHigh));
        OnPropertyChanged(nameof(IsMinuteFull));
    }

    // Returns whether it is another number than before.
    private bool CountTheMinute()
    {
        var before = (SentThisMinute, CountedThisMinute);
        SentThisMinute = AppServices.SpModApi.Traffic.SentThisMinute;
        CountedThisMinute = AppServices.SpModApi.Traffic.CountedThisMinute;
        _everySecond.IsEnabled = CountedThisMinute > 0;
        return (SentThisMinute, CountedThisMinute) != before;
    }

    private static async Task<bool> AskToCarryOnAsync(int sent)
    {
        if (Application.Current?.Dispatcher is not { } dispatcher) return false;
        return await dispatcher.InvokeAsync(() => AskToCarryOn(sent), DispatcherPriority.Normal);
    }

    private static bool AskToCarryOn(int sent)
    {
        if (Application.Current?.MainWindow is not { IsVisible: true } window
            || window.WindowState == WindowState.Minimized
            || AppServices.ServerAutoUpdate.IsRunning)
        {
            AppLog.Info("Http", $"{sent} API requests in 24 hours and nobody to ask, so nothing more is sent");
            return false;
        }

        var others = Usage.Network;
        var yes = AskWindow.Show(new AskRequest
        {
            Title = Strings.Usage_AskTitle,
            Lead = Text(Strings.Usage_AskLeadFormat, sent, SpModBudget.Stops),
            Detail =
            [
                others > 0 ? Text(Strings.Usage_AskOthersFormat, others) : Strings.Usage_AskOthersUnseen,
                Strings.Usage_DropsOut,
            ],
            First = Strings.Usage_AskCarryOn,
            Default = AskChoice.Cancel,
        }) == AskChoice.First;

        AppLog.Info("Http", $"{sent} API requests in 24 hours: the user chose {(yes ? "to carry on" : "not to send more")}");
        return yes;
    }
}
