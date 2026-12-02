using PCHealth.Core.History;
using PCHealth.Core.Inventory;
using PCHealth.Core.Models;
using PCHealth.Core.Service;
using PCHealth.Core.Smart;
using PCHealth.Core.SystemHealth;
using PCHealth.Core.Diagnostics.Checks;

namespace PCHealth.Service;

/// <summary>
/// Responde a las órdenes de la tubería. Guarda las lecturas un rato para que varias
/// ventanas o comandos seguidos no repitan el trabajo.
/// </summary>
public sealed class RequestHandler(ServiceState state, ILogger<RequestHandler> log)
{
    private static readonly TimeSpan SmartCache = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DisksCache = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan BootCache = TimeSpan.FromMinutes(10);

    private static readonly Cached<IReadOnlyList<PhysicalDiskInfo>> Disks = new(DisksCache, () => new InventoryCollector().Collect().Disks);
    private static readonly Cached<ServiceSmart> SmartReports = new(SmartCache, () => new ServiceSmart(SmartReader.ReadAll(Disks.Get())));
    private static readonly Cached<ServiceBoot> Boots = new(BootCache, () => new ServiceBoot(BootAnalysis.Read(BootPerformanceCheck.Window)));

    public object? Handle(string command, CancellationToken ct)
    {
        log.LogDebug("Petición {Command}", command);
        return command switch
        {
            ServiceProtocol.Status => new ServiceStatus(ServiceProtocol.Version,
                typeof(RequestHandler).Assembly.GetName().Version?.ToString() ?? "?",
                state.StartedAt, SmartReader.IsAdministrator(), state.LastMeasurement, HistoryStore.SharedPath),
            ServiceProtocol.Smart => SmartReports.Get(),
            ServiceProtocol.Boot => Boots.Get(),
            _ => throw new InvalidOperationException($"Orden desconocida: {command}"),
        };
    }

    /// <summary>Un valor que se recalcula cuando caduca; las peticiones simultáneas esperan a la misma lectura.</summary>
    private sealed class Cached<T>(TimeSpan ttl, Func<T> read)
    {
        private readonly object _gate = new();
        private T? _value;
        private DateTime _at;

        public T Get()
        {
            lock (_gate)
            {
                if (_value is null || DateTime.UtcNow - _at > ttl)
                {
                    _value = read();
                    _at = DateTime.UtcNow;
                }
                return _value;
            }
        }
    }
}
