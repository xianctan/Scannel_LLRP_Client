namespace Rfid.Core;

/// <summary>One general-purpose input. <see cref="State"/> is <c>low</c>, <c>high</c> or <c>unknown</c>.</summary>
public sealed record GpiState(ushort Port, bool Enabled, string State);

/// <summary>One general-purpose output as the reader last wrote it.</summary>
public sealed record GpoState(ushort Port, bool On);

public sealed record ReaderGpio(IReadOnlyList<GpiState> Inputs, IReadOnlyList<GpoState> Outputs);

/// <summary>
/// An event the reader reported. <see cref="Kind"/> is <c>gpi</c> (an input changed: <see cref="Port"/>, <see cref="High"/>),
/// <c>rospec</c> (<see cref="Name"/> is start, end or preempted, with <see cref="RoSpecId"/>) or <c>aispec</c> (end of an AISpec:
/// <see cref="RoSpecId"/>, <see cref="SpecIndex"/>). The timestamp is the reader's, in microseconds (UTC or uptime).
/// </summary>
public sealed record ReaderEvent(
    string Kind,
    ulong? TimestampMicroseconds,
    ushort? Port = null,
    bool? High = null,
    string? Name = null,
    uint? RoSpecId = null,
    ushort? SpecIndex = null);
