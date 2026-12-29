using System.Net;
using System.Net.Sockets;

namespace NetScope.Core.Targets;

/// <summary>Conversion between <see cref="IPAddress"/> and a sortable integer.</summary>
public static class IPv4
{
    public static uint ToUInt32(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    public static IPAddress FromUInt32(uint value) =>
        new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

    /// <summary>Strict dotted-quad parse; <see cref="IPAddress.TryParse(string, out IPAddress)"/> also accepts "1.2".</summary>
    public static bool TryParse(string text, out uint value)
    {
        value = 0;
        var parts = text.Split('.');
        if (parts.Length != 4) return false;
        foreach (var part in parts)
        {
            if (!TryOctet(part, out var octet)) return false;
            value = value << 8 | (uint)octet;
        }
        return true;
    }

    internal static bool TryOctet(string text, out int octet)
    {
        octet = 0;
        return text.Length is > 0 and <= 3 && text.All(char.IsAsciiDigit)
            && int.TryParse(text, out octet) && octet <= 255;
    }

    public static uint SortKey(string address) => TryParse(address, out var v) ? v : 0;
}

/// <summary>
/// Turns a target expression into a list of IPv4 addresses. Several expressions may be separated
/// by commas, semicolons or white space:
/// <list type="bullet">
/// <item>single address: 192.168.1.10</item>
/// <item>range: 192.168.1.10-192.168.1.40 or 192.168.1.10-40</item>
/// <item>subnet: 192.168.1.0/24 or 192.168.1.0/255.255.255.0</item>
/// <item>glob: 192.168.1.* or 10.0.1-3.*</item>
/// <item>host name: printer01.example.com</item>
/// </list>
/// </summary>
public static class TargetParser
{
    public const int DefaultMaximumAddresses = 65536;

    /// <summary>Expands the expression, sorted and without duplicates.</summary>
    /// <exception cref="FormatException">The expression is invalid or covers too many addresses.</exception>
    public static IReadOnlyList<IPAddress> Parse(string expression, int maximum = DefaultMaximumAddresses)
    {
        // Allow "a.b.c.d - e.f.g.h" by closing up spaces around the dash.
        var text = System.Text.RegularExpressions.Regex.Replace(expression ?? "", @"\s*-\s*(?=\d)", "-");
        var tokens = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) throw new FormatException("Enter at least one address, range or subnet.");

        var addresses = new SortedSet<uint>();
        foreach (var token in tokens)
        {
            foreach (var value in Expand(token, maximum))
            {
                addresses.Add(value);
                if (addresses.Count > maximum)
                    throw new FormatException($"The targets cover more than {maximum:N0} addresses.");
            }
        }
        return addresses.Select(IPv4.FromUInt32).ToList();
    }

    private static IEnumerable<uint> Expand(string token, int maximum)
    {
        if (token.Contains('/')) return Cidr(token, maximum);
        if (token.All(c => char.IsAsciiDigit(c) || c is '.' or '-' or '*'))
        {
            if (IPv4.TryParse(token, out var single)) return [single];
            var dash = token.IndexOf('-');
            // "a.b.c.d-..." is a range; anything else with * or - is an octet glob.
            if (dash > 0 && IPv4.TryParse(token[..dash], out var from)) return Range(token, from, token[(dash + 1)..], maximum);
            return Glob(token, maximum);
        }
        return HostName(token);
    }

    private static IEnumerable<uint> Span(uint first, uint last, string token, int maximum)
    {
        if ((ulong)last - first + 1 > (ulong)maximum)
            throw new FormatException($"'{token}' covers more than {maximum:N0} addresses.");
        for (ulong v = first; v <= last; v++) yield return (uint)v;
    }

    private static IEnumerable<uint> Range(string token, uint from, string end, int maximum)
    {
        uint to;
        if (IPv4.TryOctet(end, out var lastOctet)) to = from & 0xFFFFFF00 | (uint)lastOctet;
        else if (!IPv4.TryParse(end, out to)) throw Invalid(token);
        if (to < from) throw new FormatException($"'{token}': the range ends before it starts.");
        return Span(from, to, token, maximum);
    }

    private static IEnumerable<uint> Cidr(string token, int maximum)
    {
        var parts = token.Split('/');
        if (parts.Length != 2 || !IPv4.TryParse(parts[0], out var address)) throw Invalid(token);

        int prefix;
        if (IPv4.TryParse(parts[1], out var mask))
        {
            prefix = System.Numerics.BitOperations.PopCount(mask);
            if (mask != MaskFor(prefix)) throw new FormatException($"'{token}': the subnet mask is not contiguous.");
        }
        else if (!int.TryParse(parts[1], out prefix) || prefix is < 0 or > 32) throw Invalid(token);

        var network = address & MaskFor(prefix);
        var broadcast = network | ~MaskFor(prefix);
        // The network and broadcast addresses are not hosts, except in /31 and /32.
        return prefix >= 31 ? Span(network, broadcast, token, maximum) : Span(network + 1, broadcast - 1, token, maximum);
    }

    private static uint MaskFor(int prefix) => prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);

    private static IEnumerable<uint> Glob(string token, int maximum)
    {
        var parts = token.Split('.');
        if (parts.Length != 4) throw Invalid(token);

        var ranges = new (int From, int To)[4];
        for (var i = 0; i < 4; i++)
        {
            var part = parts[i];
            // A '*' in the host position means 1-255; elsewhere it means any value.
            if (part == "*") ranges[i] = (i == 3 ? 1 : 0, 255);
            else if (IPv4.TryOctet(part, out var v)) ranges[i] = (v, v);
            else
            {
                var ends = part.Split('-');
                if (ends.Length != 2 || !IPv4.TryOctet(ends[0], out var a) || !IPv4.TryOctet(ends[1], out var b) || b < a)
                    throw Invalid(token);
                ranges[i] = (a, b);
            }
        }

        var count = ranges.Aggregate(1L, (n, r) => n * (r.To - r.From + 1));
        if (count > maximum) throw new FormatException($"'{token}' covers more than {maximum:N0} addresses.");

        return from a in Octets(0)
               from b in Octets(1)
               from c in Octets(2)
               from d in Octets(3)
               select (uint)(a << 24 | b << 16 | c << 8 | d);

        IEnumerable<int> Octets(int i) => Enumerable.Range(ranges[i].From, ranges[i].To - ranges[i].From + 1);
    }

    private static IEnumerable<uint> HostName(string token)
    {
        try
        {
            var found = Dns.GetHostAddresses(token, AddressFamily.InterNetwork);
            if (found.Length > 0) return found.Select(IPv4.ToUInt32);
        }
        catch (Exception e) when (e is SocketException or ArgumentException) { }
        throw Invalid(token);
    }

    private static FormatException Invalid(string token) =>
        new($"'{token}' is not a valid IPv4 address, range, subnet or host name.");
}
