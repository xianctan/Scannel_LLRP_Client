namespace Rfid.Core;

public sealed record InventoryPlan(
    uint RoSpecId,
    IReadOnlyList<ushort>? AntennaIds = null,
    ushort ReportEveryTags = 1,
    ushort? TransmitPowerIndex = null,
    IReadOnlyList<InventoryAntennaPowerSetting>? AntennaPowerSettings = null,
    uint? RfModeIdentifier = null)
{
    public IReadOnlyList<ushort> EffectiveAntennaIds =>
        AntennaIds is { Count: > 0 } ? AntennaIds : [0];
}

public sealed record InventoryAntennaPowerSetting(
    ushort AntennaId,
    ushort TransmitPowerIndex);

