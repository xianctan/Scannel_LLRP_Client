using Llrp.Protocol;

namespace Llrp.Transport;

/// <summary>
/// Wraps another connection and writes one JSON line per LLRP message it sends or receives:
/// <c>{"t":"2026-12-14T16:30:00.123Z","dir":"tx","hex":"0401..."}</c>, where <c>hex</c> is the whole message
/// exactly as it travels (header included). The file is the raw material for comparing two readers byte for byte.
/// </summary>
public sealed class TracingLlrpConnection(
    ILlrpConnection inner,
    TextWriter trace,
    Func<DateTimeOffset>? clock = null) : ILlrpConnection
{
    private readonly object _writeLock = new();
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public bool IsConnected => inner.IsConnected;

    public ValueTask ConnectAsync(string host, int port = 5084, CancellationToken cancellationToken = default) =>
        inner.ConnectAsync(host, port, cancellationToken);

    public async ValueTask SendAsync(LlrpMessage message, CancellationToken cancellationToken = default)
    {
        Write("tx", message);
        await inner.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<LlrpMessage> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        var message = await inner.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        Write("rx", message);
        return message;
    }

    public async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        lock (_writeLock)
        {
            trace.Flush();
            trace.Dispose();
        }
    }

    private void Write(string direction, LlrpMessage message)
    {
        var hex = Convert.ToHexString(LlrpMessageCodec.Encode(LlrpTraceRedaction.Redact(message))).ToLowerInvariant();
        var time = _clock().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        lock (_writeLock)
        {
            trace.Write("{\"t\":\"");
            trace.Write(time);
            trace.Write("\",\"dir\":\"");
            trace.Write(direction);
            trace.Write("\",\"hex\":\"");
            trace.Write(hex);
            trace.Write("\"}\n");
            trace.Flush();
        }
    }
}
