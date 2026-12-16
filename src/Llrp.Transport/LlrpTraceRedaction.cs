using System.Buffers.Binary;
using Llrp.Protocol;

namespace Llrp.Transport;

/// <summary>
/// Keeps tag passwords out of trace files: in an ADD_ACCESSSPEC the access password of every Read, Write and Lock
/// and the kill password of every Kill are written as zeros. The message that travels is not changed, only the copy
/// that is traced.
/// </summary>
public static class LlrpTraceRedaction
{
    private const int PasswordOffset = 2; // After the OpSpecID, inside the parameter's value.
    private const int PasswordLength = 4;
    private const int AccessSpecFixedLength = 12;

    public static LlrpMessage Redact(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.AddAccessSpec)
        {
            return message;
        }

        var payload = message.Payload.ToArray();
        try
        {
            Walk(payload, 0, payload.Length);
        }
        catch (ArgumentOutOfRangeException)
        {
            // A damaged message: trace what we can, but never the original bytes of a password we could not find.
            return message with { Payload = new byte[payload.Length] };
        }
        return message with { Payload = payload };
    }

    private static void Walk(byte[] data, int start, int end)
    {
        var position = start;
        while (position + 4 <= end)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position)) & 0x03FF;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 2));
            if (length < 4 || position + length > end)
            {
                throw new ArgumentOutOfRangeException(nameof(data), "A parameter does not fit its parent.");
            }

            var valueStart = position + 4;
            var valueEnd = position + length;
            switch ((LlrpParameterType)type)
            {
                case LlrpParameterType.AccessSpec:
                    Walk(data, valueStart + AccessSpecFixedLength, valueEnd);
                    break;
                case LlrpParameterType.AccessCommand:
                    Walk(data, valueStart, valueEnd);
                    break;
                case LlrpParameterType.C1G2Read:
                case LlrpParameterType.C1G2Write:
                case LlrpParameterType.C1G2Lock:
                case LlrpParameterType.C1G2Kill:
                    if (valueStart + PasswordOffset + PasswordLength > valueEnd)
                    {
                        throw new ArgumentOutOfRangeException(nameof(data), "An OpSpec is shorter than its password.");
                    }
                    data.AsSpan(valueStart + PasswordOffset, PasswordLength).Clear();
                    break;
            }
            position = valueEnd;
        }
    }
}
