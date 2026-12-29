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
// OPEN-102 S5: the requests this connection has sent to sp-mod since midnight GMT, in the title bar
// and on Options, and the question asked before going on past SpModBudget.AsksFrom.
//
public sealed partial class SpModUsageViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) => LocalizationService.Text(format, values);

    private static SpModUsage Usage => AppServices.SpModApi.Traffic.Usage;

    private readonly SettingsService _settings = new();
    private readonly DispatcherTimer _every = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    private readonly bool _loaded;

    private SpModNeighbours? _neighbours;
    private int _refreshIsDue;

    // Whether the copies of the app on this network add up their requests.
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
            AppPaths.DataDirectory);
    }

    // Must be called on the UI thread, once.
    public void Start()
    {
        AppServices.SpModApi.Traffic.AskToCarryOn = AskToCarryOnAsync;
        Usage.Changed += (_, _) => RefreshSoon();
        _every.Tick += (_, _) => Refresh();
        _every.Start();
        ShareOnTheNetwork();
        Refresh();
        AppLog.Info("Http", $"{Usage.Total} API request(s) to sp-mod today, {Usage.ThisPc} from this PC; starts again at {Usage.StartsAgainAt.ToLocalTime():yyyy-MM-dd HH:mm}");
    }

    public void Stop()
    {
        _every.Stop();
        _neighbours?.Dispose();
        Usage.Save();
    }

    public int Sent => Usage.Total;

    public string Ticker => string.Join(" / ", Sent.ToString("N0"), SpModBudget.Ceiling.ToString("N0"));

    public bool IsHigh => Sent is >= SpModBudget.AutomaticStops and < SpModBudget.AsksFrom;

    public bool IsVeryHigh => Sent >= SpModBudget.AsksFrom;

    public string UsedLine => Text(Strings.Usage_UsedFormat, Sent, SpModBudget.Ceiling, StartsAgain);

    private static string StartsAgain => ApiProblems.Clock(Usage.StartsAgainAt);

    public string? SplitLine => AddsNetwork && Usage.NetworkCopies > 0
        ? Text(Strings.Usage_SplitFormat, Usage.ThisPc, Usage.Network)
        : null;

    public string LimitsLine =>
        Text(Strings.Usage_LimitsFormat, SpModBudget.AutomaticStops, SpModBudget.AsksFrom, SpModBudget.Stops);

    public string ToolTip => string.Join(Environment.NewLine, new[] { UsedLine, SplitLine, LimitsLine }.OfType<string>());

    public string OptionsHint => Text(Strings.Options_UsageHintFormat, SpModBudget.Ceiling);

    public string? NetworkLine =>
        !AddsNetwork ? null
        : _neighbours is null ? Text(Strings.Options_UsageNetworkFailedFormat, SpModNeighbours.Port)
        : Usage.NetworkCopies == 0 ? Strings.Options_UsageNetworkNone
        : Text(Strings.Options_UsageNetworkHeardFormat, Usage.NetworkCopies, Usage.Network);

    partial void OnAddsNetworkChanged(bool value)
    {
        if (!_loaded) return;

        var settings = _settings.Load();
        settings.AddNetworkRequests = value;
        _settings.Save(settings);
        AppLog.Info("Http", value ? "adding up requests on this network switched on" : "adding up requests on this network switched off");

        ShareOnTheNetwork();
        Refresh();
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

    private void Refresh() => OnPropertyChanged(string.Empty);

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
            AppLog.Info("Http", $"{sent} API requests today and nobody to ask, so nothing more is sent");
            return false;
        }

        var others = Usage.Network;
        var yes = AskWindow.Show(new AskRequest
        {
            Title = Strings.Usage_AskTitle,
            Lead = Text(Strings.Usage_AskLeadFormat, sent, SpModBudget.Ceiling),
            Detail =
            [
                others > 0 ? Text(Strings.Usage_AskOthersFormat, others) : Strings.Usage_AskOthersUnseen,
                Text(Strings.Usage_AskStopsFormat, SpModBudget.Stops, StartsAgain),
            ],
            First = Strings.Usage_AskCarryOn,
            Default = AskChoice.Cancel,
        }) == AskChoice.First;

        AppLog.Info("Http", $"{sent} API requests today: the user chose {(yes ? "to carry on" : "not to send more")}");
        return yes;
    }
}
