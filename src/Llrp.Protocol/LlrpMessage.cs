namespace Llrp.Protocol;

public sealed record LlrpMessage(
    LlrpVersion Version,
    LlrpMessageType Type,
    uint MessageId,
    ReadOnlyMemory<byte> Payload)
{
    public const int HeaderLength = 10;
    public int Length => checked(HeaderLength + Payload.Length);
}

