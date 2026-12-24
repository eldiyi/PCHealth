using PCHealth.Core.Diagnostics;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.Core.Reporting;

/// <summary>Una tarjeta del panel general: un aspecto del equipo en una cifra y una línea.</summary>
public sealed record StatusCard(string Key, string Title, string Value, string Detail, HealthLevel Level);

/// <summary>Panel general: tarjetas de estado y las pocas cosas que más merece la pena hacer.</summary>
public sealed record Overview(IReadOnlyList<StatusCard> Cards, IReadOnlyList<Finding> TopActions)
{
    public const int ActionCount = 3;

    public static Overview Build(DiagnosticContext ctx, DiagnosticReport report, string? systemDrive = null)
    {
        systemDrive ??= Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
        var inv = ctx.Inventory;
        return new Overview(
        [
            DisksCard(inv, ctx),
            TemperatureCard(inv, ctx),
            MemoryCard(inv.Memory, report),
            SpaceCard(inv.Volumes, systemDrive),
            StartupCard(report),
        ], TopActionsOf(report.Findings));
    }

    /// <summary>
    /// El estado del equipo en una o dos frases, para quien no quiere leer más: lo urgente si lo hay,
    /// qué está bien o qué conviene mirar, y cuántas cosas lo mejorarían.
    /// </summary>
    public static string Headline(Overview overview, IEnumerable<Finding> findings)
    {
        var parts = new List<string>();
        var critical = findings.Where(f => f.Severity == Severity.Critical).ToList();
        var good = overview.Cards.Where(c => c.Level == HealthLevel.Good).Select(c => c.Title.ToLowerInvariant()).ToList();
        var watch = overview.Cards.Where(c => c.Level is HealthLevel.Bad or HealthLevel.Caution)
            .OrderByDescending(c => c.Level).Select(c => c.Title.ToLowerInvariant()).ToList();

        if (critical.Count == 1)
            parts.Add($"Hay algo urgente: «{critical[0].Title}».");
        else if (critical.Count > 1)
            parts.Add($"Hay {critical.Count} cosas urgentes; la primera: «{critical[0].Title}».");
        if (watch.Count > 0)
            parts.Add($"Conviene mirar {Join(watch)}" + (good.Count > 0 ? "; lo demás está bien." : "."));
        else if (critical.Count == 0 && good.Count > 0)
            parts.Add(good.Count == overview.Cards.Count
                ? $"Tu equipo está bien en lo importante: {Join(good)} sin problemas."
                : $"No se ve nada preocupante: {Join(good)} sin problemas.");

        var more = overview.TopActions.Count(f => f.Severity < Severity.Critical);
        if (critical.Count == 0)
            parts.Add(more switch
            {
                0 => "No hace falta hacer nada.",
                1 => "Abajo tienes una cosa que lo mejoraría.",
                _ => $"Abajo tienes las {more} cosas que más lo mejorarían.",
            });
        return string.Join(" ", parts);
    }

    private static string Join(IReadOnlyList<string> items) =>
        items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " y " + items[^1];

    /// <summary>
    /// Lo más importante primero: por gravedad y, a igual gravedad, por lo que se gana
    /// (segundos de arranque, memoria, disco). La información pura no es una «cosa que hacer».
    /// </summary>
    public static IReadOnlyList<Finding> TopActionsOf(IEnumerable<Finding> findings, int count = ActionCount) =>
        findings.Where(f => f.Severity > Severity.Info && !string.IsNullOrWhiteSpace(f.HowToFix))
            .OrderByDescending(f => f.Severity)
            .ThenByDescending(Gain)
            .Take(count)
            .ToList();

    /// <summary>Una medida común aproximada: 1 s de arranque ≈ 500 MB de RAM ≈ 5 GB de disco.</summary>
    private static double Gain(Finding f) => f.Impact is not { } i ? 0 :
        (i.BootTime?.TotalSeconds ?? 0) * 10 + (i.RamBytes ?? 0) / 50e6 + (i.DiskBytes ?? 0) / 500e6;

    private static StatusCard DisksCard(SystemInventory inv, DiagnosticContext ctx)
    {
        if (inv.Disks.Count == 0) return new("disks", "Discos", "—", "No se encontraron discos", HealthLevel.Unknown);
        var levels = inv.Disks.Select(d => (Disk: d, Level: LevelOf(d, ctx.SmartFor(d.DiskNumber)))).ToList();
        var known = levels.Where(l => l.Level != HealthLevel.Unknown).ToList();
        if (known.Count == 0)
            return new("disks", "Discos", "Sin datos", $"{Plural(inv.Disks.Count, "disco", "discos")} · SMART no disponible", HealthLevel.Unknown);
        var worst = known.MaxBy(l => l.Level);
        var detail = worst.Level == HealthLevel.Good
            ? $"{Plural(inv.Disks.Count, "disco", "discos")} en buen estado"
            : $"{worst.Disk.Model}" + (ctx.SmartFor(worst.Disk.DiskNumber)?.Health.HealthPercent is { } p ? $" · {p} % de vida" : "");
        return new("disks", "Discos", LevelText(worst.Level), detail, worst.Level);
    }

    private static HealthLevel LevelOf(PhysicalDiskInfo d, SmartReport? smart) =>
        smart is { IsAvailable: true } ? smart.Health.Level : d.Health switch
        {
            WindowsHealthStatus.Healthy => HealthLevel.Good,
            WindowsHealthStatus.Warning => HealthLevel.Caution,
            WindowsHealthStatus.Unhealthy => HealthLevel.Bad,
            _ => HealthLevel.Unknown,
        };

