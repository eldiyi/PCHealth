using System.Globalization;

namespace PCHealth.Core.SystemHealth;

/// <summary>Un código de parada de pantallazo azul con su explicación.</summary>
/// <param name="IsGraphics">True si suele deberse a la tarjeta gráfica o a su controlador.</param>
public sealed record StopCode(uint Code, string Name, string Cause, string Advice, bool IsGraphics = false)
{
    public string Hex => $"0x{Code:X}";
}

/// <summary>Los códigos de parada más frecuentes, explicados.</summary>
public static class StopCodes
{
    private const string DriverAdvice = "Actualiza los controladores (sobre todo gráfica, red, audio y chipset) desde la web del fabricante y quita los programas que instalan controladores propios que ya no uses.";
    private const string MemoryAdvice = "Si tienes XMP/EXPO o overclock activado, prueba a desactivarlo en la BIOS. Pasa un test de memoria (MemTest86 o Diagnóstico de memoria de Windows).";
    private const string GpuAdvice = "Instala el controlador de la gráfica más reciente (mejor con instalación limpia), quita el overclock o undervolt de la GPU y comprueba sus temperaturas y la fuente de alimentación.";
    private const string DiskAdvice = "Revisa la salud SMART del disco en la pestaña Salud del hardware, los cables SATA y el firmware del SSD.";

