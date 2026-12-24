using System.Globalization;
using PCHealth.Core.History;
using PCHealth.Core.Models;

namespace PCHealth.Core.Smart;

/// <summary>Vida restante de un disco contada en tiempo, en lenguaje sencillo.</summary>
/// <param name="Years">Años que le quedan según el ritmo de uso; null si no se puede calcular.</param>
/// <param name="Text">Frase corta para la tarjeta: «A tu ritmo, le quedan unos 9 años».</param>
/// <param name="Detail">De dónde sale la cifra, para la ayuda emergente.</param>
public sealed record LifeEstimate(double? Years, string Text, string Detail)
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Por encima de esto ya no tiene sentido dar una cifra: el disco se quedará viejo antes.</summary>
    public const double MaxYears = 20;

    /// <summary>Horas al día que se suponen si el historial aún no permite calcularlas.</summary>
    public const double DefaultHoursPerDay = 8;

    /// <summary>El disco da el desgaste en números enteros: con menos de esto la cuenta sale muy imprecisa.</summary>
    public const int MinUsedForEstimate = 3;

    /// <summary>A partir de aquí los discos mecánicos fallan bastante más a menudo.</summary>
    public const double HddRiskYears = 5;

    /// <summary>
    /// Calcula la vida restante.
    /// </summary>
    /// <param name="isSsd">Los SSD se gastan al escribir; los discos mecánicos, con los años.</param>
    /// <param name="healthPercent">Vida restante que da el propio SSD (100 = nuevo).</param>
    /// <param name="powerOnHours">Horas encendido según SMART.</param>
    /// <param name="hoursPerDay">Horas encendido al día calculadas con el historial, si las hay.</param>
    /// <param name="usedPerDay">Puntos de vida que gasta al día según el historial (pendiente), si se conoce.</param>
    public static LifeEstimate? For(bool isSsd, int? healthPercent, ulong? powerOnHours, double? hoursPerDay = null, double? usedPerDay = null)
    {
        if (!isSsd) return ForHdd(powerOnHours);
        if (healthPercent is not { } health || health is < 0 or > 100) return null;

        var used = 100 - health;
        if (health == 0)
            return new(0, "Ha llegado al final de su vida útil",
                "El propio SSD dice que ha gastado todas las escrituras garantizadas. Suele seguir funcionando un tiempo, " +
                "pero conviene tener copia de seguridad y pensar en cambiarlo.");

        var perDay = hoursPerDay is > 0 and <= 24 ? hoursPerDay.Value : DefaultHoursPerDay;
        var measuredHours = hoursPerDay is > 0 and <= 24;

        // Ritmo de desgaste: el medido día a día en el historial o, si no, la media desde que se estrenó.
        double? years = null;
        string how;
        if (usedPerDay is > 0)
        {
            years = health / usedPerDay.Value / 365;
            how = $"Según las mediciones de las últimas semanas gasta un {(usedPerDay.Value * 30).ToString("0.#", Es)} % de vida al mes.";
        }
        else if (used >= MinUsedForEstimate && powerOnHours is > 0 and var hours)
        {
            var hoursLeft = (double)hours * health / used;
            years = hoursLeft / perDay / 365;
            how = $"Ha gastado el {used} % de su vida en {hours.ToString("N0", Es)} horas encendido" +
                  (measuredHours ? $" y lo usas unas {perDay:0} horas al día." : $"; se calcula con unas {DefaultHoursPerDay:0} horas de uso al día.");
        }
        else
        {
            return new(null, "Casi sin desgaste: le quedan muchos años",
                used == 0
                    ? "Todavía no ha gastado ni el 1 % de las escrituras que garantiza el fabricante."
                    : $"Solo ha gastado el {used} % de las escrituras que garantiza el fabricante; con tan poco aún no se puede calcular bien cuánto le queda.");
        }

        var note = " Es una estimación: si cambias tu forma de usarlo (por ejemplo, editas vídeo o descargas mucho), cambiará.";
        if (years >= MaxYears)
            return new(years, $"A tu ritmo, le quedan más de {MaxYears:0} años", how + note);
        return new(years, $"A tu ritmo, le quedan {Duration(years.Value)}", how + note);
    }

    private static LifeEstimate? ForHdd(ulong? powerOnHours)
    {
        if (powerOnHours is not { } hours || hours == 0) return null;
        var years = hours / 24.0 / 365;
        var detail = "Los discos mecánicos no se gastan por escribir, pero sus piezas envejecen: a partir de unos " +
                     $"{HddRiskYears:0} años encendidos fallan bastante más a menudo. Ten copia de seguridad de lo importante.";
        var age = years < 1 ? $"{hours.ToString("N0", Es)} horas" : $"{years.ToString("0.#", Es)} años";
        return years >= HddRiskYears
            ? new(0, $"Lleva {age} encendido: es un disco veterano", detail)
            : new(null, $"Lleva {age} encendido", detail);
    }

    /// <summary>
    /// Horas al día y gasto diario del disco a partir del historial (necesita al menos 14 días entre la primera y la
    /// última medición para no dejarse engañar por un día suelto).
    /// </summary>
    public static (double? HoursPerDay, double? UsedPerDay) Rates(IReadOnlyList<HistorySnapshot> history, string serial)
    {
        double? Slope(string metric)
        {
            var points = history
                .SelectMany(s => s.Smart.Where(m => m.Metric == metric && m.Serial == serial).Select(m => (s.Day, m.Value)))
                .OrderBy(p => p.Day).ToList();
            if (points.Count < 2) return null;
            var span = points[^1].Day.DayNumber - points[0].Day.DayNumber;
            if (span < MinDays) return null;
            var fit = LinearFit.Of(points.Select(p => ((double)p.Day.DayNumber, p.Value)).ToList());
            return fit?.Slope;
        }

        var hours = Slope(SmartMetrics.PowerOnHours);
        var used = Slope(SmartMetrics.NvmeUsed);
        return (hours is > 0 and <= 24 ? hours : null, used is > 0 ? used : null);
    }

    public const int MinDays = 14;

    private static string Duration(double years)
    {
        if (years < 1)
        {
            var months = Math.Max(1, (int)Math.Round(years * 12));
            return months == 1 ? "un mes" : $"unos {months} meses";
        }
        var y = (int)Math.Round(years);
        return y == 1 ? "un año" : $"unos {y} años";
    }
}
