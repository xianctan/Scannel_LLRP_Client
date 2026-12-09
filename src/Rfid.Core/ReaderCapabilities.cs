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
    ReaderRegulatoryCapabilities? Regulatory = null);

public sealed record ReaderRegulatoryCapabilities(
    ushort CountryCode,
    ushort CommunicationsStandard,
    bool FrequencyHopping,
    IReadOnlyList<ReaderTransmitPowerLevel> TransmitPowerLevels,
    IReadOnlyList<ReaderFrequencyHopTable> FrequencyHopTables,
    IReadOnlyList<uint> FixedFrequenciesKhz);

public sealed record ReaderTransmitPowerLevel(ushort Index, short CentiDbm)
{
    public double Dbm => CentiDbm / 100d;
}

public sealed record ReaderFrequencyHopTable(
    byte Id,
    IReadOnlyList<uint> FrequenciesKhz);

