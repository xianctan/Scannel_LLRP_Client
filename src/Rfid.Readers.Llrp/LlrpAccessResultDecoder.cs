using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

/// <summary>Decodes the OpSpec results (Read, Write, Lock, Kill) that ride on the tag reports of RO_ACCESS_REPORT.</summary>
public static class LlrpAccessResultDecoder
{
    public static IReadOnlyList<TagAccessResult> Decode(LlrpMessage message)
    {
        if (message.Type is not LlrpMessageType.RoAccessReport)
        {
            throw new LlrpProtocolException($"Expected RO_ACCESS_REPORT, received {message.Type}.");
        }

        return LlrpTlvParameterCodec.DecodeMany(message.Payload.Span)
            .Where(parameter => parameter.Type == (ushort)LlrpParameterType.TagReportData)
            .Select(DecodeTag)
            .Where(result => result is not null)
            .Cast<TagAccessResult>()
            .ToArray();
    }

    private static TagAccessResult? DecodeTag(LlrpTlvParameter tagReport)
    {
        var parameters = LlrpRawParameterCodec.DecodeMany(tagReport.Value.Span);
        var resultParameters = parameters.Where(parameter => !parameter.IsTvEncoded && KindOf(parameter.Type) is not null).ToArray();
        if (resultParameters.Length == 0)
        {
            return null;
        }

        var accessSpec = parameters.FirstOrDefault(parameter =>
            parameter.IsTvEncoded && parameter.Type == (byte)LlrpTvParameterType.AccessSpecId)
            ?? throw new LlrpProtocolException("Access result is missing AccessSpecID.");
        var epcParameter = parameters.FirstOrDefault(IsEpcParameter)
            ?? throw new LlrpProtocolException("Access result is missing EPC data.");
        return new TagAccessResult(
            BinaryPrimitives.ReadUInt32BigEndian(accessSpec.Value.Span),
            DecodeEpc(epcParameter),
            resultParameters.Select(DecodeResult).ToArray());
    }

    private static string? KindOf(ushort type) => (LlrpParameterType)type switch
    {
        LlrpParameterType.C1G2ReadOpSpecResult => "read",
        LlrpParameterType.C1G2WriteOpSpecResult => "write",
        LlrpParameterType.C1G2LockOpSpecResult => "lock",
        LlrpParameterType.C1G2KillOpSpecResult => "kill",
        _ => null
    };

    private static TagOperationResult DecodeResult(LlrpRawParameter parameter)
    {
        var kind = KindOf(parameter.Type)!;
        var value = parameter.Value.Span;
        var fixedLength = kind switch { "read" => 5, "write" => 5, _ => 3 };
        if (value.Length < fixedLength)
        {
            throw new LlrpProtocolException($"C1G2 {kind} result is shorter than its fixed fields.");
        }

        var code = value[0];
        var name = TagAccessCodes.Name(kind, code) ?? throw new LlrpProtocolException($"Unknown C1G2 {kind} result {code}.");
        var opSpecId = BinaryPrimitives.ReadUInt16BigEndian(value[1..]);
        ushort words = 0;
        string? data = null;
        if (kind is "read" or "write")
        {
            words = BinaryPrimitives.ReadUInt16BigEndian(value[3..]);
        }
        if (kind == "read")
        {
            if (value.Length != 5 + (words * 2))
            {
                throw new LlrpProtocolException("C1G2 read word count does not match its data length.");
            }
            data = code == 0 ? Convert.ToHexString(value[5..]) : null;
        }
        else if (value.Length != fixedLength)
        {
            throw new LlrpProtocolException($"C1G2 {kind} result has unexpected trailing bytes.");
        }

        return new TagOperationResult(opSpecId, kind, code, name, words, data);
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
