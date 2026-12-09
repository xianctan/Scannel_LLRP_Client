using System.Net;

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
