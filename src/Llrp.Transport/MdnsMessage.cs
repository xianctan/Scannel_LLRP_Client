using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Llrp.Transport;

/// <summary>
/// The two packets of a one-shot multicast DNS lookup (RFC 6762): the question we send and
/// the answer we read. Only host-name address records are understood.
/// </summary>
public static class MdnsMessage
{
    public const int TypeA = 1;
    public const int TypeAaaa = 28;

    private const ushort ClassInternetUnicastResponse = 0x8001;
    private const int HeaderLength = 12;
    private const int MaximumNameJumps = 16;

    public static string NormalizeName(string name) => name.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>
    /// The questions to send, one packet each: the IPv4 address, then the IPv6 address. They must be
    /// separate packets: the multicast DNS responder in the Pico firmware (lwIP) ignores a packet
    /// that carries two questions.
    /// </summary>
    public static byte[][] BuildQueries(string name) => [BuildQuery(name, TypeA), BuildQuery(name, TypeAaaa)];

    /// <summary>One packet with one question for one record type.</summary>
    public static byte[] BuildQuery(string name, int type)
    {
        var normalized = NormalizeName(name);
        var labels = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0)
        {
            throw new ArgumentException("The name is empty.", nameof(name));
        }

        var nameBytes = new List<byte>();
        foreach (var label in labels)
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length is 0 or > 63)
            {
                throw new ArgumentException($"The name label '{label}' is not 1 to 63 bytes long.", nameof(name));
            }

            nameBytes.Add((byte)bytes.Length);
            nameBytes.AddRange(bytes);
        }

        nameBytes.Add(0);
        if (nameBytes.Count > 255)
        {
            throw new ArgumentException("The name is too long.", nameof(name));
        }

        var packet = new List<byte>(HeaderLength + nameBytes.Count + 4);
        var header = new byte[HeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), 1); // one question
        packet.AddRange(header);
        packet.AddRange(nameBytes);
        var tail = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(tail.AsSpan(0), (ushort)type);
        BinaryPrimitives.WriteUInt16BigEndian(tail.AsSpan(2), ClassInternetUnicastResponse);
        packet.AddRange(tail);
        return [.. packet];
    }

    /// <summary>
    /// The addresses an answer packet gives for <paramref name="name"/>. A damaged or unrelated
    /// packet gives an empty list; nothing here throws on bad input.
    /// </summary>
    public static IReadOnlyList<IPAddress> ParseAddresses(ReadOnlySpan<byte> packet, string name)
    {
        var wanted = NormalizeName(name);
        var found = new List<IPAddress>();
        if (packet.Length < HeaderLength)
        {
            return found;
        }

        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        if ((flags & 0x8000) == 0)
        {
            return found; // a question, not an answer
        }

        int questions = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
        int records = BinaryPrimitives.ReadUInt16BigEndian(packet[6..])
            + BinaryPrimitives.ReadUInt16BigEndian(packet[8..])
            + BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);
        var offset = HeaderLength;

        for (var index = 0; index < questions; index++)
        {
            if (!TrySkipName(packet, ref offset) || offset + 4 > packet.Length)
            {
                return found;
            }

            offset += 4;
        }

        for (var index = 0; index < records; index++)
        {
            if (!TryReadName(packet, ref offset, out var recordName) || offset + 10 > packet.Length)
            {
                return found;
            }

            int type = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 8)..]);
            offset += 10;
            if (offset + length > packet.Length)
            {
                return found;
            }

            if (string.Equals(NormalizeName(recordName), wanted, StringComparison.Ordinal))
            {
                if (type == TypeA && length == 4)
                {
                    found.Add(new IPAddress(packet.Slice(offset, 4)));
                }
                else if (type == TypeAaaa && length == 16)
                {
                    found.Add(new IPAddress(packet.Slice(offset, 16)));
                }
            }

            offset += length;
        }

        return found;
    }

    private static bool TrySkipName(ReadOnlySpan<byte> packet, ref int offset) =>
        TryReadName(packet, ref offset, out _);

    private static bool TryReadName(ReadOnlySpan<byte> packet, ref int offset, out string name)
    {
        var labels = new List<string>();
        var position = offset;
        var resumeAt = -1;
        var jumps = 0;
        name = string.Empty;
        while (true)
        {
            if (position >= packet.Length)
            {
                return false;
            }

            int length = packet[position];
            if (length == 0)
            {
                position++;
                break;
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= packet.Length || ++jumps > MaximumNameJumps)
                {
                    return false;
                }

                var target = ((length & 0x3F) << 8) | packet[position + 1];
                if (resumeAt < 0)
                {
                    resumeAt = position + 2;
                }

                position = target;
                continue;
            }

            if ((length & 0xC0) != 0 || position + 1 + length > packet.Length)
            {
                return false;
            }

            labels.Add(Encoding.UTF8.GetString(packet.Slice(position + 1, length)));
            position += 1 + length;
        }

        offset = resumeAt >= 0 ? resumeAt : position;
        name = string.Join('.', labels);
        return true;
    }
}