    private static readonly Dictionary<uint, StopCode> Known = new StopCode[]
    {
        new(0x0A, "IRQL_NOT_LESS_OR_EQUAL", "Un controlador o la memoria RAM accedió a memoria indebida.", DriverAdvice + " " + MemoryAdvice),
        new(0x19, "BAD_POOL_HEADER", "Un controlador ha dañado la memoria del sistema.", DriverAdvice),
        new(0x1A, "MEMORY_MANAGEMENT", "Fallo en la gestión de memoria: muy a menudo, la RAM o su configuración.", MemoryAdvice),
        new(0x1E, "KMODE_EXCEPTION_NOT_HANDLED", "Un controlador ha fallado.", DriverAdvice),
        new(0x3B, "SYSTEM_SERVICE_EXCEPTION", "Un controlador o un componente del sistema ha fallado.", DriverAdvice),
        new(0x50, "PAGE_FAULT_IN_NONPAGED_AREA", "Acceso a memoria inválida: controlador defectuoso o RAM inestable.", DriverAdvice + " " + MemoryAdvice),
        new(0x7A, "KERNEL_DATA_INPAGE_ERROR", "No se pudo leer del disco parte de la memoria del sistema.", DiskAdvice),
        new(0x7B, "INACCESSIBLE_BOOT_DEVICE", "Windows no pudo acceder al disco de arranque.", DiskAdvice + " Comprueba también el modo SATA (AHCI) en la BIOS."),
        new(0x7E, "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "Un controlador ha fallado.", DriverAdvice),
        new(0x9C, "MACHINE_CHECK_EXCEPTION", "El procesador ha detectado un error de hardware.", "Quita cualquier overclock y comprueba temperaturas y voltajes."),
        new(0x9F, "DRIVER_POWER_STATE_FAILURE", "Un controlador no respondió al entrar o salir de suspensión.", DriverAdvice),
        new(0xA0, "INTERNAL_POWER_ERROR", "Error en la gestión de energía.", DriverAdvice + " Actualiza también la BIOS."),
        new(0xC2, "BAD_POOL_CALLER", "Un controlador ha usado mal la memoria del sistema.", DriverAdvice),
        new(0xD1, "DRIVER_IRQL_NOT_LESS_OR_EQUAL", "Un controlador accedió a memoria indebida (a menudo red, audio o gráfica).", DriverAdvice),
        new(0xEF, "CRITICAL_PROCESS_DIED", "Se cerró un proceso imprescindible de Windows.", "Ejecuta «sfc /scannow» y «DISM /Online /Cleanup-Image /RestoreHealth» como administrador. " + DiskAdvice),
        new(0xFC, "ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY", "Un controlador intentó ejecutar memoria protegida.", DriverAdvice),
        new(0x101, "CLOCK_WATCHDOG_TIMEOUT", "Un núcleo del procesador dejó de responder.", "Quita el overclock o el undervolt del procesador (PBO, Curve Optimizer) y actualiza la BIOS."),
        new(0x10E, "VIDEO_MEMORY_MANAGEMENT_INTERNAL", "Fallo en la gestión de memoria de la gráfica.", GpuAdvice, true),
        new(0x113, "VIDEO_DXGKRNL_FATAL_ERROR", "Fallo grave del subsistema gráfico de Windows.", GpuAdvice, true),
        new(0x116, "VIDEO_TDR_FAILURE", "El controlador de la gráfica dejó de responder y Windows no pudo reiniciarlo.", GpuAdvice, true),
        new(0x117, "VIDEO_TDR_TIMEOUT_DETECTED", "El controlador de la gráfica tardó demasiado en responder.", GpuAdvice, true),
        new(0x119, "VIDEO_SCHEDULER_INTERNAL_ERROR", "Fallo en el planificador de la gráfica.", GpuAdvice, true),
        new(0x124, "WHEA_UNCORRECTABLE_ERROR", "El hardware ha informado de un error que no pudo corregir (procesador, RAM o bus).", "Quita cualquier overclock (CPU, RAM y XMP/EXPO), actualiza la BIOS y comprueba temperaturas y la fuente de alimentación."),
        new(0x133, "DPC_WATCHDOG_VIOLATION", "Un controlador se quedó bloqueado demasiado tiempo (a menudo almacenamiento).", DriverAdvice + " " + DiskAdvice),
        new(0x139, "KERNEL_SECURITY_CHECK_FAILURE", "Windows detectó una estructura del sistema dañada, casi siempre por un controlador.", DriverAdvice),
        new(0x13A, "KERNEL_MODE_HEAP_CORRUPTION", "Un controlador ha dañado la memoria del sistema.", DriverAdvice),
        new(0x154, "UNEXPECTED_STORE_EXCEPTION", "Fallo al leer datos de memoria comprimida o del disco.", DiskAdvice),
    }.ToDictionary(s => s.Code);

    /// <summary>True si la RAM es una de las causas habituales (entonces conviene ofrecer la prueba de memoria).</summary>
    public static bool IsMemoryRelated(StopCode stop) => stop.Advice.Contains(MemoryAdvice, StringComparison.Ordinal);

    public static StopCode Lookup(uint code) => Known.TryGetValue(code, out var s)
        ? s
        : new StopCode(code, $"0x{code:X}", "Código poco habitual.", "Busca el código en la documentación de Microsoft («Bug check code reference») y analiza el minivolcado con WinDbg.");
}

public sealed record BlueScreen(DateTime Time, uint Code, string? DumpPath)
{
    public StopCode Stop => StopCodes.Lookup(Code);
}

/// <summary>Un apagado sin cerrar Windows (corte de luz, cuelgue, botón de apagado mantenido…).</summary>
/// <param name="DuringSleep">
/// Estaba suspendido o hibernando (<c>SleepInProgress</c> distinto de 0): en portátiles suele ser que se acabó la batería
/// o que no volvió bien de la suspensión, no un cuelgue con el equipo en uso.
/// </param>
public sealed record UnexpectedShutdown(DateTime Time, bool PowerButtonPressed, bool DuringSleep = false);

public sealed record CrashHistory(IReadOnlyList<BlueScreen> BlueScreens, IReadOnlyList<UnexpectedShutdown> Shutdowns);

/// <summary>Pantallazos azules (evento 1001) y apagados bruscos (Kernel-Power 41) del registro System.</summary>
public static class CrashAnalysis
{
    public const string WerProvider = "Microsoft-Windows-WER-SystemErrorReporting";
    public const string KernelPowerProvider = "Microsoft-Windows-Kernel-Power";

