using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NetScope.Core.Storage;

namespace NetScope.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        ThemeBox.ItemsSource = Enum.GetValues<ThemeChoice>();
        ThemeBox.SelectedItem = settings.Theme;
        ClientBox.DisplayMemberPath = "Value";
        ClientBox.SelectedValuePath = "Key";
        ClientBox.ItemsSource = new Dictionary<SshClient, string>
        {
            [SshClient.OpenSsh] = "OpenSSH", [SshClient.PuTty] = "PuTTY", [SshClient.Custom] = "Custom program",
        };
        ClientBox.SelectedValue = settings.SshClient;
        PathBox.Text = settings.SshPath;
        UserBox.Text = settings.SshUser;
        PortBox.Text = settings.SshPort.ToString();
        ArgumentsBox.Text = settings.SshArguments;
        TimeoutBox.Text = settings.TimeoutMilliseconds.ToString();
        HostsBox.Text = settings.MaxConcurrentHosts.ToString();
        ConnectionsBox.Text = settings.MaxConcurrentConnections.ToString();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true) PathBox.Text = dialog.FileName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!TryNumber(PortBox, 1, 65535, "SSH port", out var port)
            || !TryNumber(TimeoutBox, 100, 30000, "Timeout", out var timeout)
            || !TryNumber(HostsBox, 1, 512, "Hosts scanned at once", out var hosts)
            || !TryNumber(ConnectionsBox, 1, 2048, "Connections at once", out var connections))
            return;

        _settings.Theme = (ThemeChoice)ThemeBox.SelectedItem;
        _settings.SshClient = (SshClient)ClientBox.SelectedValue;
        _settings.SshPath = PathBox.Text.Trim();
        _settings.SshUser = UserBox.Text.Trim();
        _settings.SshPort = port;
        _settings.SshArguments = ArgumentsBox.Text;
        _settings.TimeoutMilliseconds = timeout;
        _settings.MaxConcurrentHosts = hosts;
        _settings.MaxConcurrentConnections = connections;
        try
        {
            _settings.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "The settings apply until you close NetScope but could not be saved: " + error.Message, Title);
        }
        DialogResult = true;
    }

    private bool TryNumber(TextBox box, int minimum, int maximum, string name, out int value)
    {
        if (int.TryParse(box.Text, out value) && value >= minimum && value <= maximum) return true;
        MessageBox.Show(this, $"{name} must be a number from {minimum} to {maximum}.", Title);
        box.Focus();
        return false;
    }
}
