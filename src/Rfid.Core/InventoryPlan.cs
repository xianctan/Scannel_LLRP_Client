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
    uint? DurationMilliseconds = null)
{
    public IReadOnlyList<ushort> EffectiveAntennaIds =>
        AntennaIds is { Count: > 0 } ? AntennaIds : [0];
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

