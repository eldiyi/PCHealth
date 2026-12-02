using PCHealth.Core.Diagnostics;
using PCHealth.Core.Inventory;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.Tests;

public class HardwareChecksTests
{
    private const ulong GB = 1UL << 30;

    private static MemoryModuleInfo Dimm(string bank, string locator, int rated = 3600, int configured = 3600, int formFactor = 8)
        => new(bank, locator, "Corsair", "CMK32GX4M2D3600C18", 16 * GB, rated, configured, formFactor);

    private static MemoryInfo Memory(int? slots, params MemoryModuleInfo[] modules)
        => new(32 * GB, 16 * GB, modules, slots);

    private static PhysicalDiskInfo Disk(int n, DiskMediaType media, DiskBusType bus)
        => new(n, $"Disco{n}", "SN", "FW", media, bus, 1000 * GB, WindowsHealthStatus.Healthy, "OK");

    private static StorageEnvironment Storage(
        bool? trimDisabled = false,
        StorageController[]? controllers = null,
        PartitionInfo[]? partitions = null,
        Dictionary<int, PcieLink>? links = null,
        int? systemDisk = null)
        => new(trimDisabled, controllers ?? [], partitions ?? [], links ?? [], systemDisk);

    // ------------------------------------------------------------ Memoria

    [Theory]
    [InlineData("P0 CHANNEL A", "DIMM 1", "0A")]
    [InlineData("P0 CHANNEL B", "DIMM 1", "0B")]
    [InlineData("BANK 0", "ChannelA-DIMM1", "0A")]
    [InlineData("BANK 2", "ChannelB-DIMM0", "0B")]
    [InlineData("BANK 0", "Controller1-ChannelA-DIMM0", "1A")]
    [InlineData("", "DIMM_B2", "0B")]
    [InlineData("BANK 0", "DIMM 1", null)]
    public void Memory_channel_is_parsed_from_smbios_strings(string bank, string locator, string? expected)
        => Assert.Equal(expected, HardwareChecks.ParseChannel(bank, locator));

    [Fact]
    public void Dual_channel_memory_gives_no_finding()
    {
        var mem = Memory(4, Dimm("P0 CHANNEL A", "DIMM 1"), Dimm("P0 CHANNEL B", "DIMM 1"));
        Assert.Empty(HardwareChecks.CheckMemoryChannels(mem));
        Assert.Empty(HardwareChecks.CheckMemorySpeed(mem));
    }

    [Fact]
    public void Two_modules_in_the_same_channel_are_reported()
    {
        var mem = Memory(4, Dimm("P0 CHANNEL A", "DIMM 0"), Dimm("P0 CHANNEL A", "DIMM 1"));
        var f = Assert.Single(HardwareChecks.CheckMemoryChannels(mem));
        Assert.Equal(Severity.Warning, f.Severity);
    }

    [Fact]
    public void Ddr5_controllers_with_the_same_channel_letter_are_different_channels()
    {
        var mem = Memory(2, Dimm("BANK 0", "Controller0-ChannelA-DIMM0", formFactor: 12),
                            Dimm("BANK 0", "Controller1-ChannelA-DIMM0", formFactor: 12));
        Assert.Empty(HardwareChecks.CheckMemoryChannels(mem));
    }

    [Fact]
    public void Single_socketed_module_is_single_channel_but_soldered_memory_is_ignored()
    {
        Assert.Single(HardwareChecks.CheckMemoryChannels(Memory(2, Dimm("BANK 0", "ChannelA-DIMM0"))));
        Assert.Empty(HardwareChecks.CheckMemoryChannels(Memory(null, Dimm("BANK 0", "LPDDR5", formFactor: 0))));
    }

    [Fact]
    public void Memory_below_rated_speed_suggests_xmp()
    {
        var mem = Memory(4, Dimm("P0 CHANNEL A", "DIMM 1", 6000, 4800), Dimm("P0 CHANNEL B", "DIMM 1", 6000, 4800));
        var f = Assert.Single(HardwareChecks.CheckMemorySpeed(mem));
        Assert.Contains("4800", f.Title);
        Assert.Contains("6000", f.Title);
    }

    [Fact]
    public void Half_speed_is_a_units_mismatch_not_a_slow_module()
    {
        var mem = Memory(2, Dimm("BANK 0", "ChannelA-DIMM0", 3200, 1600), Dimm("BANK 1", "ChannelB-DIMM0", 3200, 1600));
        Assert.Empty(HardwareChecks.CheckMemorySpeed(mem));
    }

    // ------------------------------------------------------------ Almacenamiento

