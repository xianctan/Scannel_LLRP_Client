using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpTidReadResultDecoder
{
    public static IReadOnlyList<TidReadResult> Decode(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.RoAccessReport)
        {
            throw new LlrpProtocolException($"Expected RO_ACCESS_REPORT, received {message.Type}.");
        }

        return LlrpTlvParameterCodec.DecodeMany(message.Payload.Span)
            .Where(parameter => parameter.Type == (ushort)LlrpParameterType.TagReportData)
            .Select(DecodeTag)
            .Where(result => result is not null)
            .Cast<TidReadResult>()
            .ToArray();
    }

    private static TidReadResult? DecodeTag(LlrpTlvParameter tagReport)
    {
        var parameters = LlrpRawParameterCodec.DecodeMany(tagReport.Value.Span);
        var resultParameter = parameters.FirstOrDefault(parameter =>
            !parameter.IsTvEncoded && parameter.Type == (ushort)LlrpParameterType.C1G2ReadOpSpecResult);
        if (resultParameter is null)
        {
            return null;
        }

        var accessSpec = parameters.FirstOrDefault(parameter =>
            parameter.IsTvEncoded && parameter.Type == (byte)LlrpTvParameterType.AccessSpecId)
            ?? throw new LlrpProtocolException("TID read result is missing AccessSpecID.");
        var epcParameter = parameters.FirstOrDefault(IsEpcParameter)
            ?? throw new LlrpProtocolException("TID read result is missing EPC data.");
        var value = resultParameter.Value.Span;
        if (value.Length < 5)
        {
            throw new LlrpProtocolException("C1G2ReadOpSpecResult is shorter than its fixed fields.");
        }

        var statusValue = value[0];
        if (statusValue > (byte)TidReadStatus.IncorrectPassword)
        {
            throw new LlrpProtocolException($"Unknown C1G2 read result {statusValue}.");
        }
        var wordCount = BinaryPrimitives.ReadUInt16BigEndian(value[3..]);
        var dataLength = wordCount * 2;
        if (value.Length != 5 + dataLength)
        {
            throw new LlrpProtocolException("C1G2 read word count does not match its data length.");
        }

        var status = (TidReadStatus)statusValue;
        return new TidReadResult(
            BinaryPrimitives.ReadUInt32BigEndian(accessSpec.Value.Span),
            BinaryPrimitives.ReadUInt16BigEndian(value[1..]),
            DecodeEpc(epcParameter),
            status,
            status is TidReadStatus.Success ? Convert.ToHexString(value[5..]) : null);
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
}
