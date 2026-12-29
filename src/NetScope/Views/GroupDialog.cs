using System.Windows;
using System.Windows.Controls;
using NetScope.Core.Storage;

namespace NetScope.Views;

internal static class GroupDialog
{
    public static string? Ask(Window owner, int count, IReadOnlyList<string> names, bool add)
    {
        var choice = new ComboBox { IsEditable = add, ItemsSource = names, Margin = new(0, 8, 0, 12) };
        if (!add) choice.SelectedIndex = 0;
        var ok = new Button { Content = "OK", IsDefault = true, Width = 90 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 90, Margin = new(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new(16) };
        panel.Children.Add(new TextBlock
        {
            Text = add ? $"Add {count:N0} selected address(es) to a group:" : $"Remove {count:N0} selected address(es) from a group:",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(choice);
        panel.Children.Add(buttons);
        var window = new Window
        {
            Title = add ? "Add to group" : "Remove from group",
            Content = panel,
            Owner = owner,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        string? result = null;
        ok.Click += (_, _) =>
        {
            try
            {
                result = GroupStore.NormalizeName(choice.Text);
                window.DialogResult = true;
            }
            catch (ArgumentException e)
            {
                MessageBox.Show(window, e.Message, "NetScope", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        window.Loaded += (_, _) => choice.Focus();
        return window.ShowDialog() == true ? result : null;
    }
}