    [Fact]
    public void Trim_disabled_matters_only_with_an_ssd()
    {
        var hdd = new[] { Disk(0, DiskMediaType.HDD, DiskBusType.SATA) };
        var nvme = new[] { Disk(0, DiskMediaType.SSD, DiskBusType.NVMe) };
        Assert.Empty(HardwareChecks.CheckTrim(hdd, Storage(trimDisabled: true)));
        Assert.Single(HardwareChecks.CheckTrim(nvme, Storage(trimDisabled: true)));
        Assert.Empty(HardwareChecks.CheckTrim(nvme, Storage(trimDisabled: false)));
    }

    [Fact]
    public void Nvme_link_below_its_generation_or_width_is_reported()
    {
        var disks = new[] { Disk(1, DiskMediaType.SSD, DiskBusType.NVMe) };

        var gen = Assert.Single(HardwareChecks.CheckPcieLinks(disks, Storage(links: new() { [1] = new PcieLink(3, 4, 4, 4) })));
        Assert.Equal("storage.pcie-gen", gen.CheckId);
        Assert.Equal(Severity.Suggestion, gen.Severity);

        var width = Assert.Single(HardwareChecks.CheckPcieLinks(disks, Storage(links: new() { [1] = new PcieLink(4, 2, 4, 4) })));
        Assert.Equal("storage.pcie-width", width.CheckId);

        Assert.Empty(HardwareChecks.CheckPcieLinks(disks, Storage(links: new() { [1] = new PcieLink(4, 4, 4, 4) })));
    }

    [Fact]
    public void Ide_mode_controller_is_reported_when_there_are_sata_disks()
    {
        var disks = new[] { Disk(0, DiskMediaType.SSD, DiskBusType.SATA) };
        Assert.Single(HardwareChecks.CheckSataMode(disks, Storage(controllers: [new("Controladora IDE", "pciide")])));
        Assert.Empty(HardwareChecks.CheckSataMode(disks, Storage(controllers: [new("SATA AHCI", "storahci")])));
    }

    [Fact]
    public void Windows_on_hdd_is_reported_and_mentions_an_existing_ssd()
    {
        var disks = new[] { Disk(0, DiskMediaType.HDD, DiskBusType.SATA), Disk(1, DiskMediaType.SSD, DiskBusType.NVMe) };
        var f = Assert.Single(HardwareChecks.CheckSystemOnHdd(disks, Storage(systemDisk: 0)));
        Assert.Contains("Ya tienes un SSD", f.HowToFix);
        Assert.Empty(HardwareChecks.CheckSystemOnHdd(disks, Storage(systemDisk: 1)));
    }

    [Fact]
    public void Misaligned_partitions_are_grouped_per_disk()
    {
        var disks = new[] { Disk(0, DiskMediaType.SSD, DiskBusType.SATA) };
        var parts = new PartitionInfo[] { new(0, 0, 1_048_576, GB), new(0, 1, 32_256, GB), new(0, 2, 32_256 + GB, GB) };
        var f = Assert.Single(HardwareChecks.CheckAlignment(disks, Storage(partitions: parts)));
        Assert.Contains("2 partición", f.Title);
    }

    // ------------------------------------------------------------ Temperatura y GPU

    [Theory]
    [InlineData(DiskMediaType.HDD, DiskBusType.SATA, 50, HealthLevel.Caution)]
    [InlineData(DiskMediaType.HDD, DiskBusType.SATA, 56, HealthLevel.Bad)]
    [InlineData(DiskMediaType.SSD, DiskBusType.SATA, 50, HealthLevel.Good)]
    [InlineData(DiskMediaType.SSD, DiskBusType.NVMe, 62, HealthLevel.Good)]
    [InlineData(DiskMediaType.SSD, DiskBusType.NVMe, 70, HealthLevel.Caution)]
    [InlineData(DiskMediaType.SSD, DiskBusType.NVMe, 80, HealthLevel.Bad)]
    public void Temperature_is_classified_by_disk_type(DiskMediaType media, DiskBusType bus, int celsius, HealthLevel expected)
        => Assert.Equal(expected, TemperatureThresholds.For(media, bus).Classify(celsius));

    [Fact]
    public void Gpu_memory_registry_value_accepts_qword_and_binary()
    {
        Assert.Equal(17_095_983_104UL, GpuMemoryReader.ToUInt64(17_095_983_104L));
        Assert.Equal(8UL * GB, GpuMemoryReader.ToUInt64(BitConverter.GetBytes(8UL * GB)));
        Assert.Equal(4UL * GB - 1, GpuMemoryReader.ToUInt64(BitConverter.GetBytes(uint.MaxValue)));
        Assert.Null(GpuMemoryReader.ToUInt64("texto"));
    }
}
