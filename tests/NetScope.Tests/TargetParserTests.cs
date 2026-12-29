using NetScope.Core.Models;
using NetScope.Core.Scanning;
using NetScope.Core.Targets;

namespace NetScope.Tests;

public class TargetParserTests
{
    private static string[] Parse(string text) => TargetParser.Parse(text).Select(a => a.ToString()).ToArray();

    [Theory]
    [InlineData("192.168.1.10", 1, "192.168.1.10", "192.168.1.10")]
    [InlineData("192.168.1.10-12", 3, "192.168.1.10", "192.168.1.12")]
    [InlineData("192.168.1.250 - 192.168.2.5", 12, "192.168.1.250", "192.168.2.5")]
    [InlineData("192.168.1.0/24", 254, "192.168.1.1", "192.168.1.254")]
    [InlineData("192.168.1.77/255.255.255.0", 254, "192.168.1.1", "192.168.1.254")]
    [InlineData("10.0.0.4/31", 2, "10.0.0.4", "10.0.0.5")]
    [InlineData("10.0.0.9/32", 1, "10.0.0.9", "10.0.0.9")]
    [InlineData("192.168.1.*", 255, "192.168.1.1", "192.168.1.255")]
    [InlineData("10.0.1-2.*", 510, "10.0.1.1", "10.0.2.255")]
    [InlineData("10.1.*.5", 256, "10.1.0.5", "10.1.255.5")]
    public void ExpandsExpressions(string expression, int count, string first, string last)
    {
        var result = Parse(expression);

        Assert.Equal(count, result.Length);
        Assert.Equal(first, result[0]);
        Assert.Equal(last, result[^1]);
    }

    [Fact]
    public void CombinesSortsAndRemovesDuplicates() =>
        Assert.Equal(["10.0.0.1", "10.0.0.2", "10.0.0.10"], Parse("10.0.0.10, 10.0.0.1-2; 10.0.0.2"));

    [Theory]
    [InlineData("")]
    [InlineData("192.168.1.256")]
    [InlineData("192.168.1")]
    [InlineData("192.168.1.20-10")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/255.0.255.0")]
    [InlineData("10.0.0.0/8")]
    [InlineData("*.*.*.*")]
    [InlineData("0.0.0.0-255.255.255.255")]
    public void RejectsBadOrOversizedExpressions(string expression) =>
        Assert.Throws<FormatException>(() => TargetParser.Parse(expression));

    [Fact]
    public void ParsesPortLists() => Assert.Equal([22, 80, 8000, 8001, 8002], PortList.Parse("80,22, 8000-8002,80"));

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("90-80")]
    [InlineData("http")]
    public void RejectsBadPortLists(string text) => Assert.Throws<FormatException>(() => PortList.Parse(text));

    [Fact]
    public void DepthAndServiceSelectionChooseThePorts()
    {
        Assert.Empty(ServiceCatalog.TcpPorts(new ScanOptions { Depth = ScanDepth.Ping }));
        Assert.Contains(1024, ServiceCatalog.TcpPorts(new ScanOptions { Depth = ScanDepth.Deep }));

        var printers = new ScanOptions { Depth = ScanDepth.Deep, ServiceIds = ["print", "dns"] };
        Assert.Equal([515, 631, 9100], ServiceCatalog.TcpPorts(printers));
        Assert.Equal(["dns"], ServiceCatalog.UdpServices(printers).Select(s => s.Id));
    }
}
