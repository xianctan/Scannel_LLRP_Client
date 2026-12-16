using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

/// <summary>The read-only view of <see cref="LlrpAccessResultDecoder"/>: one result per Read in the reports.</summary>
public static class LlrpTidReadResultDecoder
{
    public static IReadOnlyList<TidReadResult> Decode(LlrpMessage message) =>
        LlrpAccessResultDecoder.Decode(message)
            .SelectMany(access => access.Results
                .Where(result => result.Kind == "read")
                .Select(result => new TidReadResult(
                    access.AccessSpecId,
                    result.OpSpecId,
                    access.Epc,
                    (TidReadStatus)result.Code,
                    result.DataHex)))
            .ToArray();
}
