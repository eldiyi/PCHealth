using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.Network;
using Xunit;

namespace PCHealth.Tests;

public class NetworkCheckTests
{
    private static NetworkConnection Cable(long mbps) => new("Ethernet", "Realtek PCIe GbE", ConnectionKind.Cable, mbps * 1_000_000, "192.168.1.1");

    private static NetworkConnection Wifi(int signal, WifiStandard standard = WifiStandard.Ax) =>
        new("Wi-Fi", "Intel Wi-Fi 6", ConnectionKind.WiFi, 866_000_000, "192.168.1.1", new WifiLink(signal, "MiCasa", standard));

    [Fact]
    public void Cable_at_100_megabits_is_a_suggestion()
    {
        var f = Assert.Single(NetworkCheck.Evaluate([Cable(100)]));
        Assert.Equal("system.network.cable-slow", f.CheckId);
        Assert.Equal(Severity.Suggestion, f.Severity);
        Assert.Contains("100 Mb/s", f.Title);
        Assert.Empty(NetworkCheck.Evaluate([Cable(1000)]));
        Assert.Empty(NetworkCheck.Evaluate([Cable(0)])); // velocidad desconocida
    }

    [Fact]
    public void Weak_and_old_wifi_are_reported()
    {
        Assert.Empty(NetworkCheck.Evaluate([Wifi(80)]));
        Assert.Equal("system.network.wifi-weak", Assert.Single(NetworkCheck.Evaluate([Wifi(25)])).CheckId);
        var old = Assert.Single(NetworkCheck.Evaluate([Wifi(90, WifiStandard.G)]));
        Assert.Equal("system.network.wifi-old", old.CheckId);
        Assert.Contains("802.11g", old.Title);
    }

    [Fact]
    public void Wlan_attributes_are_read_at_the_right_offsets()
    {
        var bytes = new byte[WlanReader.SignalOffset + 4];
        BitConverter.GetBytes(6).CopyTo(bytes, WlanReader.SsidLengthOffset);
        "MiCasa"u8.ToArray().CopyTo(bytes, WlanReader.SsidOffset);
        BitConverter.GetBytes(10).CopyTo(bytes, WlanReader.PhyTypeOffset);
        BitConverter.GetBytes(73).CopyTo(bytes, WlanReader.SignalOffset);

        var link = WlanReader.Parse(bytes);
        Assert.Equal(new WifiLink(73, "MiCasa", WifiStandard.Ax), link);
        Assert.Equal("Wi-Fi 6 (802.11ax)", link.StandardText);
        Assert.Null(WlanReader.Parse(new byte[WlanReader.SignalOffset + 4]).Ssid); // sin permiso de ubicación
    }
}

public class NetworkProbeTests
{
    private static PingStats Ok(double ms) => new(10, 10, ms);
    private static readonly PingStats None = new(10, 0, null);
    private static readonly NetworkConnection WifiConnection =
        new("Wi-Fi", "Intel", ConnectionKind.WiFi, 866_000_000, "192.168.1.1", new WifiLink(80, null, WifiStandard.Ax));

    [Fact]
    public void Good_connection()
    {
        var v = NetworkProbe.Judge(new(Ok(3), Ok(18), 25), WifiConnection);
        Assert.False(v.Bad);
        Assert.Equal("La conexión va bien", v.Summary);
        Assert.Contains("Internet: 18 ms", v.Detail);
    }

    [Fact]
    public void Tells_router_problems_from_internet_problems()
    {
        Assert.Equal("No hay conexión con el router", NetworkProbe.Judge(new(None, None, null), WifiConnection).Summary);
        Assert.Equal("Llega al router, pero no a Internet", NetworkProbe.Judge(new(Ok(2), None, null), WifiConnection).Summary);
    }

    [Fact]
    public void Slow_wifi_to_the_router_comes_first_and_suggests_moving_closer()
    {
        var v = NetworkProbe.Judge(new(new PingStats(10, 7, 60), Ok(140), 30), WifiConnection);
        Assert.True(v.Bad);
        Assert.Equal("La conexión con el router falla", v.Summary);
        Assert.Contains("Acércate al router", v.Detail);
        Assert.Contains("140 ms", v.Detail);
    }

    [Fact]
    public void Slow_dns_is_reported()
    {
        var v = NetworkProbe.Judge(new(Ok(2), Ok(20), 450), null);
        Assert.Equal("Las webs tardan en empezar a cargar", v.Summary);
    }

    [Fact]
    public void Ping_stats_compute_loss()
    {
        Assert.Equal(30, new PingStats(10, 7, 5).LossPercent);
        Assert.False(None.Reached);
    }

    [Fact]
    public void Download_meaning_points_at_the_bottleneck()
    {
        Assert.Contains("por cable", NetworkProbe.DownloadMeaning(60, WifiConnection));
        var slowCable = new NetworkConnection("Ethernet", "Realtek", ConnectionKind.Cable, 100_000_000, "192.168.1.1");
        Assert.Contains("categoría 5e", NetworkProbe.DownloadMeaning(94, slowCable));
        Assert.DoesNotContain("cable", NetworkProbe.DownloadMeaning(3, null));
    }
}
