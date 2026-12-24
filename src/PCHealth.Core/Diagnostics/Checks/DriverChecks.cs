using PCHealth.Core.Apps;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Core.Diagnostics.Checks;

/// <summary>Resultado del Diagnóstico de memoria de Windows, si se ha pasado.</summary>
public sealed class MemoryTestCheck(Func<CancellationToken, MemoryTestResult?>? source = null)
    : DataHealthCheck<MemoryTestResult?>(source)
{
    /// <summary>Un resultado más antiguo ya no dice cómo está la memoria hoy.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(365);

    public override string Id => "memory.test";
    public override string Name => "Prueba de memoria RAM";
    public override DiagnosticCategory Category => DiagnosticCategory.Memoria;

    protected override MemoryTestResult? Read(CancellationToken ct) => MemoryDiagnostics.ReadLast(ct);

    protected override IEnumerable<Finding> Evaluate(MemoryTestResult? data, DiagnosticContext ctx) => Evaluate(data, DateTime.Now);

    public static IEnumerable<Finding> Evaluate(MemoryTestResult? last, DateTime now)
    {
        if (last is null || now - last.Time > Window) yield break;
        if (last.ErrorsFound)
            yield return new Finding("memory.test.errors", Severity.Critical,
                "La prueba de memoria encontró errores en la RAM",
                $"El {Date(last.Time)} el Diagnóstico de memoria de Windows encontró fallos. Una memoria que falla provoca " +
                "pantallazos azules, programas que se cierran solos y archivos que se dañan al guardarlos.",
                "Si tienes XMP/EXPO o algún overclock activado, desactívalo en la BIOS y repite la prueba. Si sigue fallando, " +
                "deja un solo módulo cada vez para saber cuál es y cámbialo: muchos tienen garantía de por vida.",
                Remedies: [Remedy.MemoryTest, Remedy.Dismiss("memory.test.errors", last.Time)]);
        else
            yield return new Finding("memory.test.ok", Severity.Info,
                "La última prueba de memoria no encontró errores",
                $"El Diagnóstico de memoria de Windows probó la RAM el {Date(last.Time)} y estaba bien.",
                "Nada que hacer. Si aparecen pantallazos azules de memoria, vuelve a pasarla.");
    }
}

/// <summary>Controladores de red, sonido, Bluetooth, almacenamiento y chipset muy antiguos.</summary>
public sealed class DriverCheck(Func<CancellationToken, IReadOnlyList<DriverInfo>>? source = null)
    : DataHealthCheck<IReadOnlyList<DriverInfo>>(source)
{
    /// <summary>A partir de cuántos días se considera antiguo (3 años).</summary>
    public const int OldDays = 3 * 365;

    /// <summary>Clases de dispositivo cuyos controladores suelen dar problemas si son viejos.</summary>
    private static readonly Dictionary<string, string> Classes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NET"] = "red",
        ["BLUETOOTH"] = "Bluetooth",
        ["MEDIA"] = "sonido",
        ["HDC"] = "almacenamiento",
        ["SCSIADAPTER"] = "almacenamiento",
        ["SYSTEM"] = "chipset",
        ["CAMERA"] = "cámara",
        ["IMAGE"] = "cámara",
        ["BIOMETRIC"] = "huella o cara",
    };

    public override string Id => "system.drivers";
    public override string Name => "Controladores antiguos";
    public override DiagnosticCategory Category => DiagnosticCategory.Sistema;

    protected override IReadOnlyList<DriverInfo> Read(CancellationToken ct) => Drivers.Read();

    protected override IEnumerable<Finding> Evaluate(IReadOnlyList<DriverInfo> data, DiagnosticContext ctx)
        => Evaluate(data, DateOnly.FromDateTime(DateTime.Today));

    /// <summary>
    /// Los del fabricante del dispositivo con más de <see cref="OldDays"/> días. Los de Microsoft vienen con Windows y se
    /// actualizan con él; las fechas de antes del 2000 son de mentira (Intel pone 1968 en los de su chipset).
    /// </summary>
    internal static IReadOnlyList<DriverInfo> Old(IReadOnlyList<DriverInfo> drivers, DateOnly today) =>
        drivers.Where(d => Classes.ContainsKey(d.DeviceClass)
                           && d.Provider.Length > 0 && !d.Provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
                           && d.Date is { Year: >= 2000 } date
                           && today.DayNumber - DateOnly.FromDateTime(date).DayNumber > OldDays)
            .DistinctBy(d => (d.Device, d.Version))
            .OrderBy(d => d.Date)
            .ToList();

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<DriverInfo> drivers, DateOnly today)
    {
        var old = Old(drivers, today);
        if (old.Count == 0) yield break;

        string Age(DriverInfo d) => ChromiumAge.Describe(today.DayNumber - DateOnly.FromDateTime(d.Date!.Value).DayNumber)["de hace ".Length..];
        var kinds = old.Select(d => Classes[d.DeviceClass]).Distinct().ToList();
        var kindText = kinds.Count == 1 ? kinds[0] : string.Join(", ", kinds[..^1]) + " y " + kinds[^1];
        yield return new Finding("system.drivers.old", Severity.Suggestion,
            old.Count == 1
                ? $"El controlador de «{old[0].Device}» es de hace {Age(old[0])}"
                : $"{old.Count} controladores tienen más de 3 años ({kindText})",
            "Los controladores son los programas que hacen funcionar cada pieza del equipo. Los muy antiguos no reciben " +
            "correcciones y pueden dar cortes de red o de sonido, fallos al suspender o pantallazos azules.",
            "Busca tu modelo en la web del fabricante del portátil o de la placa base y descarga los controladores más " +
            "recientes. Windows Update también ofrece algunos en «Actualizaciones opcionales». Si todo funciona bien, no es urgente.",
            string.Join(" · ", old.Take(6).Select(d => $"{d.Device} ({d.Provider}, {Date(d.Date!.Value)})")) +
            (old.Count > 6 ? $" · y {old.Count - 6} más" : ""),
            Remedies:
            [
                Remedy.Settings("Abrir Actualizaciones opcionales", "ms-settings:windowsupdate-optionalupdates"),
                Remedy.Program("Abrir el Administrador de dispositivos", "devmgmt.msc"),
                new Remedy(RemedyKind.Dismiss, "Ya lo he revisado",
                    "system.drivers.old@" + string.Join("+", old.Select(d => d.Device + " " + d.Version))),
            ]);
    }
}