    private static StatusCard TemperatureCard(SystemInventory inv, DiagnosticContext ctx)
    {
        var temps = inv.Disks
            .Select(d => (Disk: d, Temp: ctx.SmartFor(d.DiskNumber)?.TemperatureCelsius))
            .Where(x => x.Temp is not null)
            .Select(x => (x.Disk, Temp: x.Temp!.Value, Level: TemperatureThresholds.For(x.Disk.MediaType, x.Disk.BusType).Classify(x.Temp)))
            .ToList();
        if (temps.Count == 0)
            return new("temperature", "Temperatura", "— °C", "Sin lectura de temperatura (prueba como administrador)", HealthLevel.Unknown);
        var hottest = temps.OrderByDescending(t => t.Level).ThenByDescending(t => t.Temp).First();
        var detail = hottest.Level switch
        {
            HealthLevel.Bad => $"{hottest.Disk.Model} está demasiado caliente",
            HealthLevel.Caution => $"{hottest.Disk.Model} está templado",
            _ => temps.Count == 1 ? hottest.Disk.Model : $"El disco más caliente: {hottest.Disk.Model}",
        };
        return new("temperature", "Temperatura", $"{hottest.Temp} °C", detail, hottest.Level);
    }

    private static StatusCard MemoryCard(MemoryInfo? m, DiagnosticReport report)
    {
        if (m is null || m.TotalBytes == 0) return new("memory", "Memoria", "—", "Sin datos de memoria", HealthLevel.Unknown);
        var worst = WorstIn(report, DiagnosticCategory.Memoria);
        var level = m.UsedPercent >= 90 || worst >= Severity.Critical ? HealthLevel.Bad
            : m.UsedPercent >= 80 || worst >= Severity.Warning ? HealthLevel.Caution
            : HealthLevel.Good;
        var issue = report.Findings.Where(f => CategoryOf(report, f) == DiagnosticCategory.Memoria && f.Severity >= Severity.Warning)
            .OrderByDescending(f => f.Severity).FirstOrDefault();
        var detail = issue?.Title ?? $"{ByteSize.Format(m.UsedBytes)} de {ByteSize.Format(m.TotalBytes)} en uso";
        return new("memory", "Memoria", $"{m.UsedPercent:F0} % en uso", detail, level);
    }

    private static StatusCard SpaceCard(IReadOnlyList<VolumeInfo> volumes, string systemDrive)
    {
        var sys = volumes.FirstOrDefault(v => v.DriveLetter.TrimEnd('\\').Equals(systemDrive, StringComparison.OrdinalIgnoreCase))
                  ?? volumes.FirstOrDefault();
        if (sys is null) return new("space", "Espacio", "—", "Sin datos de unidades", HealthLevel.Unknown);
        var level = sys.UsedPercent >= 90 ? HealthLevel.Bad : sys.UsedPercent >= 80 ? HealthLevel.Caution : HealthLevel.Good;
        var others = volumes.Count(v => v != sys && v.UsedPercent >= 90);
        var detail = $"{sys.DriveLetter.TrimEnd('\\')} {sys.UsedPercent:F0} % lleno de {ByteSize.Format(sys.TotalBytes)}" +
                     (others > 0 ? $" · {Plural(others, "otra unidad casi llena", "otras unidades casi llenas")}" : "");
        return new("space", "Espacio", $"{ByteSize.Format(sys.FreeBytes)} libres", detail, level);
    }

    private static StatusCard StartupCard(DiagnosticReport report)
    {
        var findings = report.Outcomes.Where(o => o.Category == DiagnosticCategory.Arranque)
            .SelectMany(o => o.Findings).Where(f => f.Severity > Severity.Info)
            .OrderByDescending(f => f.Severity).ToList();
        var ran = report.Outcomes.Any(o => o.Category == DiagnosticCategory.Arranque && o.Status is CheckStatus.Passed or CheckStatus.HasFindings);
        if (findings.Count == 0)
            return new("startup", "Arranque", ran ? "Correcto" : "—", ran ? "Nada que frene el arranque" : "No se pudo comprobar",
                ran ? HealthLevel.Good : HealthLevel.Unknown);
        var level = findings[0].Severity >= Severity.Warning ? HealthLevel.Caution : HealthLevel.Good;
        if (findings[0].Severity == Severity.Critical) level = HealthLevel.Bad;
        return new("startup", "Arranque", Plural(findings.Count, "cosa por revisar", "cosas por revisar"), findings[0].Title, level);
    }

    private static Severity? WorstIn(DiagnosticReport report, DiagnosticCategory category) =>
        report.Outcomes.Where(o => o.Category == category).SelectMany(o => o.Findings).Select(f => (Severity?)f.Severity).Max();

    private static DiagnosticCategory? CategoryOf(DiagnosticReport report, Finding f) =>
        report.Outcomes.FirstOrDefault(o => o.Findings.Contains(f))?.Category;

    public static string LevelText(HealthLevel level) => level switch
    {
        HealthLevel.Good => "Bien",
        HealthLevel.Caution => "Precaución",
        HealthLevel.Bad => "Mal",
        _ => "Desconocido",
    };

    private static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
