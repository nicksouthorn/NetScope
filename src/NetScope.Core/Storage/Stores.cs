using System.Text.Json;
using System.Text.Json.Serialization;
using NetScope.Core.Models;
using NetScope.Core.Targets;

namespace NetScope.Core.Storage;

/// <summary>Where NetScope keeps its settings and notes.</summary>
public static class AppPaths
{
    /// <summary>%APPDATA%\NetScope, or the NETSCOPE_DATA environment variable when set.</summary>
    public static string DataFolder =>
        Environment.GetEnvironmentVariable("NETSCOPE_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetScope");

    public static string DefaultScanFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NetScope Scans");
}

/// <summary>JSON reading and writing with the options used throughout.</summary>
public static class Json
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Writes through a temporary file so that a crash cannot leave half a file behind.</summary>
    public static void WriteFile<T>(string path, T value)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>Saves and loads scan files (*.nsscan, which are JSON).</summary>
public static class ScanStore
{
    public const string Extension = ".nsscan";

    /// <summary>A name made of the start time, the targets and a random part.</summary>
    public static string SuggestFileName(ScanDocument scan)
    {
        var targets = new string(scan.Targets.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());
        if (targets.Length > 40) targets = targets[..40];
        var when = scan.StartedAt == default ? DateTimeOffset.Now : scan.StartedAt;
        return $"scan_{when:yyyyMMdd-HHmmss}_{targets.Trim('_', '.')}_{Guid.NewGuid().ToString("N")[..6]}{Extension}";
    }

    /// <summary>Saves to a new file in the folder, never overwriting an existing one.</summary>
    public static string SaveNew(ScanDocument scan, string folder)
    {
        Directory.CreateDirectory(folder);
        while (true)
        {
            var path = Path.Combine(folder, SuggestFileName(scan));
            if (File.Exists(path)) continue;
            using var stream = new FileStream(path, FileMode.CreateNew);
            JsonSerializer.Serialize(stream, scan, Json.Options);
            return path;
        }
    }

    public static void Save(ScanDocument scan, string path) => Json.WriteFile(path, scan);

    /// <summary>Loads a saved scan or a JSON export.</summary>
    /// <exception cref="InvalidDataException">The file is not a NetScope scan.</exception>
    public static ScanDocument Load(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("format", out var format)
                && format.ValueKind == JsonValueKind.String && format.GetString() == ScanDocument.CurrentFormat
                && JsonSerializer.Deserialize<ScanDocument>(text, Json.Options) is { Hosts: not null } scan
                && scan.Hosts.All(h => h is { Address: not null, Ports: not null, Groups: not null }
                    && h.Groups.All(g => !string.IsNullOrWhiteSpace(g) && !g.Any(char.IsControl))))
                return scan;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not a NetScope scan.", e);
        }
        throw new InvalidDataException($"{Path.GetFileName(path)} is not a NetScope scan.");
    }
}

/// <summary>Builds the shared IP and MAC identity used for notes and groups.</summary>
public static class DeviceIdentity
{
    public static string Key(string address, string mac) => $"{address}|{mac.ToUpperInvariant().Replace('-', ':')}";
}

/// <summary>
/// Free-text notes that follow a device from scan to scan. A note is shown again only when both
/// the IP address and the MAC address match those it was written against.
/// </summary>
public sealed class NoteStore
{
    private readonly string _path;
    private readonly Dictionary<string, string> _notes;
    private bool _dirty;

    public NoteStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.DataFolder, "notes.json");
        try
        {
            _notes = File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path), Json.Options) ?? []
                : [];
        }
        catch (JsonException)
        {
            // Keep the damaged file for recovery rather than overwriting it with an empty one.
            File.Copy(_path, $"{_path}.damaged-{DateTime.Now:yyyyMMddHHmmss}");
            _notes = [];
        }
    }

    public string? Get(string address, string mac) => _notes.GetValueOrDefault(DeviceIdentity.Key(address, mac));

    public void Set(string address, string mac, string note)
    {
        var key = DeviceIdentity.Key(address, mac);
        if (string.IsNullOrWhiteSpace(note)) _dirty |= _notes.Remove(key);
        else if (_notes.GetValueOrDefault(key) != note)
        {
            _notes[key] = note;
            _dirty = true;
        }
    }

    /// <summary>Copies a remembered note onto a host.</summary>
    public void Apply(HostResult host)
    {
        if (Get(host.Address, host.MacAddress) is { } note) host.Notes = note;
    }

    /// <summary>Writes any changes to disk.</summary>
    public void Flush()
    {
        if (!_dirty) return;
        Json.WriteFile(_path, _notes.OrderBy(n => IPv4.SortKey(n.Key.Split('|')[0])).ToDictionary());
        _dirty = false;
    }
}

