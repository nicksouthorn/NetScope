using System.Windows;
using NetScope.Core.Models;
using NetScope.Core.Storage;

namespace NetScope.Actions;

// How to add a menu entry:
//   1. Create a class implementing IHostAction (right-click menu of a result) or
//      IToolAction (Tools menu), with a public parameterless constructor.
//   2. Build. ActionRegistry finds it automatically; no other code needs changing.

/// <summary>What an action may ask of the application.</summary>
public interface IActionContext
{
    AppSettings Settings { get; }
    Window Owner { get; }
    /// <summary>The results currently held, including unsaved notes.</summary>
    ScanDocument CurrentScan { get; }
    /// <summary>The selected hosts, including any selection outside the first row.</summary>
    IReadOnlyList<HostResult> SelectedHosts { get; }
    /// <summary>Known group names, including groups remembered from earlier scans.</summary>
    IReadOnlyList<string> GroupNames { get; }
    /// <summary>Asks for a line of text; returns null if cancelled.</summary>
    string? Prompt(string title, string message, string initial = "");
    void ShowStatus(string message);
    /// <summary>Scans one host again and updates its row.</summary>
    void Rescan(string address, ScanDepth depth);
    /// <summary>Adds or removes a group on the selected host identities.</summary>
    void UpdateGroups(IReadOnlyList<HostResult> hosts, string group, bool add);
    /// <summary>Applies changed settings.</summary>
    void SettingsChanged();
}

/// <summary>An entry in the right-click menu of a host.</summary>
public interface IHostAction
{
    string Header { get; }
    /// <summary>Entries in the same group are kept together, separated from other groups.</summary>
    int Group { get; }
    /// <summary>Position within the group.</summary>
    int Order { get; }
    /// <summary>Whether this action applies to a multiple-row selection.</summary>
    bool SupportsMultiple => false;
    bool CanExecute(HostResult host) => true;
    void Execute(HostResult host, IActionContext context);
}

/// <summary>An entry in the Tools menu.</summary>
public interface IToolAction
{
    string Header { get; }
    int Order { get; }
    string Shortcut => "";
    void Execute(IActionContext context);
}

/// <summary>Finds and creates every action in the application.</summary>
public static class ActionRegistry
{
    public static IReadOnlyList<IHostAction> HostActions() =>
        Create<IHostAction>().OrderBy(a => a.Group).ThenBy(a => a.Order).ToList();

    public static IReadOnlyList<IToolAction> ToolActions() => Create<IToolAction>().OrderBy(a => a.Order).ToList();

    private static IEnumerable<T> Create<T>() =>
        typeof(ActionRegistry).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(T).IsAssignableFrom(t))
            .Select(t => (T)Activator.CreateInstance(t)!);
}
