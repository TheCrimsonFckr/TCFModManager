using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.ServerMap.Hosting;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public enum SharingState
{
    Off,
    WaitingForServer,
    Starting,
    Sharing,
    AddonShares,
    PortInUse,
    NoCertificate,
    Failed,
}

// OPEN-101: this machine's app answering the players who connect to its server, while the switch is
// on and the server is running. Options, the Server map page and Publish read the one instance.
public sealed partial class ServerSharingViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) => LocalizationService.Text(format, values);

    private readonly SettingsService _settings = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly bool _loaded;

    private ServerMapListener? _listener;
    private CancellationTokenSource? _latest;
    private (string? Exe, bool Running) _seen;
    private string? _failure;

    [ObservableProperty]
    private bool _isOn;

    // Empty means SPT's port plus one.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Line))]
    private string _portInput = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Line))]
    [NotifyPropertyChangedFor(nameof(HasLine))]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private SharingState _state;

    public ServerSharingViewModel()
    {
        var stored = _settings.Load().ServerMap;
        _isOn = stored.ShareFromApp;
        _portInput = stored.SharePort?.ToString() ?? "";
        _loaded = true;
    }

    public bool HasServer => AppServices.Play.Server?.Exists == true || AppServices.ServerMap.IsServerOwner;

    public bool HasLine => State != SharingState.Off;

    // Named to match the shared ErrorText style.
    public bool HasError => State is SharingState.PortInUse or SharingState.NoCertificate or SharingState.Failed;

    public string PortHint => Text(Strings.Sharing_PortHintFormat, ServerMapEndpoint.DefaultSharingPort(SptAddress().Port));

    public string Line => State switch
    {
        SharingState.WaitingForServer or SharingState.Starting => Strings.Sharing_Waiting,
        SharingState.Sharing => Text(Strings.Sharing_OnFormat, Port),
        SharingState.AddonShares => Strings.Sharing_AddonShares,
        SharingState.PortInUse => Text(Strings.Sharing_PortInUseFormat, Port),
        SharingState.NoCertificate => Strings.Sharing_NoCertificate,
        SharingState.Failed => Text(Strings.Sharing_FailedFormat, _failure),
        _ => "",
    };

    private int Port => int.TryParse(PortInput.Trim(), out var port) && port is > 0 and <= 65535
        ? port
        : ServerMapEndpoint.DefaultSharingPort(SptAddress().Port);

    private static (string Host, int Port) SptAddress()
    {
        var address = SptDirectLaunch.ServerAddress(AppServices.Play.Server?.ExePath);
        var colon = address.LastIndexOf(':');
        return (address[..colon].Trim('[', ']'), int.Parse(address[(colon + 1)..]));
    }

    // Must be called on the UI thread, once.
    public void Start()
    {
        AppServices.Play.PropertyChanged += OnPlayChanged;
        _seen = Seen();
        _ = EvaluateAsync();
    }

    // The app is closing.
    public void Stop()
    {
        _latest?.Cancel();
        if (Interlocked.Exchange(ref _listener, null) is { } listener)
            Task.Run(async () => await listener.DisposeAsync()).Wait(TimeSpan.FromSeconds(3));
    }

    private static (string?, bool) Seen() => (AppServices.Play.Server?.ExePath, AppServices.Play.IsServerRunning);

    private void OnPlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlayViewModel.Server) or nameof(PlayViewModel.IsServerRunning))) return;

        var seen = Seen();
        if (seen == _seen) return;

        _seen = seen;
        OnPropertyChanged(nameof(HasServer));
        OnPropertyChanged(nameof(PortHint));
        _ = EvaluateAsync();
    }

    partial void OnIsOnChanged(bool value)
    {
        if (!_loaded) return;

        if (value) PrepareFolder();

        var settings = _settings.Load();
        settings.ServerMap.ShareFromApp = value;
        _settings.Save(settings);
        AppLog.Info("ServerMap", value ? "sharing from the app switched on" : "sharing from the app switched off");

        AppServices.ServerMap.RefreshLocalKey();
        OnPropertyChanged(nameof(HasServer));
        _ = EvaluateAsync();
    }

    partial void OnPortInputChanged(string value)
    {
        if (!_loaded) return;

        var settings = _settings.Load();
        settings.ServerMap.SharePort = int.TryParse(value.Trim(), out var port) && port is > 0 and <= 65535 ? port : null;
        _settings.Save(settings);
        _ = EvaluateAsync();
    }

    // A host who never had the addon starts on this network only, with a key ready to hand out.
    private void PrepareFolder()
    {
        try
        {
            var installPath = _settings.Load().SptInstallPath;
            var isNew = !ServerMapKeyFile.TryFind(installPath, out _);
            var directory = ServerMapConfigFolder.FindOrCreate(installPath);
            var switches = Path.Combine(directory, ServerMapServerSettings.FileName);
            if (isNew && !File.Exists(switches)) ServerMapServerSettings.TryWriteLanOnly(switches, true);
            HostKey.Current(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ServerMap", $"couldn't make the sharing folder: {ex.Message}");
        }
    }

    private async Task EvaluateAsync()
    {
        _latest?.Cancel();
        var mine = _latest = new CancellationTokenSource();

        await _gate.WaitAsync();
        try
        {
            if (mine.IsCancellationRequested) return;

            if (Interlocked.Exchange(ref _listener, null) is { } old)
            {
                await Task.Run(async () => await old.DisposeAsync());
                AppLog.Info("ServerMap", $"stopped sharing on port {old.Port}");
            }

            if (!IsOn) State = SharingState.Off;
            else if (AppServices.Play.Server?.ExePath is not { } exe || !AppServices.Play.IsServerRunning) State = SharingState.WaitingForServer;
            else await ShareAsync(exe, mine.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ShareAsync(string exe, CancellationToken ct)
    {
        State = SharingState.Starting;

        if (!await SptServerReadiness.WaitUntilListeningAsync(
                SptServerReadiness.PortsFor(exe), TimeSpan.FromMinutes(10), () => AppServices.Play.IsServerRunning, ct))
        {
            State = SharingState.WaitingForServer;
            return;
        }

        var spt = SptAddress();
        using (var client = ServerMapClient.TryCreate(new ServerMapEndpoint(spt.Host, spt.Port)))
        {
            if (client is not null && await client.HelloAsync(ct) is { Found: true, Hello.IsApp: false })
            {
                State = SharingState.AddonShares;
                AppLog.Info("ServerMap", "the Server Map addon is sharing this server, so the app isn't");
                return;
            }
        }

        var serverDirectory = Path.GetDirectoryName(exe)!;
        var directory = ServerMapConfigFolder.FindOrCreate(_settings.Load().SptInstallPath);
        var version = AppServices.SptEnvironment.InstalledVersion;
        var port = Port;

        var started = await Task.Run(async () =>
        {
            if (SptCertificate.Load(serverDirectory) is not { } certificate) return null;
            var host = new ServerMapHost(directory, Path.Combine(serverDirectory, "user", "profiles"), version);
            return await ServerMapListener.StartAsync(host, port, certificate, ct);
        }, ct);

        if (started?.Listener is null)
        {
            _failure = started?.Error?.Message;
            State = started?.Problem switch
            {
                null => SharingState.NoCertificate,
                ListenProblem.PortInUse => SharingState.PortInUse,
                _ => SharingState.Failed,
            };
            AppLog.Warn("ServerMap", $"couldn't share on port {port}: {State} {_failure}");
            return;
        }

        _listener = started.Listener;
        State = SharingState.Sharing;
        AppLog.Info("ServerMap", $"sharing on port {port}");

        AppServices.PublishProfilePlaylists(AppServices.ModLists.Load());

        var map = AppServices.ServerMap;
        if (map is { IsPageEnabled: true, IsConfigured: true, IsConnected: false, IsBusy: false }) _ = map.ConnectAsync();
    }
}
