using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

/// <summary>Builds the messages that switch an output and choose the reader events, and decodes the answers and the events.</summary>
public static class LlrpGpioMessages
{
    // Parameter numbers of the LLRP standard (table of section 16).
    private const ushort GpoWriteData = 219;
    private const ushort GpiPortCurrentState = 225;
    private const ushort ReaderEventNotificationSpec = 244;
    private const ushort EventNotificationState = 245;
    private const ushort ReaderEventNotificationData = 246;
    private const ushort GpiEvent = 248;
    private const ushort RoSpecEvent = 249;
    private const ushort AiSpecEvent = 254;
    private const ushort UtcTimestamp = 128;
    private const ushort Uptime = 129;

    private const ushort EventTypeGpi = 1;
    private const ushort EventTypeRoSpec = 2;
    private const ushort EventTypeAiSpec = 6;

    /// <summary>SET_READER_CONFIG that writes one output: the reset flag clear, then one GPOWriteData.</summary>
    public static byte[] BuildSetGpo(ushort port, bool on)
    {
        if (port == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Output numbers start at 1.");
        }
        var value = new byte[3];
        BinaryPrimitives.WriteUInt16BigEndian(value, port);
        value[2] = on ? (byte)0x80 : (byte)0;
        return Prefixed(LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(GpoWriteData, value)));
    }

    /// <summary>SET_READER_CONFIG with a ReaderEventNotificationSpec that turns the three event types on or off.</summary>
    public static byte[] BuildSetEventNotifications(bool gpi, bool rospec, bool aispec)
    {
        var states = new List<byte>();
        foreach (var (type, enabled) in new[] { (EventTypeGpi, gpi), (EventTypeRoSpec, rospec), (EventTypeAiSpec, aispec) })
        {
            var value = new byte[3];
            BinaryPrimitives.WriteUInt16BigEndian(value, type);
            value[2] = enabled ? (byte)0x80 : (byte)0;
            states.AddRange(LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(EventNotificationState, value)));
        }
        return Prefixed(LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(ReaderEventNotificationSpec, states.ToArray())));
    }

    private static byte[] Prefixed(byte[] parameters)
    {
        var body = new byte[1 + parameters.Length];
        parameters.CopyTo(body, 1); // byte 0: ResetToFactoryDefault, clear
        return body;
    }

    /// <summary>Reads the inputs and outputs out of a GET_READER_CONFIG_RESPONSE (either request kind, or both in one).</summary>
    public static ReaderGpio DecodeGpio(LlrpMessage message)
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
            throw new LlrpProtocolException($"Reading the inputs and outputs failed: {status.Code} {status.Description}".TrimEnd());
        }

        var inputs = new List<GpiState>();
        var outputs = new List<GpoState>();
        foreach (var parameter in parameters.Skip(1))
        {
            var value = parameter.Value.Span;
            if (parameter.Type == GpiPortCurrentState)
            {
                if (value.Length != 4)
                {
                    throw new LlrpProtocolException("GPIPortCurrentState must contain four bytes.");
                }
                inputs.Add(new GpiState(
                    BinaryPrimitives.ReadUInt16BigEndian(value),
                    (value[2] & 0x80) != 0,
                    value[3] switch { 0 => "low", 1 => "high", 2 => "unknown", _ => throw new LlrpProtocolException($"Unknown GPI state {value[3]}.") }));
            }
            else if (parameter.Type == GpoWriteData)
            {
                if (value.Length != 3)
                {
                    throw new LlrpProtocolException("GPOWriteData must contain three bytes.");
                }
                outputs.Add(new GpoState(BinaryPrimitives.ReadUInt16BigEndian(value), (value[2] & 0x80) != 0));
            }
        }
        return new ReaderGpio(inputs.OrderBy(input => input.Port).ToArray(), outputs.OrderBy(output => output.Port).ToArray());
    }

    /// <summary>The GPI, ROSpec and AISpec events of a READER_EVENT_NOTIFICATION. Other event kinds are left out; a malformed one throws.</summary>
    public static IReadOnlyList<ReaderEvent> DecodeEvents(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.ReaderEventNotification)
        {
            throw new LlrpProtocolException($"Expected READER_EVENT_NOTIFICATION, received {message.Type}.");
        }
        var data = LlrpTlvParameterCodec.DecodeMany(message.Payload.Span)
            .FirstOrDefault(parameter => parameter.Type == ReaderEventNotificationData)
            ?? throw new LlrpProtocolException("READER_EVENT_NOTIFICATION has no ReaderEventNotificationData.");

        var parts = LlrpTlvParameterCodec.DecodeMany(data.Value.Span);
        ulong? timestamp = null;
        var events = new List<ReaderEvent>();
        foreach (var part in parts)
        {
            var value = part.Value.Span;
            switch (part.Type)
            {
                case UtcTimestamp or Uptime:
                    Require(value.Length == 8, "timestamp");
                    timestamp = BinaryPrimitives.ReadUInt64BigEndian(value);
                    break;
                case GpiEvent:
                    Require(value.Length == 3, "GPIEvent");
                    events.Add(new ReaderEvent("gpi", timestamp, Port: BinaryPrimitives.ReadUInt16BigEndian(value), High: (value[2] & 0x80) != 0));
                    break;
                case RoSpecEvent:
                    Require(value.Length == 9, "ROSpecEvent");
                    events.Add(new ReaderEvent(
                        "rospec",
                        timestamp,
                        Name: value[0] switch { 0 => "start", 1 => "end", 2 => "preempted", _ => $"unknown {value[0]}" },
                        RoSpecId: BinaryPrimitives.ReadUInt32BigEndian(value[1..])));
                    break;
                case AiSpecEvent:
                    Require(value.Length >= 7, "AISpecEvent");
                    events.Add(new ReaderEvent(
                        "aispec",
                        timestamp,
                        Name: value[0] == 0 ? "end" : $"unknown {value[0]}",
                        RoSpecId: BinaryPrimitives.ReadUInt32BigEndian(value[1..]),
                        SpecIndex: BinaryPrimitives.ReadUInt16BigEndian(value[5..])));
                    break;
            }
        }
        return events;
    }

    private static void Require(bool condition, string what)
    {
        if (!condition)
        {
            throw new LlrpProtocolException($"The {what} parameter of a reader event has the wrong length.");
        }
    }
}
