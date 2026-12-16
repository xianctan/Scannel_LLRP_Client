using System.Collections.Concurrent;
using System.Threading.Channels;
using Llrp.Protocol;
using Llrp.Transport;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public sealed class LlrpReaderSession : IAsyncDisposable
{
    private readonly ILlrpConnection _connection;
    private readonly ConcurrentDictionary<uint, PendingRequest> _pending = new();
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<TagAccessResult>> _pendingAccess = new();
    private readonly Channel<LlrpMessage> _notifications = Channel.CreateBounded<LlrpMessage>(
        new BoundedChannelOptions(1_024)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = true
        });
    private readonly Channel<TagObservation> _tagObservations = Channel.CreateBounded<TagObservation>(
        new BoundedChannelOptions(8_192)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = true
        });
    private readonly SemaphoreSlim _inventoryGate = new(1, 1);
    private readonly SemaphoreSlim _accessGate = new(1, 1);
    private readonly HashSet<uint> _activeRoSpecs = [];
    private readonly ConcurrentDictionary<uint, CancellationTokenSource> _timedInventoryCleanup = new();
    // ROSpecs that start by the client and end on an input: the reader ends them, so the session learns of it from the ROSpec event.
    private readonly ConcurrentDictionary<uint, byte> _endsOnInput = new();
    private (bool Gpi, bool RoSpec, bool AiSpec) _eventChoice;
    private readonly CancellationTokenSource _lifetime = new();
    private ReaderRoSpec[] _configuredRoSpecs = [];
    private ReaderAntennaProperties[] _antennaProperties = [];
    private Task? _receiveLoop;
    private int _nextMessageId;

    public LlrpReaderSession(ILlrpConnection connection)
    {
        _connection = connection;
    }

    public ReaderConnectionState State { get; private set; } = ReaderConnectionState.Disconnected;
    public ReaderEndpoint? Endpoint { get; private set; }
    public LlrpVersion ProtocolVersion { get; private set; } = LlrpVersion.Version1_0_1;
    public ReaderCapabilities? Capabilities { get; private set; }
    public ChannelReader<LlrpMessage> Notifications => _notifications.Reader;
    public ChannelReader<TagObservation> TagObservations => _tagObservations.Reader;
    public IReadOnlyList<ReaderRoSpec> ConfiguredRoSpecs => _configuredRoSpecs;
    public IReadOnlyList<ReaderAntennaProperties> AntennaProperties => _antennaProperties;
    public IReadOnlyCollection<uint> ActiveRoSpecIds
    {
        get
        {
            lock (_activeRoSpecs)
            {
                return _activeRoSpecs.ToArray();
            }
        }
    }

    public async Task ConnectAsync(ReaderEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        if (State is not ReaderConnectionState.Disconnected)
        {
            throw new InvalidOperationException($"Cannot connect while the reader is {State}.");
        }

        State = ReaderConnectionState.Connecting;
        Endpoint = endpoint;
        try
        {
            await _connection.ConnectAsync(endpoint.Host, endpoint.Port, cancellationToken).ConfigureAwait(false);
            State = ReaderConnectionState.Connected;
            _receiveLoop = ReceiveLoopAsync(_lifetime.Token);
        }
        catch
        {
            State = ReaderConnectionState.Faulted;
            throw;
        }
    }

    public async Task InitializeAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ProtocolVersion = await NegotiateProtocolVersionAsync(timeout, cancellationToken).ConfigureAwait(false);
        var response = await RequestAsync(
            LlrpMessageType.GetReaderCapabilities,
            LlrpMessageType.GetReaderCapabilitiesResponse,
            LlrpMessageBodies.EncodeGetReaderCapabilities(LlrpRequestedCapabilities.All),
            timeout,
            ProtocolVersion,
            cancellationToken).ConfigureAwait(false);
        Capabilities = LlrpReaderCapabilitiesDecoder.Decode(response);
        await RefreshConfiguredRoSpecsAsync(timeout, cancellationToken).ConfigureAwait(false);
        try
        {
            await RefreshAntennaPropertiesAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (LlrpProtocolException)
        {
            // AntennaProperties is optional in LLRP. Keep the connection usable when a reader omits it.
            _antennaProperties = [];
        }
    }

    public async Task<IReadOnlyList<ReaderAntennaProperties>> RefreshAntennaPropertiesAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var response = await RequestAsync(
            LlrpMessageType.GetReaderConfig,
            LlrpMessageType.GetReaderConfigResponse,
            LlrpMessageBodies.EncodeGetReaderConfig(LlrpRequestedConfiguration.AntennaProperties),
            timeout,
            ProtocolVersion,
            cancellationToken).ConfigureAwait(false);
        _antennaProperties = LlrpAntennaPropertiesDecoder.Decode(response).ToArray();
        return _antennaProperties;
    }

    public async Task<IReadOnlyList<ReaderRoSpec>> RefreshConfiguredRoSpecsAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var response = await RequestAsync(
            LlrpMessageType.GetRoSpecs,
            LlrpMessageType.GetRoSpecsResponse,
            ReadOnlyMemory<byte>.Empty,
            timeout,
            ProtocolVersion,
            cancellationToken).ConfigureAwait(false);
        _configuredRoSpecs = LlrpRoSpecDecoder.Decode(response).ToArray();
        return _configuredRoSpecs;
    }

    public async Task<LlrpVersion> NegotiateProtocolVersionAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var discoveryResponse = await RequestAsync(
            LlrpMessageType.GetSupportedVersion,
            LlrpMessageType.GetSupportedVersionResponse,
            ReadOnlyMemory<byte>.Empty,
            timeout,
            LlrpVersion.Version1_1,
            cancellationToken).ConfigureAwait(false);

        if (discoveryResponse.Type is LlrpMessageType.ErrorMessage)
        {
            var error = LlrpMessageBodies.DecodeRequiredStatus(discoveryResponse.Payload.Span);
            // A reader that only speaks LLRP 1.0.1 either refuses the 1.1 header (UnsupportedVersion) or does not know the
            // 1.1 negotiation messages (UnsupportedMessage); both mean "use 1.0.1".
            if (error.Code is LlrpStatusCode.UnsupportedVersion or LlrpStatusCode.UnsupportedMessage)
            {
                return LlrpVersion.Version1_0_1;
            }

            throw new LlrpProtocolException($"Protocol-version discovery failed: {error.Code} {error.Description}".TrimEnd());
        }

        var versionResponse = LlrpMessageBodies.DecodeGetSupportedVersionResponse(discoveryResponse);
        EnsureSuccess(versionResponse.Status, "Protocol-version discovery");

        // Version 1.1 is the highest version for which the client currently implements all advertised behavior.
        var selected = (LlrpVersion)Math.Min((byte)versionResponse.SupportedVersion, (byte)LlrpVersion.Version1_1);
        if ((byte)selected < (byte)LlrpVersion.Version1_0_1)
        {
            throw new LlrpProtocolException($"Reader advertised invalid supported version {(byte)versionResponse.SupportedVersion}.");
        }

        var setResponse = await RequestAsync(
            LlrpMessageType.SetProtocolVersion,
            LlrpMessageType.SetProtocolVersionResponse,
            LlrpMessageBodies.EncodeSetProtocolVersion(selected),
            timeout,
            LlrpVersion.Version1_1,
            cancellationToken).ConfigureAwait(false);

        var setStatus = LlrpMessageBodies.DecodeRequiredStatus(setResponse.Payload.Span);
        EnsureSuccess(setStatus, "Setting protocol version");
        return selected;
    }

    public async Task StartInventoryAsync(
        InventoryPlan plan,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (Capabilities is null)
        {
            throw new InvalidOperationException("Initialize the reader before starting inventory.");
        }

        if (plan.EffectiveAntennaIds.Any(id => id > Capabilities.MaximumAntennas))
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "The inventory plan contains an unsupported antenna ID.");
        }

        foreach (var port in plan.GpiPorts)
        {
            if (port > (Capabilities.GpiCount ?? 0))
            {
                throw new ArgumentOutOfRangeException(nameof(plan), $"This reader has no input {port}.");
            }
        }

        if (plan.AntennaPowerSettings?.Any(setting => setting.AntennaId > Capabilities.MaximumAntennas) == true)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "A power setting contains an unsupported antenna ID.");
        }

        await _inventoryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var added = false;
        try
        {
            lock (_activeRoSpecs)
            {
                if (_activeRoSpecs.Contains(plan.RoSpecId))
                {
                    throw new InvalidOperationException($"ROSpec {plan.RoSpecId} is already active in this session.");
                }
            }

            await ExecuteCommandAsync(
                LlrpMessageType.AddRoSpec,
                LlrpMessageType.AddRoSpecResponse,
                LlrpInventoryMessageBuilder.BuildAddRoSpec(plan, Capabilities),
                timeout,
                cancellationToken).ConfigureAwait(false);
            added = true;

            if (plan.GpiStop is not null && !plan.StartsByItself)
            {
                // Nothing else tells the session that the input ended the ROSpec: ask the reader for ROSpec events.
                _endsOnInput[plan.RoSpecId] = 0;
                await SetEventNotificationsAsync(_eventChoice.Gpi, _eventChoice.RoSpec, _eventChoice.AiSpec, timeout, cancellationToken)
                    .ConfigureAwait(false);
            }

            await ExecuteRoSpecIdCommandAsync(
                LlrpMessageType.EnableRoSpec,
                LlrpMessageType.EnableRoSpecResponse,
                plan.RoSpecId,
                timeout,
                cancellationToken).ConfigureAwait(false);
            if (!plan.StartsByItself)
            {
                await ExecuteRoSpecIdCommandAsync(
                    LlrpMessageType.StartRoSpec,
                    LlrpMessageType.StartRoSpecResponse,
                    plan.RoSpecId,
                    timeout,
                    cancellationToken).ConfigureAwait(false);
            }

            lock (_activeRoSpecs)
            {
                _activeRoSpecs.Add(plan.RoSpecId);
            }

            if (plan.DurationMilliseconds is { } duration)
            {
                ScheduleTimedInventoryCleanup(plan.RoSpecId, duration, timeout);
            }
        }
        catch
        {
            _endsOnInput.TryRemove(plan.RoSpecId, out _);
            if (added)
            {
                await TryDeleteRoSpecAsync(plan.RoSpecId, timeout).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            _inventoryGate.Release();
        }
    }

    public async Task StopInventoryAsync(
        uint roSpecId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        await _inventoryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CancelTimedInventoryCleanup(roSpecId);
            _endsOnInput.TryRemove(roSpecId, out _);
            lock (_activeRoSpecs)
            {
                if (!_activeRoSpecs.Contains(roSpecId))
                {
                    throw new InvalidOperationException($"ROSpec {roSpecId} is not active in this session.");
                }
            }

            try
            {
                await ExecuteRoSpecIdCommandAsync(
                    LlrpMessageType.StopRoSpec,
                    LlrpMessageType.StopRoSpecResponse,
                    roSpecId,
                    timeout,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (LlrpProtocolException)
            {
                // A ROSpec that ended by its own trigger (an AISpec duration, a tag observation, a ROSpec duration) is
                // not running any more and a reader refuses to stop it. Disable and delete still say whether it is gone.
            }

            await ExecuteRoSpecIdCommandAsync(
                LlrpMessageType.DisableRoSpec,
                LlrpMessageType.DisableRoSpecResponse,
                roSpecId,
                timeout,
                cancellationToken).ConfigureAwait(false);
            await ExecuteRoSpecIdCommandAsync(
                LlrpMessageType.DeleteRoSpec,
                LlrpMessageType.DeleteRoSpecResponse,
                roSpecId,
                timeout,
                cancellationToken).ConfigureAwait(false);

            lock (_activeRoSpecs)
            {
                _activeRoSpecs.Remove(roSpecId);
            }
        }
        finally
        {
            _inventoryGate.Release();
        }
    }

    public async Task<TidReadResult> ReadTidAsync(
        TidReadPlan plan,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var accessPlan = LlrpAccessMessageBuilder.ToAccessPlan(plan);
        var access = await ExecuteAccessAsync(accessPlan, timeout, timeout, cancellationToken).ConfigureAwait(false);
        var read = access.Results.FirstOrDefault(result => result.Kind == "read" && result.OpSpecId == plan.OpSpecId)
            ?? throw new LlrpProtocolException("The reader's access report has no result for the TID read.");
        return new TidReadResult(access.AccessSpecId, read.OpSpecId, access.Epc, (TidReadStatus)read.Code, read.DataHex);
    }

    /// <summary>
    /// How long to wait for the results of a plan: the reader waits up to about 3 s for the module per operation (a tag that
    /// does not answer takes longer), so reads get 5 s, everything else 8 s, added up for the operations and at most 30 s.
    /// </summary>
    public static TimeSpan DefaultAccessResultTimeout(TagAccessPlan plan) =>
        TimeSpan.FromSeconds(Math.Min(30, plan.Operations.Sum(operation => operation is ReadOperation ? 5 : 8)));

    /// <summary>
    /// Runs the operations of the plan on the tag whose EPC it names, in one AccessSpec that the reader deletes after one
    /// execution, and returns the results in the order of the operations. <paramref name="commandTimeout"/> bounds each
    /// request to the reader; <paramref name="resultTimeout"/> the wait for the report (default: <see cref="DefaultAccessResultTimeout"/>).
    /// </summary>
    public async Task<TagAccessResult> ExecuteAccessAsync(
        TagAccessPlan plan,
        TimeSpan commandTimeout,
        TimeSpan? resultTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        plan.Validate();
        if (Capabilities is null)
        {
            throw new InvalidOperationException("Initialize the reader before accessing tag memory.");
        }
        if (plan.AntennaId > Capabilities.MaximumAntennas)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "The tag access contains an unsupported antenna ID.");
        }
        lock (_activeRoSpecs)
        {
            if (_activeRoSpecs.Count == 0 || (plan.RoSpecId != 0 && !_activeRoSpecs.Contains(plan.RoSpecId)))
            {
                throw new InvalidOperationException("A matching inventory ROSpec must be active before accessing tag memory.");
            }
        }

        var addMessage = LlrpAccessMessageBuilder.BuildAddAccessSpec(plan);
        await _accessGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var completion = new TaskCompletionSource<TagAccessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var added = false;
        try
        {
            if (!_pendingAccess.TryAdd(plan.AccessSpecId, completion))
            {
                throw new InvalidOperationException($"AccessSpec {plan.AccessSpecId} already has a pending access.");
            }

            await ExecuteCommandAsync(
                LlrpMessageType.AddAccessSpec,
                LlrpMessageType.AddAccessSpecResponse,
                addMessage,
                commandTimeout,
                cancellationToken).ConfigureAwait(false);
            added = true;
            await ExecuteCommandAsync(
                LlrpMessageType.EnableAccessSpec,
                LlrpMessageType.EnableAccessSpecResponse,
                LlrpAccessMessageBuilder.BuildAccessSpecId(plan.AccessSpecId),
                commandTimeout,
                cancellationToken).ConfigureAwait(false);

            return await completion.Task.WaitAsync(resultTimeout ?? DefaultAccessResultTimeout(plan), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pendingAccess.TryRemove(plan.AccessSpecId, out _);
            if (added)
            {
                await TryDeleteAccessSpecAsync(plan.AccessSpecId, commandTimeout).ConfigureAwait(false);
            }
            _accessGate.Release();
        }
    }

    /// <summary>The state of the reader's inputs and outputs. Needs a reader that reports GPIO in its capabilities.</summary>
    public async Task<ReaderGpio> GetGpioAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var capabilities = Capabilities ?? throw new InvalidOperationException("Initialize the reader before reading its inputs.");
        var inputCount = capabilities.GpiCount ?? 0;
        var outputCount = capabilities.GpoCount ?? 0;
        if (inputCount == 0 && outputCount == 0)
        {
            throw new InvalidOperationException("The reader reports no inputs or outputs.");
        }

        var inputs = new List<GpiState>();
        var outputs = new List<GpoState>();
        if (inputCount > 0)
        {
            var response = await RequestAsync(
                LlrpMessageType.GetReaderConfig,
                LlrpMessageType.GetReaderConfigResponse,
                LlrpMessageBodies.EncodeGetReaderConfig(LlrpRequestedConfiguration.GpiPortCurrentState),
                timeout,
                ProtocolVersion,
                cancellationToken).ConfigureAwait(false);
            inputs.AddRange(LlrpGpioMessages.DecodeGpio(response).Inputs);
        }
        if (outputCount > 0)
        {
            var response = await RequestAsync(
                LlrpMessageType.GetReaderConfig,
                LlrpMessageType.GetReaderConfigResponse,
                LlrpMessageBodies.EncodeGetReaderConfig(LlrpRequestedConfiguration.GpoWriteData),
                timeout,
                ProtocolVersion,
                cancellationToken).ConfigureAwait(false);
            outputs.AddRange(LlrpGpioMessages.DecodeGpio(response).Outputs);
        }
        return new ReaderGpio(inputs, outputs);
    }

    /// <summary>Switches one output (1 to the reader's output count).</summary>
    public async Task SetGpoAsync(ushort port, bool on, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var outputCount = (Capabilities ?? throw new InvalidOperationException("Initialize the reader before switching an output.")).GpoCount ?? 0;
        if (port == 0 || port > outputCount)
        {
            throw new ArgumentOutOfRangeException(nameof(port), $"This reader has no output {port}.");
        }
        await ExecuteCommandAsync(
            LlrpMessageType.SetReaderConfig,
            LlrpMessageType.SetReaderConfigResponse,
            LlrpGpioMessages.BuildSetGpo(port, on),
            timeout,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Chooses which reader events arrive as READER_EVENT_NOTIFICATION (see <see cref="Notifications"/>).</summary>
    public async Task SetEventNotificationsAsync(bool gpi, bool rospec, bool aispec, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (State is not ReaderConnectionState.Connected)
        {
            throw new InvalidOperationException("The reader is not connected.");
        }
        // The session needs the ROSpec event for as long as a ROSpec ends on an input, whatever the caller asked for.
        var needRoSpec = rospec || !_endsOnInput.IsEmpty;
        await ExecuteCommandAsync(
            LlrpMessageType.SetReaderConfig,
            LlrpMessageType.SetReaderConfigResponse,
            LlrpGpioMessages.BuildSetEventNotifications(gpi, needRoSpec, aispec),
            timeout,
            cancellationToken).ConfigureAwait(false);
        _eventChoice = (gpi, rospec, aispec);
    }

    public async Task<LlrpMessage> RequestAsync(
        LlrpMessageType type,
        LlrpMessageType expectedResponseType,
        ReadOnlyMemory<byte> payload,
        TimeSpan timeout,
        LlrpVersion version = LlrpVersion.Version1_1,
        CancellationToken cancellationToken = default)
    {
        if (State is not ReaderConnectionState.Connected)
        {
            throw new InvalidOperationException("The reader is not connected.");
        }

        var messageId = unchecked((uint)Interlocked.Increment(ref _nextMessageId));
        var completion = new TaskCompletionSource<LlrpMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(messageId, new PendingRequest(expectedResponseType, completion)))
        {
            throw new InvalidOperationException($"Message ID {messageId} is already pending.");
        }

        try
        {
            await _connection.SendAsync(new LlrpMessage(version, type, messageId, payload), cancellationToken)
                .ConfigureAwait(false);
            return await completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(messageId, out _);
        }
    }

    public ValueTask SendAsync(
        LlrpMessageType type,
        ReadOnlyMemory<byte> payload,
        LlrpVersion version = LlrpVersion.Version1_1,
        CancellationToken cancellationToken = default)
    {
        var messageId = unchecked((uint)Interlocked.Increment(ref _nextMessageId));
        return _connection.SendAsync(new LlrpMessage(version, type, messageId, payload), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        uint[] activeRoSpecs;
        lock (_activeRoSpecs)
        {
            activeRoSpecs = _activeRoSpecs.ToArray();
        }

        if (State is ReaderConnectionState.Connected)
        {
            foreach (var roSpecId in activeRoSpecs)
            {
                try
                {
                    await StopInventoryAsync(roSpecId, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch
                {
                    // Continue closing the transport even when a reader no longer accepts commands.
                }
            }
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);

        if (_receiveLoop is not null)
        {
            try
            {
                await _receiveLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        State = ReaderConnectionState.Disconnected;
        _notifications.Writer.TryComplete();
        _tagObservations.Writer.TryComplete();
        foreach (var pending in _pending.Values)
        {
            pending.Completion.TrySetCanceled();
        }
        foreach (var pending in _pendingAccess.Values)
        {
            pending.TrySetCanceled();
        }

        _lifetime.Dispose();
        _inventoryGate.Dispose();
        _accessGate.Dispose();
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await _connection.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (message.Type is LlrpMessageType.Keepalive)
                {
                    await _connection.SendAsync(
                        new LlrpMessage(message.Version, LlrpMessageType.KeepaliveAck, message.MessageId, ReadOnlyMemory<byte>.Empty),
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (message.Type is LlrpMessageType.RoAccessReport)
                {
                    try
                    {
                        foreach (var result in LlrpAccessResultDecoder.Decode(message))
                        {
                            if (_pendingAccess.TryGetValue(result.AccessSpecId, out var completion))
                            {
                                completion.TrySetResult(result);
                            }
                        }
                    }
                    catch (LlrpProtocolException)
                    {
                        // A damaged access result must not end the session: the waiting access times out instead.
                    }
                    foreach (var observation in LlrpTagReportDecoder.Decode(message, DateTimeOffset.UtcNow))
                    {
                        _tagObservations.Writer.TryWrite(observation);
                    }
                }

                if (message.Type is LlrpMessageType.ReaderEventNotification && !_endsOnInput.IsEmpty)
                {
                    WatchForEndedRoSpecs(message);
                }

                if (_pending.TryGetValue(message.MessageId, out var pending) &&
                    (message.Type == pending.ExpectedResponseType || message.Type is LlrpMessageType.ErrorMessage) &&
                    _pending.TryRemove(message.MessageId, out _))
                {
                    pending.Completion.TrySetResult(message);
                }
                else
                {
                    _notifications.Writer.TryWrite(message);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            State = ReaderConnectionState.Faulted;
            _notifications.Writer.TryComplete(exception);
            _tagObservations.Writer.TryComplete(exception);
            foreach (var pending in _pending.Values)
            {
                pending.Completion.TrySetException(exception);
            }
        }
    }

    private static void EnsureSuccess(LlrpStatus status, string operation)
    {
        if (!status.IsSuccess)
        {
            throw new LlrpProtocolException($"{operation} failed: {status.Code} {status.Description}".TrimEnd());
        }
    }

    private async Task ExecuteRoSpecIdCommandAsync(
        LlrpMessageType requestType,
        LlrpMessageType responseType,
        uint roSpecId,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        await ExecuteCommandAsync(
            requestType,
            responseType,
            LlrpInventoryMessageBuilder.BuildRoSpecId(roSpecId),
            timeout,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteCommandAsync(
        LlrpMessageType requestType,
        LlrpMessageType responseType,
        ReadOnlyMemory<byte> payload,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var response = await RequestAsync(
            requestType,
            responseType,
            payload,
            timeout,
            ProtocolVersion,
            cancellationToken).ConfigureAwait(false);
        var status = LlrpMessageBodies.DecodeRequiredStatus(response.Payload.Span);
        EnsureSuccess(status, requestType.ToString());
    }

    private async Task TryDeleteRoSpecAsync(uint roSpecId, TimeSpan timeout)
    {
        try
        {
            await ExecuteRoSpecIdCommandAsync(
                LlrpMessageType.DeleteRoSpec,
                LlrpMessageType.DeleteRoSpecResponse,
                roSpecId,
                timeout,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original setup failure. Reconciliation will clean this ID after reconnect.
        }
    }

    private async Task TryDeleteAccessSpecAsync(uint accessSpecId, TimeSpan timeout)
    {
        try
        {
            await ExecuteCommandAsync(
                LlrpMessageType.DeleteAccessSpec,
                LlrpMessageType.DeleteAccessSpecResponse,
                LlrpAccessMessageBuilder.BuildAccessSpecId(accessSpecId),
                timeout,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Operation-count AccessSpecs may already have been deleted by the reader.
        }
    }

    private void ScheduleTimedInventoryCleanup(uint roSpecId, uint durationMilliseconds, TimeSpan timeout)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        if (!_timedInventoryCleanup.TryAdd(roSpecId, cancellation))
        {
            cancellation.Dispose();
            throw new InvalidOperationException($"ROSpec {roSpecId} already has a cleanup timer.");
        }

        _ = CleanupTimedInventoryAsync(roSpecId, durationMilliseconds, timeout, cancellation.Token);
    }

    private void WatchForEndedRoSpecs(LlrpMessage message)
    {
        IReadOnlyList<ReaderEvent> events;
        try
        {
            events = LlrpGpioMessages.DecodeEvents(message);
        }
        catch (LlrpProtocolException)
        {
            return;
        }

        foreach (var ended in events.Where(e => e is { Kind: "rospec", Name: "end", RoSpecId: not null }))
        {
            if (_endsOnInput.TryRemove(ended.RoSpecId!.Value, out _))
            {
                _ = CleanupEndedRoSpecAsync(ended.RoSpecId.Value);
            }
        }
    }

    /// <summary>A ROSpec the reader ended on an input is not running and not armed: remove it, so the session does not list it as active.</summary>
    private async Task CleanupEndedRoSpecAsync(uint roSpecId)
    {
        var timeout = TimeSpan.FromSeconds(5);
        try
        {
            await _inventoryGate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            try
            {
                lock (_activeRoSpecs)
                {
                    if (!_activeRoSpecs.Contains(roSpecId))
                    {
                        return; // A manual stop got there first.
                    }
                }

                await ExecuteRoSpecIdCommandAsync(
                    LlrpMessageType.DisableRoSpec, LlrpMessageType.DisableRoSpecResponse, roSpecId, timeout, _lifetime.Token).ConfigureAwait(false);
                await ExecuteRoSpecIdCommandAsync(
                    LlrpMessageType.DeleteRoSpec, LlrpMessageType.DeleteRoSpecResponse, roSpecId, timeout, _lifetime.Token).ConfigureAwait(false);
                lock (_activeRoSpecs)
                {
                    _activeRoSpecs.Remove(roSpecId);
                }
                _configuredRoSpecs = _configuredRoSpecs.Where(roSpec => roSpec.Id != roSpecId).ToArray();
            }
            finally
            {
                _inventoryGate.Release();
            }
        }
        catch
        {
            // Keep the ROSpec tracked so a manual stop or session disposal can retry the cleanup.
        }
    }

    private async Task CleanupTimedInventoryAsync(
        uint roSpecId,
        uint durationMilliseconds,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(durationMilliseconds + 100d), cancellationToken)
                .ConfigureAwait(false);
            await _inventoryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                lock (_activeRoSpecs)
                {
                    if (!_activeRoSpecs.Contains(roSpecId))
                    {
                        return;
                    }
                }

                await ExecuteRoSpecIdCommandAsync(
                    LlrpMessageType.DisableRoSpec,
                    LlrpMessageType.DisableRoSpecResponse,
                    roSpecId,
                    timeout,
                    cancellationToken).ConfigureAwait(false);
                await ExecuteRoSpecIdCommandAsync(
                    LlrpMessageType.DeleteRoSpec,
                    LlrpMessageType.DeleteRoSpecResponse,
                    roSpecId,
                    timeout,
                    cancellationToken).ConfigureAwait(false);

                lock (_activeRoSpecs)
                {
                    _activeRoSpecs.Remove(roSpecId);
                }
                _configuredRoSpecs = _configuredRoSpecs.Where(roSpec => roSpec.Id != roSpecId).ToArray();
            }
            finally
            {
                _inventoryGate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // Keep the ROSpec tracked so manual stop or session disposal can retry cleanup.
        }
        finally
        {
            if (_timedInventoryCleanup.TryRemove(roSpecId, out var cancellation))
            {
                cancellation.Dispose();
            }
        }
    }

    private void CancelTimedInventoryCleanup(uint roSpecId)
    {
        if (_timedInventoryCleanup.TryRemove(roSpecId, out var cancellation))
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    private sealed record PendingRequest(
        LlrpMessageType ExpectedResponseType,
        TaskCompletionSource<LlrpMessage> Completion);
}

