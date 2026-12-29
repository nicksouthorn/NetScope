using System.Net;
using System.Net.NetworkInformation;
using NetScope.Core.Discovery;
using NetScope.Core.Models;
using NetScope.Core.Probes;

namespace NetScope.Core.Scanning;

/// <summary>Scans a list of addresses, reporting each host as it is finished.</summary>
public sealed class ScanEngine
{
    /// <param name="targets">Addresses to scan.</param>
    /// <param name="options">Depth or services, timeouts and concurrency.</param>
    /// <param name="progress">Receives one result per address, in completion order.</param>
    /// <param name="cancellationToken">Stops the scan.</param>
    public async Task ScanAsync(IReadOnlyList<IPAddress> targets, ScanOptions options,
        IProgress<HostResult> progress, CancellationToken cancellationToken)
    {
        // Resolve the port list first so that a mistake in it is reported before anything is sent.
        var tcpPorts = ServiceCatalog.TcpPorts(options);
        var udpServices = ServiceCatalog.UdpServices(options);
        using var connections = new SemaphoreSlim(Math.Max(1, options.MaxConcurrentConnections));

        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.MaxConcurrentHosts),
            CancellationToken = cancellationToken,
        };
        await Parallel.ForEachAsync(targets, parallel, async (address, ct) =>
            progress.Report(await ScanHostAsync(address, options, tcpPorts, udpServices, connections, ct)));
    }

    private static async Task<HostResult> ScanHostAsync(IPAddress address, ScanOptions options,
        IReadOnlyList<int> tcpPorts, IReadOnlyList<ServiceDefinition> udpServices,
        SemaphoreSlim connections, CancellationToken ct)
    {
        var timeout = options.TimeoutMilliseconds;
        var host = new HostResult { Address = address.ToString() };

        await PingAsync(host, address, timeout, ct);
        host.MacAddress = await MacResolver.ResolveAsync(address, ct);

        var tcp = await Task.WhenAll(tcpPorts.Select(port => Limited(() => ScanTcpAsync(address, port, options, ct))));
        host.Ports.AddRange(tcp.OfType<PortResult>());
        host.IsUp = host.PingReplied || host.MacAddress.Length > 0 || host.Ports.Count > 0;

        // In a depth scan, only hosts that are known to exist are sent UDP queries.
        if (host.IsUp || options.ServiceIds.Count > 0)
        {
            var udp = await Task.WhenAll(udpServices.Select(service => Limited(async () =>
            {
                var port = service.Ports[0];
                var found = await service.Probe.ProbeAsync(new ProbeContext(address, port, timeout), ct);
                return found is null ? null : new PortResult(port, Protocol.Udp, found.Service, found.Detail) { ServiceId = service.Id };
            })));
            host.Ports.AddRange(udp.OfType<PortResult>());
            host.IsUp |= host.Ports.Count > 0;
        }

        if (host.IsUp && options.ResolveHostnames)
        {
            var (name, netBiosMac) = await HostnameResolver.ResolveAsync(address, timeout, ct);
            host.Hostname = name;
            // NetBIOS reports the MAC even across routers, where ARP cannot reach.
            if (host.MacAddress.Length == 0) host.MacAddress = netBiosMac;
        }

        host.Manufacturer = VendorLookup.Find(host.MacAddress);
        host.Ports = [.. host.Ports.OrderBy(p => p.Port).ThenBy(p => p.Protocol)];
        return host;

        async Task<T> Limited<T>(Func<Task<T>> action)
        {
            await connections.WaitAsync(ct);
            try { return await action(); }
            finally { connections.Release(); }
        }
    }

    private static async Task PingAsync(HostResult host, IPAddress address, int timeout, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(timeout), cancellationToken: ct);
            if (reply.Status != IPStatus.Success) return;
            host.PingReplied = true;
            host.PingMilliseconds = reply.RoundtripTime;
        }
        catch (PingException)
        {
            // Unreachable network or similar; the other checks still run.
        }
    }

    private static async Task<PortResult?> ScanTcpAsync(IPAddress address, int port, ScanOptions options, CancellationToken ct)
    {
        var context = new ProbeContext(address, port, options.TimeoutMilliseconds);
        using (var socket = await Net.ConnectAsync(address, port, options.TimeoutMilliseconds, ct))
            if (socket is null) return null;

        var searching = options.ServiceIds.Count > 0;
        // A depth scan identifies with every probe except the API one, which makes several requests.
        // The API probe goes first when searching, as an API server is also a web server.
        var candidates = ServiceCatalog.Services
            .Where(s => s.Protocol == Protocol.Tcp && s.Ports.Contains(port)
                && (searching ? options.ServiceIds.Contains(s.Id) : s.Id != "api"))
            .OrderBy(s => s.Id == "api" ? 0 : 1);

        foreach (var service in candidates)
        {
            var found = await service.Probe.ProbeAsync(context, ct);
            if (found is not null)
                return new PortResult(port, Protocol.Tcp, found.Service, found.Detail) { ServiceId = found.ServiceId ?? service.Id };
        }

        // A service search reports only confirmed services; a depth scan reports every open port.
        return searching ? null : new PortResult(port, Protocol.Tcp, ServiceCatalog.WellKnownName(port));
    }
}
