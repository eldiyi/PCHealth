using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Core.History;

/// <summary>Convierte un análisis (datos del equipo + diagnóstico) en la medición del día.</summary>
public static class HistoryRecorder
{
    /// <summary>Cómo se identifica un disco en el historial. Sin número de serie no se puede seguir de un día a otro.</summary>
    public static string SerialKey(PhysicalDiskInfo disk) =>
        string.IsNullOrWhiteSpace(disk.SerialNumber) ? $"{disk.Model}#{disk.DiskNumber}" : disk.SerialNumber.Trim();

    public static HistorySnapshot Capture(DiagnosticContext ctx, DiagnosticReport report, DateTime? now = null)
    {
        var findings = report.Findings
            .Where(f => f.Severity >= Severity.Suggestion)
            .Select(f => new FindingSample(f.CheckId, f.Severity, f.Title))
            .ToList();
        return Hardware(ctx, now ?? DateTime.Now, LastBootSeconds(ctx)) with { Score = report.Score.Value, Findings = findings };
    }

    /// <summary>
    /// Solo lo que no depende del usuario (volúmenes, SMART y arranque): la medición del servicio,
    /// que corre como sistema y no puede valorar cosas como las apps instaladas de cada usuario.
    /// </summary>
    public static HistorySnapshot Hardware(DiagnosticContext ctx, DateTime at, double? bootSeconds)
    {
        var volumes = ctx.Inventory.Volumes
            .Where(v => !string.IsNullOrEmpty(v.DriveLetter) && v.TotalBytes > 0)
            .Select(v => new VolumeSample(v.DriveLetter, v.Label, v.TotalBytes, v.FreeBytes))
            .ToList();

        var smart = new List<SmartSample>();
        foreach (var disk in ctx.Inventory.Disks)
        {
            if (ctx.SmartFor(disk.DiskNumber) is not { IsAvailable: true } r) continue;
            var serial = SerialKey(disk);
            smart.AddRange(Metrics(r).Select(m => new SmartSample(serial, disk.Model, m.Metric, m.Value)));
        }

        return new HistorySnapshot(DateOnly.FromDateTime(at), at, null, bootSeconds, volumes, smart, []);
    }

    internal static IEnumerable<(string Metric, double Value)> Metrics(SmartReport r)
    {
        if (r.TemperatureCelsius is { } t) yield return (SmartMetrics.Temperature, t);
        if (r.PowerOnHours is { } h) yield return (SmartMetrics.PowerOnHours, h);
        foreach (var a in r.AtaAttributes.Where(a => SmartMetrics.AtaIds.Contains(a.Id)))
            yield return (SmartMetrics.Ata(a.Id), a.Raw & 0xFFFF_FFFF); // los fabricantes usan los bytes altos para otras cosas
        if (r.Nvme is { } n)
        {
            yield return (SmartMetrics.NvmeUsed, n.PercentageUsed);
            yield return (SmartMetrics.NvmeSpare, n.AvailableSparePercent);
            yield return (SmartMetrics.NvmeMediaErrors, n.MediaErrors);
        }
    }

    /// <summary>El último arranque, si se puede leer (el registro de rendimiento necesita administrador).</summary>
    private static double? LastBootSeconds(DiagnosticContext ctx)
    {
        if (!ctx.HasElevatedData) return null;
        try
        {
            var boots = ctx.IsAdmin ? BootAnalysis.Read(TimeSpan.FromDays(3)) : Service.ServiceClient.Default.TryGetBoot();
            return boots?.Latest is { } boot ? boot.MainPathMs / 1000.0 : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Diagnostics.Eventing.Reader.EventLogException or InvalidOperationException)
        {
            return null;
        }
    }
}
