using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NetScope.Actions;
using NetScope.Core.Models;
using NetScope.Core.Output;
using NetScope.Core.Scanning;
using NetScope.Core.Storage;
using NetScope.Core.Targets;
using NetScope.Themes;
using NetScope.Views;

namespace NetScope;

public partial class MainWindow : Window, IActionContext
{
    private const string ScanFilter = "NetScope scan (*.nsscan;*.json)|*.nsscan;*.json|All files (*.*)|*.*";

    private readonly AppSettings _settings;
    private readonly NoteStore _notes;
    private readonly GroupStore _groups;
    private readonly ObservableCollection<HostRow> _rows = [];
    private readonly ListCollectionView _view;
    private readonly IReadOnlyList<IHostAction> _hostActions = ActionRegistry.HostActions();
    private readonly DispatcherTimer _noteTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private readonly Dictionary<string, HostRow> _index = [];
    private readonly HashSet<string> _groupNames = new(StringComparer.OrdinalIgnoreCase);
    private bool _updatingGroups;

    private sealed record GroupOption(string Label, string? Group);

    private ScanDocument _scan = new();
    private int _up;
    private string? _path;
    private bool _unsaved;
    private CancellationTokenSource? _cancellation;

    public MainWindow(AppSettings settings, NoteStore notes, GroupStore groups)
    {
        _settings = settings;
        _notes = notes;
        _groups = groups;
        InitializeComponent();

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
        _view.SortDescriptions.Add(new SortDescription(nameof(HostRow.SortKey), ListSortDirection.Ascending));
        _rows.CollectionChanged += Rows_Changed;
        Results.ItemsSource = _view;
        _noteTimer.Tick += (_, _) => FlushNotes();

        FillLists();
        RefreshGroupChoices();
        BuildToolsMenu();
        AddShortcuts();
        CheckThemeItem();
        Closing += OnClosing;
        UpdateCounts();
    }

    // ----- setting up -----

    private void FillLists()
    {
        Fill<ScanDepth?>(DepthBox, ("Ping only", ScanDepth.Ping), ("Quick (common ports)", ScanDepth.Quick),
            ("Standard (servers and printers)", ScanDepth.Standard), ("Deep (ports 1-1024 and more)", ScanDepth.Deep),
            ("Custom ports", ScanDepth.Custom), ("Find services by type", null));
        Fill(StateFilterBox, ("Hosts that are up", HostStateFilter.Up), ("All addresses", HostStateFilter.All),
            ("Hosts that are down", HostStateFilter.Down));
        Fill(PingFilterBox, ("Any", PingFilter.Any), ("Replied", PingFilter.Replied), ("No reply", PingFilter.NoReply));
        Fill(ServiceFilterBox, [("Any service", ""), .. ServiceCatalog.Services.Select(s => (s.Name, s.Id))]);
        Fill(ServiceStateBox, ("Open or not", ServiceStateFilter.Any), ("Is open", ServiceStateFilter.HasOpen),
            ("Is not open", ServiceStateFilter.NoneOpen));

        foreach (var service in ServiceCatalog.Services)
            ServiceBoxes.Children.Add(new CheckBox { Content = service.Name, Tag = service.Id, Margin = new(0, 0, 12, 0) });

        TargetsBox.Text = _settings.LastTargets;
        PortsBox.Text = _settings.CustomPorts;
        DepthBox.SelectedValue = _settings.LastDepth;

        static void Fill<T>(ComboBox box, params (string Label, T Value)[] items)
        {
            box.DisplayMemberPath = "Key";
            box.SelectedValuePath = "Value";
            box.ItemsSource = items.Select(i => new KeyValuePair<string, T>(i.Label, i.Value)).ToList();
            box.SelectedIndex = 0;
        }
    }

    private void BuildToolsMenu()
    {
        foreach (var action in ActionRegistry.ToolActions())
        {
            var item = new MenuItem { Header = action.Header, InputGestureText = action.Shortcut };
            item.Click += (_, _) => Run(() => action.Execute(this));
            ToolsMenu.Items.Add(item);

            if (action.Shortcut.Length > 0 && new KeyGestureConverter().ConvertFromInvariantString(action.Shortcut) is KeyGesture gesture)
                Bind(gesture.Key, gesture.Modifiers, () => action.Execute(this));
        }
    }

