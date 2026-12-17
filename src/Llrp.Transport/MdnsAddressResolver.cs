using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Llrp.Transport;

/// <summary>
/// Looks a ".local" name up with multicast DNS, without help from the operating system.
/// Windows does not always do this itself (work laptops, VPN software), so the client asks
/// the network directly. The question goes out on every network the machine is on, and the
/// first reader that answers wins.
/// </summary>
public sealed class MdnsAddressResolver : ILlrpAddressResolver
{
    public static readonly IPEndPoint MulticastGroup = new(IPAddress.Parse("224.0.0.251"), 5353);

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan AnswerGrace = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan[] SendTimes =
        [TimeSpan.Zero, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(900)];
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(30);

    private readonly Func<IReadOnlyList<Route>> _routes;
    private readonly TimeSpan _timeout;
    private readonly ConcurrentDictionary<string, (IPAddress[] Addresses, DateTime Expires)> _cache = new();

    public MdnsAddressResolver(Func<IReadOnlyList<Route>>? routes = null, TimeSpan? timeout = null)
    {
        _routes = routes ?? FindRoutes;
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>One way to send the question: from this local address, to this destination.</summary>
    /// <param name="LocalAddress">The IPv4 address of the network card to send from.</param>
    /// <param name="Destination">Where to send the question (the multicast group, except in tests).</param>
    /// <param name="Ipv6ScopeId">The card's IPv6 interface number, so a link-local answer can be used.</param>
    public sealed record Route(IPAddress LocalAddress, IPEndPoint Destination, int Ipv6ScopeId);

    public async ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        var name = MdnsMessage.NormalizeName(host);
        if (_cache.TryGetValue(name, out var cached) && cached.Expires > DateTime.UtcNow)
        {
            return cached.Addresses;
        }

        var routes = _routes();
        if (routes.Count == 0)
        {
            throw new SocketException((int)SocketError.NetworkUnreachable);
        }

        var query = MdnsMessage.BuildQueries(name);
        var found = new ConcurrentQueue<IPAddress>();
        var firstAnswer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workers = routes
            .Select(route => AskAsync(route, query, name, found, firstAnswer, stop.Token))
            .ToArray();

        try
        {
            var finished = await Task.WhenAny(firstAnswer.Task, Task.Delay(_timeout, cancellationToken))
                .ConfigureAwait(false);
            if (finished == firstAnswer.Task)
            {
                await Task.Delay(AnswerGrace, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(workers).ConfigureAwait(false);
        }

        var addresses = found.Distinct().ToArray();
        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        _cache[name] = (addresses, DateTime.UtcNow + CacheTime);
        return addresses;
    }

    private static async Task AskAsync(
        Route route,
        byte[][] query,
        string name,
        ConcurrentQueue<IPAddress> found,
        TaskCompletionSource firstAnswer,
        CancellationToken cancellationToken)
    {
        Socket socket;
        try
        {
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        }
        catch (SocketException)
        {
            return;
        }

        using (socket)
        {
            try
            {
                socket.Bind(new IPEndPoint(route.LocalAddress, 0));
                if (IsMulticast(route.Destination.Address))
                {
                    socket.SetSocketOption(
                        SocketOptionLevel.IP, SocketOptionName.MulticastInterface, route.LocalAddress.GetAddressBytes());
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                }
            }
            catch (SocketException)
            {
                return; // a card that cannot send multicast is simply skipped
            }

            var sender = SendAsync(socket, route.Destination, query, cancellationToken);
            var receiver = ReceiveAsync(socket, route, name, found, firstAnswer, cancellationToken);
            await Task.WhenAll(sender, receiver).ConfigureAwait(false);
        }
    }

    private static async Task SendAsync(
        Socket socket, IPEndPoint destination, byte[][] query, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        try
        {
            foreach (var at in SendTimes)
            {
                var wait = at - (DateTime.UtcNow - started);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                }

                foreach (var packet in query)
                {
                    await socket.SendToAsync(packet, SocketFlags.None, destination, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static async Task ReceiveAsync(
        Socket socket,
        Route route,
        string name,
        ConcurrentQueue<IPAddress> found,
        TaskCompletionSource firstAnswer,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[9000];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, remote, cancellationToken)
                    .ConfigureAwait(false);
                var addresses = MdnsMessage.ParseAddresses(buffer.AsSpan(0, result.ReceivedBytes), name);
                if (addresses.Count == 0)
                {
                    continue;
                }

                foreach (var address in addresses)
                {
                    found.Enqueue(WithScope(address, route.Ipv6ScopeId));
                }

                firstAnswer.TrySetResult();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static IPAddress WithScope(IPAddress address, int scopeId) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv6LinkLocal && scopeId > 0
            ? new IPAddress(address.GetAddressBytes(), scopeId)
            : address;

    private static bool IsMulticast(IPAddress address) => (address.GetAddressBytes()[0] & 0xF0) == 0xE0;

    private static IReadOnlyList<Route> FindRoutes()
    {
        var routes = new List<Route>();
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (card.OperationalStatus != OperationalStatus.Up
                || card.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel
                || !card.SupportsMulticast)
            {
                continue;
            }

            var properties = card.GetIPProperties();
            var scopeId = 0;
            try
            {
                scopeId = properties.GetIPv6Properties().Index;
            }
            catch (NetworkInformationException)
            {
            }

            foreach (var address in properties.UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    routes.Add(new Route(address.Address, MulticastGroup, scopeId));
                }
            }
        }

        return routes;
    }
}
