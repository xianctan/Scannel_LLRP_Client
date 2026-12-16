using System.Buffers.Binary;
using Llrp.Protocol;
using Rfid.Core;

namespace Rfid.Readers.Llrp;

public static class LlrpAccessMessageBuilder
{
    private const byte C1G2ProtocolId = 1;

    public static ReadOnlyMemory<byte> BuildAddAccessSpec(TidReadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.AccessSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "AccessSpec ID zero is reserved.");
        }
        if (plan.OpSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "OpSpec ID zero is reserved by this client.");
        }

        return BuildAddAccessSpec(ToAccessPlan(plan));
    }

    public static TagAccessPlan ToAccessPlan(TidReadPlan plan) => new(
        plan.AccessSpecId,
        plan.Epc,
        [new ReadOperation(plan.OpSpecId, TagMemoryBank.Tid, plan.WordPointer, plan.WordCount)],
        plan.AntennaId,
        plan.RoSpecId);

    public static ReadOnlyMemory<byte> BuildAddAccessSpec(TagAccessPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        plan.Validate();

        var epc = HexBytes.Parse(plan.Epc, "The target EPC", ushort.MaxValue / 8);
        var bitCount = checked((ushort)(epc.Length * 8));
        var targetValue = new byte[7 + (epc.Length * 2)];
        targetValue[0] = 0x60; // EPC memory bank and Match=true.
        BinaryPrimitives.WriteUInt16BigEndian(targetValue.AsSpan(1), 32); // Skip CRC and PC words.
        BinaryPrimitives.WriteUInt16BigEndian(targetValue.AsSpan(3), bitCount);
        targetValue.AsSpan(5, epc.Length).Fill(0xFF);
        BinaryPrimitives.WriteUInt16BigEndian(targetValue.AsSpan(5 + epc.Length), bitCount);
        epc.CopyTo(targetValue, 7 + epc.Length);
        var target = EncodeTlv((ushort)LlrpParameterType.C1G2TargetTag, targetValue);
        var tagSpec = EncodeTlv((ushort)LlrpParameterType.C1G2TagSpec, target);

        var parts = new List<ReadOnlyMemory<byte>> { tagSpec };
        parts.AddRange(plan.Operations.Select(operation => (ReadOnlyMemory<byte>)EncodeOperation(operation)));
        var accessCommand = EncodeTlv((ushort)LlrpParameterType.AccessCommand, Concat(parts.ToArray()));

        var stopValue = new byte[3];
        stopValue[0] = 1; // Stop and automatically delete after one execution.
        BinaryPrimitives.WriteUInt16BigEndian(stopValue.AsSpan(1), 1);
        var stopTrigger = EncodeTlv((ushort)LlrpParameterType.AccessSpecStopTrigger, stopValue);
        var report = EncodeTlv((ushort)LlrpParameterType.AccessReportSpec, new byte[] { 1 });

        var fixedValue = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(fixedValue, plan.AccessSpecId);
        BinaryPrimitives.WriteUInt16BigEndian(fixedValue.AsSpan(4), plan.AntennaId);
        fixedValue[6] = C1G2ProtocolId;
        fixedValue[7] = 0; // Disabled, as required by ADD_ACCESSSPEC.
        BinaryPrimitives.WriteUInt32BigEndian(fixedValue.AsSpan(8), plan.RoSpecId);
        return EncodeTlv(
            (ushort)LlrpParameterType.AccessSpec,
            Concat(fixedValue, stopTrigger, accessCommand, report));
    }

    private static byte[] EncodeOperation(TagOperation operation)
    {
        switch (operation)
        {
            case ReadOperation read:
            {
                var value = new byte[11];
                BinaryPrimitives.WriteUInt16BigEndian(value, read.OpSpecId);
                BinaryPrimitives.WriteUInt32BigEndian(value.AsSpan(2), read.AccessPassword);
                value[6] = (byte)((byte)read.Bank << 6);
                BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(7), read.WordPointer);
                BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(9), read.WordCount);
                return EncodeTlv((ushort)LlrpParameterType.C1G2Read, value);
            }
            case WriteOperation write:
            {
                var data = HexBytes.Parse(write.DataHex, "The write data", 64);
                var value = new byte[11 + data.Length];
                BinaryPrimitives.WriteUInt16BigEndian(value, write.OpSpecId);
                BinaryPrimitives.WriteUInt32BigEndian(value.AsSpan(2), write.AccessPassword);
                value[6] = (byte)((byte)write.Bank << 6);
                BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(7), write.WordPointer);
                BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(9), (ushort)(data.Length / 2));
                data.CopyTo(value, 11);
                return EncodeTlv((ushort)LlrpParameterType.C1G2Write, value);
            }
            case LockOperation lockOperation:
            {
                var head = new byte[6];
                BinaryPrimitives.WriteUInt16BigEndian(head, lockOperation.OpSpecId);
                BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(2), lockOperation.AccessPassword);
                var payloads = lockOperation.Locks
                    .Select(setting => EncodeTlv((ushort)LlrpParameterType.C1G2LockPayload, new[] { (byte)setting.Privilege, (byte)setting.Field }))
                    .ToList();
                payloads.Insert(0, head);
                return EncodeTlv((ushort)LlrpParameterType.C1G2Lock, Concat(payloads.Select(payload => (ReadOnlyMemory<byte>)payload).ToArray()));
            }
            case KillOperation kill:
            {
                var value = new byte[6];
                BinaryPrimitives.WriteUInt16BigEndian(value, kill.OpSpecId);
                BinaryPrimitives.WriteUInt32BigEndian(value.AsSpan(2), kill.KillPassword);
                return EncodeTlv((ushort)LlrpParameterType.C1G2Kill, value);
            }
            default:
                throw new ArgumentException($"Unsupported operation {operation.GetType().Name}.", nameof(operation));
        }
    }

    public static ReadOnlyMemory<byte> BuildAccessSpecId(uint accessSpecId)
    {
        if (accessSpecId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(accessSpecId), "AccessSpec ID zero is reserved for all AccessSpecs.");
        }

        var value = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(value, accessSpecId);
        return value;
    }

    private static byte[] EncodeTlv(ushort type, ReadOnlyMemory<byte> value) =>
        LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(type, value));

    private static byte[] Concat(params ReadOnlyMemory<byte>[] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.Span.CopyTo(result.AsSpan(offset));
            offset += part.Length;
        }
        return result;
    }
}
