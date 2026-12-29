using System.Buffers.Binary;
using System.Text;

namespace NetScope.Core.Probes;

/// <summary>Just enough of the DNS wire format for a query and for reading PTR answers.</summary>
public static class DnsMessage
{
    public const ushort TypeNs = 2;
    public const ushort TypePtr = 12;

    /// <summary>Builds a single-question query. An empty name means the root.</summary>
    public static byte[] Query(ushort id, string name, ushort type)
    {
        var packet = new List<byte>
        {
            (byte)(id >> 8), (byte)id, 0x01, 0x00, // recursion desired
            0, 1, 0, 0, 0, 0, 0, 0,                // one question
        };
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            packet.Add((byte)label.Length);
            packet.AddRange(Encoding.ASCII.GetBytes(label));
        }
        packet.AddRange([0, (byte)(type >> 8), (byte)type, 0, 1]); // end of name, type, class IN
        return [.. packet];
    }

    public static bool IsResponseTo(byte[] data, ushort id) =>
        data.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(data) == id && (data[2] & 0x80) != 0;

    /// <summary>Returns the target of the first PTR answer, or null.</summary>
    public static string? ReadPointer(byte[] data)
    {
        try
        {
            var questions = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
            var answers = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6));
            var offset = 12;
            for (var i = 0; i < questions; i++)
            {
                ReadName(data, ref offset);
                offset += 4;
            }
            for (var i = 0; i < answers; i++)
            {
                ReadName(data, ref offset);
                var type = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));
                var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 8));
                offset += 10;
                if (type == TypePtr)
                {
                    var start = offset;
                    return ReadName(data, ref start);
                }
                offset += length;
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException)
        {
            // Truncated or malformed packet from the network.
        }
        return null;
    }

    private static string ReadName(byte[] data, ref int offset)
    {
        var labels = new List<string>();
        var position = offset;
        var jumped = false;
        for (var guard = 0; guard < 64; guard++)
        {
            int length = data[position];
            if (length == 0)
            {
                if (!jumped) offset = position + 1;
                return string.Join('.', labels);
            }
            if ((length & 0xC0) == 0xC0) // compression pointer
            {
                if (!jumped) offset = position + 2;
                position = (length & 0x3F) << 8 | data[position + 1];
                jumped = true;
                continue;
            }
            labels.Add(Encoding.UTF8.GetString(data, position + 1, length));
            position += length + 1;
        }
        throw new ArgumentException("DNS name is too long or loops.");
    }
}

/// <summary>Asks a DNS server for the root name servers, which changes nothing.</summary>
public sealed class DnsProbe : IServiceProbe
{
    public async Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken)
    {
        var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        var reply = await Net.UdpExchangeAsync(context.Address, context.Port,
            DnsMessage.Query(id, "", DnsMessage.TypeNs), context.TimeoutMilliseconds, cancellationToken);
        if (reply is null || !DnsMessage.IsResponseTo(reply, id)) return null;

        var detail = (reply[3] & 0x0F) switch
        {
            0 => (reply[3] & 0x80) != 0 ? "recursive resolver" : "answers queries",
            5 => "refuses outside queries",
            var code => $"response code {code}",
        };
        return new ProbeResult("DNS", detail);
    }
}

/// <summary>Sends an SNTP client request, the same query every computer makes to set its clock.</summary>
public sealed class NtpProbe : IServiceProbe
{
    public async Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken)
    {
        var request = new byte[48];
        request[0] = 0x23; // version 4, client mode
        var reply = await Net.UdpExchangeAsync(context.Address, context.Port, request, context.TimeoutMilliseconds, cancellationToken);
        return reply is { Length: >= 48 } && (reply[0] & 0x07) == 4
            ? new ProbeResult("NTP", $"stratum {reply[1]}")
            : null;
    }
}
