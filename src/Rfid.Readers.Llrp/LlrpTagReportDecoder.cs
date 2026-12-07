using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpTagReportDecoder
{
    public static IReadOnlyList<TagObservation> Decode(LlrpMessage message, DateTimeOffset receivedAt)
    {
        if (message.Type is not LlrpMessageType.RoAccessReport)
        {
            throw new LlrpProtocolException($"Expected RO_ACCESS_REPORT, received {message.Type}.");
        }

        var reportParameters = LlrpTlvParameterCodec.DecodeMany(message.Payload.Span);
        return reportParameters
            .Where(parameter => parameter.Type == (ushort)LlrpParameterType.TagReportData)
            .Select(parameter => DecodeTag(parameter.Value.Span, receivedAt))
            .ToArray();
    }

    private static TagObservation DecodeTag(ReadOnlySpan<byte> bytes, DateTimeOffset receivedAt)
    {
        var parameters = LlrpRawParameterCodec.DecodeMany(bytes);
        var epcParameter = parameters.FirstOrDefault(IsEpcParameter)
            ?? throw new LlrpProtocolException("TagReportData does not contain EPC data.");

        var epc = DecodeEpc(epcParameter);
        var antennaId = ReadUInt16(parameters, LlrpTvParameterType.AntennaId);
        var channelIndex = ReadUInt16(parameters, LlrpTvParameterType.ChannelIndex);
        var seenCount = ReadUInt16(parameters, LlrpTvParameterType.TagSeenCount) ?? 1;
        var roSpecId = ReadUInt32(parameters, LlrpTvParameterType.RoSpecId);
        var rssiParameter = FindTv(parameters, LlrpTvParameterType.PeakRssi);
        double? peakRssi = rssiParameter is null ? null : unchecked((sbyte)rssiParameter.Value.Span[0]);
        var firstSeenUtc = ReadUInt64(parameters, LlrpTvParameterType.FirstSeenTimestampUtc);
        var observedAt = firstSeenUtc is null ? receivedAt : FromUnixMicroseconds(firstSeenUtc.Value);

        return new TagObservation(
            epc,
            antennaId,
            peakRssi,
            observedAt,
            seenCount,
            RoSpecId: roSpecId,
            ChannelIndex: channelIndex);
    }

    private static bool IsEpcParameter(LlrpRawParameter parameter) =>
        (parameter.IsTvEncoded && parameter.Type == (byte)LlrpTvParameterType.Epc96) ||
        (!parameter.IsTvEncoded && parameter.Type == (ushort)LlrpParameterType.EpcData);

    private static string DecodeEpc(LlrpRawParameter parameter)
    {
        if (parameter.IsTvEncoded)
        {
            return Convert.ToHexString(parameter.Value.Span);
        }

        if (parameter.Value.Length < 2)
        {
            throw new LlrpProtocolException("EPCData is missing its bit length.");
        }

        var bitLength = BinaryPrimitives.ReadUInt16BigEndian(parameter.Value.Span);
        var byteLength = (bitLength + 7) / 8;
        if (byteLength > parameter.Value.Length - 2)
        {
            throw new LlrpProtocolException("EPCData bit length exceeds its available bytes.");
        }

        return Convert.ToHexString(parameter.Value.Span.Slice(2, byteLength));
    }

    private static LlrpRawParameter? FindTv(
        IEnumerable<LlrpRawParameter> parameters,
        LlrpTvParameterType type) =>
        parameters.FirstOrDefault(parameter => parameter.IsTvEncoded && parameter.Type == (byte)type);

    private static ushort? ReadUInt16(IEnumerable<LlrpRawParameter> parameters, LlrpTvParameterType type)
    {
        var parameter = FindTv(parameters, type);
        return parameter is null ? null : BinaryPrimitives.ReadUInt16BigEndian(parameter.Value.Span);
    }

    private static uint? ReadUInt32(IEnumerable<LlrpRawParameter> parameters, LlrpTvParameterType type)
    {
        var parameter = FindTv(parameters, type);
        return parameter is null ? null : BinaryPrimitives.ReadUInt32BigEndian(parameter.Value.Span);
    }

    private static ulong? ReadUInt64(IEnumerable<LlrpRawParameter> parameters, LlrpTvParameterType type)
    {
        var parameter = FindTv(parameters, type);
        return parameter is null ? null : BinaryPrimitives.ReadUInt64BigEndian(parameter.Value.Span);
    }

    private static DateTimeOffset FromUnixMicroseconds(ulong microseconds)
    {
        if (microseconds > (ulong)(DateTimeOffset.MaxValue - DateTimeOffset.UnixEpoch).Ticks / 10)
        {
            throw new LlrpProtocolException($"UTC timestamp {microseconds} microseconds is out of range.");
        }

        return DateTimeOffset.UnixEpoch.AddTicks((long)microseconds * 10);
    }
}
