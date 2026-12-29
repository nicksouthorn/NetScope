using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using NetScope.Core.Probes;
using NetScope.Core.Targets;

namespace NetScope.Core.Discovery;

/// <summary>Finds MAC addresses. ARP only works for hosts on a directly attached subnet.</summary>
public static class MacResolver
{
    public static string Format(ReadOnlySpan<byte> mac) =>
        mac.Length == 0 ? "" : string.Join(':', mac.ToArray().Select(b => b.ToString("X2")));

    /// <summary>Returns the MAC address, or an empty string when it cannot be found.</summary>
    public static async Task<string> ResolveAsync(IPAddress address, CancellationToken ct)
    {
        foreach (var (local, mask, mac) in LocalInterfaces())
        {
            if (local.Equals(address)) return Format(mac); // this computer
            var bits = IPv4.ToUInt32(mask);
            if (bits == 0 || (IPv4.ToUInt32(local) & bits) != (IPv4.ToUInt32(address) & bits)) continue;

            // SendARP blocks for several seconds when nothing answers, so keep it off the pool.
            return await Task.Factory.StartNew(() => Arp(address), ct,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(ct);
        }
        return "";
    }

    private static string Arp(IPAddress address)
    {
        // SendARP requires space for two ULONGs even for a six-byte Ethernet address.
        var mac = new byte[8];
        var length = mac.Length;
        var target = BitConverter.ToUInt32(address.GetAddressBytes());
        return SendARP(target, 0, mac, ref length) == 0 && length == 6 ? Format(mac.AsSpan(0, length)) : "";
    }

    private static IEnumerable<(IPAddress Address, IPAddress Mask, byte[] Mac)> LocalInterfaces() =>
        from nic in NetworkInterface.GetAllNetworkInterfaces()
        where nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
        from unicast in nic.GetIPProperties().UnicastAddresses
        where unicast.Address.AddressFamily == AddressFamily.InterNetwork
        select (unicast.Address, unicast.IPv4Mask, nic.GetPhysicalAddress().GetAddressBytes());

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destination, uint source, [Out] byte[] mac, ref int length);
}

/// <summary>The answer to a NetBIOS node status request.</summary>
public sealed record NetBiosInfo(string Name, string MacAddress);

/// <summary>
/// Learns a host name without logging on: reverse DNS, then a NetBIOS node status request,
/// then a multicast DNS reverse lookup sent directly to the host.
/// </summary>
public static class HostnameResolver
{
    public static async Task<(string Hostname, string MacAddress)> ResolveAsync(IPAddress address, int timeout, CancellationToken ct)
    {
        var netBios = await QueryNetBiosAsync(address, timeout, ct);
        var name = await ReverseDnsAsync(address, timeout * 2, ct);
        if (name.Length == 0) name = netBios?.Name ?? "";
        if (name.Length == 0) name = await QueryMulticastDnsAsync(address, timeout, ct);
        return (Net.Clean(name), netBios?.MacAddress ?? "");
    }

    private static async Task<string> ReverseDnsAsync(IPAddress address, int timeout, CancellationToken ct)
    {
        try
        {
            var entry = await Dns.GetHostEntryAsync(address.ToString(), ct)
                .WaitAsync(TimeSpan.FromMilliseconds(timeout), ct);
            return entry.HostName == address.ToString() ? "" : entry.HostName;
        }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException)
        {
            return "";
        }
    }

    private static async Task<string> QueryMulticastDnsAsync(IPAddress address, int timeout, CancellationToken ct)
    {
        var reverse = string.Join('.', address.GetAddressBytes().Reverse()) + ".in-addr.arpa";
        var reply = await Net.UdpExchangeAsync(address, 5353,
            DnsMessage.Query(0, reverse, DnsMessage.TypePtr), timeout, ct);
        return reply is null ? "" : DnsMessage.ReadPointer(reply) ?? "";
    }

    private static async Task<NetBiosInfo?> QueryNetBiosAsync(IPAddress address, int timeout, CancellationToken ct)
    {
        // NBSTAT query for the wildcard name "*", encoded as two letters per byte.
        byte[] request =
        [
            0x4E, 0x53, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0,
            32, (byte)'C', (byte)'K', .. Enumerable.Repeat((byte)'A', 30), 0,
            0, 0x21, 0, 1,
        ];
        var reply = await Net.UdpExchangeAsync(address, 137, request, timeout, ct);
        return reply is null ? null : ParseNodeStatus(reply);
    }

    /// <summary>Extracts the workstation name and MAC address from a node status response.</summary>
    public static NetBiosInfo? ParseNodeStatus(byte[] data)
    {
        // header(12) + name(34) + type, class, TTL, length(10), then the number of names.
        const int countAt = 56;
        if (data.Length <= countAt) return null;
        var count = data[countAt];
        var end = countAt + 1 + count * 18;
        if (data.Length < end + 6) return null;

        var name = "";
        for (var i = 0; i < count && name.Length == 0; i++)
        {
            var at = countAt + 1 + i * 18;
            var suffix = data[at + 15];
            var group = (data[at + 16] & 0x80) != 0;
            if (suffix == 0 && !group) name = Encoding.ASCII.GetString(data, at, 15).TrimEnd(' ', '\0');
        }
        var mac = data.AsSpan(end, 6);
        return new NetBiosInfo(name, mac.IndexOfAnyExcept((byte)0) < 0 ? "" : MacResolver.Format(mac));
    }
}
