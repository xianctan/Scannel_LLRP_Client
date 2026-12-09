using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpInventoryMessageBuilder
{
    private const byte C1G2ProtocolId = 1;

    public static ReadOnlyMemory<byte> BuildAddRoSpec(
        InventoryPlan plan,
        ReaderCapabilities? capabilities = null)
    {
        Validate(plan);

        var startTrigger = EncodeTlv((ushort)LlrpParameterType.RoSpecStartTrigger, new byte[] { 0 });
        var stopTrigger = EncodeTlv((ushort)LlrpParameterType.RoSpecStopTrigger, new byte[5]);
        var boundary = EncodeTlv(
            (ushort)LlrpParameterType.RoBoundarySpec,
            Concat(startTrigger, stopTrigger));

        var aiStopTrigger = EncodeTlv((ushort)LlrpParameterType.AiSpecStopTrigger, new byte[5]);
        var antennaConfigurations = BuildAntennaConfigurations(plan, capabilities);
        var inventoryParameterValue = new byte[3 + antennaConfigurations.Length];
        BinaryPrimitives.WriteUInt16BigEndian(inventoryParameterValue, 1);
        inventoryParameterValue[2] = C1G2ProtocolId;
        antennaConfigurations.CopyTo(inventoryParameterValue, 3);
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

    private static byte[] BuildAntennaConfigurations(
        InventoryPlan plan,
        ReaderCapabilities? capabilities)
    {
        var perAntenna = plan.AntennaPowerSettings ?? [];
        if (plan.TransmitPowerIndex is not null && perAntenna.Count > 0)
        {
            throw new ArgumentException(
                "Use either a shared transmit power or per-antenna power settings, not both.",
                nameof(plan));
        }

        if (plan.TransmitPowerIndex is null && perAntenna.Count == 0)
        {
            return Array.Empty<byte>();
        }

        if (perAntenna.GroupBy(setting => setting.AntennaId).Any(group => group.Count() > 1))
        {
            throw new ArgumentException("Per-antenna power settings contain a duplicate antenna ID.", nameof(plan));
        }

        var selectedAntennas = plan.EffectiveAntennaIds;
        if (perAntenna.Any(setting =>
            setting.AntennaId == 0 ||
            (!selectedAntennas.Contains((ushort)0) && !selectedAntennas.Contains(setting.AntennaId))))
        {
            throw new ArgumentException(
                "Per-antenna power settings may reference only selected, non-zero antenna IDs.",
                nameof(plan));
        }

        var regulatory = capabilities?.Regulatory
            ?? throw new ArgumentException(
                "Transmit power cannot be selected because the reader did not report regulatory capabilities.",
                nameof(capabilities));
        ushort hopTableId;
        ushort channelIndex;
        if (regulatory.FrequencyHopping)
        {
            var hopTable = regulatory.FrequencyHopTables.FirstOrDefault()
                ?? throw new ArgumentException(
                    "The reader reports frequency hopping but did not advertise a hop table.",
                    nameof(capabilities));
            hopTableId = hopTable.Id;
            channelIndex = 0; // Ignored in frequency-hopping regions.
        }
        else
        {
            if (regulatory.FixedFrequenciesKhz.Count == 0)
            {
                throw new ArgumentException(
                    "The reader did not advertise a fixed-frequency channel.",
                    nameof(capabilities));
            }

            hopTableId = 0; // Ignored in fixed-frequency regions.
            channelIndex = 1;
        }

        var settings = plan.TransmitPowerIndex is not null
            ? selectedAntennas.Select(antennaId =>
                new InventoryAntennaPowerSetting(antennaId, plan.TransmitPowerIndex.Value))
            : perAntenna;
        return Concat(settings.Select(setting =>
        {
            if (!regulatory.TransmitPowerLevels.Any(level => level.Index == setting.TransmitPowerIndex))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(plan),
                    setting.TransmitPowerIndex,
                    $"Transmit-power index {setting.TransmitPowerIndex} for antenna {setting.AntennaId} " +
                    "was not advertised by the reader.");
            }

            var transmitterValue = new byte[6];
            BinaryPrimitives.WriteUInt16BigEndian(transmitterValue, hopTableId);
            BinaryPrimitives.WriteUInt16BigEndian(transmitterValue.AsSpan(2), channelIndex);
            BinaryPrimitives.WriteUInt16BigEndian(transmitterValue.AsSpan(4), setting.TransmitPowerIndex);
            var transmitter = EncodeTlv((ushort)LlrpParameterType.RfTransmitter, transmitterValue);
            var antennaValue = new byte[2 + transmitter.Length];
            BinaryPrimitives.WriteUInt16BigEndian(antennaValue, setting.AntennaId);
            transmitter.CopyTo(antennaValue, 2);
            return (ReadOnlyMemory<byte>)EncodeTlv(
                (ushort)LlrpParameterType.AntennaConfiguration,
                antennaValue);
        }).ToArray());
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

