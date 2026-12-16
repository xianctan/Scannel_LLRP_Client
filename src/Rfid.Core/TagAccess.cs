using System.Text;

namespace Rfid.Core;

public enum TagMemoryBank : byte { Reserved = 0, Epc = 1, Tid = 2, User = 3 }

public enum LockField : byte { KillPassword = 0, AccessPassword = 1, Epc = 2, Tid = 3, User = 4 }

/// <summary>
/// The four lock privileges of the LLRP standard. The effect of <see cref="ReadWrite"/> on a real tag is not
/// verified: the standard's wording is ambiguous (see docs/llrp/phase3.md in the Pico reader repository).
/// </summary>
public enum LockPrivilege : byte { ReadWrite = 0, PermaLock = 1, PermaUnlock = 2, Unlock = 3 }

public abstract record TagOperation(ushort OpSpecId)
{
    public abstract string Kind { get; }
}

public sealed record ReadOperation(ushort OpSpecId, TagMemoryBank Bank, ushort WordPointer, ushort WordCount, uint AccessPassword = 0)
    : TagOperation(OpSpecId)
{
    // The generated ToString would print the password: print everything else.
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"OpSpecId = {OpSpecId}, Bank = {Bank}, WordPointer = {WordPointer}, WordCount = {WordCount}");
        return true;
    }

    public override string Kind => "read";
}

public sealed record WriteOperation(ushort OpSpecId, TagMemoryBank Bank, ushort WordPointer, string DataHex, uint AccessPassword = 0)
    : TagOperation(OpSpecId)
{
    // The generated ToString would print the password: print everything else.
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"OpSpecId = {OpSpecId}, Bank = {Bank}, WordPointer = {WordPointer}, DataHex = {DataHex}");
        return true;
    }

    public override string Kind => "write";
}

public sealed record LockOperation(ushort OpSpecId, IReadOnlyList<LockSetting> Locks, uint AccessPassword = 0)
    : TagOperation(OpSpecId)
{
    // The generated ToString would print the password: print everything else.
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"OpSpecId = {OpSpecId}, Locks = {string.Join('/', Locks.Select(setting => setting.Field + ":" + setting.Privilege))}");
        return true;
    }

    public override string Kind => "lock";
}

public sealed record LockSetting(LockField Field, LockPrivilege Privilege);

public sealed record KillOperation(ushort OpSpecId, uint KillPassword) : TagOperation(OpSpecId)
{
    // The generated ToString would print the password: print everything else.
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"OpSpecId = {OpSpecId}");
        return true;
    }

    public override string Kind => "kill";
}

public sealed record TagAccessPlan(
    uint AccessSpecId,
    string Epc,
    IReadOnlyList<TagOperation> Operations,
    ushort AntennaId = 0,
    uint RoSpecId = 0)
{
    public const int MaxOperations = 4;
    public const int MaxReadWords = 31;
    public const int MaxWriteWords = 32;
    public const int MaxLockPayloads = 5;

    /// <summary>True when the plan changes a tag: a write, a lock or a kill.</summary>
    public bool ChangesTag => Operations.Any(operation => operation is not ReadOperation);

    public bool Kills => Operations.Any(operation => operation is KillOperation);

    /// <summary>Throws <see cref="ArgumentException"/> (or its range subclass) when the reader would have to refuse the plan.</summary>
    public void Validate()
    {
        if (AccessSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(AccessSpecId), "AccessSpec ID zero is reserved.");
        }
        _ = HexBytes.Parse(Epc, "The target EPC", maximumBytes: ushort.MaxValue / 8);
        if (Operations.Count is 0 or > MaxOperations)
        {
            throw new ArgumentException($"A tag access needs 1 to {MaxOperations} operations.", nameof(Operations));
        }
        if (Operations.Select(operation => operation.OpSpecId).Distinct().Count() != Operations.Count ||
            Operations.Any(operation => operation.OpSpecId == 0))
        {
            throw new ArgumentException("Operation IDs must be non-zero and different.", nameof(Operations));
        }

        foreach (var operation in Operations)
        {
            switch (operation)
            {
                case ReadOperation { WordCount: 0 or > MaxReadWords }:
                    throw new ArgumentOutOfRangeException(nameof(Operations), $"A read covers 1 to {MaxReadWords} words.");
                case ReadOperation read when !Enum.IsDefined(read.Bank):
                case WriteOperation write when !Enum.IsDefined(write.Bank):
                    throw new ArgumentOutOfRangeException(nameof(Operations), "The memory bank is not 0 to 3.");
                case WriteOperation write:
                    var data = HexBytes.Parse(write.DataHex, "The write data", maximumBytes: MaxWriteWords * 2);
                    if (data.Length == 0 || data.Length % 2 != 0)
                    {
                        throw new ArgumentException("The write data must be 1 to 32 whole 16-bit words.", nameof(Operations));
                    }
                    break;
                case LockOperation lockOperation:
                    if (lockOperation.Locks.Count is 0 or > MaxLockPayloads ||
                        lockOperation.Locks.Select(setting => setting.Field).Distinct().Count() != lockOperation.Locks.Count ||
                        lockOperation.Locks.Any(setting => !Enum.IsDefined(setting.Field) || !Enum.IsDefined(setting.Privilege)))
                    {
                        throw new ArgumentException("A lock names 1 to 5 different fields with a valid privilege each.", nameof(Operations));
                    }
                    break;
                case KillOperation { KillPassword: 0 }:
                    throw new ArgumentException("A kill needs a non-zero kill password.", nameof(Operations));
            }
        }
    }
}

public sealed record TagOperationResult(ushort OpSpecId, string Kind, byte Code, string CodeName, ushort Words, string? DataHex);

public sealed record TagAccessResult(uint AccessSpecId, string Epc, IReadOnlyList<TagOperationResult> Results);

/// <summary>The result codes of the standard's four OpSpec results.</summary>
public static class TagAccessCodes
{
    private static readonly string[] Read =
        ["success", "nonspecific tag error", "no response from the tag", "nonspecific reader error", "memory overrun", "memory locked", "incorrect password"];
    private static readonly string[] Write =
        ["success", "memory overrun", "memory locked", "insufficient power", "nonspecific tag error", "no response from the tag", "nonspecific reader error"];
    private static readonly string[] Lock =
        ["success", "insufficient power", "nonspecific tag error", "no response from the tag", "nonspecific reader error"];
    private static readonly string[] Kill =
        ["success", "zero kill password", "insufficient power", "nonspecific tag error", "no response from the tag", "nonspecific reader error"];

    /// <summary>The name of a result code, or null for a code the standard does not define for that kind.</summary>
    public static string? Name(string kind, byte code)
    {
        var table = kind switch { "read" => Read, "write" => Write, "lock" => Lock, "kill" => Kill, _ => null };
        return table is not null && code < table.Length ? table[code] : null;
    }
}

public static class HexBytes
{
    /// <summary>Parses hexadecimal text (spaces, dashes and colons allowed). The text may be empty.</summary>
    public static byte[] Parse(string text, string what, int maximumBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text, what);
        var normalized = new string(text.Where(character => !char.IsWhiteSpace(character) && character is not '-' and not ':').ToArray());
        if (normalized.Length == 0 || normalized.Length % 2 != 0 || normalized.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException($"{what} must contain a whole number of hexadecimal bytes.");
        }
        if (normalized.Length / 2 > maximumBytes)
        {
            throw new ArgumentOutOfRangeException(what, $"{what} is longer than {maximumBytes} bytes.");
        }
        return Convert.FromHexString(normalized);
    }
}
