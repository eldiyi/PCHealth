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
    DateTime? DriverDate = null)
{
    public GpuKind Kind => GpuKinds.Classify(Name);
}

/// <summary>Qué tipo de gráfica es. En portátiles es habitual tener una integrada y una dedicada a la vez.</summary>
public enum GpuKind { Unknown, Integrated, Dedicated, Basic }

public static partial class GpuKinds
{
    /// <summary>Por el nombre del adaptador, que es lo único fiable sin el controlador de cada fabricante.</summary>
    public static GpuKind Classify(string name)
    {
        if (BasicName().IsMatch(name)) return GpuKind.Basic;
        if (DedicatedName().IsMatch(name)) return GpuKind.Dedicated;
        if (IntegratedName().IsMatch(name)) return GpuKind.Integrated;
        return GpuKind.Unknown;
    }

    /// <summary>
    /// La gráfica que más importa: la dedicada si la hay (juegos, vídeo, la que se calienta), si no la primera que no sea
    /// el adaptador básico de Windows.
    /// </summary>
    public static GpuInfo? Primary(IEnumerable<GpuInfo> gpus)
        => gpus.Where(g => g.Kind != GpuKind.Basic)
            .OrderBy(g => g.Kind switch { GpuKind.Dedicated => 0, GpuKind.Unknown => 1, _ => 2 })
            .FirstOrDefault();

    /// <summary>Hay a la vez una integrada y una dedicada (lo normal en portátiles para juegos).</summary>
    public static bool IsHybrid(IEnumerable<GpuInfo> all)
    {
        var kinds = all.Select(g => g.Kind).ToHashSet();
        return kinds.Contains(GpuKind.Integrated) && kinds.Contains(GpuKind.Dedicated);
    }

    /// <summary>«NVIDIA GeForce RTX 4050 Laptop GPU (dedicada)» si hay integrada y dedicada; si no, solo el nombre.</summary>
    public static string Describe(GpuInfo gpu, IEnumerable<GpuInfo> all)
    {
        return IsHybrid(all) && gpu.Kind is GpuKind.Integrated or GpuKind.Dedicated
            ? $"{gpu.Name} ({(gpu.Kind == GpuKind.Dedicated ? "dedicada" : "integrada")})"
            : gpu.Name;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"Basic Display|Basic Render|B[aá]sico", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex BasicName();

    // NVIDIA siempre es dedicada; AMD: RX, Pro, FirePro, R5-R9, HD, VII; Intel: Arc A/B (Alchemist, Battlemage) y Arc Pro.
    [System.Text.RegularExpressions.GeneratedRegex(@"NVIDIA|GeForce|Quadro|\bRTX\b|\bGTX\b|Tesla|Radeon\s*(\(TM\)\s*)?(RX|Pro|R[5-9]|HD|VII)\b|\bRX\s?\d{3,4}\b|FirePro|Arc\s*(\(TM\)\s*)?(A\d|B\d|Pro)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex DedicatedName();

    // AMD «Radeon(TM) Graphics», «Radeon 780M», «Radeon Vega 8»; Intel UHD, Iris, HD Graphics, «Intel(R) Graphics», «Arc(TM) Graphics».
    [System.Text.RegularExpressions.GeneratedRegex(@"Radeon\s*(\(TM\)\s*)?(Graphics|Vega|\d{3}M\b)|UHD|Iris|Intel.*(HD )?Graphics|Arc\s*(\(TM\)\s*)?Graphics",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex IntegratedName();
}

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
