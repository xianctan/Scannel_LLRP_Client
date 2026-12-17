using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Llrp.Protocol;

namespace Llrp.Transport;

public sealed class TcpLlrpConnection(
    int maximumMessageLength = LlrpMessageCodec.DefaultMaximumMessageLength,
    TimeSpan? connectTimeout = null,
    ILlrpAddressResolver? addressResolver = null)
    : ILlrpConnection
{
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumAddressAttemptTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ResolutionRetryDelay = TimeSpan.FromMilliseconds(250);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly TimeSpan _connectTimeout = connectTimeout ?? DefaultConnectTimeout;
    private readonly ILlrpAddressResolver _addressResolver =
        addressResolver ?? LocalNameAwareAddressResolver.Default;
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

        if (_connectTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout), "Connection timeout must be positive.");
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_connectTimeout);

        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var resolutionAttempts = 0;
        var addressAttempts = 0;
        while (!timeoutSource.IsCancellationRequested)
        {
            IPAddress[] addresses;
            try
            {
                resolutionAttempts++;
                addresses = await _addressResolver.ResolveAsync(host, timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException exception)
            {
                failures["DNS"] = exception.Message;
                addresses = [];
            }

            var candidates = addresses
                .Distinct()
                .OrderBy(AddressPreference)
                .ToArray();
            if (candidates.Length == 0)
            {
                failures["DNS"] = "no addresses returned";
            }

            foreach (var address in candidates)
            {
                addressAttempts++;
                var endpoint = FormatEndpoint(address, port);
                var client = new TcpClient(address.AddressFamily) { NoDelay = true };
                using var attemptSource = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token);
                attemptSource.CancelAfter(MaximumAddressAttemptTime);
                try
                {
                    await client.ConnectAsync(address, port, attemptSource.Token).ConfigureAwait(false);
                    _client = client;
                    _stream = client.GetStream();
                    return;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    failures[endpoint] = "timed out";
                }
                catch (SocketException exception)
                {
                    failures[endpoint] = exception.SocketErrorCode.ToString();
                }
                finally
                {
                    if (!client.Connected)
                    {
                        client.Dispose();
                    }
                }

                if (timeoutSource.IsCancellationRequested)
                {
                    break;
                }
            }

            if (timeoutSource.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await Task.Delay(ResolutionRetryDelay, timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var detail = failures.Count == 0
            ? "No resolved address accepted the connection."
            : string.Join("; ", failures.Select(failure => $"{failure.Key}: {failure.Value}"));
        throw new TimeoutException(
            $"Could not connect to LLRP reader '{host}:{port}' within {_connectTimeout.TotalSeconds:g} seconds " +
            $"after {resolutionAttempts} resolution and {addressAttempts} address attempts. {detail}");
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

    private static int AddressPreference(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv6LinkLocal)
        {
            return 0;
        }

        return address.AddressFamily == AddressFamily.InterNetwork ? 1 : 2;
    }

    private static string FormatEndpoint(IPAddress address, int port) =>
        address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{address}]:{port}"
            : $"{address}:{port}";
}

