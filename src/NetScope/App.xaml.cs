using System.Windows;
using System.Windows.Threading;
using NetScope.Core.Storage;
using NetScope.Themes;

namespace NetScope;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var settings = AppSettings.Load();
        ThemeManager.Apply(settings.Theme);

        var window = new MainWindow(settings, new NoteStore(), new GroupStore());
        window.Show();
        // A scan file may be passed on the command line or dropped onto the program.
        if (e.Args.Length > 0) window.OpenScan(e.Args[0]);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "NetScope", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
