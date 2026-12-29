using System.ComponentModel;
using System.Runtime.CompilerServices;
using NetScope.Core.Models;
using NetScope.Core.Targets;

namespace NetScope;

/// <summary>A row of the results grid.</summary>
public sealed class HostRow(HostResult result, Action<HostRow> notesChanged) : INotifyPropertyChanged
{
    public HostResult Result { get; } = result;

    public string Address => Result.Address;
    public uint SortKey { get; } = IPv4.SortKey(result.Address);
    public bool IsUp => Result.IsUp;
    public string Status => Result.IsUp ? "Up" : "Down";
    public string Ping => Result.PingReplied ? $"{Result.PingMilliseconds} ms" : "No reply";
    public long PingSort => Result.PingMilliseconds ?? long.MaxValue;
    public string Hostname => Result.Hostname;
    public string MacAddress => Result.MacAddress;
    public string Manufacturer => Result.Manufacturer;
    public string Services => string.Join(", ", Result.Ports.Select(p => $"{p.Service} ({p.Port})"));
    public string Groups => string.Join(", ", Result.Groups);
    public IReadOnlyList<PortResult> Ports => Result.Ports;
    public string NotesPreview => Result.Notes.ReplaceLineEndings(" ");

    public string Notes
    {
        get => Result.Notes;
        set
        {
            if (Result.Notes == value) return;
            Result.Notes = value;
            notesChanged(this);
            Changed();
            Changed(nameof(NotesPreview));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetGroups(IEnumerable<string> groups)
    {
        Result.Groups = [.. groups];
        Changed(nameof(Groups));
    }

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
