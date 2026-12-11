namespace Rfid.Core;

public sealed record ReaderCapabilities(
    uint ManufacturerEnterpriseNumber,
    uint ModelNumber,
    string FirmwareVersion,
    ushort MaximumAntennas,
    bool CanSetAntennaProperties,
    bool HasUtcClock,
    ushort? GpiCount,
    ushort? GpoCount,
    ReaderRegulatoryCapabilities? Regulatory = null,
    bool CanDoTagInventoryStateAwareSingulation = false);

public sealed record ReaderRegulatoryCapabilities(
    ushort CountryCode,
    ushort CommunicationsStandard,
    bool FrequencyHopping,
    IReadOnlyList<ReaderTransmitPowerLevel> TransmitPowerLevels,
    IReadOnlyList<ReaderFrequencyHopTable> FrequencyHopTables,
    IReadOnlyList<uint> FixedFrequenciesKhz,
    IReadOnlyList<ReaderRfMode> RfModes);

public sealed record ReaderTransmitPowerLevel(ushort Index, short CentiDbm)
{
    public double Dbm => CentiDbm / 100d;
}

public sealed record ReaderFrequencyHopTable(
    byte Id,
    IReadOnlyList<uint> FrequenciesKhz);

public sealed record ReaderRfMode(
    uint ModeIdentifier,
    byte DivideRatioValue,
    bool EpcHagConformance,
    byte ModulationValue,
    byte ForwardLinkModulationValue,
    byte SpectralMaskValue,
    uint BackscatterDataRateBps,
    uint PieValue,
    uint MinimumTariNanoseconds,
    uint MaximumTariNanoseconds,
    uint TariStepNanoseconds)
{
    public string DivideRatio => DivideRatioValue == 0 ? "8" : "64/3";

    public string Modulation => ModulationValue switch
    {
        0 => "FM0",
        1 => "Miller-2",
        2 => "Miller-4",
        3 => "Miller-8",
        _ => "Unknown"
    };

    public string ForwardLinkModulation => ForwardLinkModulationValue switch
    {
        0 => "PR-ASK",
        1 => "SSB-ASK",
        2 => "DSB-ASK",
        _ => "Unknown"
    };

    public string SpectralMask => SpectralMaskValue switch
    {
        1 => "Single-interrogator",
        2 => "Multi-interrogator",
        3 => "Dense-interrogator",
        _ => "Unknown"
    };
}

