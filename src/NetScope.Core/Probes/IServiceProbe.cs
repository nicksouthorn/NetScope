using System.Net;
using System.Net.Sockets;

namespace NetScope.Core.Probes;

/// <summary>The address and port a probe is to examine.</summary>
public sealed record ProbeContext(IPAddress Address, int Port, int TimeoutMilliseconds);

/// <summary>A positive identification. <paramref name="ServiceId"/> overrides the catalogue's id when set.</summary>
public sealed record ProbeResult(string Service, string Detail = "", string? ServiceId = null);

/// <summary>
/// Confirms that a particular service answers on a port. Probes must be read-only: no log-ons,
/// and nothing that could create, change or print anything on the target.
/// </summary>
public interface IServiceProbe
{
    /// <returns>The identification, or null when the service is not there.</returns>
    Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken);
}

/// <summary>Socket helpers shared by the probes.</summary>
public static class Net
{
    public static async Task<Socket?> ConnectAsync(IPAddress address, int port, int timeout, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(address, port, cts.Token);
            return socket;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            socket.Dispose();
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Sends one datagram and waits for one reply from the same address and port.</summary>
    public static async Task<byte[]?> UdpExchangeAsync(IPAddress address, int port, byte[] request, int timeout, CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(address, port, cts.Token);
            await socket.SendAsync(request, SocketFlags.None, cts.Token);
            var buffer = new byte[4096];
            var length = await socket.ReceiveAsync(buffer, SocketFlags.None, cts.Token);
            return buffer[..length];
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            // A closed UDP port shows up as a SocketException (ICMP port unreachable).
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Makes text received from the network safe to display on one line.</summary>
    public static string Clean(string? text, int maximum = 120)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var chars = text.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? ' ' : c);
        var cleaned = string.Join(' ', new string(chars.ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length > maximum ? cleaned[..maximum] + "…" : cleaned;
    }
}
