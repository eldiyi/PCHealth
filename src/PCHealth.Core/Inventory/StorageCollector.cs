using Microsoft.Win32;
using PCHealth.Core.Models;
using static PCHealth.Core.Inventory.WmiHelper;

namespace PCHealth.Core.Inventory;

/// <summary>
/// Recoge la configuración del almacenamiento (TRIM, modo de la controladora, particiones,
/// enlace PCIe y disco del sistema). Todo es de solo lectura y sin administrador.
/// </summary>
public sealed class StorageCollector
{
    private readonly List<string> _errors = [];

    public IReadOnlyList<string> Errors => _errors;

    /// <param name="volumes">Volúmenes del inventario, para saber en qué disco está Windows.</param>
    public StorageEnvironment Collect(IReadOnlyList<VolumeInfo> volumes)
    {
        _errors.Clear();
        return new StorageEnvironment(
            TrimDisabled: ReadTrimDisabled(),
            Controllers: GetControllers(),
            Partitions: GetPartitions(),
            PcieLinks: GetPcieLinks(),
            SystemDiskNumber: GetSystemDisk(volumes));
    }

    /// <summary>
    /// <c>DisableDeleteNotification</c> = 1 desactiva TRIM en NTFS (lo mismo que muestra
    /// <c>fsutil behavior query DisableDeleteNotify</c>).
    /// </summary>
    private bool? ReadTrimDisabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            return key?.GetValue("DisableDeleteNotification") is int v ? v != 0 : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            _errors.Add($"TRIM → {ex.Message}");
            return null;
        }
    }

    /// <summary>Controladoras IDE/ATA (clase HDC) y SCSI/RAID/NVMe, con su servicio.</summary>
    private List<StorageController> GetControllers() =>
        Query(CimV2, "SELECT Name, Service FROM Win32_PnPEntity WHERE PNPClass = 'HDC' OR PNPClass = 'SCSIAdapter'", _errors)
            .Select(c => new StorageController(c.Str("Name"), c.Str("Service")))
            .Where(c => c.Service.Length > 0)
            .ToList();

    private List<PartitionInfo> GetPartitions() =>
        Query(CimV2, "SELECT DiskIndex, Index, StartingOffset, Size FROM Win32_DiskPartition", _errors)
            .Select(p => new PartitionInfo(p.I32("DiskIndex"), p.I32("Index"), p.U64("StartingOffset"), p.U64("Size")))
            .ToList();

    private Dictionary<int, PcieLink> GetPcieLinks()
    {
        var links = new Dictionary<int, PcieLink>();
        foreach (var d in Query(CimV2, "SELECT Index, PNPDeviceID FROM Win32_DiskDrive", _errors))
        {
            var pnp = d.Str("PNPDeviceID");
            if (pnp.Length == 0) continue;
            try
            {
                if (PciLinkReader.ForDisk(pnp) is { } link) links[d.I32("Index")] = link;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _errors.Add($"PCIe → {ex.Message}");
                break;
            }
        }
        return links;
    }

    private static int? GetSystemDisk(IReadOnlyList<VolumeInfo> volumes)
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\'); // "C:"
        return volumes.FirstOrDefault(v => string.Equals(v.DriveLetter, root, StringComparison.OrdinalIgnoreCase))?.DiskNumber;
    }
}
