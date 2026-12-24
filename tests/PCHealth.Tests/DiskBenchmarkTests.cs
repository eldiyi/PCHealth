using PCHealth.Core.Models;
using PCHealth.Core.Performance;
using Xunit;

namespace PCHealth.Tests;

public class DiskBenchmarkTests
{
    private const ulong GB = 1024UL * 1024 * 1024;

    [Fact]
    public void Size_IsOneGigabyteOrLessWhenSpaceIsShort()
    {
        Assert.Equal(DiskBenchmark.NormalSize, DiskBenchmark.SizeFor(500 * GB, light: false));
        Assert.Equal(DiskBenchmark.LightSize, DiskBenchmark.SizeFor(500 * GB, light: true));
        var tight = DiskBenchmark.SizeFor(3 * GB, light: false);
        Assert.True(tight <= 3 * (long)GB / 10 && tight % DiskBenchmark.BlockSize == 0);
        Assert.Equal(0, DiskBenchmark.SizeFor(300UL * 1024 * 1024, light: false));
    }

    [Fact]
    public void Folder_UsesTempOnItsDriveAndOwnFolderElsewhere()
    {
        var temp = @"C:\Users\ana\AppData\Local\Temp\";
        Assert.Equal(temp, DiskBenchmark.FolderFor(@"C:\", temp));
        Assert.Equal(@"D:\PCHealth-prueba", DiskBenchmark.FolderFor(@"D:\", temp));
    }

    [Fact]
    public void HardDisksAreReadOneRequestAtATime()
    {
        Assert.Equal(1, DiskBenchmark.ThreadsFor(DiskMediaType.HDD));
        Assert.Equal(4, DiskBenchmark.ThreadsFor(DiskMediaType.SSD));
    }

    [Fact]
    public void Expectation_DependsOnTheConnection()
    {
        Assert.Equal(2000, DiskBenchmark.ExpectedRead(DiskBusType.NVMe, DiskMediaType.SSD, new PcieLink(4, 4, 4, 4)));
        Assert.Equal(600, DiskBenchmark.ExpectedRead(DiskBusType.NVMe, DiskMediaType.SSD, new PcieLink(3, 2, 3, 4)));
        Assert.Equal(250, DiskBenchmark.ExpectedRead(DiskBusType.SATA, DiskMediaType.SSD, null));
        Assert.Equal(60, DiskBenchmark.ExpectedRead(DiskBusType.SATA, DiskMediaType.HDD, null));
        Assert.Null(DiskBenchmark.ExpectedRead(DiskBusType.SATA, DiskMediaType.Unknown, null));
    }

    [Fact]
    public void Verdict_ExplainsSlowDisks()
    {
        var fast = DiskBenchmark.Judge(new(2400, 1500, 85, 1), DiskBusType.NVMe, DiskMediaType.SSD, new PcieLink(4, 4, 4, 4));
        Assert.False(fast.Slow);
        Assert.Equal("Va como cabe esperar de un SSD NVMe", fast.Summary);

        var usb2 = DiskBenchmark.Judge(new(35, 30, 1, 1), DiskBusType.USB, DiskMediaType.HDD, null);
        Assert.True(usb2.Slow);
        Assert.Contains("USB 2.0", usb2.Detail);
        Assert.DoesNotContain("fotos, vídeos", usb2.Detail);

        var sata = DiskBenchmark.Judge(new(200, 180, 30, 1), DiskBusType.SATA, DiskMediaType.SSD, null);
        Assert.True(sata.Slow);
        Assert.Contains("SATA II", sata.Detail);

        var hdd = DiskBenchmark.Judge(new(170, 150, 0.7, 1), DiskBusType.SATA, DiskMediaType.HDD, null);
        Assert.False(hdd.Slow);
        Assert.Contains("en un SSD", hdd.Detail);
    }
}
