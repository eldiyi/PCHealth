using System.Globalization;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;

namespace PCHealth.Core.History;

/// <summary>Recta de mínimos cuadrados: y = Intercept + Slope·x.</summary>
public readonly record struct LinearFit(double Slope, double Intercept)
{
    /// <summary>Null si hay menos de dos puntos o todos tienen la misma x.</summary>
    public static LinearFit? Of(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2) return null;
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y);
        double sxx = points.Sum(p => (p.X - mx) * (p.X - mx));
        if (sxx == 0) return null;
        var slope = points.Sum(p => (p.X - mx) * (p.Y - my)) / sxx;
        return new LinearFit(slope, my - slope * mx);
    }
}

/// <summary>
/// Busca tendencias preocupantes en los últimos 30 días del historial: unidades que se van a llenar,
/// contadores SMART que suben, desgaste de SSD, caídas de la puntuación y arranques más lentos.
/// </summary>
public static class TrendAnalyzer
{
    public const int WindowDays = 30;
    public const int RecentDays = 7;

    /// <summary>Mínimo de mediciones y de días cubiertos para fiarse de una recta.</summary>
    public const int MinPoints = 3;
    public const int MinSpanDays = 5;

    /// <summary>Por debajo de este ritmo no se avisa de que una unidad se llena (ruido de temporales).</summary>
    public const double MinGrowthBytesPerDay = 100L * 1024 * 1024;

    public static IReadOnlyList<TrendAlert> Analyze(IReadOnlyList<HistorySnapshot> history, DateOnly today)
    {
        var window = history.Where(s => s.Day > today.AddDays(-WindowDays) && s.Day <= today).OrderBy(s => s.Day).ToList();
        if (window.Count < 2) return [];

        var alerts = new List<TrendAlert>();
        alerts.AddRange(VolumeForecasts(window, today));
        alerts.AddRange(SmartCounters(window, today));
        alerts.AddRange(SsdWear(window, today));
        if (ScoreDrop(window, today) is { } drop) alerts.Add(drop);
        if (SlowerBoot(window) is { } boot) alerts.Add(boot);
        return alerts.OrderByDescending(a => a.Level).ToList();
    }

