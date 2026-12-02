using System.Management;
using PCHealth.Core.Inventory;

namespace PCHealth.Core.SystemHealth;

// ======================================================================== arranque

/// <summary>Un arranque medido por Windows (evento 100).</summary>
/// <param name="MainPathMs">Hasta que aparece el escritorio.</param>
/// <param name="PostBootMs">Desde el escritorio hasta que el equipo deja de estar ocupado.</param>
public sealed record BootRecord(DateTime Time, long BootMs, long MainPathMs, long PostBootMs);

/// <summary>Algo que ha retrasado los arranques (aplicación, controlador o servicio).</summary>
public sealed record BootCulprit(string Kind, string Name, int Count, long DegradationMs);

public sealed record BootPerformance(IReadOnlyList<BootRecord> Boots, IReadOnlyList<BootCulprit> Culprits)
{
    public BootRecord? Latest => Boots.Count > 0 ? Boots[0] : null;
}

/// <summary>
/// Registro Microsoft-Windows-Diagnostics-Performance/Operational: 100 = arranque, 101 = aplicación
/// lenta, 102 = controlador lento, 103 = servicio lento. Leerlo necesita administrador.
/// </summary>
public static class BootAnalysis
{
    public const string LogName = "Microsoft-Windows-Diagnostics-Performance/Operational";

    public static BootPerformance Read(TimeSpan window, CancellationToken ct = default)
        => Analyze(EventLogSource.Read(LogName,
            $"*[System[(EventID=100 or EventID=101 or EventID=102 or EventID=103) and {EventLogSource.Since(window)}]]", 1000, ct));

    public static BootPerformance Analyze(IEnumerable<EventEntry> events)
    {
        var list = events.ToList();
        var boots = list.Where(e => e.Id == 100)
            .Select(e => new BootRecord(e.Time, e.GetLong("BootTime") ?? 0, e.GetLong("MainPathBootTime") ?? 0, e.GetLong("BootPostBootTime") ?? 0))
            .Where(b => b.BootMs > 0)
            .OrderByDescending(b => b.Time)
            .ToList();

        var culprits = list.Where(e => e.Id is 101 or 102 or 103)
            .Select(e => (Kind: e.Id switch { 101 => "Aplicación", 102 => "Controlador", _ => "Servicio" },
                          Name: FirstNonEmpty(e.Get("FriendlyName"), e.Get("Name"), "desconocido"),
                          Ms: e.GetLong("DegradationTime") ?? 0))
            .GroupBy(x => (x.Kind, x.Name.ToUpperInvariant()))
            .Select(g => new BootCulprit(g.Key.Kind, g.First().Name, g.Count(), g.Sum(x => x.Ms)))
            .OrderByDescending(c => c.DegradationMs)
            .ToList();

        return new BootPerformance(boots, culprits);
    }

    private static string FirstNonEmpty(params string?[] values) => values.First(v => !string.IsNullOrWhiteSpace(v))!;
}

// ======================================================================== fiabilidad

/// <summary>Cierres inesperados y bloqueos de una aplicación.</summary>
public sealed record AppCrashCount(string App, int Crashes, int Hangs, DateTime Last)
{
    public int Total => Crashes + Hangs;
}

/// <summary>Historial de fiabilidad de Windows (Win32_ReliabilityRecords).</summary>
public static class ReliabilityAnalysis
{
    public const int AppCrashEvent = 1000, AppHangEvent = 1002;

    public static IReadOnlyList<AppCrashCount> Read(TimeSpan window, ICollection<string>? errors = null)
    {
        var since = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now - window);
        var rows = WmiHelper.Query(WmiHelper.CimV2,
            $"SELECT ProductName, EventIdentifier, TimeGenerated FROM Win32_ReliabilityRecords " +
            $"WHERE TimeGenerated > '{since}' AND (EventIdentifier = {AppCrashEvent} OR EventIdentifier = {AppHangEvent})", errors);
        return Analyze(rows.Select(r => (r.Str("ProductName"), r.I32("EventIdentifier"), r.Date("TimeGenerated") ?? DateTime.MinValue)));
    }

    public static IReadOnlyList<AppCrashCount> Analyze(IEnumerable<(string Product, int EventId, DateTime Time)> records)
        => records
            .Where(r => !string.IsNullOrWhiteSpace(r.Product))
            .GroupBy(r => r.Product.ToLowerInvariant())
            .Select(g => new AppCrashCount(g.First().Product,
                g.Count(r => r.EventId == AppCrashEvent), g.Count(r => r.EventId == AppHangEvent), g.Max(r => r.Time)))
            .OrderByDescending(a => a.Total)
            .ToList();
}

// ======================================================================== batería

/// <summary>Estado de una batería de portátil.</summary>
public sealed record BatteryHealth(string Name, long DesignedCapacityMWh, long FullChargeCapacityMWh, int? CycleCount)
{
    /// <summary>Capacidad perdida respecto a la de fábrica, en %.</summary>
    public double WearPercent => DesignedCapacityMWh <= 0
        ? 0
        : Math.Clamp(100.0 * (1 - (double)FullChargeCapacityMWh / DesignedCapacityMWh), 0, 100);
}

/// <summary>Lee las baterías de root\WMI (en un equipo de sobremesa no hay ninguna).</summary>
public static class BatteryReader
{
    private const string WmiScope = @"root\WMI";

    public static IReadOnlyList<BatteryHealth> Read(ICollection<string>? errors = null)
    {
        // En sobremesa estas clases no tienen instancias; si no existen, la consulta devuelve vacío.
        var stat = WmiHelper.Query(WmiScope, "SELECT InstanceName, DesignedCapacity, DeviceName FROM BatteryStaticData");
        if (stat.Count == 0) return [];
        var full = WmiHelper.Query(WmiScope, "SELECT InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity", errors)
            .ToDictionary(o => o.Str("InstanceName"), o => (long)o.U64("FullChargedCapacity"));
        var cycles = WmiHelper.Query(WmiScope, "SELECT InstanceName, CycleCount FROM BatteryCycleCount")
            .ToDictionary(o => o.Str("InstanceName"), o => o.I32("CycleCount"));

        return stat.Select(s =>
            {
                var id = s.Str("InstanceName");
                return new BatteryHealth(
                    s.Str("DeviceName") is { Length: > 0 } n ? n : "Batería",
                    (long)s.U64("DesignedCapacity"),
                    full.GetValueOrDefault(id),
                    cycles.TryGetValue(id, out var c) && c > 0 ? c : null);
            })
            .Where(b => b.DesignedCapacityMWh > 0 && b.FullChargeCapacityMWh > 0)
            .ToList();
    }
}
