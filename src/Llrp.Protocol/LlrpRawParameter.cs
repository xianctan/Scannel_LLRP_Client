namespace Llrp.Protocol;

public sealed record LlrpRawParameter(bool IsTvEncoded, ushort Type, ReadOnlyMemory<byte> Value);

