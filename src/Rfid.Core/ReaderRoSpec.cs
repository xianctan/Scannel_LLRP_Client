namespace Rfid.Core;

public sealed record ReaderRoSpec(
    uint Id,
    byte Priority,
    string State);
