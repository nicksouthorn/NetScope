using System.IO;
using NetScope.Core.Storage;
using NetScope.Views;

namespace NetScope.Actions;

public sealed class CompareScansAction : IToolAction
{
    public string Header => "_Compare scans…";
    public int Order => 1;
    public string Shortcut => "Ctrl+D";
    public void Execute(IActionContext context) =>
        new DiffWindow(context.CurrentScan) { Owner = context.Owner }.Show();
}

public sealed class OpenScanFolderAction : IToolAction
{
    public string Header => "Open saved scans _folder";
    public int Order => 2;

    public void Execute(IActionContext context)
    {
        Directory.CreateDirectory(AppPaths.DefaultScanFolder);
        Launcher.Start("explorer.exe", AppPaths.DefaultScanFolder);
    }
}

public sealed class SettingsAction : IToolAction
{
    public string Header => "_Settings…";
    public int Order => 100;

    public void Execute(IActionContext context)
    {
        if (new SettingsWindow(context.Settings) { Owner = context.Owner }.ShowDialog() == true)
            context.SettingsChanged();
    }
}
