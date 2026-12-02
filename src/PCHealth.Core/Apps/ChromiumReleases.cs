using System.Text.RegularExpressions;

namespace PCHealth.Core.Apps;

/// <summary>
/// Fechas aproximadas de las versiones estables de Chromium y equivalencias de los
/// envoltorios (Electron, Qt WebEngine). Sirve para decir "este motor es de hace N meses"
/// sin consultar internet.
/// </summary>
/// <summary>Textos de antigüedad del motor.</summary>
public static class ChromiumAge
{
    /// <summary>Menos de esto se considera al día (Chromium saca versión cada ~4 semanas).</summary>
    public const int UpToDateDays = 45;
    public const int OldDays = 180;
    public const int VeryOldDays = 365;

    /// <summary>"al día", "de hace 4 meses", "de hace 2,1 años".</summary>
    public static string Describe(int days)
    {
        if (days < UpToDateDays) return "al día";
        if (days < VeryOldDays) return $"de hace {Math.Max(2, (int)Math.Round(days / 30.44))} meses";
        var years = days / 365.25;
        return years < 1.05 ? "de hace 1 año" : $"de hace {years:0.#} años";
    }
}

public static partial class ChromiumReleases
{
    /// <summary>Puntos de referencia (versión principal, fecha de la versión estable). Entre ellos se interpola.</summary>
    private static readonly (int Major, DateOnly Date)[] Anchors =
    [
        (60, new(2017, 7, 25)),
        (70, new(2018, 10, 16)),
        (80, new(2020, 2, 4)),
        (90, new(2021, 4, 13)),
        (100, new(2022, 3, 29)),
        (110, new(2023, 2, 7)),
        (120, new(2023, 12, 5)),
        (130, new(2024, 10, 15)),
        (135, new(2025, 4, 1)),
        (140, new(2025, 9, 2)),
        (144, new(2026, 1, 13)),
    ];

    private const int DaysPerVersionBefore = 42;  // antes de M60 el ciclo era de ~6 semanas
    private const int DaysPerVersionAfter = 28;   // ciclo de 4 semanas

    /// <summary>
    /// Estima la fecha de salida de una versión de Chromium.
    /// </summary>
    /// <param name="current">
    /// La versión más reciente que hay en el equipo (Edge o WebView2, que se actualizan solos) y la fecha
    /// de hoy. Si es posterior a la tabla, sirve de último punto de referencia: así las estimaciones
    /// no se desvían aunque la tabla se quede antigua.
    /// </param>
    public static DateOnly EstimateRelease(int major, (int Major, DateOnly Date)? current = null)
    {
        var anchors = Anchors.ToList();
        if (current is { } c && c.Major > anchors[^1].Major && c.Date > anchors[^1].Date)
            anchors.Add(c);

        if (major <= anchors[0].Major)
            return anchors[0].Date.AddDays((major - anchors[0].Major) * DaysPerVersionBefore);
        if (major >= anchors[^1].Major)
            return anchors[^1].Date.AddDays((major - anchors[^1].Major) * DaysPerVersionAfter);

        for (var i = 1; i < anchors.Count; i++)
        {
            var (hiMajor, hiDate) = anchors[i];
            if (major > hiMajor) continue;
            var (loMajor, loDate) = anchors[i - 1];
            var fraction = (double)(major - loMajor) / (hiMajor - loMajor);
            return loDate.AddDays((int)Math.Round((hiDate.DayNumber - loDate.DayNumber) * fraction));
        }
        return anchors[^1].Date;
    }

    /// <summary>Electron N lleva Chromium 2N+64 desde Electron 15 (Electron 44 → Chromium 152).</summary>
    public static int? ChromiumForElectron(int electronMajor) => electronMajor >= 15 ? 2 * electronMajor + 64 : null;

    /// <summary>Versión de Chromium en la que se basa cada Qt WebEngine (aproximada).</summary>
    public static int? ChromiumForQt(int qtMajor, int qtMinor) => (qtMajor, qtMinor) switch
    {
        (5, 12) => 69,
        (5, 13) => 73,
        (5, 14) => 77,
        (5, 15) => 87,
        (6, 2) => 90,
        (6, 3) => 94,
        (6, 4) => 102,
        (6, 5) => 108,
        (6, 6) => 112,
        (6, 7) => 118,
        (6, 8) => 122,
        (6, 9) => 130,
        (6, 10) => 134,
        _ => null,
    };

    /// <summary>"152.0.7977.169" → 152.</summary>
    public static int? MajorOf(string? version)
        => version is not null && LeadingNumber().Match(version) is { Success: true } m && int.TryParse(m.Value, out var n) ? n : null;

    /// <summary>Extrae la versión de Chromium de una cadena de versión de CEF ("156.0.15+gcf671c0+chromium-156.0.8078.80").</summary>
    public static string? ChromiumFromCefVersion(string? cefVersion)
        => cefVersion is not null && CefChromium().Match(cefVersion) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"chromium-(\d+\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex CefChromium();
}
