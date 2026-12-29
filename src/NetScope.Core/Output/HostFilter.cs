using NetScope.Core.Models;

namespace NetScope.Core.Output;

public enum PingFilter { Any, Replied, NoReply }

public enum HostStateFilter { Up, All, Down }

public enum ServiceStateFilter { Any, HasOpen, NoneOpen }

/// <summary>Decides which hosts are shown.</summary>
public sealed record HostFilter(
    HostStateFilter State = HostStateFilter.Up,
    PingFilter Ping = PingFilter.Any,
    ServiceStateFilter ServiceState = ServiceStateFilter.Any,
    string ServiceId = "",
    string Search = "",
    string? Group = null)
{
    public bool Matches(HostResult host)
    {
        if (State == HostStateFilter.Up && !host.IsUp || State == HostStateFilter.Down && host.IsUp) return false;
        if (Ping == PingFilter.Replied && !host.PingReplied || Ping == PingFilter.NoReply && host.PingReplied) return false;
        if (Group is not null && (Group.Length == 0
                ? host.Groups.Count != 0
                : !host.Groups.Contains(Group, StringComparer.OrdinalIgnoreCase))) return false;

        // With a service chosen, "open" and "none open" refer to that service; an API server is also a web server.
        var open = host.Ports.Any(p => ServiceId.Length == 0 || p.ServiceId == ServiceId
            || ServiceId == "http" && p.ServiceId == "api");
        if (ServiceState == ServiceStateFilter.HasOpen && !open || ServiceState == ServiceStateFilter.NoneOpen && open) return false;

        var search = Search.Trim();
        return search.Length == 0
            || new[] { host.Address, host.Hostname, host.MacAddress, host.Manufacturer, host.Notes }
                .Concat(host.Groups)
                .Concat(host.Ports.Select(p => p.ToString()))
                .Any(value => value.Contains(search, StringComparison.OrdinalIgnoreCase));
    }
}
