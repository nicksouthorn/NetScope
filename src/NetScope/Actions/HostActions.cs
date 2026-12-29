using System.Diagnostics;
using System.Windows;
using NetScope.Core.Integration;
using NetScope.Core.Models;
using NetScope.Views;

namespace NetScope.Actions;

// Groups: 0 group membership, 1 remote sessions, 2 file shares, 3 diagnostics, 4 clipboard.

/// <summary>Starts programs without going through a shell, so arguments are never reinterpreted.</summary>
internal static class Launcher
{
    public static void Start(string fileName, params string[] arguments) =>
        Start(new LaunchCommand(fileName, arguments));

    public static void Start(LaunchCommand command)
    {
        var info = new ProcessStartInfo(command.FileName) { UseShellExecute = true };
        foreach (var argument in command.Arguments) info.ArgumentList.Add(argument);
        Process.Start(info)?.Dispose();
    }
}

internal static class GroupActions
{
    public static void Open(IActionContext context, bool add)
    {
        var hosts = context.SelectedHosts;
        if (hosts.Count == 0) throw new InvalidOperationException("Select at least one address.");
        var names = add ? context.GroupNames : hosts.SelectMany(h => h.Groups)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!add && names.Count == 0)
        {
            context.ShowStatus("The selected addresses do not belong to any groups.");
            return;
        }

        var name = GroupDialog.Ask(context.Owner, hosts.Count, names, add);
        if (name is not null) context.UpdateGroups(hosts, name, add);
    }
}

public sealed class AddGroupAction : IHostAction
{
    public string Header => "Add to group…";
    public int Group => 0;
    public int Order => 1;
    public bool SupportsMultiple => true;
    public void Execute(HostResult host, IActionContext context) => GroupActions.Open(context, true);
}

public sealed class RemoveGroupAction : IHostAction
{
    public string Header => "Remove from group…";
    public int Group => 0;
    public int Order => 2;
    public bool SupportsMultiple => true;
    public void Execute(HostResult host, IActionContext context) => GroupActions.Open(context, false);
}

public sealed class SshAction : IHostAction
{
    public string Header => "Open SSH session";
    public int Group => 1;
    public int Order => 1;
    public void Execute(HostResult host, IActionContext context) =>
        Launcher.Start(Commands.Ssh(context.Settings, host.Address));
}

public sealed class WebAction : IHostAction
{
    public string Header => "Open in web browser";
    public int Group => 1;
    public int Order => 2;

    public void Execute(HostResult host, IActionContext context)
    {
        Commands.CheckAddress(host.Address);
        // Prefer HTTPS, then HTTP, on whichever port the scan found it.
        var web = host.Ports
            .Where(p => p.Service.StartsWith("HTTP", StringComparison.Ordinal))
            .OrderByDescending(p => p.Service.StartsWith("HTTPS", StringComparison.Ordinal))
            .FirstOrDefault();
        var url = web is null
            ? $"http://{host.Address}/"
            : $"{(web.Service.StartsWith("HTTPS", StringComparison.Ordinal) ? "https" : "http")}://{host.Address}:{web.Port}/";
        Launcher.Start(url);
    }
}

public sealed class RemoteDesktopAction : IHostAction
{
    public string Header => "Open Remote Desktop";
    public int Group => 1;
    public int Order => 3;

    public void Execute(HostResult host, IActionContext context)
    {
        Commands.CheckAddress(host.Address);
        Launcher.Start("mstsc.exe", "/v:" + host.Address);
    }
}

public sealed class SmbAction : IHostAction
{
    public string Header => "Browse SMB shares in Explorer";
    public int Group => 2;
    public int Order => 1;
    public void Execute(HostResult host, IActionContext context) =>
        Launcher.Start("explorer.exe", Commands.SharePath(host.Address));
}

public sealed class SmbShareAction : IHostAction
{
    public string Header => "Open a named SMB share…";
    public int Group => 2;
    public int Order => 2;

    public void Execute(HostResult host, IActionContext context)
    {
        var share = context.Prompt("Open SMB share", $"Share name on {host.Address}:", "C$");
        if (!string.IsNullOrWhiteSpace(share))
            Launcher.Start("explorer.exe", Commands.SharePath(host.Address, share));
    }
}

public sealed class NfsAction : IHostAction
{
    public string Header => "Open NFS export in Explorer…";
    public int Group => 2;
    public int Order => 3;

    public void Execute(HostResult host, IActionContext context)
    {
        var export = context.Prompt("Open NFS export",
            $"Export path on {host.Address} (needs the Windows 'Client for NFS' feature):", "export");
        if (!string.IsNullOrWhiteSpace(export))
            Launcher.Start("explorer.exe", Commands.SharePath(host.Address, export));
    }
}

public sealed class PingAction : IHostAction
{
    public string Header => "Ping continuously";
    public int Group => 3;
    public int Order => 1;

    public void Execute(HostResult host, IActionContext context)
    {
        Commands.CheckAddress(host.Address);
        Launcher.Start("cmd.exe", "/k", "ping", "-t", host.Address);
    }
}

public sealed class TraceRouteAction : IHostAction
{
    public string Header => "Trace route";
    public int Group => 3;
    public int Order => 2;

    public void Execute(HostResult host, IActionContext context)
    {
        Commands.CheckAddress(host.Address);
        Launcher.Start("cmd.exe", "/k", "tracert", host.Address);
    }
}

public sealed class RescanAction : IHostAction
{
    public string Header => "Deep scan this host";
    public int Group => 3;
    public int Order => 3;
    public void Execute(HostResult host, IActionContext context) => context.Rescan(host.Address, ScanDepth.Deep);
}

public sealed class CopyAddressAction : IHostAction
{
    public string Header => "Copy IP address";
    public int Group => 4;
    public int Order => 1;
    public void Execute(HostResult host, IActionContext context) => Clipboard.SetText(host.Address);
}

public sealed class CopyMacAction : IHostAction
{
    public string Header => "Copy MAC address";
    public int Group => 4;
    public int Order => 2;
    public bool CanExecute(HostResult host) => host.MacAddress.Length > 0;
    public void Execute(HostResult host, IActionContext context) => Clipboard.SetText(host.MacAddress);
}

public sealed class CopyHostnameAction : IHostAction
{
    public string Header => "Copy host name";
    public int Group => 4;
    public int Order => 3;
    public bool CanExecute(HostResult host) => host.Hostname.Length > 0;
    public void Execute(HostResult host, IActionContext context) => Clipboard.SetText(host.Hostname);
}
