using System.Net;
using System.Net.Sockets;

namespace Llrp.Transport;

public interface ILlrpAddressResolver
{
    ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}

public sealed class SystemLlrpAddressResolver : ILlrpAddressResolver
{
    public static SystemLlrpAddressResolver Instance { get; } = new();

    private SystemLlrpAddressResolver()
    {
    }

    public async ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// The resolver the client uses by default. A plain name goes to the system. A ".local" name
/// is asked of the system and of multicast DNS at the same moment, and the first answer wins,
/// because some Windows machines cannot resolve ".local" names at all and others take seconds
/// to give up.
/// </summary>
public sealed class LocalNameAwareAddressResolver(ILlrpAddressResolver system, ILlrpAddressResolver multicast)
    : ILlrpAddressResolver
{
    public static LocalNameAwareAddressResolver Default { get; } =
        new(SystemLlrpAddressResolver.Instance, new MdnsAddressResolver());

    public static bool IsLocalName(string host) =>
        !IPAddress.TryParse(host, out _)
        && MdnsMessage.NormalizeName(host).EndsWith(".local", StringComparison.Ordinal);

    public async ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (!IsLocalName(host))
        {
            return await system.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new List<Task<(IPAddress[] Addresses, Exception? Error)>>
        {
            Attempt(system, host, stop.Token),
            Attempt(multicast, host, stop.Token),
        };

        Exception? firstError = null;
        while (pending.Count > 0)
        {
            var finished = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(finished);
            cancellationToken.ThrowIfCancellationRequested();
            var (addresses, error) = await finished.ConfigureAwait(false);
            if (addresses.Length > 0)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                return addresses;
            }

            firstError ??= error;
        }

        throw firstError as SocketException ?? new SocketException((int)SocketError.HostNotFound);
    }

    private static async Task<(IPAddress[] Addresses, Exception? Error)> Attempt(
        ILlrpAddressResolver resolver, string host, CancellationToken cancellationToken)
    {
        try
        {
            return (await resolver.ResolveAsync(host, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception exception)
        {
            return ([], exception);
        }
    }
}
