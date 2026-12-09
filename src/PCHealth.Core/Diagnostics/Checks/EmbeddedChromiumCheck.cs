using PCHealth.Core.Apps;
using PCHealth.Core.Formatting;

namespace PCHealth.Core.Diagnostics.Checks;

/// <summary>
/// Aplicaciones que llevan su propia copia de Chromium (Electron, CEF, Qt WebEngine…): cuánto
/// ocupan, si están desactualizadas y si se abren solas al iniciar Windows.
/// </summary>
public sealed class EmbeddedChromiumCheck : IHealthCheck
{
    public string Id => "apps.chromium";
    public string Name => "Navegadores escondidos (Chromium)";
    public DiagnosticCategory Category => DiagnosticCategory.Aplicaciones;
    public bool RequiresAdmin => false;

    /// <summary>La primera vez lee los .exe para sacar su versión: necesita más margen que el resto.</summary>
    public TimeSpan? Timeout => TimeSpan.FromSeconds(90);

    public async Task<IReadOnlyList<Finding>> RunAsync(DiagnosticContext ctx, CancellationToken ct)
    {
        var scan = await ctx.GetChromiumScanAsync().WaitAsync(ct);
        return Evaluate(scan, DateOnly.FromDateTime(DateTime.Today));
    }

    public static IReadOnlyList<Finding> Evaluate(ChromiumScan scan, DateOnly today)
    {
        var findings = new List<Finding>();
        var hidden = scan.HiddenCopies.ToList();
        if (hidden.Count == 0) return findings;

        // ---- resumen (informativo: tenerlas no es un fallo, pero conviene saberlo)
        var disk = Sum(hidden, a => a.SizeBytes);
        var running = hidden.Where(a => a.IsRunning).ToList();
        var ram = Sum(running, a => a.PrivateBytes);
        var withWeb = hidden.Where(a => a.Alternative is not null).ToList();
        findings.Add(new Finding(
            "apps.chromium.summary", Severity.Info,
            hidden.Count == 1 ? "1 aplicación lleva su propio navegador Chromium" : $"{hidden.Count} aplicaciones llevan su propio navegador Chromium",
            $"Cada una incluye una copia completa del motor de Chrome. Entre todas ocupan {ByteSize.Format(disk)} en disco" +
            (running.Count > 0 ? $" y las {running.Count} abiertas usan {ByteSize.Format(ram)} de RAM." : ".") +
            " Edge y WebView2 son copias compartidas y no cuentan.",
            withWeb.Count > 0
                ? "Tienen versión web, que se abre en el navegador que ya usas: " +
                  string.Join(", ", withWeb.Select(a => $"{a.Name} ({a.Alternative!.Url})")) + "."
                : null,
            string.Join(", ", hidden.Select(a => a.Name)),
            new Impact(DiskBytes: disk, RamBytes: ram > 0 ? ram : null),
            [Remedy.Tab("Ver las aplicaciones", "navegadores")]));

        // ---- motores de hace más de un año
        var outdated = hidden.Where(a => a.AgeDays(today) >= ChromiumAge.VeryOldDays).ToList();
        var inUse = outdated.Where(a => a.IsRunning || a.Autostart is { Enabled: true }).ToList();
        var dormant = outdated.Except(inUse).ToList();

        if (inUse.Count > 0)
            findings.Add(new Finding(
                "apps.chromium.outdated", Severity.Warning,
                inUse.Count == 1
                    ? $"{inUse[0].Name} usa un Chromium {ChromiumAge.Describe(inUse[0].AgeDays(today)!.Value)}"
                    : $"{inUse.Count} aplicaciones en uso tienen un Chromium de hace más de un año",
                "Chromium corrige fallos de seguridad cada pocas semanas. Estas copias no se actualizan con tu navegador: " +
                "arrastran vulnerabilidades ya públicas y las tienen activas mientras están abiertas.",
                "Actualízalas desde su propia opción de actualización, con «Buscar actualizaciones» en Navegadores escondidos o desde su web; " +
                "si alguna ya no la usas, desinstálala.",
                Describe(inUse, today),
                Remedies: [Remedy.Tab("Ver las aplicaciones", "navegadores")]));

        if (dormant.Count > 0)
            findings.Add(new Finding(
                "apps.chromium.outdated-idle", Severity.Suggestion,
                dormant.Count == 1
                    ? $"{dormant[0].Name} tiene un Chromium {ChromiumAge.Describe(dormant[0].AgeDays(today)!.Value)}"
                    : $"{dormant.Count} aplicaciones instaladas tienen un Chromium de hace más de un año",
                "Ahora no están abiertas, pero al abrirlas cargan un motor con fallos de seguridad que los navegadores ya han corregido. " +
                "Muchas son juegos o lanzadores que se actualizan solos al abrirlos.",
                "Ábrelas para que se actualicen o desinstala las que ya no uses.",
                Describe(dormant, today),
                new Impact(DiskBytes: Sum(dormant, a => a.SizeBytes)),
                [Remedy.Tab("Ver las aplicaciones", "navegadores")]));

        // ---- arranque automático
        var autostart = hidden.Where(a => a.Autostart is { Enabled: true }).ToList();
        if (autostart.Count > 0)
        {
            var autoRam = Sum(autostart, a => a.PrivateBytes);
            findings.Add(new Finding(
                "apps.chromium.autostart", Severity.Suggestion,
                autostart.Count == 1
                    ? $"{autostart[0].Name} se abre al iniciar Windows"
                    : $"{autostart.Count} aplicaciones con Chromium se abren al iniciar Windows",
                "Cada una arranca su propio navegador en segundo plano: alarga el arranque y ocupa memoria aunque no la uses" +
                (autoRam > 0 ? $" (ahora mismo {ByteSize.Format(autoRam)} entre todas)." : "."),
                "Desactiva las que no necesites en Administrador de tareas → Aplicaciones de arranque, o en los ajustes de cada una. " +
                "Las de ratón, teclado o auriculares a veces hacen falta para aplicar tu configuración.",
                string.Join(", ", autostart.Select(a => a.IsRunning ? $"{a.Name} ({ByteSize.Format(a.PrivateBytes)})" : a.Name)),
                new Impact(RamBytes: autoRam > 0 ? autoRam : null),
                [Remedy.ChooseStartup, Remedy.Tab("Ver las aplicaciones", "navegadores")]));
        }

        return findings;
    }

    private static string Describe(IEnumerable<ChromiumApp> apps, DateOnly today)
        => string.Join(", ", apps.OrderBy(a => a.ChromiumMajor).Select(a =>
            $"{a.Name} (Chromium {a.ChromiumMajor}, {ChromiumAge.Describe(a.AgeDays(today)!.Value)})"));

    private static ulong Sum(IEnumerable<ChromiumApp> apps, Func<ChromiumApp, ulong> selector)
        => (ulong)apps.Sum(a => (decimal)selector(a));
}
