using System.Net;
using System.Net.Sockets;
using System.Text;
using NetScope.Actions;
using NetScope.Core.Discovery;
using NetScope.Core.Integration;
using NetScope.Core.Models;
using NetScope.Core.Probes;
using NetScope.Core.Scanning;
using NetScope.Core.Storage;

namespace NetScope.Tests;

/// <summary>A TCP server on 127.0.0.1 that sends a fixed reply and records what it was sent.</summary>
public sealed class FakeServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly StringBuilder _received = new();

    public FakeServer(string reply, bool waitForRequest = false, int port = 0)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _ = ServeAsync(reply, waitForRequest);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string Received { get { lock (_received) return _received.ToString(); } }

    private async Task ServeAsync(string reply, bool waitForRequest)
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                _ = HandleAsync(client, reply, waitForRequest);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    private async Task HandleAsync(TcpClient client, string reply, bool waitForRequest)
    {
        using var _ = client;
        var stream = client.GetStream();
        var buffer = new byte[2048];
        try
        {
            if (waitForRequest) await Record(await stream.ReadAsync(buffer));
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
            client.Client.Shutdown(SocketShutdown.Send);
            int read;
            while ((read = await stream.ReadAsync(buffer)) > 0) await Record(read);
        }
        catch (Exception e) when (e is IOException or SocketException) { }

        Task Record(int count)
        {
            lock (_received) _received.Append(Encoding.ASCII.GetString(buffer, 0, count));
            return Task.CompletedTask;
        }
    }

    public void Dispose() => _listener.Stop();
}

public class ProbeTests
{
    private static ProbeContext Local(int port) => new(IPAddress.Loopback, port, 2000);

    [Fact]
    public async Task BannerProbeConfirmsOnlyTheExpectedGreeting()
    {
        using var server = new FakeServer("SSH-2.0-Test\r\n");

        var ssh = await new BannerProbe("SSH", "SSH-").ProbeAsync(Local(server.Port), default);
        var ftp = await new BannerProbe("FTP", "220").ProbeAsync(Local(server.Port), default);

        Assert.Equal("SSH-2.0-Test", ssh?.Detail);
        Assert.Null(ftp);
        Assert.Equal("", server.Received);
    }

    [Fact]
    public async Task HttpAndApiProbesOnlySendGetRequests()
    {
        const string body = "{\"openapi\":\"3.0.0\"}";
        using var server = new FakeServer(
            $"HTTP/1.1 200 OK\r\nServer: test\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}",
            waitForRequest: true);

        var web = await new HttpProbe().ProbeAsync(Local(server.Port), default);
        var api = await new ApiProbe().ProbeAsync(Local(server.Port), default);

        Assert.Equal(("HTTP", "200 OK; test", "api"), (web?.Service, web?.Detail, web?.ServiceId));
        Assert.Equal("HTTP API", api?.Service);
        Assert.StartsWith("GET / HTTP/1.1", server.Received);
        Assert.DoesNotContain("POST ", server.Received);
    }

    [Theory]
    [InlineData("/redfish/v1", 200, "application/json", "{\"RedfishVersion\":\"1.6\"}", "", "Redfish API at /redfish/v1")]
    [InlineData("/", 401, "text/plain", "", "Bearer realm=x", "Token protected API at /")]
    [InlineData("/", 404, "application/problem+json", "{}", "", "JSON response at /")]
    [InlineData("/api", 404, "application/json", "{}", "", null)]
    [InlineData("/", 200, "text/html", "<html/>", "", null)]
    public void ApiEvidenceIsClassified(string path, int status, string type, string body, string auth, string? expected) =>
        Assert.Equal(expected, ApiProbe.Classify(path, new HttpReply(false, status, "", type, "", auth, body)));

    [Fact]
    public async Task ServiceSearchReportsOnlyConfirmedServicesAndNeverWritesToPrinters()
    {
        using var printer = new FakeServer("", port: 9100);
        var found = new List<HostResult>();
        var options = new ScanOptions { ServiceIds = ["print"], ResolveHostnames = false };

        await new ScanEngine().ScanAsync([IPAddress.Loopback], options, new Sink(found), default);

        var host = Assert.Single(found);
        Assert.True(host.IsUp);
        Assert.Contains(host.Ports, p => p is { Port: 9100, Service: "JetDirect", ServiceId: "print" });
        Assert.Equal("", printer.Received);
    }

    [Fact]
    public async Task CustomDepthReportsOpenPortsAndCanBeCancelled()
    {
        using var server = new FakeServer("hello");
        var found = new List<HostResult>();
        var options = new ScanOptions { Depth = ScanDepth.Custom, CustomPorts = server.Port.ToString(), ResolveHostnames = false };

        await new ScanEngine().ScanAsync([IPAddress.Loopback], options, new Sink(found), default);

        Assert.Equal(server.Port, Assert.Single(Assert.Single(found).Ports).Port);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScanEngine().ScanAsync([IPAddress.Loopback], options, new Sink(found), new CancellationToken(canceled: true)));
    }

    private sealed class Sink(List<HostResult> results) : IProgress<HostResult>
    {
        public void Report(HostResult value) { lock (results) results.Add(value); }
    }
}

