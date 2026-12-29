namespace NetScope.Core.Models;

/// <summary>How thoroughly each address is examined.</summary>
public enum ScanDepth
{
    /// <summary>ICMP echo (plus ARP and hostname lookup) only.</summary>
    Ping,
    /// <summary>A dozen of the most common TCP ports.</summary>
    Quick,
    /// <summary>Common server, database and printer ports, plus DNS, DHCP and NTP.</summary>
    Standard,
    /// <summary>All ports from 1 to 1024 plus everything in <see cref="Standard"/>.</summary>
    Deep,
    /// <summary>A user supplied TCP port list.</summary>
    Custom,
}

public enum Protocol { Tcp, Udp }

/// <summary>An open (or, for UDP, responding) port found on a host.</summary>
public sealed record PortResult(int Port, Protocol Protocol, string Service, string Detail = "")
{
    /// <summary>Id of the service definition that positively identified the port, if any.</summary>
    public string ServiceId { get; init; } = "";

    public override string ToString() =>
        $"{Port}/{Protocol.ToString().ToLowerInvariant()} {Service}{(Detail.Length > 0 ? " - " + Detail : "")}";
}

/// <summary>Everything learnt about one address.</summary>
public sealed class HostResult
{
    public string Address { get; set; } = "";
    public bool PingReplied { get; set; }
    public long? PingMilliseconds { get; set; }
    /// <summary>True when anything at all answered: ping, ARP or a port.</summary>
    public bool IsUp { get; set; }
    public string MacAddress { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Hostname { get; set; } = "";
    public List<PortResult> Ports { get; set; } = [];
    public string Notes { get; set; } = "";
    public List<string> Groups { get; set; } = [];
}

/// <summary>The settings for one scan run.</summary>
public sealed class ScanOptions
{
    public ScanDepth Depth { get; set; } = ScanDepth.Quick;
    /// <summary>TCP ports used when <see cref="Depth"/> is Custom.</summary>
    public string CustomPorts { get; set; } = "";
    /// <summary>When not empty, the scan looks only for these services and <see cref="Depth"/> is ignored.</summary>
    public List<string> ServiceIds { get; set; } = [];
    public int TimeoutMilliseconds { get; set; } = 1000;
    public int MaxConcurrentHosts { get; set; } = 64;
    public int MaxConcurrentConnections { get; set; } = 256;
    public bool ResolveHostnames { get; set; } = true;
}

/// <summary>A complete scan as saved to disk or exported as JSON.</summary>
public sealed class ScanDocument
{
    public const string CurrentFormat = "netscope-scan-1";

    public string Format { get; set; } = CurrentFormat;
    public string Targets { get; set; } = "";
    public ScanDepth Depth { get; set; }
    public List<string> ServiceIds { get; set; } = [];
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset FinishedAt { get; set; }
    public List<HostResult> Hosts { get; set; } = [];
}
