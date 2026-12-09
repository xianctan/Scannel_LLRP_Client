using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpAntennaPropertiesDecoder
{
    public static IReadOnlyList<ReaderAntennaProperties> Decode(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.GetReaderConfigResponse)
        {
            throw new LlrpProtocolException($"Expected GET_READER_CONFIG_RESPONSE, received {message.Type}.");
        }

        var parameters = LlrpTlvParameterCodec.DecodeMany(message.Payload.Span);
        if (parameters.Count == 0 || parameters[0].Type != (ushort)LlrpParameterType.LlrpStatus)
        {
            throw new LlrpProtocolException("GET_READER_CONFIG_RESPONSE is missing its leading LLRPStatus parameter.");
        }

        var status = LlrpMessageBodies.DecodeStatus(parameters[0]);
        if (!status.IsSuccess)
        {
            throw new LlrpProtocolException(
                $"Reading antenna properties failed: {status.Code} {status.Description}".TrimEnd());
        }

        return parameters
            .Skip(1)
            .Where(parameter => parameter.Type == (ushort)LlrpParameterType.AntennaProperties)
            .Select(DecodeAntenna)
            .OrderBy(antenna => antenna.AntennaId)
            .ToArray();
    }

    private static ReaderAntennaProperties DecodeAntenna(LlrpTlvParameter parameter)
    {
        var value = parameter.Value.Span;
        if (value.Length != 5)
        {
            throw new LlrpProtocolException("AntennaProperties must contain five bytes of fixed fields.");
        }

        return new ReaderAntennaProperties(
            BinaryPrimitives.ReadUInt16BigEndian(value[1..]),
            (value[0] & 0x80) != 0,
            BinaryPrimitives.ReadInt16BigEndian(value[3..]));
    }
}
