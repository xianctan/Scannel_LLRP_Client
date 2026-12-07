namespace Rfid.Core;

public sealed record TagObservation(
    string Epc,
    ushort? AntennaId,
    double? PeakRssiDbm,
    DateTimeOffset ObservedAt,
    uint SeenCount = 1,
    string? Tid = null,
    uint? RoSpecId = null,
    ushort? ChannelIndex = null);