/// <summary>Persists group membership using the same IP and MAC identity as notes.</summary>
public sealed class GroupStore
{
    private readonly string _path;
    private readonly Dictionary<string, List<string>> _groups;
    private bool _dirty;

    public GroupStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.DataFolder, "groups.json");
        try
        {
            _groups = File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(_path), Json.Options)
                    ?? throw new InvalidDataException("The groups file does not contain a group dictionary.")
                : [];
            if (_groups.Any(pair => pair.Value is null || pair.Value.Any(name =>
                string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))))
                throw new InvalidDataException("The groups file contains an invalid group name.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Unable to read group assignments from '{_path}'; the file was not changed.", e);
        }
    }

    public IReadOnlyList<string>? Get(string address, string mac) =>
        _groups.TryGetValue(DeviceIdentity.Key(address, mac), out var groups) ? groups.ToArray() : null;

    public IEnumerable<string> Names => _groups.Values.SelectMany(groups => groups).Distinct(StringComparer.OrdinalIgnoreCase);

    public void Set(string address, string mac, IEnumerable<string> groups)
    {
        var names = groups.Select(NormalizeName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var key = DeviceIdentity.Key(address, mac);
        if (_groups.TryGetValue(key, out var existing) && existing.SequenceEqual(names)) return;
        // Keep an empty entry so removing the last group also overrides older saved scans.
        _groups[key] = names;
        _dirty = true;
    }

    public void Apply(HostResult host)
    {
        if (Get(host.Address, host.MacAddress) is { } groups) host.Groups = [.. groups];
        else if (host.Groups.Count > 0)
        {
            Set(host.Address, host.MacAddress, host.Groups);
            host.Groups = [.. _groups[DeviceIdentity.Key(host.Address, host.MacAddress)]];
        }
    }

    public void Flush()
    {
        if (!_dirty) return;
        Json.WriteFile(_path, _groups.OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary());
        _dirty = false;
    }

    public static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new ArgumentException("Enter a non-empty group name without control characters.", nameof(name));
        return name.Trim();
    }
}

public enum ThemeChoice { System, Light, Dark }

public enum SshClient { OpenSsh, PuTty, Custom }

/// <summary>User preferences, stored in settings.json.</summary>
public sealed class AppSettings
{
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public SshClient SshClient { get; set; } = SshClient.OpenSsh;
    /// <summary>Path to ssh.exe, putty.exe or another client. Blank means find it on PATH.</summary>
    public string SshPath { get; set; } = "";
    public string SshUser { get; set; } = "";
    public int SshPort { get; set; } = 22;
    /// <summary>Arguments for a custom client, with {host}, {port} and {user} placeholders.</summary>
    public string SshArguments { get; set; } = "{user}@{host} -p {port}";
    public int TimeoutMilliseconds { get; set; } = 1000;
    public int MaxConcurrentHosts { get; set; } = 64;
    public int MaxConcurrentConnections { get; set; } = 256;
    public string LastTargets { get; set; } = "";
    public ScanDepth LastDepth { get; set; } = ScanDepth.Quick;
    public string CustomPorts { get; set; } = "22,80,443,8000-8100";

    public static string FilePath => Path.Combine(AppPaths.DataFolder, "settings.json");

    public static AppSettings Load(string? path = null)
    {
        try
        {
            path ??= FilePath;
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json.Options) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unreadable settings are replaced by the defaults.
        }
        return new();
    }

    public void Save(string? path = null) => Json.WriteFile(path ?? FilePath, this);
}