    private void AddShortcuts()
    {
        Bind(Key.N, ModifierKeys.Control, () => New_Click(this, new()));
        Bind(Key.O, ModifierKeys.Control, () => Open_Click(this, new()));
        Bind(Key.S, ModifierKeys.Control, () => Save_Click(this, new()));
        Bind(Key.S, ModifierKeys.Control | ModifierKeys.Shift, () => SaveAs_Click(this, new()));
        Bind(Key.E, ModifierKeys.Control, () => Export_Click(this, new()));
        Bind(Key.F5, ModifierKeys.None, () => Start_Click(this, new()));
        Bind(Key.Escape, ModifierKeys.None, () => _cancellation?.Cancel());
        TargetsBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Start_Click(this, new()); };
    }

    private void Bind(Key key, ModifierKeys modifiers, Action action)
    {
        var command = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(command, (_, _) => Run(action)));
        InputBindings.Add(new KeyBinding { Command = command, Key = key, Modifiers = modifiers });
    }

    /// <summary>Runs a menu command, reporting failures such as a missing program or a locked file.</summary>
    private void Run(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            ShowError(e.Message);
        }
    }

    private void ShowError(string message) =>
        MessageBox.Show(this, message, "NetScope", MessageBoxButton.OK, MessageBoxImage.Warning);

    // ----- scanning -----

    private void Depth_Changed(object sender, SelectionChangedEventArgs e)
    {
        var depth = DepthBox.SelectedValue as ScanDepth?;
        CustomPanel.Visibility = depth == ScanDepth.Custom ? Visibility.Visible : Visibility.Collapsed;
        ServicePanel.Visibility = depth is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private ScanOptions Options(ScanDepth? depth, List<string> services) => new()
    {
        Depth = depth ?? ScanDepth.Quick,
        ServiceIds = services,
        CustomPorts = PortsBox.Text,
        TimeoutMilliseconds = _settings.TimeoutMilliseconds,
        MaxConcurrentHosts = _settings.MaxConcurrentHosts,
        MaxConcurrentConnections = _settings.MaxConcurrentConnections,
    };

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null) return;

        var depth = DepthBox.SelectedValue as ScanDepth?;
        var services = depth is null
            ? ServiceBoxes.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList()
            : [];
        if (depth is null && services.Count == 0)
        {
            ShowError("Tick at least one service to look for.");
            return;
        }
        if (!ConfirmDiscard()) return;

        var targets = TargetsBox.Text;
        var options = Options(depth, services);
        await ScanAsync(targets, options, addresses =>
        {
            _rows.Clear();
            RefreshGroupChoices();
            _path = null;
            Title = "NetScope";
            _scan = new ScanDocument
            {
                Targets = targets.Trim(), Depth = options.Depth, ServiceIds = services, StartedAt = DateTimeOffset.Now,
            };
            // Show what was searched for.
            ServiceStateBox.SelectedValue = services.Count > 0 ? ServiceStateFilter.HasOpen : ServiceStateFilter.Any;
            ServiceFilterBox.SelectedValue = services.Count == 1 ? services[0] : "";

            _settings.LastTargets = targets.Trim();
            _settings.LastDepth = options.Depth;
            _settings.CustomPorts = PortsBox.Text;
            Run(() => _settings.Save());
        });
    }

    private async Task ScanAsync(string targets, ScanOptions options, Action<IReadOnlyList<System.Net.IPAddress>> begin)
    {
        var elapsed = Stopwatch.StartNew();
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        try
        {
            ShowStatus("Preparing…");
            // Parsing may look up host names, so it is done off the UI thread.
            var addresses = await Task.Run(() => TargetParser.Parse(targets), token);
            ServiceCatalog.TcpPorts(options); // reports a bad port list before the old results are cleared
            begin(addresses);

            var done = 0;
            var servicesFound = 0;
            Progress.Maximum = addresses.Count;
            Progress.Value = 0;
            ShowStatus($"Scanning {addresses.Count:N0} address(es)…");
            var progress = new Progress<HostResult>(host =>
            {
                Progress.Value = ++done;
                servicesFound += host.Ports.Count;
                Show(host);
                ShowStatus($"Scanned {done:N0} of {addresses.Count:N0}");
            });
            await Task.Run(() => new ScanEngine().ScanAsync(addresses, options, progress, token), token);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            ShowStatus($"Finished: {done:N0} address(es) scanned in {elapsed.Elapsed.TotalSeconds:N0} s; {servicesFound:N0} open service(s)");
        }
        catch (OperationCanceledException)
        {
            ShowStatus("Scan stopped. The results so far are kept.");
        }
        catch (FormatException e)
        {
            ShowStatus("");
            ShowError(e.Message);
        }
        catch (Exception e)
        {
            ShowStatus("Scan failed.");
            ShowError(e.Message);
        }
        finally
        {
            _scan.FinishedAt = DateTimeOffset.Now;
            _cancellation.Dispose();
            _cancellation = null;
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
        }
    }

    private void Show(HostResult host)
    {
        _notes.Apply(host);
        _groups.Apply(host);
        var existing = _index.GetValueOrDefault(host.Address);
        var selected = existing is not null && Results.SelectedItems.Contains(existing);
        if (existing is not null) _rows.Remove(existing);
        var row = new HostRow(host, OnNotesChanged);
        _rows.Add(row);
        AddGroupChoices(host.Groups);
        if (selected && Results.Items.Contains(row)) Results.SelectedItems.Add(row);
        _unsaved = true;
        UpdateCounts();
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cancellation?.Cancel();

    public async void Rescan(string address, ScanDepth depth)
    {
        if (_cancellation is not null)
        {
            ShowStatus("Wait for the current scan to finish first.");
            return;
        }
        await ScanAsync(address, Options(depth, []), _ =>
        {
            if (_scan.StartedAt == default) _scan.StartedAt = DateTimeOffset.Now;
        });
    }

    // ----- filtering, selection and notes -----

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_view is null || _updatingGroups || ServiceStateBox.SelectedValue is null || ServiceFilterBox.SelectedValue is null) return;
        var filter = new HostFilter(
            (HostStateFilter)StateFilterBox.SelectedValue,
            (PingFilter)PingFilterBox.SelectedValue,
            (ServiceStateFilter)ServiceStateBox.SelectedValue,
            (string)ServiceFilterBox.SelectedValue,
            SearchBox.Text,
            (GroupFilterBox.SelectedItem as GroupOption)?.Group);
        _view.Filter = item => filter.Matches(((HostRow)item).Result);
        UpdateCounts();
    }

    private void UpdateCounts() =>
        CountText.Text = $"{_view.Count:N0} shown  |  {_up:N0} up  |  {_rows.Count:N0} scanned";

    /// <summary>Keeps the address index and the up count in step with the rows, however they change.</summary>
    private void Rows_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _index.Clear();
            _up = 0;
        }
        foreach (var row in e.OldItems?.Cast<HostRow>() ?? [])
        {
            _index.Remove(row.Address);
            if (row.IsUp) _up--;
        }
        foreach (var row in e.NewItems?.Cast<HostRow>() ?? [])
        {
            _index[row.Address] = row;
            if (row.IsUp) _up++;
        }
    }

    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Details.DataContext = Results.SelectedItem;
        Details.IsEnabled = Results.SelectedItem is HostRow;
    }

    private void OnNotesChanged(HostRow row)
    {
        _notes.Set(row.Address, row.MacAddress, row.Notes);
        _unsaved |= _path is not null;
        _noteTimer.Stop();
        _noteTimer.Start();
    }

    private void FlushNotes()
    {
        _noteTimer.Stop();
        try { _notes.Flush(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowStatus("Notes could not be saved: " + e.Message);
        }
    }

    private void RefreshGroupChoices()
    {
        _groupNames.Clear();
        _groupNames.UnionWith(_groups.Names);
        _groupNames.UnionWith(_rows.SelectMany(row => row.Result.Groups));
        SetGroupChoices();
    }

    private void AddGroupChoices(IEnumerable<string> groups)
    {
        var changed = false;
        foreach (var group in groups) changed |= _groupNames.Add(group);
        if (changed) SetGroupChoices();
    }

    private void SetGroupChoices()
    {
        var selected = (GroupFilterBox.SelectedItem as GroupOption)?.Group;
        var options = new List<GroupOption> { new("All groups", null), new("Ungrouped", "") };
        options.AddRange(_groupNames.Order(StringComparer.OrdinalIgnoreCase).Select(name => new GroupOption($"Group: {name}", name)));
        _updatingGroups = true;
        try
        {
            GroupFilterBox.ItemsSource = options;
            GroupFilterBox.SelectedItem = options.FirstOrDefault(option =>
                string.Equals(option.Group, selected, StringComparison.OrdinalIgnoreCase)) ?? options[0];
        }
        finally { _updatingGroups = false; }
        Filter_Changed(this, new RoutedEventArgs());
    }

    // ----- context menu -----

    /// <summary>Right-clicking selects the row the menu will act on.</summary>
    private void Results_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Results, (DependencyObject)e.OriginalSource) is DataGridRow row && !row.IsSelected)
        {
            Results.SelectedItems.Clear();
            row.IsSelected = true;
        }
    }

    private void Results_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Results.SelectedItem is not HostRow row)
        {
            e.Handled = true;
            return;
        }
        var menu = Results.ContextMenu;
        menu.Items.Clear();
        int? group = null;
        foreach (var action in _hostActions)
        {
            if (group is not null && group != action.Group) menu.Items.Add(new Separator());
            group = action.Group;
            var item = new MenuItem
            {
                Header = action.Header,
                IsEnabled = action.CanExecute(row.Result) && (Results.SelectedItems.Count == 1 || action.SupportsMultiple),
            };
            item.Click += (_, _) => Run(() => action.Execute(row.Result, this));
            menu.Items.Add(item);
        }
    }

    // ----- files -----

    /// <summary>The scan as it stands, with every host whether or not it is shown.</summary>
    public ScanDocument CurrentScan => WithHosts(_rows);

    private ScanDocument WithHosts(IEnumerable<HostRow> rows) => new()
    {
        Targets = _scan.Targets,
        Depth = _scan.Depth,
        ServiceIds = _scan.ServiceIds,
        StartedAt = _scan.StartedAt,
        FinishedAt = _scan.FinishedAt,
        Hosts = rows.OrderBy(r => r.SortKey).Select(r => r.Result).ToList(),
    };

    /// <summary>Offers to save unsaved results. False means the user cancelled.</summary>
    private bool ConfirmDiscard()
    {
        if (!_unsaved || _rows.Count == 0) return true;
        var answer = MessageBox.Show(this, "Save the current results first?", "NetScope",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) Save_Click(this, new());
        return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && !_unsaved;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null || !ConfirmDiscard()) return;
        _rows.Clear();
        RefreshGroupChoices();
        _scan = new();
        _path = null;
        _unsaved = false;
        Title = "NetScope";
        Progress.Value = 0;
        ShowStatus("");
        UpdateCounts();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null) return;
        var dialog = new OpenFileDialog { Filter = ScanFilter, InitialDirectory = ExistingScanFolder() };
        if (dialog.ShowDialog(this) == true && ConfirmDiscard()) OpenScan(dialog.FileName);
    }

    public void OpenScan(string path) => Run(() =>
    {
        var scan = ScanStore.Load(path);
        foreach (var host in scan.Hosts)
        {
            _notes.Apply(host);
            _groups.Apply(host);
        }
        _groups.Flush();
        _rows.Clear();
        RefreshGroupChoices();
        _scan = scan;
        foreach (var host in scan.Hosts)
        {
            _rows.Add(new HostRow(host, OnNotesChanged));
            AddGroupChoices(host.Groups);
        }
        _path = Path.GetFullPath(path);
        _unsaved = false;
        TargetsBox.Text = scan.Targets;
        ServiceStateBox.SelectedValue = ServiceStateFilter.Any;
        ServiceFilterBox.SelectedValue = "";
        Title = $"NetScope - {Path.GetFileName(path)}";
        ShowStatus($"Opened {path}");
        UpdateCounts();
    });

    private void Save_Click(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_rows.Count == 0) return;
        _groups.Flush();
        if (_path is null) _path = ScanStore.SaveNew(CurrentScan, AppPaths.DefaultScanFolder);
        else ScanStore.Save(CurrentScan, _path);
        Saved();
    });

    private void SaveAs_Click(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_rows.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Filter = "NetScope scan (*.nsscan)|*.nsscan",
            FileName = ScanStore.SuggestFileName(_scan),
            InitialDirectory = ExistingScanFolder(),
        };
        if (dialog.ShowDialog(this) != true) return;
        _groups.Flush();
        ScanStore.Save(CurrentScan, dialog.FileName);
        _path = dialog.FileName;
        Saved();
    });

    private void Saved()
    {
        _unsaved = false;
        FlushNotes();
        Title = $"NetScope - {Path.GetFileName(_path)}";
        ShowStatus($"Saved {_path}");
    }

    private static string ExistingScanFolder()
    {
        Directory.CreateDirectory(AppPaths.DefaultScanFolder);
        return AppPaths.DefaultScanFolder;
    }

    private void Export_Click(object sender, RoutedEventArgs e) => Run(() =>
    {
        var shown = _view.Cast<HostRow>().ToList();
        if (shown.Count == 0)
        {
            ShowError("There are no results to export. Check the filters.");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = "Text (*.txt)|*.txt|CSV (*.csv)|*.csv|JSON (*.json)|*.json",
            FilterIndex = 2,
            FileName = Path.GetFileNameWithoutExtension(ScanStore.SuggestFileName(_scan)),
        };
        if (dialog.ShowDialog(this) != true) return;
        var format = dialog.FilterIndex switch { 1 => ExportFormat.Text, 3 => ExportFormat.Json, _ => ExportFormat.Csv };
        Exporter.Export(WithHosts(shown), format, dialog.FileName);
        ShowStatus($"Exported {shown.Count:N0} host(s) to {dialog.FileName}");
    });

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscard())
        {
            e.Cancel = true;
            return;
        }
        try { _groups.Flush(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError("Groups could not be saved: " + ex.Message);
            e.Cancel = true;
            return;
        }
        _cancellation?.Cancel();
        FlushNotes();
    }

    // ----- theme and action context -----

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = Enum.Parse<ThemeChoice>((string)((MenuItem)sender).Tag);
        Run(() => _settings.Save());
        SettingsChanged();
    }

    private void CheckThemeItem()
    {
        foreach (var item in ViewMenu.Items.OfType<MenuItem>())
            item.IsChecked = (string)item.Tag == _settings.Theme.ToString();
    }

    public void SettingsChanged()
    {
        ThemeManager.Apply(_settings.Theme);
        CheckThemeItem();
    }

    public AppSettings Settings => _settings;

    public IReadOnlyList<HostResult> SelectedHosts =>
        Results.SelectedItems.Cast<HostRow>().Select(row => row.Result).ToArray();

    public IReadOnlyList<string> GroupNames => _groupNames.Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public void UpdateGroups(IReadOnlyList<HostResult> hosts, string group, bool add)
    {
        group = GroupStore.NormalizeName(group);
        if (hosts.Count == 0) throw new InvalidOperationException("Select at least one address.");

        var rows = new List<HostRow>();
        foreach (var host in hosts)
        {
            if (!_index.TryGetValue(host.Address, out var row)
                || DeviceIdentity.Key(row.Address, row.MacAddress) != DeviceIdentity.Key(host.Address, host.MacAddress))
                throw new InvalidOperationException("The selected results changed. Select the addresses again and retry.");
            rows.Add(row);
        }

        var changed = 0;
        foreach (var row in rows)
        {
            var names = row.Result.Groups.ToList();
            if (add)
            {
                if (names.Contains(group, StringComparer.OrdinalIgnoreCase)) continue;
                names.Add(group);
            }
            else if (names.RemoveAll(name => string.Equals(name, group, StringComparison.OrdinalIgnoreCase)) == 0)
                continue;
            _groups.Set(row.Address, row.MacAddress, names);
            row.SetGroups(names);
            changed++;
        }

        if (changed > 0)
        {
            _unsaved |= _path is not null;
            RefreshGroupChoices();
        }
        try { _groups.Flush(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Groups were changed in the results but could not be saved. Retry before closing.", ex);
        }
        ShowStatus(changed == 0
            ? add ? "The selected addresses already belong to that group." : "None of the selected addresses belong to that group."
            : $"{(add ? "Added" : "Removed")} group '{group}' {(add ? "to" : "from")} {changed:N0} address(es).");
    }

    // Window.Owner is the parent window; actions want this window.
    Window IActionContext.Owner => this;

    public string? Prompt(string title, string message, string initial = "") =>
        InputDialog.Ask(this, title, message, initial);

    public void ShowStatus(string message) => StatusText.Text = message;
}
