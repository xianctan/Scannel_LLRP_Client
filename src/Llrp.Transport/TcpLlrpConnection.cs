using System.Buffers.Binary;
using System.Net.Sockets;
using Llrp.Protocol;

namespace Llrp.Transport;

public sealed class TcpLlrpConnection(int maximumMessageLength = LlrpMessageCodec.DefaultMaximumMessageLength)
    : ILlrpConnection
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;

    public bool IsConnected => _client?.Connected == true && _stream is not null;

    public async ValueTask ConnectAsync(string host, int port = 5084, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        if (_client is not null)
        {
            throw new InvalidOperationException("This connection has already been used.");
        }

        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            _client = client;
            _stream = client.GetStream();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async ValueTask SendAsync(LlrpMessage message, CancellationToken cancellationToken = default)
    {
        var stream = GetStream();
        var bytes = LlrpMessageCodec.Encode(message);
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async ValueTask<LlrpMessage> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        var stream = GetStream();
        var header = new byte[LlrpMessage.HeaderLength];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);

        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(2));
        if (declaredLength < LlrpMessage.HeaderLength || declaredLength > maximumMessageLength)
        {
            throw new LlrpProtocolException($"Invalid LLRP message length: {declaredLength}.");
        }

        var messageBytes = new byte[declaredLength];
        header.CopyTo(messageBytes, 0);
        await stream.ReadExactlyAsync(messageBytes.AsMemory(LlrpMessage.HeaderLength), cancellationToken).ConfigureAwait(false);
        return LlrpMessageCodec.Decode(messageBytes, maximumMessageLength);
    }

    public async ValueTask DisposeAsync()
    {
        if (_stream is not null)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }

        _client?.Dispose();
        _sendLock.Dispose();
        _stream = null;
        _client = null;
    }

    private NetworkStream GetStream() =>
        _stream ?? throw new InvalidOperationException("The LLRP connection is not connected.");
}

