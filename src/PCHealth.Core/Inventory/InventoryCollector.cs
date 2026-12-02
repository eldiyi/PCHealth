using PCHealth.Core.Models;
using static PCHealth.Core.Inventory.WmiHelper;

namespace PCHealth.Core.Inventory;

/// <summary>
/// Recoge el inventario de hardware usando WMI. Todas las operaciones son de solo lectura
/// y no requieren permisos de administrador.
/// </summary>
public sealed class InventoryCollector
{
    private readonly List<string> _errors = [];

    /// <summary>Consultas que fallaron durante la última recogida (útil para diagnóstico).</summary>
    public IReadOnlyList<string> Errors => _errors;

    public SystemInventory Collect()
    {
        _errors.Clear();
        var disks = GetPhysicalDisks();
        return new SystemInventory(
            ComputerName: Environment.MachineName,
            OperatingSystem: GetOperatingSystem(),
            Cpu: GetCpu(),
            Memory: GetMemory(),
            Gpus: GetGpus(),
            Disks: disks,
            Volumes: GetVolumes(),
            CollectedAt: DateTime.Now);
    }

    /// <summary>Solo los volúmenes (más rápido que el inventario completo).</summary>
    public IReadOnlyList<VolumeInfo> CollectVolumes()
    {
        _errors.Clear();
        return GetVolumes();
    }

    private string GetOperatingSystem()
    {
        var os = Query(CimV2, "SELECT Caption, Version FROM Win32_OperatingSystem", _errors).FirstOrDefault();
        return os is null ? Environment.OSVersion.ToString() : $"{os.Str("Caption")} ({os.Str("Version")})";
    }

    private CpuInfo? GetCpu()
    {
        var cpus = Query(CimV2,
            "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, LoadPercentage FROM Win32_Processor",
            _errors);
        if (cpus.Count == 0) return null;

        // En equipos con varios sockets sumamos núcleos; el nombre es el del primero.
        var first = cpus[0];
        return new CpuInfo(
            Name: first.Str("Name"),
            Manufacturer: first.Str("Manufacturer"),
            Cores: cpus.Sum(c => c.I32("NumberOfCores")),
            LogicalProcessors: cpus.Sum(c => c.I32("NumberOfLogicalProcessors")),
            MaxClockMHz: first.I32("MaxClockSpeed"),
            LoadPercent: first.NullableI32("LoadPercentage"));
    }

    private MemoryInfo? GetMemory()
    {
        var os = Query(CimV2, "SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem", _errors)
            .FirstOrDefault();
        if (os is null) return null;

        var modules = Query(CimV2,
                "SELECT BankLabel, DeviceLocator, Manufacturer, PartNumber, Capacity, ConfiguredClockSpeed, Speed, FormFactor FROM Win32_PhysicalMemory",
                _errors)
            .Select(m => new MemoryModuleInfo(
                BankLabel: m.Str("BankLabel"),
                DeviceLocator: m.Str("DeviceLocator"),
                Manufacturer: m.Str("Manufacturer"),
                PartNumber: m.Str("PartNumber"),
                CapacityBytes: m.U64("Capacity"),
                RatedSpeedMHz: m.I32("Speed"),
                ConfiguredSpeedMHz: m.I32("ConfiguredClockSpeed"),
                FormFactor: m.I32("FormFactor")))
            .ToList();

        // Ranuras de la placa: solo los arrays de memoria del sistema (Use = 3).
        var slots = Query(CimV2, "SELECT MemoryDevices, Use FROM Win32_PhysicalMemoryArray", _errors)
            .Where(a => a.I32("Use") == 3)
            .Sum(a => a.I32("MemoryDevices"));

        // WMI devuelve estos dos valores en KB.
        return new MemoryInfo(
            TotalBytes: os.U64("TotalVisibleMemorySize") * 1024,
            AvailableBytes: os.U64("FreePhysicalMemory") * 1024,
            Modules: modules,
            SlotCount: slots > 0 ? slots : null);
    }

