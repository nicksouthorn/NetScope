using NetScope.Core.Models;
using NetScope.Core.Probes;

namespace NetScope.Core.Scanning;

/// <summary>A kind of service that can be searched for.</summary>
public sealed record ServiceDefinition(string Id, string Name, Protocol Protocol, int[] Ports, IServiceProbe Probe);

/// <summary>
/// The services NetScope knows about and the ports examined at each scan depth.
/// To support a new service, implement <see cref="IServiceProbe"/> (or reuse one) and add a line to
/// <see cref="Services"/>; it then appears in the service search list and the result filter.
/// </summary>
public static class ServiceCatalog
{
    private static readonly IServiceProbe Web = new HttpProbe();

    public static IReadOnlyList<ServiceDefinition> Services { get; } =
    [
        new("http", "HTTP(S) web server", Protocol.Tcp, [80, 81, 443, 3000, 5000, 5001, 8000, 8008, 8080, 8081, 8443, 8888, 9000, 9090], Web),
        new("api", "API server", Protocol.Tcp, [80, 443, 2375, 3000, 4000, 5000, 5001, 6443, 8000, 8008, 8080, 8081, 8443, 8888, 9000, 9090, 9200], new ApiProbe()),
        new("ssh", "SSH server", Protocol.Tcp, [22, 2222], new BannerProbe("SSH", "SSH-")),
        new("print", "Print server", Protocol.Tcp, [515, 631, 9100], new ConnectProbe(p => p switch { 515 => "LPD", 631 => "IPP", _ => "JetDirect" })),
        new("dns", "DNS server", Protocol.Udp, [53], new DnsProbe()),
        new("dhcp", "DHCP server", Protocol.Udp, [67], new DhcpProbe()),
        new("ntp", "NTP time server", Protocol.Udp, [123], new NtpProbe()),
        new("smb", "SMB / Windows file share", Protocol.Tcp, [139, 445], new ConnectProbe(p => p == 139 ? "NetBIOS session" : "SMB")),
        new("nfs", "NFS server", Protocol.Tcp, [111, 2049], new ConnectProbe(p => p == 111 ? "RPC portmapper" : "NFS")),
        new("ftp", "FTP server", Protocol.Tcp, [21], new BannerProbe("FTP", "220")),
        new("telnet", "Telnet server", Protocol.Tcp, [23], new ConnectProbe("Telnet")),
        new("smtp", "SMTP mail server", Protocol.Tcp, [25, 465, 587], new BannerProbe("SMTP", "220", 465)),
        new("pop3", "POP3 mail server", Protocol.Tcp, [110, 995], new BannerProbe("POP3", "+OK", 995)),
        new("imap", "IMAP mail server", Protocol.Tcp, [143, 993], new BannerProbe("IMAP", "* OK", 993)),
        new("rdp", "Remote Desktop", Protocol.Tcp, [3389], new ConnectProbe("RDP")),
        new("vnc", "VNC server", Protocol.Tcp, [5900, 5901], new BannerProbe("VNC", "RFB ")),
        new("ldap", "LDAP directory", Protocol.Tcp, [389, 636], new ConnectProbe(p => p == 636 ? "LDAPS" : "LDAP")),
        new("database", "Database server", Protocol.Tcp, [1433, 1521, 3306, 5432, 6379, 27017], new ConnectProbe(WellKnownName)),
    ];

    private static readonly int[] QuickPorts = [21, 22, 23, 25, 53, 80, 110, 139, 143, 443, 445, 3389, 8080];

    private static readonly int[] StandardPorts =
    [
        .. QuickPorts,
        81, 111, 135, 389, 465, 515, 587, 631, 636, 993, 995, 1433, 1521, 2049, 2222, 2375, 3000, 3306, 4000, 5000,
        5001, 5432, 5900, 5901, 6379, 6443, 8000, 8008, 8081, 8443, 8888, 9000, 9090, 9100, 9200, 27017,
    ];

    public static ServiceDefinition? Find(string id) => Services.FirstOrDefault(s => s.Id == id);

    /// <summary>The TCP ports a scan with these options connects to.</summary>
    public static IReadOnlyList<int> TcpPorts(ScanOptions options)
    {
        IEnumerable<int> ports = options.ServiceIds.Count > 0
            ? Services.Where(s => s.Protocol == Protocol.Tcp && options.ServiceIds.Contains(s.Id)).SelectMany(s => s.Ports)
            : options.Depth switch
            {
                ScanDepth.Quick => QuickPorts,
                ScanDepth.Standard => StandardPorts,
                ScanDepth.Deep => Enumerable.Range(1, 1024).Concat(StandardPorts),
                ScanDepth.Custom => PortList.Parse(options.CustomPorts),
                _ => [],
            };
        return ports.Distinct().Order().ToList();
    }

    /// <summary>The UDP services a scan with these options queries.</summary>
    public static IReadOnlyList<ServiceDefinition> UdpServices(ScanOptions options) =>
        Services.Where(s => s.Protocol == Protocol.Udp && (options.ServiceIds.Count > 0
            ? options.ServiceIds.Contains(s.Id)
            : options.Depth is ScanDepth.Standard or ScanDepth.Deep)).ToList();

    /// <summary>A conventional name for a port that no probe identified.</summary>
    public static string WellKnownName(int port) => port switch
    {
        21 => "FTP", 22 => "SSH", 23 => "Telnet", 25 => "SMTP", 53 => "DNS", 80 => "HTTP", 110 => "POP3",
        111 => "RPC portmapper", 135 => "MS RPC", 139 => "NetBIOS session", 143 => "IMAP", 389 => "LDAP",
        443 => "HTTPS", 445 => "SMB", 515 => "LPD", 631 => "IPP", 636 => "LDAPS", 993 => "IMAPS",
        995 => "POP3S", 1433 => "MS SQL", 1521 => "Oracle", 2049 => "NFS", 3306 => "MySQL", 3389 => "RDP",
        5432 => "PostgreSQL", 5900 => "VNC", 6379 => "Redis", 9100 => "JetDirect", 27017 => "MongoDB",
        _ => "unknown",
    };
}

/// <summary>Parses port lists such as "22,80,8000-8100".</summary>
public static class PortList
{
    /// <exception cref="FormatException">The list is empty or contains something that is not a port.</exception>
    public static IReadOnlyList<int> Parse(string text)
    {
        var ports = new SortedSet<int>();
        foreach (var token in (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = token.Split('-');
            if (ends.Length > 2 || !TryPort(ends[0], out var from) || !TryPort(ends[^1], out var to) || to < from)
                throw new FormatException($"'{token}' is not a port or port range (1-65535).");
            for (var p = from; p <= to; p++) ports.Add(p);
        }
        return ports.Count > 0 ? ports.ToList() : throw new FormatException("Enter at least one port.");
    }

    private static bool TryPort(string text, out int port) => int.TryParse(text, out port) && port is >= 1 and <= 65535;
}
