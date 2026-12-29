using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NetScope.Actions;
using NetScope.Core.Models;
using NetScope.Core.Storage;

namespace NetScope.Tests;

public class GroupUiTests
{
    [Fact]
    public async Task MultiSelectionGroupsFilterAndPersistAcrossReopenedScans()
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
                        Hosts =
                        [
                            Host("192.0.2.1", "00:11:22:33:44:55"),
                            Host("192.0.2.2", "00:11:22:33:44:66"),
                            Host("192.0.2.3", ""),
                        ],
                    }, path);
                    var groupPath = folder.File("groups.json");
                    window = new MainWindow(new AppSettings(), new NoteStore(folder.File("notes.json")), new GroupStore(groupPath))
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000,
                    };
                    window.OpenScan(path);
                    window.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var results = (DataGrid)window.FindName("Results");
                    Assert.Equal(DataGridSelectionMode.Extended, results.SelectionMode);
                    Assert.Contains(results.Columns, column => Equals(column.Header, "Groups"));
                    var rows = results.Items.Cast<HostRow>().ToDictionary(row => row.Address);
                    results.SelectedItems.Add(rows["192.0.2.1"]);
                    results.SelectedItems.Add(rows["192.0.2.2"]);
                    Assert.Equal(2, window.SelectedHosts.Count);
                    RightClick(window, results, rows["192.0.2.1"]);
                    Assert.Equal(2, window.SelectedHosts.Count);
                    RightClick(window, results, rows["192.0.2.3"]);
                    Assert.Equal("192.0.2.3", Assert.Single(window.SelectedHosts).Address);
                    results.SelectedItems.Clear();
                    results.SelectedItems.Add(rows["192.0.2.1"]);
                    results.SelectedItems.Add(rows["192.0.2.2"]);

                    OpenContextMenu(window, results);
                    var menu = results.ContextMenu.Items.OfType<MenuItem>().ToDictionary(item => item.Header.ToString()!);
                    Assert.True(menu["Add to group…"].IsEnabled);
                    Assert.True(menu["Remove from group…"].IsEnabled);
                    Assert.False(menu["Open SSH session"].IsEnabled);

                    typeof(MainWindow).GetMethod("Show", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(window, [Host("192.0.2.1", "00:11:22:33:44:55")]);
                    Assert.Equal(2, window.SelectedHosts.Count);
                    rows = results.Items.Cast<HostRow>().ToDictionary(row => row.Address);

                    Exception? dialogError = null;
                    _ = dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        try
                        {
                            var dialog = window.OwnedWindows.OfType<Window>().Single();
                            var content = (StackPanel)dialog.Content;
                            content.Children.OfType<ComboBox>().Single().Text = " Pi-Cluster ";
                            var buttons = content.Children.OfType<StackPanel>().Single();
                            buttons.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        catch (Exception ex)
                        {
                            dialogError = ex;
                            foreach (Window owned in window.OwnedWindows) owned.Close();
                        }
                    });
                    menu["Add to group…"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    if (dialogError is not null) throw dialogError;
                    Assert.Equal(["Pi-Cluster"], rows["192.0.2.1"].Result.Groups);
                    Assert.Equal(["Pi-Cluster"], rows["192.0.2.2"].Result.Groups);
                    Assert.Empty(rows["192.0.2.3"].Result.Groups);
                    Assert.Equal("Pi-Cluster", rows["192.0.2.1"].Groups);
                    Assert.Equal(2, window.SelectedHosts.Count);

                    results.SelectedItems.Clear();
                    results.SelectedItems.Add(rows["192.0.2.1"]);
                    window.UpdateGroups(window.SelectedHosts, "IoT", true);
                    window.UpdateGroups(window.SelectedHosts, "iot", true);
                    Assert.Equal(["Pi-Cluster", "IoT"], rows["192.0.2.1"].Result.Groups);
                    Assert.Throws<InvalidOperationException>(() => window.UpdateGroups(
                        [Host("192.0.2.1", "AA:BB:CC:DD:EE:FF")], "wrong", true));

                    var filter = (ComboBox)window.FindName("GroupFilterBox");
                    filter.SelectedValue = "Pi-Cluster";
                    Assert.Equal(2, results.Items.Count);
                    filter.SelectedValue = "IoT";
                    Assert.Equal("192.0.2.1", Assert.IsType<HostRow>(Assert.Single(results.Items.Cast<object>())).Address);
                    filter.SelectedValue = "";
                    Assert.Equal("192.0.2.3", Assert.IsType<HostRow>(Assert.Single(results.Items.Cast<object>())).Address);
                    filter.SelectedIndex = 0;

                    window.OpenScan(path);
                    var restored = window.CurrentScan.Hosts.ToDictionary(host => host.Address);
                    Assert.Equal(["Pi-Cluster", "IoT"], restored["192.0.2.1"].Groups);
                    Assert.Equal(["Pi-Cluster"], restored["192.0.2.2"].Groups);
                    Assert.Empty(restored["192.0.2.3"].Groups);

                    rows = results.Items.Cast<HostRow>().ToDictionary(row => row.Address);
                    results.SelectedItems.Add(rows["192.0.2.1"]);
                    results.SelectedItems.Add(rows["192.0.2.2"]);
                    window.UpdateGroups(window.SelectedHosts, "pi-cluster", false);
                    Assert.Equal(["IoT"], rows["192.0.2.1"].Result.Groups);
                    Assert.Empty(rows["192.0.2.2"].Result.Groups);
                    var reloaded = new GroupStore(groupPath);
                    Assert.Equal(["IoT"], reloaded.Get("192.0.2.1", "00:11:22:33:44:55"));
                    Assert.Empty(reloaded.Get("192.0.2.2", "00:11:22:33:44:66")!);

                    window.UpdateGroups([rows["192.0.2.1"].Result], "All groups", true);
                    filter.SelectedValue = "All groups";
                    Assert.Equal("Group: All groups", filter.Text);
                    Assert.Equal("192.0.2.1", Assert.IsType<HostRow>(Assert.Single(results.Items.Cast<object>())).Address);
                    filter.SelectedIndex = 0;

                    var importPath = folder.File("import.nsscan");
                    var imported = Host("192.0.2.9", "00:11:22:33:44:99");
                    imported.Groups = ["Imported"];
                    ScanStore.Save(new ScanDocument { Hosts = [imported] }, importPath);
                    var importGroups = folder.File("import-groups.json");
                    var importWindow = new MainWindow(new AppSettings(), new NoteStore(folder.File("import-notes.json")),
                        new GroupStore(importGroups));
                    importWindow.OpenScan(importPath);
                    Assert.Equal(["Imported"], new GroupStore(importGroups).Get(imported.Address, imported.MacAddress));
                    importWindow.OpenScan(path);
                    Assert.Contains("Imported", importWindow.GroupNames);

                    var blockedPath = folder.File("blocked-groups.json");
                    Directory.CreateDirectory(blockedPath);
                    var blocked = new MainWindow(new AppSettings(), new NoteStore(folder.File("other-notes.json")), new GroupStore(blockedPath));
                    blocked.OpenScan(path);
                    var blockedResults = (DataGrid)blocked.FindName("Results");
                    blockedResults.SelectedIndex = 0;
                    Assert.Throws<IOException>(() => blocked.UpdateGroups(blocked.SelectedHosts, "Retry", true));
                    Directory.Delete(blockedPath);
                    blocked.UpdateGroups(blocked.SelectedHosts, "Retry", true);
                    Assert.Equal(["Retry"], new GroupStore(blockedPath).Get("192.0.2.1", "00:11:22:33:44:55"));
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
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    private static HostResult Host(string address, string mac) =>
        new() { Address = address, MacAddress = mac, IsUp = true };

    private static void OpenContextMenu(MainWindow window, DataGrid results)
    {
        var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [results, true], null)!;
        var handler = typeof(MainWindow).GetMethod("Results_ContextMenuOpening", BindingFlags.Instance | BindingFlags.NonPublic)!;
        handler.Invoke(window, [results, args]);
    }

    private static void RightClick(MainWindow window, DataGrid results, HostRow row)
    {
        results.ScrollIntoView(row);
        results.UpdateLayout();
        var container = Assert.IsType<DataGridRow>(results.ItemContainerGenerator.ContainerFromItem(row));
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
        {
            RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
            Source = container,
        };
        var handler = typeof(MainWindow).GetMethod("Results_RightButtonDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
        handler.Invoke(window, [results, args]);
    }
}
