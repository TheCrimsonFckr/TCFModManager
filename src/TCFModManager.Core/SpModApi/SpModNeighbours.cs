using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.SpModApi;

//
// Tells the other copies of the app on this network how many requests this PC has sent to sp-mod, and
// takes in what they say (OPEN-102 S5). The counts and a made-up id for each copy, and nothing else.
//
public sealed class SpModNeighbours : IDisposable
{
    public const int Port = 46969;

    private const int LargestMessage = 16 * 1024;

    private static readonly TimeSpan SayEvery = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SayAtMostEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RestAfterError = TimeSpan.FromSeconds(5);

    private readonly SpModUsage _usage;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _somethingToSay = new(1, 1);
    private readonly Socket _socket;

    // Until the first message has gone out.
    private bool _asks = true;

    private SpModNeighbours(SpModUsage usage, Socket socket)
    {
        _usage = usage;
        _socket = socket;
    }

    // Null when the port can't be opened.
    public static SpModNeighbours? Start(SpModUsage usage)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.EnableBroadcast = true;
            socket.Bind(new IPEndPoint(IPAddress.Any, Port));
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            AppLog.Warn("Http", $"not sharing the request count on this network: {ex.Message}");
            return null;
        }

        var neighbours = new SpModNeighbours(usage, socket);
        usage.Changed += neighbours.OnChanged;
        _ = Task.Run(neighbours.ListenAsync);
        _ = Task.Run(neighbours.SayAsync);
        AppLog.Info("Http", "sharing the request count with other copies on this network");
        return neighbours;
    }

    private void OnChanged(object? sender, EventArgs e) => SaySomething();

    private void SaySomething()
    {
        try
        {
            if (_somethingToSay.CurrentCount == 0) _somethingToSay.Release();
        }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
        {
        }
    }

    private async Task ListenAsync()
    {
        var buffer = new byte[LargestMessage];

        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var got = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _stop.Token).ConfigureAwait(false);
                if (got.RemoteEndPoint is not IPEndPoint from || !IsOnThisNetwork(from.Address, Networks())) continue;
                if (_usage.Heard(buffer.AsSpan(0, got.ReceivedBytes)) == true)
                {
                    AppLog.Info("Http", $"another copy on this network, {_usage.NetworkCopies} in all; {_usage.Total} API request(s) in 24 hours between them");
                    SaySomething();
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                AppLog.Debug("Http", $"listening for other copies: {ex.Message}");
                await RestAsync(RestAfterError).ConfigureAwait(false);
            }
        }
    }

    private async Task SayAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await _somethingToSay.WaitAsync(SayEvery, _stop.Token).ConfigureAwait(false);
                var message = Encoding.UTF8.GetBytes(_usage.ToMessage(_asks));

                foreach (var network in Networks())
                {
                    try
                    {
                        await _socket.SendToAsync(message, SocketFlags.None, new IPEndPoint(BroadcastOf(network), Port), _stop.Token).ConfigureAwait(false);
                        _asks = false;
                    }
                    catch (SocketException ex)
                    {
                        AppLog.Debug("Http", $"telling other copies: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            await RestAsync(SayAtMostEvery).ConfigureAwait(false);
        }
    }

    private async Task RestAsync(TimeSpan time)
    {
        try
        {
            await Task.Delay(time, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    // ---- networks ----

    // The IPv4 networks with a way out to the internet, which leaves out virtual ones.
    private static List<(IPAddress Address, IPAddress Mask)> Networks()
    {
        try
        {
            return
            [
                .. NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp))
                    .Select(n => n.GetIPProperties())
                    .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                    .SelectMany(p => p.UnicastAddresses)
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask is { } mask && !mask.Equals(IPAddress.Any))
                    .Select(a => (a.Address, a.IPv4Mask)),
            ];
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    internal static IPAddress BroadcastOf((IPAddress Address, IPAddress Mask) network)
    {
        var address = network.Address.GetAddressBytes();
        var mask = network.Mask.GetAddressBytes();
        return new IPAddress([.. address.Select((b, i) => (byte)(b | ~mask[i]))]);
    }

    internal static bool IsOnThisNetwork(IPAddress from, IReadOnlyList<(IPAddress Address, IPAddress Mask)> networks)
    {
        var other = from.MapToIPv4().GetAddressBytes();
        return networks.Any(n =>
        {
            var address = n.Address.GetAddressBytes();
            var mask = n.Mask.GetAddressBytes();
            return Enumerable.Range(0, 4).All(i => (address[i] & mask[i]) == (other[i] & mask[i]));
        });
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _usage.Changed -= OnChanged;
        _stop.Cancel();
        _socket.Dispose();
    }
}
