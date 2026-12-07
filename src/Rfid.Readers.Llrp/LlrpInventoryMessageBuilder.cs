using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpInventoryMessageBuilder
{
    private const byte C1G2ProtocolId = 1;

    public static ReadOnlyMemory<byte> BuildAddRoSpec(InventoryPlan plan)
    {
        Validate(plan);

        var startTrigger = EncodeTlv((ushort)LlrpParameterType.RoSpecStartTrigger, new byte[] { 0 });
        var stopTrigger = EncodeTlv((ushort)LlrpParameterType.RoSpecStopTrigger, new byte[5]);
        var boundary = EncodeTlv(
            (ushort)LlrpParameterType.RoBoundarySpec,
            Concat(startTrigger, stopTrigger));

        var aiStopTrigger = EncodeTlv((ushort)LlrpParameterType.AiSpecStopTrigger, new byte[5]);
        var inventoryParameterValue = new byte[3];
        BinaryPrimitives.WriteUInt16BigEndian(inventoryParameterValue, 1);
        inventoryParameterValue[2] = C1G2ProtocolId;
        var inventoryParameter = EncodeTlv(
            (ushort)LlrpParameterType.InventoryParameterSpec,
            inventoryParameterValue);

        var antennaIds = plan.EffectiveAntennaIds;
        var aiSpecFixed = new byte[2 + (antennaIds.Count * 2)];
        BinaryPrimitives.WriteUInt16BigEndian(aiSpecFixed, (ushort)antennaIds.Count);
        for (var index = 0; index < antennaIds.Count; index++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(aiSpecFixed.AsSpan(2 + (index * 2)), antennaIds[index]);
        }

        var aiSpec = EncodeTlv(
            (ushort)LlrpParameterType.AiSpec,
            Concat(aiSpecFixed, aiStopTrigger, inventoryParameter));

        // ROSpec ID, antenna, RSSI, first/last timestamps and seen count.
        var selectorValue = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(selectorValue, 0x9780);
        var selector = EncodeTlv((ushort)LlrpParameterType.TagReportContentSelector, selectorValue);
        var reportFixed = new byte[3];
        reportFixed[0] = 1; // Upon N TagReportData parameters or end of AISpec.
        BinaryPrimitives.WriteUInt16BigEndian(reportFixed.AsSpan(1), plan.ReportEveryTags);
        var report = EncodeTlv(
            (ushort)LlrpParameterType.RoReportSpec,
            Concat(reportFixed, selector));

        var roSpecFixed = new byte[6];
        BinaryPrimitives.WriteUInt32BigEndian(roSpecFixed, plan.RoSpecId);
        roSpecFixed[4] = 0; // Highest priority.
        roSpecFixed[5] = 0; // Disabled, as required by ADD_ROSPEC.
        return EncodeTlv(
            (ushort)LlrpParameterType.RoSpec,
            Concat(roSpecFixed, boundary, aiSpec, report));
    }

    public static ReadOnlyMemory<byte> BuildRoSpecId(uint roSpecId)
    {
        if (roSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(roSpecId), "ROSpec ID zero is reserved for all ROSpecs.");
        }

        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, roSpecId);
        return bytes;
    }

    private static void Validate(InventoryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.RoSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "ROSpec ID zero is illegal for a new ROSpec.");
        }

        if (plan.EffectiveAntennaIds.Count > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "Too many antenna IDs were supplied.");
        }
    }

    private static byte[] EncodeTlv(ushort type, ReadOnlyMemory<byte> value) =>
        LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(type, value));

    private static byte[] Concat(params ReadOnlyMemory<byte>[] parts)
    {
        var length = parts.Sum(part => part.Length);
        var result = new byte[length];
        var offset = 0;
        foreach (var part in parts)
        {
            part.Span.CopyTo(result.AsSpan(offset));
            offset += part.Length;
        }

        return result;
    }
}

