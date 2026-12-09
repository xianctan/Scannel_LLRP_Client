using System.Buffers.Binary;
using System.Text;

namespace Llrp.Protocol;

public static class LlrpMessageBodies
{
    public static ReadOnlyMemory<byte> EncodeSetProtocolVersion(LlrpVersion version) =>
        new byte[] { (byte)version };

    public static ReadOnlyMemory<byte> EncodeGetReaderCapabilities(LlrpRequestedCapabilities requested) =>
        new byte[] { (byte)requested };

    public static ReadOnlyMemory<byte> EncodeGetReaderConfig(
        LlrpRequestedConfiguration requested,
        ushort antennaId = 0,
        ushort gpiPortNumber = 0,
        ushort gpoPortNumber = 0)
    {
        var bytes = new byte[7];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, antennaId);
        bytes[2] = (byte)requested;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(3), gpiPortNumber);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(5), gpoPortNumber);
        return bytes;
    }

    public static LlrpVersionResponse DecodeGetSupportedVersionResponse(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.GetSupportedVersionResponse)
        {
            throw new LlrpProtocolException($"Expected GET_SUPPORTED_VERSION_RESPONSE, received {message.Type}.");
        }

        if (message.Payload.Length < 2)
        {
            throw new LlrpProtocolException("GET_SUPPORTED_VERSION_RESPONSE is missing its version fields.");
        }

        var payload = message.Payload.Span;
        var status = DecodeRequiredStatus(payload[2..]);
        return new LlrpVersionResponse((LlrpVersion)payload[0], (LlrpVersion)payload[1], status);
    }

    public static LlrpStatus DecodeRequiredStatus(ReadOnlySpan<byte> payload)
    {
        var parameters = LlrpTlvParameterCodec.DecodeMany(payload);
        if (parameters.Count == 0 || parameters[0].Type != (ushort)LlrpParameterType.LlrpStatus)
        {
            throw new LlrpProtocolException("The response does not begin with the required LLRPStatus parameter.");
        }

        return DecodeStatus(parameters[0]);
    }

    public static LlrpStatus DecodeStatus(LlrpTlvParameter parameter)
    {
        if (parameter.Type != (ushort)LlrpParameterType.LlrpStatus)
        {
            throw new LlrpProtocolException($"Parameter {parameter.Type} is not an LLRPStatus parameter.");
        }

        var value = parameter.Value.Span;
        if (value.Length < 4)
        {
            throw new LlrpProtocolException("LLRPStatus is shorter than its fixed fields.");
        }

        var code = (LlrpStatusCode)BinaryPrimitives.ReadUInt16BigEndian(value);
        var descriptionLength = BinaryPrimitives.ReadUInt16BigEndian(value[2..]);
        if (descriptionLength > value.Length - 4)
        {
            throw new LlrpProtocolException("LLRPStatus error-description length exceeds the parameter value.");
        }

        var description = Encoding.UTF8.GetString(value.Slice(4, descriptionLength));
        var errorParameters = value[(4 + descriptionLength)..].ToArray();
        return new LlrpStatus(code, description, errorParameters);
    }
}

public enum LlrpRequestedCapabilities : byte
{
    All = 0,
    GeneralDevice = 1,
    Llrp = 2,
    Regulatory = 3,
    AirProtocol = 4
}

public enum LlrpRequestedConfiguration : byte
{
    All = 0,
    Identification = 1,
    AntennaProperties = 2,
    AntennaConfiguration = 3,
    RoReportSpec = 4,
    ReaderEventNotificationSpec = 5,
    AccessReportSpec = 6,
    LlrpConfigurationStateValue = 7,
    KeepaliveSpec = 8,
    GpiPortCurrentState = 9,
    GpoWriteData = 10,
    EventsAndReports = 11
}

public sealed record LlrpVersionResponse(
    LlrpVersion CurrentVersion,
    LlrpVersion SupportedVersion,
    LlrpStatus Status);

