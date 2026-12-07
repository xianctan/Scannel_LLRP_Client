namespace Llrp.Protocol;

public sealed record LlrpTlvParameter(ushort Type, ReadOnlyMemory<byte> Value)
{
    public const int HeaderLength = 4;
    public int Length => checked(HeaderLength + Value.Length);
}

