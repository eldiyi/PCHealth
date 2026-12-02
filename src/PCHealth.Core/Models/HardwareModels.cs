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
    IReadOnlyList<MemoryModuleInfo> Modules)
{
    public ulong UsedBytes => TotalBytes - AvailableBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
}

public sealed record MemoryModuleInfo(
    string Slot,
    string Manufacturer,
    string PartNumber,
    ulong CapacityBytes,
    int SpeedMHz);

public sealed record GpuInfo(
    string Name,
    string DriverVersion,
    ulong? AdapterRamBytes);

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