public class ProtocolTests
{
    [Fact]
    public void ReadsACompressedPointerAnswer()
    {
        var query = DnsMessage.Query(7, "1.0.0.10.in-addr.arpa", DnsMessage.TypePtr);
        query[2] = 0x84; // response
        query[7] = 1;    // one answer
        byte[] answer =
        [
            0xC0, 12, 0, 12, 0, 1, 0, 0, 0, 60, 0, 12,
            4, (byte)'h', (byte)'o', (byte)'s', (byte)'t', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0,
        ];
        byte[] reply = [.. query, .. answer];

        Assert.True(DnsMessage.IsResponseTo(reply, 7));
        Assert.Equal("host.local", DnsMessage.ReadPointer(reply));
        Assert.Null(DnsMessage.ReadPointer(reply[..^8]));
    }

    [Fact]
    public void ReadsNetBiosNameAndMac()
    {
        var data = new byte[57 + 2 * 18 + 6];
        data[56] = 2;
        Encoding.ASCII.GetBytes("WORKGROUP      ").CopyTo(data, 57);
        data[57 + 16] = 0x80; // group name, not the computer
        Encoding.ASCII.GetBytes("FILESERVER     ").CopyTo(data, 75);
        new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55 }.CopyTo(data, 93);

        Assert.Equal(new NetBiosInfo("FILESERVER", "00:11:22:33:44:55"), HostnameResolver.ParseNodeStatus(data));
        Assert.Null(HostnameResolver.ParseNodeStatus(data[..70]));
    }

    [Fact]
    public void DhcpUsesInformAndReadsTheAcknowledgement()
    {
        var packet = DhcpProbe.BuildInform(0x01020304, IPAddress.Parse("10.0.0.5"), [1, 2, 3, 4, 5, 6]);
        Assert.Equal([53, 1, 8], packet[240..243]); // INFORM, never DISCOVER
        Assert.Null(DhcpProbe.ParseAck(packet));

        packet[0] = 2;
        byte[] options = [53, 1, 5, 54, 4, 10, 0, 0, 1, 3, 4, 10, 0, 0, 254, 255];
        options.CopyTo(packet, 240);
        var reply = DhcpProbe.ParseAck(packet);

        Assert.Equal((0x01020304u, "10.0.0.1", "10.0.0.254"),
            (reply!.TransactionId, reply.ServerId!.ToString(), reply.Router!.ToString()));
    }

    [Fact]
    public void FindsManufacturersAndRandomisedAddresses()
    {
        Assert.True(VendorLookup.Count > 30000);
        Assert.Contains("Cisco", VendorLookup.Find("00:00:0C:12:34:56"));
        Assert.Contains("locally administered", VendorLookup.Find("DA:A1:19:00:00:01"));
        Assert.Equal("", VendorLookup.Find(""));
    }
}

public class IntegrationTests
{
    [Fact]
    public void BuildsSshCommandsForEachClient()
    {
        var settings = new AppSettings { SshUser = "admin", SshPort = 2222 };
        Assert.Equal(["/k", "ssh.exe", "-p", "2222", "admin@10.0.0.1"], Commands.Ssh(settings, "10.0.0.1").Arguments);

        settings.SshClient = SshClient.PuTty;
        Assert.Equal(["-ssh", "admin@10.0.0.1", "-P", "2222"], Commands.Ssh(settings, "10.0.0.1").Arguments);

        settings.SshClient = SshClient.Custom;
        settings.SshPath = @"C:\Tools\term.exe";
        settings.SshUser = "";
        Assert.Equal(["10.0.0.1", "-p", "2222"], Commands.Ssh(settings, "10.0.0.1").Arguments);
    }

    [Fact]
    public void RefusesValuesThatCouldInjectCommands()
    {
        Assert.Throws<ArgumentException>(() => Commands.Ssh(new AppSettings { SshUser = "a&calc" }, "10.0.0.1"));
        Assert.Throws<ArgumentException>(() => Commands.Ssh(new AppSettings(), "10.0.0.1 & calc"));
        Assert.Throws<ArgumentException>(() => Commands.SharePath("10.0.0.1", @"..\x"));
        Assert.Equal(@"\\10.0.0.1\srv\nfs", Commands.SharePath("10.0.0.1", "/srv/nfs"));
    }

    [Fact]
    public void MenuActionsAreDiscoveredAutomatically()
    {
        var headers = ActionRegistry.HostActions().Select(a => a.Header).ToList();

        Assert.Contains("Open SSH session", headers);
        Assert.Contains("Browse SMB shares in Explorer", headers);
        Assert.Contains("Open NFS export in Explorer…", headers);
        Assert.NotEmpty(ActionRegistry.ToolActions());
    }
}
