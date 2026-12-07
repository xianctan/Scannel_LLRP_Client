using System.Buffers.Binary;

namespace Llrp.Protocol;

public static class LlrpTlvParameterCodec
{
    public static byte[] Encode(LlrpTlvParameter parameter)
    {
        if (parameter.Type is < 128 or > 1023)
        {
            throw new LlrpProtocolException($"TLV parameter type {parameter.Type} is outside the supported range 128-1023.");
        }

        if (parameter.Length > ushort.MaxValue)
        {
            throw new LlrpProtocolException($"TLV parameter length {parameter.Length} exceeds {ushort.MaxValue} bytes.");
        }

        var bytes = new byte[parameter.Length];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, parameter.Type);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)parameter.Length);
        parameter.Value.Span.CopyTo(bytes.AsSpan(LlrpTlvParameter.HeaderLength));
        return bytes;
    }

    public static IReadOnlyList<LlrpTlvParameter> DecodeMany(ReadOnlySpan<byte> bytes)
    {
        var parameters = new List<LlrpTlvParameter>();
        var offset = 0;

        while (offset < bytes.Length)
        {
            if ((bytes[offset] & 0x80) != 0)
            {
                throw new LlrpProtocolException("A TV-encoded parameter appeared where only TLV parameters are valid.");
            }

            if (bytes.Length - offset < LlrpTlvParameter.HeaderLength)
            {
                throw new LlrpProtocolException("A truncated TLV parameter header was received.");
            }

            var typeAndReserved = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            if ((typeAndReserved & 0xFC00) != 0)
            {
                throw new LlrpProtocolException("Reserved TLV parameter header bits must be zero.");
            }

            var type = (ushort)(typeAndReserved & 0x03FF);
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 2)..]);
            if (length < LlrpTlvParameter.HeaderLength)
            {
                throw new LlrpProtocolException($"TLV parameter {type} has invalid length {length}.");
            }

            if (length > bytes.Length - offset)
            {
                throw new LlrpProtocolException($"TLV parameter {type} declares {length} bytes but only {bytes.Length - offset} remain.");
            }

            parameters.Add(new LlrpTlvParameter(
                type,
                bytes.Slice(offset + LlrpTlvParameter.HeaderLength, length - LlrpTlvParameter.HeaderLength).ToArray()));
            offset += length;
        }

        return parameters;
    }
}

