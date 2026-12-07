namespace Rfid.Core;

public sealed record ReaderCapabilities(
    uint ManufacturerEnterpriseNumber,
    uint ModelNumber,
    string FirmwareVersion,
    ushort MaximumAntennas,
    bool CanSetAntennaProperties,
    bool HasUtcClock,
    ushort? GpiCount,
    ushort? GpoCount);

