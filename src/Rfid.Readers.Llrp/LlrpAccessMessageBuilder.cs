using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpAccessMessageBuilder
{
    private const byte C1G2ProtocolId = 1;

    public static ReadOnlyMemory<byte> BuildAddAccessSpec(TidReadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.AccessSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "AccessSpec ID zero is reserved.");
        }
        if (plan.OpSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "OpSpec ID zero is reserved by this client.");
        }

        var epc = DecodeEpc(plan.Epc);
        var bitCount = checked((ushort)(epc.Length * 8));
        var targetValue = new byte[7 + (epc.Length * 2)];
        targetValue[0] = 0x60; // EPC memory bank and Match=true.
        BinaryPrimitives.WriteUInt16BigEndian(targetValue.AsSpan(1), 32); // Skip CRC and PC words.
        BinaryPrimitives.WriteUInt16BigEndian(targetValue.AsSpan(3), bitCount);
        targetValue.AsSpan(5, epc.Length).Fill(0xFF);
        BinaryPrimitives.WriteUInt16BigEndian(targetValue.AsSpan(5 + epc.Length), bitCount);
        epc.CopyTo(targetValue, 7 + epc.Length);
        var target = EncodeTlv((ushort)LlrpParameterType.C1G2TargetTag, targetValue);
        var tagSpec = EncodeTlv((ushort)LlrpParameterType.C1G2TagSpec, target);

        var readValue = new byte[11];
        BinaryPrimitives.WriteUInt16BigEndian(readValue, plan.OpSpecId);
        // Access password remains zero for this read-only first milestone.
        readValue[6] = 0x80; // TID memory bank.
        BinaryPrimitives.WriteUInt16BigEndian(readValue.AsSpan(7), plan.WordPointer);
        BinaryPrimitives.WriteUInt16BigEndian(readValue.AsSpan(9), plan.WordCount);
        var read = EncodeTlv((ushort)LlrpParameterType.C1G2Read, readValue);
        var accessCommand = EncodeTlv(
            (ushort)LlrpParameterType.AccessCommand,
            Concat(tagSpec, read));

        var stopValue = new byte[3];
        stopValue[0] = 1; // Stop and automatically delete after one execution.
        BinaryPrimitives.WriteUInt16BigEndian(stopValue.AsSpan(1), 1);
        var stopTrigger = EncodeTlv((ushort)LlrpParameterType.AccessSpecStopTrigger, stopValue);
        var report = EncodeTlv((ushort)LlrpParameterType.AccessReportSpec, new byte[] { 1 });

        var fixedValue = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(fixedValue, plan.AccessSpecId);
        BinaryPrimitives.WriteUInt16BigEndian(fixedValue.AsSpan(4), plan.AntennaId);
        fixedValue[6] = C1G2ProtocolId;
        fixedValue[7] = 0; // Disabled, as required by ADD_ACCESSSPEC.
        BinaryPrimitives.WriteUInt32BigEndian(fixedValue.AsSpan(8), plan.RoSpecId);
        return EncodeTlv(
            (ushort)LlrpParameterType.AccessSpec,
            Concat(fixedValue, stopTrigger, accessCommand, report));
    }

    public static ReadOnlyMemory<byte> BuildAccessSpecId(uint accessSpecId)
    {
        if (accessSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(accessSpecId), "AccessSpec ID zero is reserved for all AccessSpecs.");
        }

        var value = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(value, accessSpecId);
        return value;
    }

    private static byte[] DecodeEpc(string epc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(epc);
        var normalized = new string(epc.Where(character => !char.IsWhiteSpace(character) && character is not '-' and not ':').ToArray());
        if (normalized.Length == 0 || normalized.Length % 2 != 0 || normalized.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException("The target EPC must contain a whole number of hexadecimal bytes.", nameof(epc));
        }
        if (normalized.Length / 2 > ushort.MaxValue / 8)
        {
            throw new ArgumentOutOfRangeException(nameof(epc), "The target EPC exceeds the LLRP bit-count field.");
        }

        return Convert.FromHexString(normalized);
    }

    private static byte[] EncodeTlv(ushort type, ReadOnlyMemory<byte> value) =>
        LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(type, value));

    private static byte[] Concat(params ReadOnlyMemory<byte>[] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.Span.CopyTo(result.AsSpan(offset));
            offset += part.Length;
        }
        return result;
    }
}
