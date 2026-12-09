namespace Rfid.Core;

public sealed record InventoryPlan(
    uint RoSpecId,
    IReadOnlyList<ushort>? AntennaIds = null,
    ushort ReportEveryTags = 1,
    ushort? TransmitPowerIndex = null)
{
    public IReadOnlyList<ushort> EffectiveAntennaIds =>
        AntennaIds is { Count: > 0 } ? AntennaIds : [0];
}