    private List<GpuInfo> GetGpus()
    {
        var vramByName = GpuMemoryReader.ReadDedicatedMemory();
        return Query(CimV2, "SELECT Name, DriverVersion, DriverDate, AdapterRAM FROM Win32_VideoController", _errors)
            .Select(g =>
            {
                var name = g.Str("Name");
                // AdapterRAM es uint32 y se satura en 4 GB: preferimos el valor de 64 bits del registro.
                ulong? ram = vramByName.TryGetValue(name, out var r64) && r64 > 0 ? r64
                    : g.U64("AdapterRAM") is > 0 and var r32 ? r32 : null;
                return new GpuInfo(name, g.Str("DriverVersion"), ram, WmiHelper.Date(g, "DriverDate"));
            })
            .ToList();
    }

    private List<PhysicalDiskInfo> GetPhysicalDisks() =>
        Query(Storage,
                "SELECT DeviceId, FriendlyName, Model, SerialNumber, FirmwareVersion, MediaType, BusType, Size, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk",
                _errors)
            .Select(d => new PhysicalDiskInfo(
                DiskNumber: int.TryParse(d.Str("DeviceId"), out var n) ? n : -1,
                Model: d.Str("FriendlyName") is { Length: > 0 } fn ? fn : d.Str("Model"),
                SerialNumber: d.Str("SerialNumber"),
                FirmwareVersion: d.Str("FirmwareVersion"),
                MediaType: MapMediaType(d.I32("MediaType")),
                BusType: MapBusType(d.I32("BusType")),
                SizeBytes: d.U64("Size"),
                Health: MapHealth(d.I32("HealthStatus")),
                OperationalStatus: MapOperationalStatus(d["OperationalStatus"])))
            .OrderBy(d => d.DiskNumber)
            .ToList();

    private List<VolumeInfo> GetVolumes()
    {
        // Relación letra de unidad → número de disco físico.
        var letterToDisk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Query(Storage, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition", _errors))
        {
            if (p["DriveLetter"] is { } letter && Convert.ToChar(letter) is var c && char.IsLetter(c))
                letterToDisk[$"{c}:"] = p.I32("DiskNumber");
        }

        // DriveType 2 = extraíble, 3 = disco local.
        return Query(CimV2,
                "SELECT DeviceID, VolumeName, FileSystem, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 2 OR DriveType = 3",
                _errors)
            .Where(v => v.U64("Size") > 0)
            .Select(v =>
            {
                var letter = v.Str("DeviceID");
                return new VolumeInfo(
                    DriveLetter: letter,
                    Label: v.Str("VolumeName"),
                    FileSystem: v.Str("FileSystem"),
                    TotalBytes: v.U64("Size"),
                    FreeBytes: v.U64("FreeSpace"),
                    DiskNumber: letterToDisk.TryGetValue(letter, out var n) ? n : null);
            })
            .OrderBy(v => v.DriveLetter)
            .ToList();
    }

    // --- Traducción de los códigos numéricos de MSFT_PhysicalDisk ---

    private static DiskMediaType MapMediaType(int v) => v switch
    {
        3 => DiskMediaType.HDD,
        4 => DiskMediaType.SSD,
        5 => DiskMediaType.SCM,
        _ => DiskMediaType.Unknown,
    };

    private static DiskBusType MapBusType(int v) => v switch
    {
        1 => DiskBusType.SCSI,
        3 or 11 => DiskBusType.SATA, // 3 = ATA, 11 = SATA
        7 => DiskBusType.USB,
        8 => DiskBusType.RAID,
        10 => DiskBusType.SAS,
        15 or 14 => DiskBusType.Virtual, // 14 = Virtual, 15 = File Backed Virtual
        17 => DiskBusType.NVMe,
        0 => DiskBusType.Unknown,
        _ => DiskBusType.Other,
    };

    private static WindowsHealthStatus MapHealth(int v) => v switch
    {
        0 => WindowsHealthStatus.Healthy,
        1 => WindowsHealthStatus.Warning,
        2 => WindowsHealthStatus.Unhealthy,
        _ => WindowsHealthStatus.Unknown,
    };

    private static string MapOperationalStatus(object? raw)
    {
        if (raw is not ushort[] codes || codes.Length == 0) return "Desconocido";
        return string.Join(", ", codes.Select(c => c switch
        {
            2 => "OK",
            3 => "Degradado",
            5 => "Fallo predicho",
            6 => "Error",
            10 => "Detenido",
            11 => "En servicio",
            13 => "Sin contacto",
            0xD010 => "Offline",
            0xD012 => "Pérdida de comunicación",
            _ => $"Código {c}",
        }));
    }
}
