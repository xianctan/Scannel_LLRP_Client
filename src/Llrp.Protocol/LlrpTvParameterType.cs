namespace Llrp.Protocol;

public enum LlrpTvParameterType : byte
{
    AntennaId = 1,
    FirstSeenTimestampUtc = 2,
    FirstSeenTimestampUptime = 3,
    LastSeenTimestampUtc = 4,
    LastSeenTimestampUptime = 5,
    PeakRssi = 6,
    ChannelIndex = 7,
    TagSeenCount = 8,
    RoSpecId = 9,
    InventoryParameterSpecId = 10,
    C1G2Crc = 11,
    C1G2Pc = 12,
    Epc96 = 13,
    SpecIndex = 14,
    ClientRequestOpSpecResult = 15,
    AccessSpecId = 16,
    OpSpecId = 17,
    C1G2SingulationDetails = 18,
    C1G2XpcW1 = 19,
    C1G2XpcW2 = 20
}

