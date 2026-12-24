using PCHealth.Core.Apps;
using PCHealth.Core.Inventory;
using PCHealth.Core.Models;
using PCHealth.Core.Service;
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
    /// <summary>
    /// Recoge inventario, SMART y configuración de almacenamiento (tarda 1-3 s: llamar fuera del hilo de la interfaz).
    /// Sin permisos de administrador, pide al servicio en segundo plano (si está instalado) el SMART que no se pueda leer.
    /// </summary>
    /// <param name="useService">False en el propio servicio, que no debe preguntarse a sí mismo.</param>
    /// <param name="reuseChromiumInstalls">Ver <see cref="Apps.ChromiumScanner.Scan"/>: al abrir la app no hace falta volver a recorrer el disco.</param>
    public static DiagnosticContext Collect(bool useService = true, TimeSpan? reuseChromiumInstalls = null)
    {
        var inventoryCollector = new InventoryCollector();
        var inventory = inventoryCollector.Collect();
        var storageCollector = new StorageCollector();
        var storage = storageCollector.Collect(inventory.Volumes);
        var smart = SmartReader.ReadAll(inventory.Disks).ToDictionary(r => r.DiskNumber);
        var isAdmin = SmartReader.IsAdministrator();

        var errors = inventoryCollector.Errors.Concat(storageCollector.Errors).ToList();
        var serviceConnected = false;
        if (!isAdmin && useService && ServiceClient.Default.TryGetSmart() is { } fromService)
        {
            serviceConnected = true;
            MergeSmart(smart, fromService);
        }
        return new DiagnosticContext(inventory, smart, storage, isAdmin, errors)
        {
            ServiceConnected = serviceConnected,
            ChromiumScanner = () => Apps.ChromiumScanner.Scan(reuseInstallsFor: reuseChromiumInstalls),
        };
    }

    /// <summary>Completa con lo que ha leído el servicio los discos que no se han podido leer aquí.</summary>
    internal static void MergeSmart(Dictionary<int, SmartReport> local, IEnumerable<SmartReport> fromService)
    {
        foreach (var r in fromService.Where(r => r.IsAvailable))
            if (local.GetValueOrDefault(r.DiskNumber) is not { IsAvailable: true })
                local[r.DiskNumber] = r;
    }

    /// <summary>El servicio en segundo plano ha respondido: hay SMART completo y registro de arranques sin ser administrador.</summary>
    public bool ServiceConnected { get; init; }

    /// <summary>Hay acceso a lo que normalmente solo lee un administrador (directamente o a través del servicio).</summary>
    public bool HasElevatedData => IsAdmin || ServiceConnected;

    public SmartReport? SmartFor(int diskNumber) => Smart.GetValueOrDefault(diskNumber);

    /// <summary>Cómo se analizan las apps con Chromium (se puede sustituir en las pruebas).</summary>
    public Func<ChromiumScan> ChromiumScanner { get; init; } = () => Apps.ChromiumScanner.Scan();

    private readonly object _chromiumGate = new();
    private Task<ChromiumScan>? _chromium;

    /// <summary>
    /// El análisis de apps con Chromium recorre el disco, así que no va en <see cref="Collect"/>:
    /// se lanza la primera vez que alguien lo pide y la comprobación y la interfaz comparten el resultado.
    /// </summary>
    public Task<ChromiumScan> GetChromiumScanAsync()
    {
        lock (_chromiumGate)
            // Recorre Archivos de programa y AppData: con prioridad baja, para no ralentizar el arranque del equipo.
            return _chromium ??= Task.Run(() => Performance.LowPriority.Run(ChromiumScanner));
    }
}
