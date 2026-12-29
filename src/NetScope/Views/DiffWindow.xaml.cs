using System.IO;
using System.Windows;
using Microsoft.Win32;
using NetScope.Core.Models;
using NetScope.Core.Output;
using NetScope.Core.Storage;

namespace NetScope.Views;

/// <summary>Shows the differences between two scans, or two exported files, in unified diff form.</summary>
public partial class DiffWindow : Window
{
    private const long MaximumFileBytes = 50 * 1024 * 1024;

    /// <summary>One side of the comparison: a scan, or plain text when the file is not a scan.</summary>
    private sealed record Side(string Name, ScanDocument? Scan, string[] Text);

    private readonly ScanDocument _current;
    private Side? _old, _new;
    private List<DiffLine> _all = [];

    public DiffWindow(ScanDocument current)
    {
        InitializeComponent();
        _current = current;
        OldCurrentButton.IsEnabled = NewCurrentButton.IsEnabled = current.Hosts.Count > 0;
    }

    private void BrowseOld_Click(object sender, RoutedEventArgs e) { if (Browse() is { } s) SetOld(s); }
    private void BrowseNew_Click(object sender, RoutedEventArgs e) { if (Browse() is { } s) SetNew(s); }
    private void CurrentOld_Click(object sender, RoutedEventArgs e) => SetOld(Current());
    private void CurrentNew_Click(object sender, RoutedEventArgs e) => SetNew(Current());

    private Side Current() => new("current results", _current, []);

    private void SetOld(Side side)
    {
        _old = side;
        OldBox.Text = side.Name;
        Compare();
    }

    private void SetNew(Side side)
    {
        _new = side;
        NewBox.Text = side.Name;
        Compare();
    }

    private Side? Browse()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Scans and exports (*.nsscan;*.json;*.csv;*.txt)|*.nsscan;*.json;*.csv;*.txt|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(AppPaths.DefaultScanFolder) ? AppPaths.DefaultScanFolder : "",
        };
        if (dialog.ShowDialog(this) != true) return null;
        try
        {
            return Load(dialog.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(this, e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private static Side Load(string path)
    {
        if (new FileInfo(path).Length > MaximumFileBytes) throw new InvalidDataException("The file is too large to compare.");
        try
        {
            return new(path, ScanStore.Load(path), []);
        }
        catch (InvalidDataException)
        {
            return new(path, null, File.ReadAllLines(path));
        }
    }

    private void Compare()
    {
        if (_old is null || _new is null) return;

        if (_old.Scan is not null && _new.Scan is not null)
        {
            var result = ScanDiff.Compare(_old.Scan, _new.Scan);
            _all = [.. result.Lines];
            var summary = $"{result.HostsAdded} host(s) added, {result.HostsRemoved} removed, {result.HostsChanged} changed.";
            if (_old.Scan.Targets != _new.Scan.Targets || _old.Scan.Depth != _new.Scan.Depth
                || !_old.Scan.ServiceIds.SequenceEqual(_new.Scan.ServiceIds))
                summary += "  Note: the two scans used different targets or depth.";
            Summary.Text = summary;
        }
        else
        {
            // Text exports, CSV files and so on are compared line by line.
            _all = LineDiff.Compare(TextOf(_old), TextOf(_new));
            Summary.Text = $"{_all.Count(l => l.Kind == DiffKind.Added)} line(s) added, " +
                           $"{_all.Count(l => l.Kind == DiffKind.Removed)} removed.";
        }

        var changed = _all.Any(l => l.Kind is DiffKind.Added or DiffKind.Removed);
        if (!changed) Summary.Text = "No differences.";
        ExportButton.IsEnabled = changed;
        ShowLines();
    }

    private static IReadOnlyList<string> TextOf(Side side) =>
        side.Scan is null ? side.Text : Exporter.ToText(side.Scan).ReplaceLineEndings("\n").Split('\n');

    private void ShowAll_Changed(object sender, RoutedEventArgs e) => ShowLines();

    private void ShowLines() => Lines.ItemsSource = AllBox.IsChecked == true ? _all : LineDiff.Hunks(_all);

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Diff (*.diff)|*.diff",
            FileName = $"compare_{DateTime.Now:yyyyMMdd-HHmmss}.diff",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllLines(dialog.FileName,
                new[] { $"--- {_old!.Name}", $"+++ {_new!.Name}" }.Concat(LineDiff.Hunks(_all).Select(l => l.Unified)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
