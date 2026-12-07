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

        return DecodeGeneralDeviceCapabilities(general);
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
}
