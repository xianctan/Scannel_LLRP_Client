using System.Buffers.Binary;
using System.Text;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpReaderCapabilitiesDecoder
{
    public static ReaderCapabilities Decode(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.GetReaderCapabilitiesResponse)
        {
            throw new LlrpProtocolException($"Expected GET_READER_CAPABILITIES_RESPONSE, received {message.Type}.");
        }

        var parameters = LlrpTlvParameterCodec.DecodeMany(message.Payload.Span);
        if (parameters.Count == 0 || parameters[0].Type != (ushort)LlrpParameterType.LlrpStatus)
        {
            throw new LlrpProtocolException("Capability response is missing its leading LLRPStatus parameter.");
        }

        var status = LlrpMessageBodies.DecodeStatus(parameters[0]);
        if (!status.IsSuccess)
        {
            throw new LlrpProtocolException($"Reader rejected capability discovery: {status.Code} {status.Description}".TrimEnd());
        }

        var general = parameters.FirstOrDefault(parameter =>
            parameter.Type == (ushort)LlrpParameterType.GeneralDeviceCapabilities)
            ?? throw new LlrpProtocolException("Reader did not return GeneralDeviceCapabilities.");

        var capabilities = DecodeGeneralDeviceCapabilities(general);
        var llrp = parameters.FirstOrDefault(parameter =>
            parameter.Type == (ushort)LlrpParameterType.LlrpCapabilities);
        if (llrp is not null)
        {
            if (llrp.Value.IsEmpty)
            {
                throw new LlrpProtocolException("LLRPCapabilities is missing its flags field.");
            }

            capabilities = capabilities with
            {
                CanDoTagInventoryStateAwareSingulation = (llrp.Value.Span[0] & 0x10) != 0
            };
        }

        var regulatory = parameters.FirstOrDefault(parameter =>
            parameter.Type == (ushort)LlrpParameterType.RegulatoryCapabilities);

        return regulatory is null
            ? capabilities
            : capabilities with { Regulatory = DecodeRegulatoryCapabilities(regulatory) };
    }

    private static ReaderCapabilities DecodeGeneralDeviceCapabilities(LlrpTlvParameter parameter)
    {
        var value = parameter.Value.Span;
        const int fixedLength = 14;
        if (value.Length < fixedLength)
        {
            throw new LlrpProtocolException("GeneralDeviceCapabilities is shorter than its fixed fields.");
        }

        var maximumAntennas = BinaryPrimitives.ReadUInt16BigEndian(value);
        // C and T occupy the high bits of a two-byte flags/reserved field.
        var flags = value[2];
        var manufacturer = BinaryPrimitives.ReadUInt32BigEndian(value[4..]);
        var model = BinaryPrimitives.ReadUInt32BigEndian(value[8..]);
        var firmwareLength = BinaryPrimitives.ReadUInt16BigEndian(value[12..]);
        if (firmwareLength > value.Length - fixedLength)
        {
            throw new LlrpProtocolException(
                $"Firmware-version length {firmwareLength} exceeds the {value.Length}-byte " +
                $"GeneralDeviceCapabilities value: {Convert.ToHexString(value)}");
        }

        var firmware = Encoding.UTF8.GetString(value.Slice(fixedLength, firmwareLength));
        var subParameters = LlrpTlvParameterCodec.DecodeMany(value[(fixedLength + firmwareLength)..]);
        var gpio = subParameters.FirstOrDefault(candidate =>
            candidate.Type == (ushort)LlrpParameterType.GpioCapabilities);

        ushort? gpiCount = null;
        ushort? gpoCount = null;
        if (gpio is not null)
        {
            if (gpio.Value.Length != 4)
            {
                throw new LlrpProtocolException("GPIOCapabilities must contain two unsigned-short fields.");
            }

            gpiCount = BinaryPrimitives.ReadUInt16BigEndian(gpio.Value.Span);
            gpoCount = BinaryPrimitives.ReadUInt16BigEndian(gpio.Value.Span[2..]);
        }

        return new ReaderCapabilities(
            manufacturer,
            model,
            firmware,
            maximumAntennas,
            (flags & 0x80) != 0,
            (flags & 0x40) != 0,
            gpiCount,
            gpoCount);
    }

    private static ReaderRegulatoryCapabilities DecodeRegulatoryCapabilities(LlrpTlvParameter parameter)
    {
        var value = parameter.Value.Span;
        if (value.Length < 4)
        {
            throw new LlrpProtocolException("RegulatoryCapabilities is shorter than its fixed fields.");
        }

        var countryCode = BinaryPrimitives.ReadUInt16BigEndian(value);
        var communicationsStandard = BinaryPrimitives.ReadUInt16BigEndian(value[2..]);
        var parameters = LlrpTlvParameterCodec.DecodeMany(value[4..]);
        var uhf = parameters.FirstOrDefault(candidate =>
            candidate.Type == (ushort)LlrpParameterType.UhfBandCapabilities);

        if (uhf is null)
        {
            return new ReaderRegulatoryCapabilities(
                countryCode,
                communicationsStandard,
                false,
                Array.Empty<ReaderTransmitPowerLevel>(),
                Array.Empty<ReaderFrequencyHopTable>(),
                Array.Empty<uint>(),
                Array.Empty<ReaderRfMode>());
        }

        var uhfParameters = LlrpTlvParameterCodec.DecodeMany(uhf.Value.Span);
        var powerLevels = uhfParameters
            .Where(candidate => candidate.Type == (ushort)LlrpParameterType.TransmitPowerLevelTableEntry)
            .Select(DecodeTransmitPowerLevel)
            .ToArray();
        var frequencyInformation = uhfParameters.FirstOrDefault(candidate =>
            candidate.Type == (ushort)LlrpParameterType.FrequencyInformation);

        var frequencyHopping = false;
        IReadOnlyList<ReaderFrequencyHopTable> hopTables = Array.Empty<ReaderFrequencyHopTable>();
        IReadOnlyList<uint> fixedFrequencies = Array.Empty<uint>();
        if (frequencyInformation is not null)
        {
            (frequencyHopping, hopTables, fixedFrequencies) = DecodeFrequencyInformation(frequencyInformation);
        }

        var rfModes = uhfParameters
            .Where(candidate => candidate.Type == (ushort)LlrpParameterType.UhfC1G2RfModeTable)
            .SelectMany(DecodeRfModeTable)
            .ToArray();

        return new ReaderRegulatoryCapabilities(
            countryCode,
            communicationsStandard,
            frequencyHopping,
            powerLevels,
            hopTables,
            fixedFrequencies,
            rfModes);
    }

    private static IReadOnlyList<ReaderRfMode> DecodeRfModeTable(LlrpTlvParameter parameter) =>
        LlrpTlvParameterCodec.DecodeMany(parameter.Value.Span)
            .Where(candidate => candidate.Type == (ushort)LlrpParameterType.UhfC1G2RfModeTableEntry)
            .Select(DecodeRfMode)
            .ToArray();

    private static ReaderRfMode DecodeRfMode(LlrpTlvParameter parameter)
    {
        var value = parameter.Value.Span;
        const int fixedLength = 28;
        if (value.Length != fixedLength)
        {
            throw new LlrpProtocolException(
                $"UHFC1G2RFModeTableEntry must contain {fixedLength} bytes of fixed fields.");
        }

        var modeFlags = value[4];
        return new ReaderRfMode(
            BinaryPrimitives.ReadUInt32BigEndian(value),
            (byte)((modeFlags >> 7) & 0x01),
            (modeFlags & 0x40) != 0,
            value[5],
            value[6],
            value[7],
            BinaryPrimitives.ReadUInt32BigEndian(value[8..]),
            BinaryPrimitives.ReadUInt32BigEndian(value[12..]),
            BinaryPrimitives.ReadUInt32BigEndian(value[16..]),
            BinaryPrimitives.ReadUInt32BigEndian(value[20..]),
            BinaryPrimitives.ReadUInt32BigEndian(value[24..]));
    }

    private static ReaderTransmitPowerLevel DecodeTransmitPowerLevel(LlrpTlvParameter parameter)
    {
        if (parameter.Value.Length != 4)
        {
            throw new LlrpProtocolException("TransmitPowerLevelTableEntry must contain an index and power value.");
        }

        var value = parameter.Value.Span;
        return new ReaderTransmitPowerLevel(
            BinaryPrimitives.ReadUInt16BigEndian(value),
            BinaryPrimitives.ReadInt16BigEndian(value[2..]));
    }

    private static (bool Hopping, IReadOnlyList<ReaderFrequencyHopTable> HopTables, IReadOnlyList<uint> FixedFrequencies)
        DecodeFrequencyInformation(LlrpTlvParameter parameter)
    {
        var value = parameter.Value.Span;
        if (value.Length < 1)
        {
            throw new LlrpProtocolException("FrequencyInformation is missing its hopping flag.");
        }

        var hopping = (value[0] & 0x80) != 0;
        var nested = LlrpTlvParameterCodec.DecodeMany(value[1..]);
        var hopTables = nested
            .Where(candidate => candidate.Type == (ushort)LlrpParameterType.FrequencyHopTable)
            .Select(DecodeFrequencyHopTable)
            .ToArray();
        var fixedTable = nested.FirstOrDefault(candidate =>
            candidate.Type == (ushort)LlrpParameterType.FixedFrequencyTable);
        var fixedFrequencies = fixedTable is null
            ? Array.Empty<uint>()
            : DecodeFrequencyList(fixedTable.Value.Span, 0, "FixedFrequencyTable");

        return (hopping, hopTables, fixedFrequencies);
    }

    private static ReaderFrequencyHopTable DecodeFrequencyHopTable(LlrpTlvParameter parameter)
    {
        var value = parameter.Value.Span;
        if (value.Length < 4)
        {
            throw new LlrpProtocolException("FrequencyHopTable is shorter than its fixed fields.");
        }

        return new ReaderFrequencyHopTable(
            value[0],
            DecodeFrequencyList(value, 2, "FrequencyHopTable"));
    }

    private static uint[] DecodeFrequencyList(ReadOnlySpan<byte> value, int countOffset, string parameterName)
    {
        if (value.Length < countOffset + 2)
        {
            throw new LlrpProtocolException($"{parameterName} is missing its frequency count.");
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(value[countOffset..]);
        var listOffset = countOffset + 2;
        if (value.Length != listOffset + (count * sizeof(uint)))
        {
            throw new LlrpProtocolException(
                $"{parameterName} declares {count} frequencies but has an invalid value length of {value.Length}.");
        }

        var frequencies = new uint[count];
        for (var index = 0; index < count; index++)
        {
            frequencies[index] = BinaryPrimitives.ReadUInt32BigEndian(value[(listOffset + index * sizeof(uint))..]);
        }

        return frequencies;
    }
}
