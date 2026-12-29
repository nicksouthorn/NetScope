using System.Text;
using NetScope.Core.Models;
using NetScope.Core.Output;
using NetScope.Core.Storage;

namespace NetScope.Tests;

/// <summary>A temporary folder that is removed after the test.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("netscope-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

public class OutputTests
{
    private static HostResult Host(string address, bool up = true, params PortResult[] ports) => new()
    {
        Address = address, IsUp = up, PingReplied = up, PingMilliseconds = up ? 2 : null,
        MacAddress = "AA:BB:CC:00:00:01", Ports = [.. ports],
    };

    private static readonly PortResult Ssh = new(22, Protocol.Tcp, "SSH", "SSH-2.0-OpenSSH") { ServiceId = "ssh" };
    private static readonly PortResult Web = new(80, Protocol.Tcp, "HTTP") { ServiceId = "http" };

    private static ScanDocument Scan(params HostResult[] hosts) =>
        new() { Targets = "10.0.0.0/24", StartedAt = DateTimeOffset.Now, Hosts = [.. hosts] };

    [Fact]
    public void SavesUnderUniqueNamesAndLoadsBack()
    {
        using var folder = new TempFolder();
        var scan = Scan(Host("10.0.0.1", ports: Ssh));

        var first = ScanStore.SaveNew(scan, folder.Path);
        var second = ScanStore.SaveNew(scan, folder.Path);
        var loaded = ScanStore.Load(first);

        Assert.NotEqual(first, second);
        Assert.Equal(scan.Targets, loaded.Targets);
        Assert.Equal(Ssh, loaded.Hosts.Single().Ports.Single());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"hosts\":[]}")]
    [InlineData("{\"format\":\"netscope-scan-1\",\"hosts\":[null]}")]
    public void RefusesFilesThatAreNotScans(string content)
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("x.json"), content);

        Assert.Throws<InvalidDataException>(() => ScanStore.Load(folder.File("x.json")));
    }

    [Fact]
    public void ExportsTextCsvAndJson()
    {
        var host = Host("10.0.0.1", ports: [Ssh, Web]);
        host.Notes = "rack 4, \"top\"";
        var scan = Scan(host);
        using var folder = new TempFolder();

        Assert.Contains("Open         : 22/tcp SSH - SSH-2.0-OpenSSH", Exporter.ToText(scan));
        Assert.Contains("\"rack 4, \"\"top\"\"\"", Exporter.ToCsv(scan));
        Exporter.Export(scan, ExportFormat.Json, folder.File("out.json"));
        Assert.Equal(2, ScanStore.Load(folder.File("out.json")).Hosts.Single().Ports.Count);
    }

    [Theory]
    [InlineData("=HYPERLINK(1)", "'=HYPERLINK(1)")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("printer", "printer")]
    [InlineData("a,b", "\"a,b\"")]
    public void CsvNeutralisesFormulas(string value, string expected) => Assert.Equal(expected, Exporter.CsvField(value));

    [Fact]
    public void NotesFollowTheSameAddressAndMacOnly()
    {
        using var folder = new TempFolder();
        var store = new NoteStore(folder.File("notes.json"));
        store.Set("10.0.0.1", "aa-bb-cc-00-00-01", "core switch");
        store.Flush();

        var reloaded = new NoteStore(folder.File("notes.json"));
        var same = Host("10.0.0.1");
        reloaded.Apply(same);

        Assert.Equal("core switch", same.Notes);
        Assert.Null(reloaded.Get("10.0.0.1", "AA:BB:CC:00:00:02"));
        Assert.Null(reloaded.Get("10.0.0.2", "AA:BB:CC:00:00:01"));
    }

    [Fact]
    public void GroupsPersistForTheSameAddressAndMacAndCanBeCleared()
    {
        using var folder = new TempFolder();
        var path = folder.File("groups.json");
        var store = new GroupStore(path);
        store.Set("10.0.0.1", "aa-bb-cc-00-00-01", [" Pi-Cluster ", "IoT", "iot"]);
        store.Flush();

        var reloaded = new GroupStore(path);
        var same = Host("10.0.0.1");
        reloaded.Apply(same);
        Assert.Equal(["Pi-Cluster", "IoT"], same.Groups);
        Assert.Null(reloaded.Get("10.0.0.1", "AA:BB:CC:00:00:02"));
        Assert.Null(reloaded.Get("10.0.0.2", "AA:BB:CC:00:00:01"));
        Assert.Null(reloaded.Get("10.0.0.1", ""));

        reloaded.Set(same.Address, same.MacAddress, []);
        reloaded.Flush();
        var oldScanHost = Host("10.0.0.1");
        oldScanHost.Groups = ["Pi-Cluster"];
        new GroupStore(path).Apply(oldScanHost);
        Assert.Empty(oldScanHost.Groups);
    }

    [Fact]
    public void InvalidGroupDataIsReportedWithoutOverwritingIt()
    {
        using var folder = new TempFolder();
        var path = folder.File("groups.json");
        File.WriteAllText(path, "{broken");

        Assert.Throws<InvalidDataException>(() => new GroupStore(path));
        Assert.Equal("{broken", File.ReadAllText(path));
        Assert.Throws<ArgumentException>(() => GroupStore.NormalizeName(" \t "));
    }

    [Fact]
    public void GroupsFromSavedScanAreRememberedUnlessLocalMembershipExists()
    {
        using var folder = new TempFolder();
        var path = folder.File("groups.json");
        var store = new GroupStore(path);
        var imported = Host("10.0.0.1");
        imported.Groups = [" Saved ", "saved"];
        store.Apply(imported);
        store.Flush();

        var reloaded = new GroupStore(path);
        var laterScan = Host("10.0.0.1");
        reloaded.Apply(laterScan);
        Assert.Equal(["Saved"], laterScan.Groups);
        var oldScan = Host("10.0.0.1");
        oldScan.Groups = ["Other"];
        reloaded.Apply(oldScan);
        Assert.Equal(["Saved"], oldScan.Groups);
    }

    [Fact]
    public void GroupsAreFilteredSavedExportedAndCompared()
    {
        using var folder = new TempFolder();
        var host = Host("10.0.0.1");
        host.Groups = ["Pi-Cluster", "IoT"];
        var other = Host("10.0.0.2");
        Assert.True(new HostFilter(Group: "pi-cluster").Matches(host));
        Assert.False(new HostFilter(Group: "pi-cluster").Matches(other));
        Assert.True(new HostFilter(Group: "").Matches(other));
        Assert.False(new HostFilter(Group: "").Matches(host));
        Assert.True(new HostFilter(Search: "iot").Matches(host));

        var scan = Scan(host);
        var path = folder.File("scan.nsscan");
        ScanStore.Save(scan, path);
        Assert.Equal(host.Groups, ScanStore.Load(path).Hosts.Single().Groups);
        Assert.Contains("Groups       : Pi-Cluster, IoT", Exporter.ToText(scan));
        Assert.Contains("Pi-Cluster; IoT", Exporter.ToCsv(scan));
        Assert.Contains("+  group: Pi-Cluster", ScanDiff.Compare(Scan(Host("10.0.0.1")), scan).Lines.Select(line => line.Unified));

        host.Groups = ["=SUM(1,2)"];
        Assert.Contains("\"'=SUM(1,2)\"", Exporter.ToCsv(scan));

        File.WriteAllText(path, "{\"format\":\"netscope-scan-1\",\"hosts\":[{\"address\":\"10.0.0.1\",\"ports\":[]}]}");
        Assert.Empty(ScanStore.Load(path).Hosts.Single().Groups);
    }

    [Fact]
    public void FiltersByPingAndServiceStatus()
    {
        var web = Host("10.0.0.1", ports: Web);
        var down = Host("10.0.0.2", up: false);
        var api = Host("10.0.0.3", ports: new PortResult(8080, Protocol.Tcp, "HTTP") { ServiceId = "api" });
        HostResult[] hosts = [web, down, api];
        HostResult[] Apply(HostFilter filter) => hosts.Where(filter.Matches).ToArray();

        Assert.Equal([web, api], Apply(new HostFilter()));
        Assert.Equal([down], Apply(new HostFilter(HostStateFilter.All, PingFilter.NoReply)));
        Assert.Equal([web, api], Apply(new HostFilter(ServiceState: ServiceStateFilter.HasOpen, ServiceId: "http")));
        Assert.Equal([web], Apply(new HostFilter(ServiceState: ServiceStateFilter.NoneOpen, ServiceId: "api")));
        Assert.Equal([api], Apply(new HostFilter(Search: "8080")));
    }

    [Fact]
    public void ScanDiffReportsAddedRemovedAndChangedHosts()
    {
        var before = Scan(Host("10.0.0.1", ports: Ssh), Host("10.0.0.2"), Host("10.0.0.4"));
        var later = Host("10.0.0.4");
        later.PingMilliseconds = 90; // timing alone is not a change
        var after = Scan(Host("10.0.0.1", ports: [Ssh, Web]), Host("10.0.0.3"), later, Host("10.0.0.2", up: false));

        var result = ScanDiff.Compare(before, after);

        Assert.Equal((1, 1, 1), (result.HostsAdded, result.HostsRemoved, result.HostsChanged));
        Assert.Contains(result.Lines, l => l.Unified == "+  port 80/tcp HTTP");
        Assert.Contains(result.Lines, l => l.Unified == "-host 10.0.0.2");
        Assert.Contains(result.Lines, l => l.Unified == "+host 10.0.0.3");
        Assert.DoesNotContain(result.Lines, l => l.Text == "host 10.0.0.4" && l.Kind != DiffKind.Context);
    }

    [Fact]
    public void HunksUseUnifiedDiffNumbering()
    {
        var before = Enumerable.Range(1, 20).Select(i => $"line {i}").ToList();
        var after = before.ToList();
        after[9] = "changed";

        var hunks = LineDiff.Hunks(LineDiff.Compare(before, after), context: 2);

        Assert.Equal(["@@ -8,5 +8,5 @@", " line 8", " line 9", "-line 10", "+changed", " line 11", " line 12"],
            hunks.Select(l => l.Unified));
        Assert.Equal("@@ -0,0 +1,1 @@", LineDiff.Hunks(LineDiff.Compare([], ["a"]))[0].Text);
    }

    [Fact]
    public void LineDiffRebuildsBothSidesForRandomInput()
    {
        var random = new Random(1);
        for (var run = 0; run < 500; run++)
        {
            string[] Lines() => Enumerable.Range(0, random.Next(12)).Select(_ => ((char)('a' + random.Next(4))).ToString()).ToArray();
            var (before, after) = (Lines(), Lines());

            var diff = LineDiff.Compare(before, after);

            Assert.Equal(before, diff.Where(l => l.Kind != DiffKind.Added).Select(l => l.Text));
            Assert.Equal(after, diff.Where(l => l.Kind != DiffKind.Removed).Select(l => l.Text));
            Assert.Equal(Enumerable.Range(1, after.Length), diff.Where(l => l.NewNumber > 0).Select(l => l.NewNumber));
        }
    }

    [Fact]
    public void SettingsRoundTripAndSurviveDamage()
    {
        using var folder = new TempFolder();
        new AppSettings { Theme = ThemeChoice.Dark, SshClient = SshClient.PuTty }.Save(folder.File("s.json"));

        var loaded = AppSettings.Load(folder.File("s.json"));
        File.WriteAllText(folder.File("s.json"), "{ broken", Encoding.UTF8);

        Assert.Equal((ThemeChoice.Dark, SshClient.PuTty), (loaded.Theme, loaded.SshClient));
        Assert.Equal(ThemeChoice.System, AppSettings.Load(folder.File("s.json")).Theme);
    }
}
