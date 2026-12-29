using System.Text;
using System.Text.Json;
using NetScope.Core.Models;
using NetScope.Core.Storage;

namespace NetScope.Core.Output;

public enum ExportFormat { Text, Csv, Json }

/// <summary>Writes scan results as text, CSV or JSON.</summary>
public static class Exporter
{
    public static void Export(ScanDocument scan, ExportFormat format, string path)
    {
        var content = format switch
        {
            ExportFormat.Text => ToText(scan),
            ExportFormat.Csv => ToCsv(scan),
            _ => ToJson(scan),
        };
        // The byte order mark lets Excel read CSV as UTF-8.
        File.WriteAllText(path, content, new UTF8Encoding(format == ExportFormat.Csv));
    }

    public static string ToJson(ScanDocument scan) => JsonSerializer.Serialize(scan, Json.Options);

    public static string ToText(ScanDocument scan)
    {
        var text = new StringBuilder()
            .AppendLine("NetScope scan report")
            .AppendLine($"Targets : {scan.Targets}")
            .AppendLine($"Scan    : {(scan.ServiceIds.Count > 0 ? "services " + string.Join(", ", scan.ServiceIds) : scan.Depth.ToString())}")
            .AppendLine($"Started : {scan.StartedAt:yyyy-MM-dd HH:mm:ss zzz}")
            .AppendLine($"Hosts   : {scan.Hosts.Count} listed, {scan.Hosts.Count(h => h.IsUp)} up");

        foreach (var host in scan.Hosts)
        {
            text.AppendLine().AppendLine($"{host.Address}  [{(host.IsUp ? "up" : "down")}]")
                .AppendLine($"  Ping         : {(host.PingReplied ? $"reply in {host.PingMilliseconds} ms" : "no reply")}");
            if (host.Hostname.Length > 0) text.AppendLine($"  Hostname     : {host.Hostname}");
            if (host.MacAddress.Length > 0) text.AppendLine($"  MAC          : {host.MacAddress}");
            if (host.Manufacturer.Length > 0) text.AppendLine($"  Manufacturer : {host.Manufacturer}");
            if (host.Groups.Count > 0) text.AppendLine($"  Groups       : {string.Join(", ", host.Groups)}");
            foreach (var port in host.Ports) text.AppendLine($"  Open         : {port}");
            if (host.Notes.Length > 0)
                text.AppendLine($"  Notes        : {host.Notes.ReplaceLineEndings(Environment.NewLine + "                 ")}");
        }
        return text.ToString();
    }

    public static string ToCsv(ScanDocument scan)
    {
        var csv = new StringBuilder("IP Address,Status,Ping,Ping ms,Hostname,MAC Address,Manufacturer,Open Services,Notes,Groups\r\n");
        foreach (var h in scan.Hosts)
        {
            string[] fields =
            [
                h.Address, h.IsUp ? "up" : "down", h.PingReplied ? "reply" : "no reply", h.PingMilliseconds?.ToString() ?? "",
                h.Hostname, h.MacAddress, h.Manufacturer, string.Join("; ", h.Ports), h.Notes, string.Join("; ", h.Groups),
            ];
            csv.AppendJoin(',', fields.Select(CsvField)).Append("\r\n");
        }
        return csv.ToString();
    }

    /// <summary>Quotes a value and stops spreadsheets treating data from the network as a formula.</summary>
    public static string CsvField(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
