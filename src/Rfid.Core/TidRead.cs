namespace Rfid.Core;

public sealed record TidReadPlan(
    uint AccessSpecId,
    string Epc,
    ushort AntennaId = 0,
    uint RoSpecId = 0,
    ushort OpSpecId = 1,
    ushort WordPointer = 0,
    ushort WordCount = 2);

public sealed record TidReadResult(
    uint AccessSpecId,
    ushort OpSpecId,
    string Epc,
    TidReadStatus Status,
    string? Tid);

public enum TidReadStatus : byte
{
    Success = 0,
    TagError = 1,
    NoResponse = 2,
    ReaderError = 3,
    MemoryOverrun = 4,
    MemoryLocked = 5,
    IncorrectPassword = 6
}
