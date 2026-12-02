using PCHealth.Core.Inventory;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.Core.Diagnostics;

/// <summary>
/// Todos los datos del equipo recogidos una sola vez. Lo comparten las comprobaciones
/// y la interfaz, para no repetir consultas WMI ni lecturas SMART.
/// </summary>
public sealed record DiagnosticContext(
    SystemInventory Inventory,
    IReadOnlyDictionary<int, SmartReport> Smart,
    StorageEnvironment Storage,
    bool IsAdmin,
    IReadOnlyList<string> CollectionErrors)
{
    /// <summary>Recoge inventario, SMART y configuración de almacenamiento (tarda 1-3 s: llamar fuera del hilo de la interfaz).</summary>
    public static DiagnosticContext Collect()
    {
        var inventoryCollector = new InventoryCollector();
        var inventory = inventoryCollector.Collect();
        var storageCollector = new StorageCollector();
        var storage = storageCollector.Collect(inventory.Volumes);
        var smart = SmartReader.ReadAll(inventory.Disks).ToDictionary(r => r.DiskNumber);
        return new DiagnosticContext(
            inventory, smart, storage, SmartReader.IsAdministrator(),
            inventoryCollector.Errors.Concat(storageCollector.Errors).ToList());
    }

    public SmartReport? SmartFor(int diskNumber) => Smart.GetValueOrDefault(diskNumber);
}