    /// <summary>«C: se llenará en ~3 meses»: recta del espacio usado de cada unidad.</summary>
    internal static IEnumerable<TrendAlert> VolumeForecasts(IReadOnlyList<HistorySnapshot> window, DateOnly today)
    {
        var drives = window.SelectMany(s => s.Volumes.Select(v => v.Drive)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in drives)
        {
            var points = window
                .SelectMany(s => s.Volumes.Where(v => v.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase)).Select(v => (s.Day, v)))
                .ToList();
            if (!Enough(points.Select(p => p.Day))) continue;
            var latest = points[^1].v;
            var fit = LinearFit.Of(points.Select(p => ((double)p.Day.DayNumber, (double)p.v.UsedBytes)).ToList());
            if (fit is not { Slope: >= MinGrowthBytesPerDay } f) continue;

            var days = latest.FreeBytes / f.Slope;
            if (days > 180) continue;
            var level = days <= 30 ? HealthLevel.Bad : HealthLevel.Caution;
            var when = today.AddDays((int)Math.Ceiling(days));
            yield return new TrendAlert(
                $"volume:{drive}:{when:yyyy-MM}",
                level,
                $"{drive} se llenará en {Duration(days)}",
                $"En los últimos {SpanDays(points.Select(p => p.Day))} días ha crecido unos {ByteSize.Format((ulong)f.Slope)} al día. " +
                $"Quedan {ByteSize.Format(latest.FreeBytes)} libres: a este ritmo se acabarán hacia el {when.ToString("d 'de' MMMM", Es)}. " +
                "Mira en «Espacio en disco» qué carpetas están creciendo.",
                drive);
        }
    }

    /// <summary>«Los sectores reasignados han subido de 0 a 8 esta semana».</summary>
    internal static IEnumerable<TrendAlert> SmartCounters(IReadOnlyList<HistorySnapshot> window, DateOnly today)
    {
        var recent = window.Where(s => s.Day > today.AddDays(-RecentDays)).ToList();
        if (recent.Count == 0) return [];
        // La referencia es la última medición de antes de la semana (o la primera de la semana si no hay).
        var baseline = window.LastOrDefault(s => s.Day <= today.AddDays(-RecentDays)) ?? recent[0];
        var latest = recent[^1];
        if (baseline == latest) return [];

        var alerts = new List<TrendAlert>();
        foreach (var now in latest.Smart.Where(m => SmartMetrics.Counters.ContainsKey(m.Metric)))
        {
            var before = baseline.Smart.FirstOrDefault(m => m.Serial == now.Serial && m.Metric == now.Metric);
            if (before is null || now.Value <= before.Value) continue;
            var (name, level) = SmartMetrics.Counters[now.Metric];
            var span = latest.Day.DayNumber - baseline.Day.DayNumber;
            alerts.Add(new TrendAlert(
                $"smart:{now.Serial}:{now.Metric}:{now.Value:0}",
                level,
                $"{Capitalize(name)} han subido de {before.Value:0} a {now.Value:0} {(span <= RecentDays ? "esta semana" : $"en {span} días")}",
                $"Disco {now.Model}. " + (level == HealthLevel.Bad
                    ? "Un contador que sube indica que el disco se está deteriorando: haz copia de seguridad de lo importante y vigílalo."
                    : "Suele deberse al cable SATA o a la conexión: prueba a cambiar el cable o el puerto."),
                now.Model));
        }
        return alerts;
    }

    /// <summary>Desgaste de un SSD NVMe: cuándo llegará al 100 % de vida usada.</summary>
    internal static IEnumerable<TrendAlert> SsdWear(IReadOnlyList<HistorySnapshot> window, DateOnly today)
    {
        var series = window
            .SelectMany(s => s.Smart.Where(m => m.Metric == SmartMetrics.NvmeUsed).Select(m => (s.Day, m)))
            .GroupBy(p => p.m.Serial);
        foreach (var disk in series)
        {
            var points = disk.ToList();
            if (!Enough(points.Select(p => p.Day))) continue;
            var fit = LinearFit.Of(points.Select(p => ((double)p.Day.DayNumber, p.m.Value)).ToList());
            if (fit is not { Slope: > 0 } f) continue;
            var left = 100 - points[^1].m.Value;
            var days = left / f.Slope;
            if (days > 365) continue;
            yield return new TrendAlert(
                $"wear:{disk.Key}:{today.AddDays((int)days):yyyy-MM}",
                days <= 90 ? HealthLevel.Bad : HealthLevel.Caution,
                $"El SSD {points[^1].m.Model} llegará al final de su vida útil en {Duration(days)}",
                $"Ha usado el {points[^1].m.Value:0} % de las escrituras garantizadas y sube un {f.Slope * 30:0.#} % al mes. " +
                "Al llegar al 100 % suele seguir funcionando, pero conviene tener copia de seguridad y pensar en cambiarlo.",
                points[^1].m.Model);
        }
    }

    /// <summary>La puntuación ha caído 15 puntos o más en la última semana.</summary>
    internal static TrendAlert? ScoreDrop(IReadOnlyList<HistorySnapshot> window, DateOnly today)
    {
        var scored = window.Where(s => s.Score is not null).ToList();
        if (scored.Count < 2) return null;
        var latest = scored[^1];
        var baseline = scored.LastOrDefault(s => s.Day <= today.AddDays(-RecentDays))
                       ?? scored.FirstOrDefault(s => s.Day < latest.Day);
        if (baseline is null || baseline.Score - latest.Score < 15) return null;

        var before = baseline.Findings.Select(f => f.CheckId + "|" + f.Title).ToHashSet();
        var news = latest.Findings.Where(f => !before.Contains(f.CheckId + "|" + f.Title)).OrderByDescending(f => f.Severity).ToList();
        return new TrendAlert(
            $"score:{latest.Day:yyyy-MM-dd}",
            HealthLevel.Caution,
            $"La puntuación ha bajado de {baseline.Score} a {latest.Score} desde el {baseline.Day.ToString("d 'de' MMMM", Es)}",
            news.Count == 0
                ? "No hay hallazgos nuevos: han empeorado los que ya había."
                : "Novedades: " + string.Join(" · ", news.Take(3).Select(f => f.Title)) + (news.Count > 3 ? $" y {news.Count - 3} más." : "."));
    }

    /// <summary>El último arranque ha tardado bastante más que la media del mes.</summary>
    internal static TrendAlert? SlowerBoot(IReadOnlyList<HistorySnapshot> window)
    {
        var boots = window.Where(s => s.BootSeconds is > 0).ToList();
        if (boots.Count < MinPoints) return null;
        var latest = boots[^1].BootSeconds!.Value;
        var average = boots.Take(boots.Count - 1).Average(s => s.BootSeconds!.Value);
        if (latest < average * 1.5 || latest - average < 10) return null;
        return new TrendAlert(
            $"boot:{boots[^1].Day:yyyy-MM-dd}",
            HealthLevel.Caution,
            $"El último arranque tardó {latest:0} s (lo normal en este equipo son {average:0} s)",
            "Si se repite, revisa en el diagnóstico qué programas y servicios retrasan el arranque.");
    }

    /// <summary>
    /// Serie diaria para las gráficas, desde la primera medición de los últimos 30 días hasta hoy.
    /// Los días sin medición repiten el valor anterior, para que el eje X sea el calendario.
    /// </summary>
    public static IReadOnlyList<double> DailySeries(IReadOnlyList<HistorySnapshot> history, DateOnly today, Func<HistorySnapshot, double?> value)
    {
        var byDay = history.Where(s => s.Day > today.AddDays(-WindowDays) && s.Day <= today)
            .Select(s => (s.Day, Value: value(s))).Where(p => p.Value is not null)
            .GroupBy(p => p.Day).ToDictionary(g => g.Key, g => g.Last().Value!.Value);
        if (byDay.Count == 0) return [];
        var result = new List<double>();
        double? last = null;
        for (var d = byDay.Keys.Min(); d <= today; d = d.AddDays(1))
        {
            if (byDay.TryGetValue(d, out var v)) last = v;
            result.Add(last!.Value);
        }
        return result;
    }

    public static IReadOnlyList<double> ScoreSeries(IReadOnlyList<HistorySnapshot> history, DateOnly today) =>
        DailySeries(history, today, s => s.Score);

    public static IReadOnlyList<double> VolumeUsedSeries(IReadOnlyList<HistorySnapshot> history, DateOnly today, string drive) =>
        DailySeries(history, today, s => s.Volumes.FirstOrDefault(v => v.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase))?.UsedPercent);

    private static bool Enough(IEnumerable<DateOnly> days)
    {
        var list = days.Distinct().ToList();
        return list.Count >= MinPoints && SpanDays(list) >= MinSpanDays;
    }

    private static int SpanDays(IEnumerable<DateOnly> days)
    {
        var list = days.ToList();
        return list.Max().DayNumber - list.Min().DayNumber;
    }

    /// <summary>Plazo aproximado en palabras: «~5 días», «~3 semanas», «~2 meses».</summary>
    public static string Duration(double days) => days switch
    {
        < 1.5 => "~1 día",
        < 14 => $"~{days:0} días",
        < 60 => $"~{days / 7:0} semanas",
        < 547 => $"~{days / 30.4:0} meses",
        _ => $"~{days / 365:0.#} años",
    };

    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
