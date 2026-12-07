using System.Buffers.Binary;

namespace Llrp.Protocol;

/// <summary>Decodes a mixed sequence of fixed-length TV and length-prefixed TLV parameters.</summary>
public static class LlrpRawParameterCodec
{
    public static IReadOnlyList<LlrpRawParameter> DecodeMany(ReadOnlySpan<byte> bytes)
    {
        var parameters = new List<LlrpRawParameter>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            if ((bytes[offset] & 0x80) != 0)
            {
                var tvType = (byte)(bytes[offset] & 0x7F);
                var valueLength = GetTvValueLength(tvType);
                if (valueLength > bytes.Length - offset - 1)
                {
                    throw new LlrpProtocolException($"TV parameter {tvType} is truncated.");
                }

                parameters.Add(new LlrpRawParameter(
                    true,
                    tvType,
                    bytes.Slice(offset + 1, valueLength).ToArray()));
                offset += 1 + valueLength;
                continue;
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

            var tlvType = (ushort)(typeAndReserved & 0x03FF);
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 2)..]);
            if (length < LlrpTlvParameter.HeaderLength || length > bytes.Length - offset)
            {
                throw new LlrpProtocolException($"TLV parameter {tlvType} has invalid length {length}.");
            }

            parameters.Add(new LlrpRawParameter(
                false,
                tlvType,
                bytes.Slice(offset + LlrpTlvParameter.HeaderLength, length - LlrpTlvParameter.HeaderLength).ToArray()));
            offset += length;
        }

        return parameters;
    }

    private static int GetTvValueLength(byte type) => type switch
    {
        (byte)LlrpTvParameterType.AntennaId => 2,
        (byte)LlrpTvParameterType.FirstSeenTimestampUtc => 8,
        (byte)LlrpTvParameterType.FirstSeenTimestampUptime => 8,
        (byte)LlrpTvParameterType.LastSeenTimestampUtc => 8,
        (byte)LlrpTvParameterType.LastSeenTimestampUptime => 8,
        (byte)LlrpTvParameterType.PeakRssi => 1,
        (byte)LlrpTvParameterType.ChannelIndex => 2,
        (byte)LlrpTvParameterType.TagSeenCount => 2,
        (byte)LlrpTvParameterType.RoSpecId => 4,
        (byte)LlrpTvParameterType.InventoryParameterSpecId => 2,
        (byte)LlrpTvParameterType.C1G2Crc => 2,
        (byte)LlrpTvParameterType.C1G2Pc => 2,
        (byte)LlrpTvParameterType.Epc96 => 12,
        (byte)LlrpTvParameterType.SpecIndex => 2,
        (byte)LlrpTvParameterType.ClientRequestOpSpecResult => 2,
        (byte)LlrpTvParameterType.AccessSpecId => 4,
        (byte)LlrpTvParameterType.OpSpecId => 2,
        (byte)LlrpTvParameterType.C1G2SingulationDetails => 4,
        (byte)LlrpTvParameterType.C1G2XpcW1 => 2,
        (byte)LlrpTvParameterType.C1G2XpcW2 => 2,
        _ => throw new LlrpProtocolException($"Unknown TV parameter type {type}; its length cannot be inferred safely.")
    };
}

