using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Llrp.Protocol;
using Llrp.Transport;
using Rfid.Core;
using Rfid.Readers.Llrp;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ReaderSessionRegistry>();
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
            request.DurationMilliseconds);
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

app.Run();

public sealed record ConnectReaderRequest(string Host, int Port = 5084);
public sealed record StartInventoryRequest(
    uint RoSpecId,
    ushort[]? AntennaIds = null,
    ushort ReportEveryTags = 1,
    ushort? TransmitPowerIndex = null,
    InventoryAntennaPowerSetting[]? AntennaPowerSettings = null,
    uint? RfModeIdentifier = null,
    Gen2SingulationSettings? Singulation = null,
    Gen2EpcFilter? EpcFilter = null,
    uint? DurationMilliseconds = null);
public sealed record ReadTidRequest(
    uint AccessSpecId,
    string Epc,
    ushort AntennaId = 0,
    uint RoSpecId = 0,
    ushort OpSpecId = 1,
    ushort WordPointer = 0,
    ushort WordCount = 2);

public sealed class ReaderSessionRegistry : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, LlrpReaderSession> _sessions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);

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

            var session = new LlrpReaderSession(new TcpLlrpConnection());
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

