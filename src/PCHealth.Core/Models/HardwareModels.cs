namespace PCHealth.Core.Models;

/// <summary>Instantánea completa del hardware del equipo.</summary>
public sealed record SystemInventory(
    string ComputerName,
    string OperatingSystem,
    CpuInfo? Cpu,
    MemoryInfo? Memory,
    IReadOnlyList<GpuInfo> Gpus,
    IReadOnlyList<PhysicalDiskInfo> Disks,
    IReadOnlyList<VolumeInfo> Volumes,
    DateTime CollectedAt);

public sealed record CpuInfo(
    string Name,
    string Manufacturer,
    int Cores,
    int LogicalProcessors,
    int MaxClockMHz,
    int? LoadPercent);

public sealed record MemoryInfo(
    ulong TotalBytes,
    ulong AvailableBytes,
    IReadOnlyList<MemoryModuleInfo> Modules,
    int? SlotCount = null)
{
    public ulong UsedBytes => TotalBytes - AvailableBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
}

/// <summary>Un módulo de RAM según SMBIOS (Win32_PhysicalMemory).</summary>
/// <param name="RatedSpeedMHz">Velocidad máxima que declara el módulo (<c>Speed</c>), en MT/s.</param>
/// <param name="ConfiguredSpeedMHz">Velocidad a la que funciona ahora (<c>ConfiguredClockSpeed</c>), en MT/s.</param>
/// <param name="FormFactor">Código SMBIOS: 8 = DIMM, 12 = SODIMM; otros suelen ser memoria soldada.</param>
public sealed record MemoryModuleInfo(
    string BankLabel,
    string DeviceLocator,
    string Manufacturer,
    string PartNumber,
    ulong CapacityBytes,
    int RatedSpeedMHz,
    int ConfiguredSpeedMHz,
    int FormFactor = 0)
{
    public string Slot => $"{BankLabel} {DeviceLocator}".Trim();

    /// <summary>Velocidad efectiva: la configurada si se conoce, si no la nominal.</summary>
    public int SpeedMHz => ConfiguredSpeedMHz > 0 ? ConfiguredSpeedMHz : RatedSpeedMHz;

    public bool IsSocketed => FormFactor is 8 or 12;
}

public sealed record GpuInfo(
    string Name,
    string DriverVersion,
    ulong? AdapterRamBytes,
    DateTime? DriverDate = null);

public enum DiskMediaType { Unknown, HDD, SSD, SCM }

public enum DiskBusType { Unknown, SATA, NVMe, USB, SAS, SCSI, RAID, Virtual, Other }

/// <summary>Estado de salud que reporta el propio Windows (no es SMART detallado).</summary>
public enum WindowsHealthStatus { Unknown, Healthy, Warning, Unhealthy }

public sealed record PhysicalDiskInfo(
    int DiskNumber,
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    DiskMediaType MediaType,
    DiskBusType BusType,
    ulong SizeBytes,
    WindowsHealthStatus Health,
    string OperationalStatus);

public sealed record VolumeInfo(
    string DriveLetter,
    string Label,
    string FileSystem,
    ulong TotalBytes,
    ulong FreeBytes,
    int? DiskNumber)
{
    public ulong UsedBytes => TotalBytes - FreeBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
}
