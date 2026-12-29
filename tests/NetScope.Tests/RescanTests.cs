using System.Windows.Controls;
using System.Windows.Threading;
using NetScope.Actions;
using NetScope.Core.Models;
using NetScope.Core.Storage;

namespace NetScope.Tests;

public class RescanTests
{
    [Fact]
    public async Task DeepRescanUpdatesSelectedHostAndReportsItsOwnDurationAndServices()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                using var folder = new TempFolder();
                MainWindow? window = null;
                try
                {
                    var path = folder.File("scan.nsscan");
                    ScanStore.Save(new ScanDocument
                    {
                        Targets = "127.0.0.1",
                        StartedAt = DateTimeOffset.Now.AddHours(-1),
                        Hosts = [new HostResult { Address = "127.0.0.1", IsUp = true, PingReplied = true }],
                    }, path);

                    window = new MainWindow(new AppSettings { TimeoutMilliseconds = 100 }, new NoteStore(folder.File("notes.json")),
                        new GroupStore(folder.File("groups.json")));
                    window.OpenScan(path);
                    var results = (DataGrid)window.FindName("Results");
                    results.SelectedIndex = 0;
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    var original = Assert.IsType<HostRow>(results.SelectedItem);
                    var noServices = (TextBlock)window.FindName("NoServicesText");
                    Assert.Equal(System.Windows.Visibility.Visible, noServices.Visibility);

                    new RescanAction().Execute(original.Result, window);
                    var start = (Button)window.FindName("StartButton");
                    await WaitUntilAsync(() => start.IsEnabled, TimeSpan.FromSeconds(45));

                    var updated = Assert.IsType<HostRow>(results.SelectedItem);
                    Assert.NotSame(original, updated);
                    var host = Assert.Single(window.CurrentScan.Hosts);
                    Assert.Equal("127.0.0.1", host.Address);
                    Assert.True(host.IsUp);
                    Assert.Equal(host.Ports.Count == 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed,
                        noServices.Visibility);

                    var status = ((TextBlock)window.FindName("StatusText")).Text;
                    var match = System.Text.RegularExpressions.Regex.Match(status, @"scanned in (\d+) s");
                    Assert.True(match.Success, status);
                    Assert.InRange(int.Parse(match.Groups[1].Value), 0, 60);
                    Assert.Contains($"{host.Ports.Count:N0} open service(s)", status);
                    completed.TrySetResult();
                }
                catch (Exception ex) { completed.TrySetException(ex); }
                finally
                {
                    window?.Hide();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= end) throw new TimeoutException("Deep rescan did not finish.");
            await Task.Delay(50);
        }
    }
}
