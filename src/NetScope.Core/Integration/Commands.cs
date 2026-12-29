using System.Text.RegularExpressions;
using NetScope.Core.Storage;
using NetScope.Core.Targets;

namespace NetScope.Core.Integration;

/// <summary>A program and its separate arguments.</summary>
public sealed record LaunchCommand(string FileName, IReadOnlyList<string> Arguments);

/// <summary>
/// Builds the commands run from the context menu. Addresses and user names are validated because
/// they end up on a command line.
/// </summary>
public static partial class Commands
{
    public static LaunchCommand Ssh(AppSettings settings, string address)
    {
        CheckAddress(address);
        var user = settings.SshUser.Trim();
        if (user.Length > 0 && !UserPattern().IsMatch(user))
            throw new ArgumentException("The SSH user name contains characters that are not allowed.");
        if (settings.SshPort is < 1 or > 65535) throw new ArgumentException("The SSH port must be 1-65535.");

        var port = settings.SshPort.ToString();
        var destination = user.Length > 0 ? $"{user}@{address}" : address;
        var path = settings.SshPath.Trim().Trim('"');

        switch (settings.SshClient)
        {
            case SshClient.PuTty:
                return new(path.Length > 0 ? path : "putty.exe", ["-ssh", destination, "-P", port]);

            case SshClient.Custom:
                if (path.Length == 0) throw new ArgumentException("Choose the custom SSH program in Settings.");
                // Split the template before substituting, so a value can never become two arguments.
                var arguments = settings.SshArguments
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(a => user.Length == 0 ? a.Replace("{user}@", "") : a)
                    .Select(a => a.Replace("{host}", address).Replace("{port}", port).Replace("{user}", user))
                    .Where(a => a.Length > 0)
                    .ToList();
                return new(path, arguments);

            default:
                // cmd /k keeps the console open so that errors can be read after ssh exits.
                return new("cmd.exe", ["/k", path.Length > 0 ? path : "ssh.exe", "-p", port, destination]);
        }
    }

    /// <summary>The UNC path to a host, optionally with a share or NFS export.</summary>
    public static string SharePath(string address, string share = "")
    {
        CheckAddress(address);
        var parts = share.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or ".." || p.IndexOfAny(['"', '<', '>', '|', ':', '*', '?']) >= 0))
            throw new ArgumentException("The share name contains characters that are not allowed.");
        return $@"\\{address}" + string.Concat(parts.Select(p => "\\" + p));
    }

    public static void CheckAddress(string address)
    {
        // Addresses can come from a scan file someone else made.
        if (!IPv4.TryParse(address, out _)) throw new ArgumentException($"'{address}' is not an IP address.");
    }

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\\-]{0,63}$")]
    private static partial Regex UserPattern();
}
