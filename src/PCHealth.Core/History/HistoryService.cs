using Microsoft.Data.Sqlite;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;

namespace PCHealth.Core.History;

/// <summary>Lo que devuelve guardar el análisis de hoy: historial, tendencias y avisos aún no notificados.</summary>
public sealed record HistoryResult(
    DateOnly Today,
    IReadOnlyList<HistorySnapshot> History,
    IReadOnlyList<TrendAlert> Alerts,
    IReadOnlyList<TrendAlert> NewAlerts,
    string? Error = null)
{
    public static HistoryResult Failed(DateOnly today, string error) => new(today, [], [], [], error);

    /// <summary>Días distintos con medición en la ventana de tendencias.</summary>
    public int Days => History.Count;
}

/// <summary>Guarda la medición del día y calcula las tendencias de los últimos 30 días.</summary>
public static class HistoryService
{
    /// <param name="markNotified">Si es false, los avisos nuevos no se dan por notificados (p. ej. sin bandeja del sistema).</param>
    public static HistoryResult RecordAndAnalyze(DiagnosticContext ctx, DiagnosticReport report, string? path = null,
        bool markNotified = true, DateTime? now = null)
    {
        var snapshot = HistoryRecorder.Capture(ctx, report, now);
        var today = snapshot.Day;
        try
        {
            using var store = new HistoryStore(path);
            store.Save(snapshot);
            return Analyze(store, today, markNotified);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return HistoryResult.Failed(today, $"No se pudo guardar el historial: {ex.Message}");
        }
    }

    /// <summary>Solo lee (para la CLI <c>pchealth historial</c>).</summary>
    public static HistoryResult Load(string? path = null, DateOnly? today = null)
    {
        var day = today ?? DateOnly.FromDateTime(DateTime.Now);
        try
        {
            using var store = new HistoryStore(path);
            return Analyze(store, day, markNotified: false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return HistoryResult.Failed(day, $"No se pudo leer el historial: {ex.Message}");
        }
    }

    private static HistoryResult Analyze(HistoryStore store, DateOnly today, bool markNotified)
    {
        var from = today.AddDays(-TrendAnalyzer.WindowDays + 1);
        var history = HistoryMerge.Merge(store.Load(from), LoadShared(store.FilePath, from));
        var alerts = TrendAnalyzer.Analyze(history, today);
        var fresh = markNotified
            ? alerts.Where(a => a.Level >= HealthLevel.Caution && store.MarkNotified(a.Key, today)).ToList()
            : [];
        return new HistoryResult(today, history, alerts, fresh);
    }

    /// <summary>Las mediciones del servicio en segundo plano, si está instalado y se pueden leer.</summary>
    public static IReadOnlyList<HistorySnapshot> LoadShared(string userPath, DateOnly from)
    {
        var shared = HistoryStore.SharedPath;
        if (!File.Exists(shared) || Path.GetFullPath(shared).Equals(Path.GetFullPath(userPath), StringComparison.OrdinalIgnoreCase))
            return [];
        try
        {
            using var store = new HistoryStore(shared, HistoryAccess.ReadOnly);
            return store.Load(from);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return []; // p. ej. el servicio está escribiendo justo ahora: se verá la próxima vez
        }
    }
}
