using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetScope.Core.Probes;

/// <summary>A decoded DHCP server reply.</summary>
public sealed record DhcpReply(uint TransactionId, IPAddress? ServerId, IPAddress? Router, IPAddress? DnsServer);

/// <summary>
/// Detects DHCP servers with DHCPINFORM, the message a client with a fixed address uses to ask
/// for network settings. Unlike DHCPDISCOVER it never allocates or reserves a lease.
/// </summary>
public sealed class DhcpProbe : IServiceProbe
{
    private const uint MagicCookie = 0x63825363;

    // One shared socket per local address, open only while probes are waiting, so that port 68
    // is not held away from the Windows DHCP client any longer than necessary.
    private static readonly object Gate = new();
    private static readonly Dictionary<IPAddress, Listener> Listeners = [];

    public async Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken)
    {
        var local = LocalAddressFor(context.Address);
        if (local is null) return null;

        var listener = Acquire(local);
        if (listener is null) return null;
        var xid = (uint)Random.Shared.Next();
        var waiting = new TaskCompletionSource<(IPAddress From, DhcpReply Reply)>(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.Pending[xid] = waiting;
        try
        {
            var packet = BuildInform(xid, local, MacOf(local));
            await listener.Socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(context.Address, context.Port), cancellationToken);
            var (from, reply) = await waiting.Task.WaitAsync(
                TimeSpan.FromMilliseconds(context.TimeoutMilliseconds), cancellationToken);
            if (!from.Equals(context.Address) && !context.Address.Equals(reply.ServerId)) return null;

            var details = new List<string>();
            if (reply.Router is not null) details.Add($"router {reply.Router}");
            if (reply.DnsServer is not null) details.Add($"DNS {reply.DnsServer}");
            return new ProbeResult("DHCP", string.Join(", ", details));
        }
        catch (Exception e) when (e is SocketException or TimeoutException)
        {
            return null;
        }
        finally
        {
            listener.Pending.TryRemove(xid, out _);
            Release(local, listener);
        }
    }

    public static byte[] BuildInform(uint xid, IPAddress client, byte[] mac)
    {
        var packet = new byte[300];
        packet[0] = 1; // BOOTREQUEST
        packet[1] = 1; // Ethernet
        packet[2] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), xid);
        client.GetAddressBytes().CopyTo(packet, 12); // ciaddr
        mac.AsSpan(0, Math.Min(mac.Length, 6)).CopyTo(packet.AsSpan(28));
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(236), MagicCookie);
        ReadOnlySpan<byte> options =
        [
            53, 1, 8,          // message type: INFORM
            55, 3, 1, 3, 6,    // wanted: mask, router, DNS
            255,
        ];
        options.CopyTo(packet.AsSpan(240));
        return packet;
    }

    /// <summary>Parses a DHCPACK, returning null for anything else.</summary>
    public static DhcpReply? ParseAck(ReadOnlySpan<byte> data)
    {
        if (data.Length < 241 || data[0] != 2 || BinaryPrimitives.ReadUInt32BigEndian(data[236..]) != MagicCookie)
            return null;

        byte type = 0;
        IPAddress? server = null, router = null, dns = null;
        for (var i = 240; i < data.Length && data[i] != 255;)
        {
            if (data[i] == 0) { i++; continue; }
            if (i + 1 >= data.Length || i + 2 + data[i + 1] > data.Length) break;
            var value = data.Slice(i + 2, data[i + 1]);
            if (data[i] == 53 && value.Length == 1) type = value[0];
            else if (data[i] == 54 && value.Length == 4) server = new IPAddress(value);
            else if (data[i] == 3 && value.Length >= 4) router = new IPAddress(value[..4]);
            else if (data[i] == 6 && value.Length >= 4) dns = new IPAddress(value[..4]);
            i += 2 + value.Length;
        }
        return type == 5 ? new DhcpReply(BinaryPrimitives.ReadUInt32BigEndian(data[4..]), server, router, dns) : null;
    }

    private static IPAddress? LocalAddressFor(IPAddress target)
    {
        try
        {
            // Connecting a UDP socket sends nothing; it only selects the outgoing interface.
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
            socket.Connect(target, 67);
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException) { return null; }
    }

    private static byte[] MacOf(IPAddress local) =>
        NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)))
            ?.GetPhysicalAddress().GetAddressBytes() ?? [];

    private static Listener? Acquire(IPAddress local)
    {
        lock (Gate)
        {
            if (!Listeners.TryGetValue(local, out var listener))
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    socket.Bind(new IPEndPoint(local, 68));
                }
                catch (SocketException)
                {
                    socket.Dispose();
                    return null;
                }
                listener = new Listener(socket);
                Listeners[local] = listener;
                _ = listener.ReceiveAsync();
            }
            listener.Users++;
            return listener;
        }
    }

    private static void Release(IPAddress local, Listener listener)
    {
        lock (Gate)
        {
            if (--listener.Users > 0) return;
            Listeners.Remove(local);
            listener.Socket.Dispose();
        }
    }

    private sealed class Listener(Socket socket)
    {
        public Socket Socket { get; } = socket;
        public int Users { get; set; }
        public ConcurrentDictionary<uint, TaskCompletionSource<(IPAddress, DhcpReply)>> Pending { get; } = new();

        public async Task ReceiveAsync()
        {
            var buffer = new byte[2048];
            while (true)
            {
                try
                {
                    var result = await Socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0));
                    var reply = ParseAck(buffer.AsSpan(0, result.ReceivedBytes));
                    if (reply is not null && Pending.TryGetValue(reply.TransactionId, out var waiting))
                        waiting.TrySetResult((((IPEndPoint)result.RemoteEndPoint).Address, reply));
                }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    // An unreachable target or an oversized datagram; keep listening.
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                    return;
                }
            }
        }
    }
}
