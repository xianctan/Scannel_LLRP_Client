using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpRoSpecDecoder
{
    public static IReadOnlyList<ReaderRoSpec> Decode(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.GetRoSpecsResponse)
        {
            throw new LlrpProtocolException($"Expected GET_ROSPECS_RESPONSE, received {message.Type}.");
        }

        var parameters = LlrpTlvParameterCodec.DecodeMany(message.Payload.Span);
        if (parameters.Count == 0 || parameters[0].Type != (ushort)LlrpParameterType.LlrpStatus)
        {
            throw new LlrpProtocolException("GET_ROSPECS_RESPONSE is missing its leading LLRPStatus parameter.");
        }

        var status = LlrpMessageBodies.DecodeStatus(parameters[0]);
        if (!status.IsSuccess)
        {
            throw new LlrpProtocolException($"GET_ROSPECS failed: {status.Code} {status.Description}".TrimEnd());
        }

        return parameters
            .Skip(1)
            .Where(parameter => parameter.Type == (ushort)LlrpParameterType.RoSpec)
            .Select(DecodeRoSpec)
            .ToArray();
    }

    private static ReaderRoSpec DecodeRoSpec(LlrpTlvParameter parameter)
    {
        var value = parameter.Value.Span;
        if (value.Length < 6)
        {
            throw new LlrpProtocolException("ROSpec is shorter than its fixed fields.");
        }

        var priority = value[4];
        if (priority > 7)
        {
            throw new LlrpProtocolException($"ROSpec contains invalid priority {priority}.");
        }

        var state = value[5] switch
        {
            0 => "Disabled",
            1 => "Inactive",
            2 => "Active",
            var invalid => throw new LlrpProtocolException($"ROSpec contains invalid state {invalid}.")
        };

        return new ReaderRoSpec(
            BinaryPrimitives.ReadUInt32BigEndian(value),
            priority,
            state);
    }
}
