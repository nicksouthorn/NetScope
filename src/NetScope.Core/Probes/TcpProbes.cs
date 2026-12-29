using System.Net.Sockets;
using System.Text;

namespace NetScope.Core.Probes;

/// <summary>
/// Reports a port as open without sending or reading anything. This is the only probe allowed
/// on printer ports, where any data sent could be printed.
/// </summary>
public sealed class ConnectProbe(Func<int, string> name) : IServiceProbe
{
    public ConnectProbe(string name) : this(_ => name) { }

    public async Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken)
    {
        using var socket = await Net.ConnectAsync(context.Address, context.Port, context.TimeoutMilliseconds, cancellationToken);
        return socket is null ? null : new ProbeResult(name(context.Port));
    }
}

/// <summary>Identifies services that greet the client first (SSH, FTP, SMTP, VNC ...). Sends nothing.</summary>
/// <param name="name">Service name.</param>
/// <param name="greeting">The text the greeting must start with.</param>
/// <param name="encryptedPorts">Ports where the greeting is inside TLS, so an open port is accepted.</param>
public sealed class BannerProbe(string name, string greeting, params int[] encryptedPorts) : IServiceProbe
{
    public async Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken)
    {
        using var socket = await Net.ConnectAsync(context.Address, context.Port, context.TimeoutMilliseconds, cancellationToken);
        if (socket is null) return null;
        if (encryptedPorts.Contains(context.Port)) return new ProbeResult(name + " (TLS)");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(context.TimeoutMilliseconds * 2);
        try
        {
            var buffer = new byte[256];
            var length = 0;
            while (length < greeting.Length)
            {
                var read = await socket.ReceiveAsync(buffer.AsMemory(length), SocketFlags.None, cts.Token);
                if (read == 0) break;
                length += read;
            }
            var banner = Encoding.ASCII.GetString(buffer, 0, length);
            if (!banner.StartsWith(greeting, StringComparison.Ordinal)) return null;
            return new ProbeResult(name, Net.Clean(banner.Split('\n')[0]));
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
