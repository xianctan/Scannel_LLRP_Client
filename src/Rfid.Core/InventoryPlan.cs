namespace Rfid.Core;

public sealed record InventoryPlan(
    uint RoSpecId,
    IReadOnlyList<ushort>? AntennaIds = null,
    ushort ReportEveryTags = 1,
    ushort? TransmitPowerIndex = null,
    IReadOnlyList<InventoryAntennaPowerSetting>? AntennaPowerSettings = null,
    uint? RfModeIdentifier = null,
    Gen2SingulationSettings? Singulation = null,
    Gen2EpcFilter? EpcFilter = null,
    uint? DurationMilliseconds = null,
    PeriodicStart? PeriodicStart = null,
    AiSpecStop? AiStop = null,
    RoReportTrigger ReportTrigger = RoReportTrigger.UponNTagsOrEndOfAiSpec,
    GpiTrigger? GpiStart = null,
    GpiTrigger? GpiStop = null)
{
    public IReadOnlyList<ushort> EffectiveAntennaIds =>
        AntennaIds is { Count: > 0 } ? AntennaIds : [0];

    /// <summary>True when the ROSpec starts by itself (periodically or on an input) and the client must not send START_ROSPEC.</summary>
    public bool StartsByItself => PeriodicStart is not null || GpiStart is not null;

    /// <summary>Every input the plan names, for checking against the reader's input count.</summary>
    public IEnumerable<ushort> GpiPorts =>
        new[] { GpiStart?.Port, GpiStop?.Port, AiStop?.Gpi?.Port }.Where(port => port is not null).Select(port => port!.Value);
}

public sealed record InventoryAntennaPowerSetting(
    ushort AntennaId,
    ushort TransmitPowerIndex);

public sealed record Gen2SingulationSettings(
    byte Session,
    ushort TagPopulation,
    uint TagTransitTimeMilliseconds = 0,
    Gen2InventoryTarget? Target = null);

public enum Gen2InventoryTarget : byte
{
    A = 0,
    B = 1
}

public sealed record Gen2EpcFilter(string PrefixHex, bool IncludeMatches = true);

/// <summary>The ROSpec starts by itself: first after <c>OffsetMilliseconds</c>, then every <c>PeriodMilliseconds</c>.
/// The client enables it and does not send START_ROSPEC.</summary>
public sealed record PeriodicStart(uint OffsetMilliseconds, uint PeriodMilliseconds);

/// <summary>
/// An input and the level that triggers: an edge to <see cref="High"/> (or low). As a start trigger the ROSpec is enabled and waits for
/// the edge (the client does not send START_ROSPEC) and <see cref="TimeoutMilliseconds"/> is ignored; as a stop trigger the timeout is a
/// fail-safe that ends the ROSpec (or the AISpec) after that long whether or not the input moved (0: none).
/// </summary>
public sealed record GpiTrigger(ushort Port, bool High = true, uint TimeoutMilliseconds = 0);

public enum AiSpecStopKind : byte
{
    Duration = 1,
    Gpi = 2,
    TagObservation = 3
}

public enum TagObservationKind : byte
{
    NTagsOrTimeout = 0,
    IdleTimeOrTimeout = 1,
    NAttemptsOrTimeout = 2
}

/// <summary>What ends one AISpec. A duration, or a tag observation (N tags, a quiet time, or N attempts, each with a timeout).</summary>
public sealed record AiSpecStop(
    AiSpecStopKind Kind,
    uint DurationMilliseconds = 0,
    TagObservationStop? TagObservation = null,
    GpiTrigger? Gpi = null);

public sealed record TagObservationStop(
    TagObservationKind Kind,
    ushort NumberOfTags = 0,
    ushort NumberOfAttempts = 0,
    ushort IdleMilliseconds = 0,
    uint TimeoutMilliseconds = 0);

public enum RoReportTrigger : byte
{
    None = 0,
    UponNTagsOrEndOfAiSpec = 1,
    UponNTagsOrEndOfRoSpec = 2
}
