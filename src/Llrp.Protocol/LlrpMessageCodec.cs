using System.Buffers.Binary;

namespace Llrp.Protocol;

public static class LlrpMessageCodec
{
    public const int DefaultMaximumMessageLength = 16 * 1024 * 1024;

    public static byte[] Encode(LlrpMessage message)
    {
        ValidateVersion(message.Version);
        ValidateType(message.Type);

        var bytes = new byte[message.Length];
        var versionAndType = (ushort)(((byte)message.Version << 10) | (ushort)message.Type);
        BinaryPrimitives.WriteUInt16BigEndian(bytes, versionAndType);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(2), (uint)message.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), message.MessageId);
        message.Payload.Span.CopyTo(bytes.AsSpan(LlrpMessage.HeaderLength));
        return bytes;
    }

    public static LlrpMessage Decode(ReadOnlySpan<byte> bytes, int maximumMessageLength = DefaultMaximumMessageLength)
    {
        if (bytes.Length < LlrpMessage.HeaderLength)
        {
            throw new LlrpProtocolException($"An LLRP message must be at least {LlrpMessage.HeaderLength} bytes.");
        }

        var versionAndType = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        if ((versionAndType & 0xE000) != 0)
        {
            throw new LlrpProtocolException("Reserved LLRP header bits must be zero.");
        }

        var version = (LlrpVersion)((versionAndType >> 10) & 0x07);
        var type = (LlrpMessageType)(versionAndType & 0x03FF);
        ValidateVersion(version);
        ValidateType(type);

        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(bytes[2..]);
        if (declaredLength < LlrpMessage.HeaderLength)
        {
            throw new LlrpProtocolException($"Invalid LLRP message length: {declaredLength}.");
        }

        if (declaredLength > maximumMessageLength)
        {
            throw new LlrpProtocolException($"LLRP message length {declaredLength} exceeds the configured limit {maximumMessageLength}.");
        }

        if (declaredLength != bytes.Length)
        {
            throw new LlrpProtocolException($"LLRP message declares {declaredLength} bytes but {bytes.Length} bytes were supplied.");
        }

        var messageId = BinaryPrimitives.ReadUInt32BigEndian(bytes[6..]);
        return new LlrpMessage(version, type, messageId, bytes[LlrpMessage.HeaderLength..].ToArray());
    }

    private static void ValidateVersion(LlrpVersion version)
    {
        if ((byte)version is 0 or > 7)
        {
            throw new LlrpProtocolException($"Invalid LLRP protocol version value: {(byte)version}.");
        }
    }

    private static void ValidateType(LlrpMessageType type)
    {
        if ((ushort)type > 0x03FF)
        {
            throw new LlrpProtocolException($"Invalid LLRP message type: {(ushort)type}.");
        }
    }
}

