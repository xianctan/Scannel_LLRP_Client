using Llrp.Protocol;

namespace Llrp.Transport;

public interface ILlrpConnection : IAsyncDisposable
{
    bool IsConnected { get; }
    ValueTask ConnectAsync(string host, int port = 5084, CancellationToken cancellationToken = default);
    ValueTask SendAsync(LlrpMessage message, CancellationToken cancellationToken = default);
    ValueTask<LlrpMessage> ReceiveAsync(CancellationToken cancellationToken = default);
}

