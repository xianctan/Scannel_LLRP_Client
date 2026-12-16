using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Llrp.Protocol;
using Llrp.Transport;
using Rfid.Core;
using Rfid.Readers.Llrp;
using Rfid.Service;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(new ReaderSessionRegistry(builder.Configuration["LLRP_TRACE_DIR"]));
builder.Services.AddCors(options =>
{
    options.AddPolicy("DesktopClient", policy =>
        policy.WithOrigins(
                "http://localhost:1420",
                "http://127.0.0.1:1420",
                "tauri://localhost",
                "http://tauri.localhost",
                "https://tauri.localhost")
            .AllowAnyHeader()
            .AllowAnyMethod());
});

var app = builder.Build();
app.UseCors("DesktopClient");
var tagStreamJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

if (int.TryParse(builder.Configuration["parent-pid"], out var parentProcessId))
{
    var applicationLifetime = app.Lifetime;
    _ = Task.Run(async () =>
    {
        try
        {
            while (!applicationLifetime.ApplicationStopping.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), applicationLifetime.ApplicationStopping);
                try
                {
                    using var parent = Process.GetProcessById(parentProcessId);
                    if (!parent.HasExited)
                    {
                        continue;
                    }
                }
                catch (ArgumentException)
                {
                    // The parent no longer exists.
                }

                applicationLifetime.StopApplication();
                return;
            }
        }
        catch (OperationCanceledException) when (applicationLifetime.ApplicationStopping.IsCancellationRequested)
        {
        }
    });
}

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

app.MapGet("/api/readers", (ReaderSessionRegistry registry) =>
    Results.Ok(registry.Snapshot()));