    public static string Query(TimeSpan window) =>
        $"*[System[((Provider[@Name='{WerProvider}'] and EventID=1001) or (Provider[@Name='{KernelPowerProvider}'] and EventID=41)) and {EventLogSource.Since(window)}]]";

    public static CrashHistory Read(TimeSpan window, CancellationToken ct = default)
        => Analyze(EventLogSource.Read("System", Query(window), 500, ct));

    public static CrashHistory Analyze(IEnumerable<EventEntry> events)
    {
        var list = events.ToList();
        var blue = new List<BlueScreen>();
        foreach (var e in list.Where(e => e.Id == 1001 && e.Provider == WerProvider))
            if (ParseBugcheck(e.Get("param1")) is { } code)
                blue.Add(new BlueScreen(e.Time, code, e.Get("param2") is { Length: > 0 } dump ? dump : null));

        var shutdowns = new List<UnexpectedShutdown>();
        foreach (var e in list.Where(e => e.Id == 41 && e.Provider == KernelPowerProvider))
        {
            var code = (uint)(e.GetLong("BugcheckCode") ?? 0);
            if (code != 0)
            {
                // El mismo pantallazo suele aparecer también como 1001: no lo contamos dos veces.
                if (!blue.Any(b => b.Code == code && Math.Abs((b.Time - e.Time).TotalMinutes) < 30))
                    blue.Add(new BlueScreen(e.Time, code, null));
            }
            else
            {
                shutdowns.Add(new UnexpectedShutdown(e.Time,
                    (e.GetLong("PowerButtonTimestamp") ?? 0) != 0,
                    (e.GetLong("SleepInProgress") ?? 0) != 0));
            }
        }
        return new CrashHistory(blue.OrderByDescending(b => b.Time).ToList(), shutdowns.OrderByDescending(s => s.Time).ToList());
    }

    /// <summary>"0x00000116 (0xffff…, …)" → 0x116.</summary>
    internal static uint? ParseBugcheck(string? param1)
    {
        if (string.IsNullOrWhiteSpace(param1)) return null;
        var token = param1.Trim().Split(' ', '(')[0];
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) token = token[2..];
        return uint.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) && code != 0 ? code : null;
    }
}

/// <summary>Errores de hardware agrupados por componente.</summary>
public sealed record WheaSummary(string Component, int Corrected, int Fatal, DateTime Last);

/// <summary>Errores de hardware que registra WHEA-Logger.</summary>
public static class WheaAnalysis
{
    public const string Provider = "Microsoft-Windows-WHEA-Logger";

    public static string Query(TimeSpan window) => $"*[System[Provider[@Name='{Provider}'] and {EventLogSource.Since(window)}]]";

    public static IReadOnlyList<WheaSummary> Read(TimeSpan window, CancellationToken ct = default)
        => Analyze(EventLogSource.Read("System", Query(window), 2000, ct));

    public static IReadOnlyList<WheaSummary> Analyze(IEnumerable<EventEntry> events)
        => events
            .Where(e => e.Provider == Provider)
            .GroupBy(Component)
            .Select(g => new WheaSummary(g.Key,
                g.Count(e => !IsFatal(e)), g.Count(IsFatal), g.Max(e => e.Time)))
            .OrderByDescending(s => s.Fatal).ThenByDescending(s => s.Corrected)
            .ToList();

    /// <summary>Crítico o error = no corregido; advertencia = corregido por el hardware.</summary>
    private static bool IsFatal(EventEntry e) => e.Level is 1 or 2;

    internal static string Component(EventEntry e) => e.Id switch
    {
        17 or 16 => "PCI Express",
        18 or 19 => "Procesador",
        46 or 47 => "Memoria",
        _ => e.Get("ErrorSource") is { Length: > 0 } source ? source : "Hardware",
    };
}
