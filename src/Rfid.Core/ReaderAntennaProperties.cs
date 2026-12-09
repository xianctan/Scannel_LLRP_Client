namespace Rfid.Core;

public sealed record ReaderAntennaProperties(
    ushort AntennaId,
    bool Connected,
    short GainCentiDbi)
{
    public double GainDbi => GainCentiDbi / 100d;
}
