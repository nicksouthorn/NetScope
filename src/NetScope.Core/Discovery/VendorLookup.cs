using System.IO.Compression;

namespace NetScope.Core.Discovery;

/// <summary>Maps a MAC address to its manufacturer using the embedded IEEE registry.</summary>
public static class VendorLookup
{
    private static readonly Lazy<Dictionary<string, string>> Table = new(Load);

    public static int Count => Table.Value.Count;

    public static string Find(string macAddress)
    {
        var hex = new string(macAddress.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length < 12) return "";

        // Longest assignment first: MA-S (36 bits), MA-M (28 bits), MA-L (24 bits).
        foreach (var length in (int[])[9, 7, 6])
            if (Table.Value.TryGetValue(hex[..length], out var vendor) && vendor != "IEEE Registration Authority")
                return vendor;

        // Bit 1 of the first octet marks addresses made up locally, e.g. by phones and virtual machines.
        return (Convert.ToByte(hex[..2], 16) & 0x02) != 0 ? "(locally administered / randomised)" : "";
    }

    private static Dictionary<string, string> Load()
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        using var resource = typeof(VendorLookup).Assembly.GetManifestResourceStream("oui.tsv.gz")
            ?? throw new InvalidOperationException("The manufacturer database is missing from the build.");
        using var reader = new StreamReader(new GZipStream(resource, CompressionMode.Decompress));
        while (reader.ReadLine() is { } line)
        {
            var tab = line.IndexOf('\t');
            if (tab > 0) table[line[..tab]] = line[(tab + 1)..];
        }
        return table;
    }
}