app.MapPost("/api/readers/{readerId}/connect", async (
    string readerId,
    ConnectReaderRequest request,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        await registry.ConnectAsync(readerId, new ReaderEndpoint(request.Host, request.Port), cancellationToken);
        return Results.Ok(registry.Get(readerId));
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (SocketException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
    catch (IOException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
    catch (TimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapDelete("/api/readers/{readerId}", async (string readerId, ReaderSessionRegistry registry) =>
{
    return await registry.DisconnectAsync(readerId)
        ? Results.NoContent()
        : Results.NotFound();
});

app.MapPost("/api/readers/{readerId}/antennas/refresh", async (
    string readerId,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        await session.RefreshAntennaPropertiesAsync(TimeSpan.FromSeconds(5), cancellationToken);
        return Results.Ok(registry.Get(readerId));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/readers/{readerId}/inventory/start", async (
    string readerId,
    StartInventoryRequest request,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        var plan = new InventoryPlan(
            request.RoSpecId,
            request.AntennaIds,
            request.ReportEveryTags,
            request.TransmitPowerIndex,
            request.AntennaPowerSettings,
            request.RfModeIdentifier,
            request.Singulation,
            request.EpcFilter,
            request.DurationMilliseconds,
            request.PeriodicStart,
            request.AiStop,
            request.ReportTrigger ?? RoReportTrigger.UponNTagsOrEndOfAiSpec,
            request.GpiStart,
            request.GpiStop);
        await session.StartInventoryAsync(plan, TimeSpan.FromSeconds(5), cancellationToken);
        return Results.Ok(registry.Get(readerId));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (ArgumentOutOfRangeException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapDelete("/api/readers/{readerId}/inventory/{roSpecId}", async (
    string readerId,
    uint roSpecId,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        await session.StopInventoryAsync(roSpecId, TimeSpan.FromSeconds(5), cancellationToken);
        return Results.Ok(registry.Get(readerId));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/readers/{readerId}/tid/read", async (
    string readerId,
    ReadTidRequest request,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        var result = await session.ReadTidAsync(
            new TidReadPlan(
                request.AccessSpecId,
                request.Epc,
                request.AntennaId,
                request.RoSpecId,
                request.OpSpecId,
                request.WordPointer,
                request.WordCount),
            TimeSpan.FromSeconds(5),
            cancellationToken);
        return Results.Ok(result);
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (TimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/readers/{readerId}/access", async (
    string readerId,
    AccessRequest request,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        // Parsing and the confirmation check come first: nothing reaches the reader or its session unless both pass.
        var plan = AccessRequestParser.Parse(request);
        var session = registry.GetSession(readerId);
        var result = await session.ExecuteAccessAsync(
            plan,
            TimeSpan.FromSeconds(5),
            cancellationToken: cancellationToken);
        return Results.Ok(result);
    }
    catch (AccessRequestException exception)
    {
        return Results.Json(new { error = exception.Code, message = exception.Message }, statusCode: exception.StatusCode);
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (TimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapGet("/api/readers/{readerId}/gpio", async (
    string readerId,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        return Results.Ok(await session.GetGpioAsync(TimeSpan.FromSeconds(5), cancellationToken));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (TimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/readers/{readerId}/gpo/{port}", async (
    string readerId,
    ushort port,
    SetGpoRequest request,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        // An output can drive real equipment: switching it needs the caller to say so, whatever the screen did.
        if (!request.Confirm)
        {
            return Results.Json(
                new { error = "confirmation_required", message = "Switching an output can drive equipment: send \"confirm\": true to go ahead." },
                statusCode: StatusCodes.Status403Forbidden);
        }
        await session.SetGpoAsync(port, request.On, TimeSpan.FromSeconds(5), cancellationToken);
        return Results.Ok(await session.GetGpioAsync(TimeSpan.FromSeconds(5), cancellationToken));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (TimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/readers/{readerId}/events", async (
    string readerId,
    SetEventsRequest request,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        await session.SetEventNotificationsAsync(request.Gpi, request.Rospec, request.Aispec, TimeSpan.FromSeconds(5), cancellationToken);
        return Results.NoContent();
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (TimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapGet("/api/readers/{readerId}/tags", async (
    string readerId,
    ReaderSessionRegistry registry,
    HttpContext context) =>
{
    LlrpReaderSession session;
    try
    {
        session = registry.GetSession(readerId);
    }
    catch (KeyNotFoundException exception)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = exception.Message }, context.RequestAborted);
        return;
    }

    context.Response.ContentType = "application/x-ndjson";
    context.Response.Headers.CacheControl = "no-cache";
    await foreach (var observation in session.TagObservations.ReadAllAsync(context.RequestAborted))
    {
        await context.Response.WriteAsync(
            JsonSerializer.Serialize(observation, tagStreamJsonOptions),
            context.RequestAborted);
        await context.Response.WriteAsync("\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
});

app.MapPost("/api/readers/{readerId}/raw", async (
    string readerId,
    RawMessageRequest request,
    ReaderSessionRegistry registry,
    CancellationToken cancellationToken) =>
{
    try
    {
        var session = registry.GetSession(readerId);
        if (request.Type is < 1 or > 1023 || (!request.NoResponse && request.ExpectType is < 1 or > 1023))
        {
            return Results.BadRequest(new { error = "type (and expectType, unless noResponse) must be LLRP message types (1 to 1023)." });
        }

        var body = Convert.FromHexString(request.BodyHex ?? string.Empty);
        var version = request.Version is { } v ? (LlrpVersion)v : session.ProtocolVersion;
        if (request.NoResponse)
        {
            // For a message whose answer is not matched by message ID (GET_REPORT: the report comes with a new ID,
            // and arrives on the tag and notification streams).
            await session.SendAsync((LlrpMessageType)request.Type, body, version, cancellationToken);
            return Results.Accepted();
        }

        var response = await session.RequestAsync(
            (LlrpMessageType)request.Type,
            (LlrpMessageType)request.ExpectType,
            body,
            TimeSpan.FromSeconds(request.TimeoutSeconds ?? 5),
            version,
            cancellationToken);
        return Results.Ok(new RawMessageResponse(
            (ushort)response.Type,
            response.MessageId,
            Convert.ToHexString(response.Payload.Span).ToLowerInvariant()));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (FormatException exception)
    {
        return Results.BadRequest(new { error = "bodyHex is not hexadecimal: " + exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (TimeoutException)
    {
        return Results.Problem("The reader did not answer in time.", statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (LlrpProtocolException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapGet("/api/readers/{readerId}/notifications", async (
    string readerId,
    ReaderSessionRegistry registry,
    HttpContext context) =>
{
    LlrpReaderSession session;
    try
    {
        session = registry.GetSession(readerId);
    }
    catch (KeyNotFoundException exception)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = exception.Message }, context.RequestAborted);
        return;
    }

    context.Response.ContentType = "application/x-ndjson";
    await foreach (var message in session.Notifications.ReadAllAsync(context.RequestAborted))
    {
        IReadOnlyList<ReaderEvent>? events = null;
        if (message.Type is LlrpMessageType.ReaderEventNotification)
        {
            try
            {
                events = LlrpGpioMessages.DecodeEvents(message);
            }
            catch (LlrpProtocolException)
            {
                // The raw bytes below still show what the reader sent.
            }
        }

        var line = JsonSerializer.Serialize(
            new RawMessageResponse((ushort)message.Type, message.MessageId, Convert.ToHexString(message.Payload.Span).ToLowerInvariant(), events),
            tagStreamJsonOptions);
        await context.Response.WriteAsync(line + "\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
});

app.Run();

public sealed record ConnectReaderRequest(string Host, int Port = 5084);
public sealed record RawMessageRequest(int Type, int ExpectType = 0, string? BodyHex = null, int? Version = null, int? TimeoutSeconds = null, bool NoResponse = false);
public sealed record RawMessageResponse(ushort Type, uint MessageId, string BodyHex, IReadOnlyList<ReaderEvent>? Events = null);
public sealed record SetGpoRequest(bool On, bool Confirm = false);
public sealed record SetEventsRequest(bool Gpi = false, bool Rospec = false, bool Aispec = false);
public sealed record StartInventoryRequest(
    uint RoSpecId,
    ushort[]? AntennaIds = null,
    ushort ReportEveryTags = 1,
    ushort? TransmitPowerIndex = null,
    InventoryAntennaPowerSetting[]? AntennaPowerSettings = null,
    uint? RfModeIdentifier = null,
    Gen2SingulationSettings? Singulation = null,
    Gen2EpcFilter? EpcFilter = null,
    uint? DurationMilliseconds = null,
    PeriodicStart? PeriodicStart = null,
    AiSpecStop? AiStop = null,
    RoReportTrigger? ReportTrigger = null,
    GpiTrigger? GpiStart = null,
    GpiTrigger? GpiStop = null);
public sealed record ReadTidRequest(
    uint AccessSpecId,
    string Epc,
    ushort AntennaId = 0,
    uint RoSpecId = 0,
    ushort OpSpecId = 1,
    ushort WordPointer = 0,
    ushort WordCount = 2);

public sealed class ReaderSessionRegistry(string? traceDirectory = null) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, LlrpReaderSession> _sessions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>With a trace directory every connection writes its LLRP messages to its own file there.</summary>
    private ILlrpConnection CreateConnection(string readerId)
    {
        ILlrpConnection connection = new TcpLlrpConnection();
        if (string.IsNullOrWhiteSpace(traceDirectory))
        {
            return connection;
        }

        Directory.CreateDirectory(traceDirectory);
        var safeName = new string(readerId.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        var path = Path.Combine(traceDirectory, $"{safeName}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.ndjson");
        return new TracingLlrpConnection(connection, new StreamWriter(path, append: false));
    }

    public async Task ConnectAsync(string readerId, ReaderEndpoint endpoint, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(readerId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_sessions.ContainsKey(readerId))
            {
                throw new InvalidOperationException($"Reader '{readerId}' is already registered.");
            }

            var session = new LlrpReaderSession(CreateConnection(readerId));
            try
            {
                await session.ConnectAsync(endpoint, cancellationToken);
                await session.InitializeAsync(TimeSpan.FromSeconds(5), cancellationToken);
                if (!_sessions.TryAdd(readerId, session))
                {
                    await session.DisposeAsync();
                    throw new InvalidOperationException($"Reader '{readerId}' is already registered.");
                }
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public ReaderSnapshot Get(string readerId)
    {
        return _sessions.TryGetValue(readerId, out var session)
            ? ToSnapshot(readerId, session)
            : throw new KeyNotFoundException($"Reader '{readerId}' is not registered.");
    }

    public LlrpReaderSession GetSession(string readerId) =>
        _sessions.TryGetValue(readerId, out var session)
            ? session
            : throw new KeyNotFoundException($"Reader '{readerId}' is not registered.");

    public IReadOnlyList<ReaderSnapshot> Snapshot()
    {
        return _sessions.Select(pair => ToSnapshot(pair.Key, pair.Value)).ToArray();
    }

    public async Task<bool> DisconnectAsync(string readerId)
    {
        LlrpReaderSession? session;
        await _gate.WaitAsync();
        try
        {
            if (!_sessions.Remove(readerId, out session))
            {
                return false;
            }
        }
        finally
        {
            _gate.Release();
        }

        await session.DisposeAsync();
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        LlrpReaderSession[] sessions;
        await _gate.WaitAsync();
        try
        {
            sessions = _sessions.Values.ToArray();
            _sessions.Clear();
        }
        finally
        {
            _gate.Release();
        }

        foreach (var session in sessions)
        {
            await session.DisposeAsync();
        }

        _gate.Dispose();
    }

    private static ReaderSnapshot ToSnapshot(string id, LlrpReaderSession session) =>
        new(
            id,
            session.Endpoint?.Host,
            session.Endpoint?.Port,
            session.State.ToString(),
            session.ProtocolVersion.ToString(),
            session.Capabilities,
            session.ActiveRoSpecIds,
            session.ConfiguredRoSpecs,
            session.AntennaProperties);
}

public sealed record ReaderSnapshot(
    string Id,
    string? Host,
    int? Port,
    string State,
    string ProtocolVersion,
    ReaderCapabilities? Capabilities,
    IReadOnlyCollection<uint> ActiveRoSpecIds,
    IReadOnlyList<ReaderRoSpec> ConfiguredRoSpecs,
    IReadOnlyList<ReaderAntennaProperties> AntennaProperties);

