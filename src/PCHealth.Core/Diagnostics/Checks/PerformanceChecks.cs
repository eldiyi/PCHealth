using System.Globalization;
using PCHealth.Core.Apps;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Core.Diagnostics.Checks;

/// <summary>Base para comprobaciones que leen sus propios datos (registro de eventos, WMI…).</summary>
/// <typeparam name="T">Los datos que lee.</typeparam>
public abstract class DataHealthCheck<T>(Func<CancellationToken, T>? source) : IHealthCheck
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract DiagnosticCategory Category { get; }
    public virtual bool RequiresAdmin => false;
    public virtual TimeSpan? Timeout => null;
    public virtual bool RunsInBackground => false;

    /// <summary>Lectura real de los datos (se puede sustituir en las pruebas).</summary>
    protected abstract T Read(CancellationToken ct);

    protected abstract IEnumerable<Finding> Evaluate(T data, DiagnosticContext ctx);

    public Task<IReadOnlyList<Finding>> RunAsync(DiagnosticContext ctx, CancellationToken ct)
    {
        var data = (source ?? Read)(ct);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<Finding>>(Evaluate(data, ctx).ToList());
    }

    protected static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");
    protected static string Date(DateTime d) => d.ToString("d MMM yyyy", Es);
}

// ============================================================================ pantallazos azules

public sealed class CrashCheck(Func<CancellationToken, CrashHistory>? source = null) : DataHealthCheck<CrashHistory>(source)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    /// <summary>A partir de cuántos apagados durante la suspensión (en <see cref="Window"/>) se sugiere revisarlo.</summary>
    public const int SleepFailuresToSuggest = 5;

    public override string Id => "system.crashes";
    public override string Name => "Pantallazos azules y apagados bruscos";
    public override DiagnosticCategory Category => DiagnosticCategory.Sistema;

    protected override CrashHistory Read(CancellationToken ct) => CrashAnalysis.Read(Window, ct);

    protected override IEnumerable<Finding> Evaluate(CrashHistory data, DiagnosticContext ctx) => Evaluate(data, ctx.Inventory.Gpus);

    private static string DriverText(GpuInfo g) => g.DriverVersion + (g.DriverDate is { } d ? $" del {Date(d)}" : "");

    public static IEnumerable<Finding> Evaluate(CrashHistory history, IReadOnlyList<GpuInfo> gpus)
    {
        var blue = history.BlueScreens;
        if (blue.Count > 0)
        {
            var top = blue.GroupBy(b => b.Code).OrderByDescending(g => g.Count()).First().First().Stop;
            var codes = string.Join(", ", blue.GroupBy(b => b.Code).Select(g =>
                g.Count() > 1 ? $"{g.First().Stop.Name} ×{g.Count()}" : g.First().Stop.Name));

            var last = blue.Max(b => b.Time);
            // Con integrada y dedicada, el código de parada no dice cuál falló: se tienen en cuenta las dos, la dedicada primero.
            var adapters = gpus.Where(g => g.Kind != GpuKind.Basic)
                .OrderBy(g => g.Kind == GpuKind.Dedicated ? 0 : 1)
                .ToList();
            // Todos los pantallazos son de la gráfica y todos sus controladores son posteriores al último:
            // ya se ha hecho lo que se recomienda, así que se queda en información hasta ver si se repite.
            var driverUpdated = blue.All(b => b.Stop.IsGraphics) && adapters.Count > 0 &&
                                adapters.All(g => g.DriverDate is { } newer && newer.Date > last.Date);

            var fix = top.Advice;
            if (top.IsGraphics && adapters.Count == 1)
                fix += $" Ahora tienes el controlador {DriverText(adapters[0])}.";
            else if (top.IsGraphics && adapters.Count > 1)
            {
                var outdated = adapters.Where(g => g.DriverDate is not { } d || d.Date <= last.Date).ToList();
                fix += " Tienes dos gráficas y el pantallazo no dice cuál falló: " +
                       string.Join("; ", adapters.Select(g => $"{GpuKinds.Describe(g, adapters)}, controlador {DriverText(g)}")) + "." +
                       (outdated.Count == 0 ? ""
                           : outdated.Count < adapters.Count
                               ? $" Actualiza la que tiene el controlador anterior al pantallazo: {string.Join(" y ", outdated.Select(g => g.Name))}."
                               : adapters.Count == 2 ? " Actualiza las dos." : " Actualízalas todas.");
            }
            if (driverUpdated)
                fix = (adapters.Count == 1
                          ? $"Ya tienes un controlador posterior al último pantallazo ({DriverText(adapters[0])}). "
                          : "Los controladores de tus gráficas son posteriores al último pantallazo. ") +
                      $"Si no vuelve a pasar, este aviso desaparecerá solo el {Date(last + Window)}.";
            var remedies = new List<Remedy>();
            if (top.IsGraphics && !driverUpdated)
                remedies.AddRange(Remedy.GpuDriverPages(adapters
                    .Where(g => adapters.Count == 1 || g.DriverDate is not { } d || d.Date <= last.Date)
                    .Select(g => g.Name)));
            if (blue.FirstOrDefault(b => b.DumpPath is not null)?.DumpPath is { } dump)
            {
                fix += $" El último minivolcado está en {dump} (se puede analizar con WinDbg).";
                remedies.Add(Remedy.Folder(dump, "Ver el minivolcado"));
            }
            if (blue.Any(b => StopCodes.IsMemoryRelated(b.Stop)))
                remedies.Add(Remedy.MemoryTest);
            remedies.Add(Remedy.ReliabilityMonitor);
            remedies.Add(Remedy.Dismiss("system.crashes.bluescreen", last));

            yield return new Finding(
                "system.crashes.bluescreen",
                driverUpdated ? Severity.Info : blue.Count >= 3 ? Severity.Critical : Severity.Warning,
                (blue.Count == 1
                    ? $"Pantallazo azul el {Date(blue[0].Time)}: {top.Name}"
                    : $"{blue.Count} pantallazos azules en los últimos 3 meses")
                + (driverUpdated ? " (controlador ya actualizado)" : ""),
                $"{top.Cause} " + (blue.Count > 1 ? $"Códigos: {codes}. " : "") +
                "Un pantallazo azul cierra todo sin guardar y, si se repite, la causa suele ir a más.",
                fix,
                string.Join(" · ", blue.Take(5).Select(b => $"{Date(b.Time)}: {b.Stop.Hex} {b.Stop.Name}")),
                Remedies: remedies);
        }

        var shutdowns = history.Shutdowns.Where(s => !s.DuringSleep).ToList();
        var asleep = history.Shutdowns.Where(s => s.DuringSleep).ToList();
        if (asleep.Count > 0)
        {
            yield return new Finding(
                "system.crashes.sleep", asleep.Count >= SleepFailuresToSuggest ? Severity.Suggestion : Severity.Info,
                asleep.Count == 1
                    ? "1 vez el equipo se apagó mientras estaba suspendido o hibernando"
                    : $"{asleep.Count} veces el equipo se apagó mientras estaba suspendido o hibernando",
                "Windows estaba en suspensión o hibernación y no volvió con normalidad. En un portátil lo más habitual es que se " +
                "acabara la batería mientras dormía, y no es grave. Si te pasa con batería o enchufado, suele ser un controlador " +
                "o la BIOS que no se lleva bien con la suspensión: al despertar se reinicia y pierdes lo que tenías abierto.",
                "Si no se quedó sin batería: actualiza la BIOS, el chipset y la gráfica desde la web del fabricante del equipo. " +
                "Mientras tanto, guardar antes de cerrar la tapa evita perder trabajo.",
                string.Join(" · ", asleep.Take(5).Select(s => Date(s.Time))),
                Remedies: [Remedy.ReliabilityMonitor, Remedy.Dismiss("system.crashes.sleep", asleep.Max(s => s.Time))]);
        }
        if (shutdowns.Count > 0)
        {
            var button = shutdowns.Count(s => s.PowerButtonPressed);
            yield return new Finding(
                "system.crashes.shutdown", shutdowns.Count >= 3 ? Severity.Warning : Severity.Info,
                shutdowns.Count == 1 ? "1 apagado brusco en los últimos 3 meses" : $"{shutdowns.Count} apagados bruscos en los últimos 3 meses",
                "Windows se apagó sin cerrarse bien y sin pantallazo azul: un corte de luz, un cuelgue total o el botón de encendido mantenido." +
                (button > 0 ? $" En {button} se mantuvo pulsado el botón de encendido (normalmente porque el equipo se había colgado)." : "") +
                " Si no fuiste tú, puede ser la fuente de alimentación, la temperatura o un overclock inestable.",
                "Si se apaga o se cuelga solo: quita cualquier overclock (también XMP/EXPO para probar), vigila las temperaturas " +
                "y revisa la fuente de alimentación y sus cables.",
                string.Join(" · ", shutdowns.Take(5).Select(s => Date(s.Time))),
                Remedies: [Remedy.ReliabilityMonitor, Remedy.Dismiss("system.crashes.shutdown", shutdowns.Max(s => s.Time))]);
        }
    }
}

// ============================================================================ WHEA

public sealed class WheaCheck(Func<CancellationToken, IReadOnlyList<WheaSummary>>? source = null)
    : DataHealthCheck<IReadOnlyList<WheaSummary>>(source)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    public override string Id => "system.whea";
    public override string Name => "Errores de hardware (WHEA)";
    public override DiagnosticCategory Category => DiagnosticCategory.Sistema;

    protected override IReadOnlyList<WheaSummary> Read(CancellationToken ct) => WheaAnalysis.Read(Window, ct);

    protected override IEnumerable<Finding> Evaluate(IReadOnlyList<WheaSummary> data, DiagnosticContext ctx) => Evaluate(data);

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<WheaSummary> summaries)
    {
        const string why = "WHEA es el mecanismo con el que el hardware avisa a Windows de sus errores. ";
        foreach (var s in summaries)
        {
            var fix = s.Component switch
            {
                "PCI Express" => "Suele ser la gráfica o un SSD NVMe: vuelve a asentar la tarjeta, prueba otra ranura y actualiza la BIOS. Desactivar ASPM (ahorro de energía de PCIe) en la BIOS a veces lo elimina.",
                "Procesador" => "Quita el overclock o undervolt del procesador (PBO, Curve Optimizer), actualiza la BIOS y vigila temperaturas y voltajes.",
                "Memoria" => "Desactiva XMP/EXPO para probar y pasa un test de memoria (MemTest86). Si persiste, prueba los módulos de uno en uno.",
                _ => "Quita cualquier overclock, actualiza la BIOS y los controladores y vigila las temperaturas.",
            };
            if (s.Fatal > 0)
                yield return new Finding("system.whea.fatal", Severity.Critical,
                    $"Error de hardware no corregido: {s.Component}",
                    why + $"Ha habido {s.Fatal} error(es) que el hardware no pudo corregir, el último el {Date(s.Last)}. " +
                    "Suelen acabar en pantallazo azul o reinicio.",
                    fix, $"{s.Component}: {s.Fatal} graves, {s.Corrected} corregidos",
                    Remedies: s.Component == "Memoria"
                        ? [Remedy.MemoryTest, Remedy.ReliabilityMonitor, Remedy.Dismiss($"system.whea.{s.Component}", s.Last)]
                        : [Remedy.ReliabilityMonitor, Remedy.Dismiss($"system.whea.{s.Component}", s.Last)]);
            else if (s.Corrected > 0)
                yield return new Finding("system.whea.corrected", s.Corrected >= 10 ? Severity.Warning : Severity.Suggestion,
                    $"{s.Component}: {s.Corrected} errores de hardware corregidos",
                    why + "Los corregidos no cuelgan el equipo, pero indican inestabilidad (overclock, temperatura, voltaje) " +
                    $"o un componente que empieza a fallar. El último fue el {Date(s.Last)}.",
                    fix, Remedies: s.Component == "Memoria"
                        ? [Remedy.MemoryTest, Remedy.Dismiss($"system.whea.{s.Component}", s.Last)]
                        : [Remedy.Dismiss($"system.whea.{s.Component}", s.Last)]);
        }
    }
}

// ============================================================================ arranque

public sealed class BootPerformanceCheck(Func<CancellationToken, BootPerformance>? source = null) : DataHealthCheck<BootPerformance>(source)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    public override string Id => "boot.performance";
    public override string Name => "Tiempo de arranque";
    public override DiagnosticCategory Category => DiagnosticCategory.Arranque;
    public override bool RequiresAdmin => true; // el registro Diagnostics-Performance solo lo leen administradores

    protected override BootPerformance Read(CancellationToken ct) => ReadLocalOrService(ct);

    /// <summary>Lo lee directamente si es administrador; si no, se lo pide al servicio en segundo plano.</summary>
    public static BootPerformance ReadLocalOrService(CancellationToken ct = default)
    {
        if (Smart.SmartReader.IsAdministrator()) return BootAnalysis.Read(Window, ct);
        var client = Service.ServiceClient.Default;
        return client.TryGetBoot() ?? throw new UnauthorizedAccessException(
            "El registro de arranques necesita administrador y el servicio no ha respondido" + (client.LastError is { } e ? $": {e}" : "."));
    }

    protected override IEnumerable<Finding> Evaluate(BootPerformance data, DiagnosticContext ctx) => Evaluate(data);

    public static IEnumerable<Finding> Evaluate(BootPerformance boot)
    {
        if (boot.Latest is { } last)
        {
            var seconds = last.MainPathMs / 1000.0;
            var avg = boot.Boots.Take(10).Average(b => b.MainPathMs) / 1000.0;
            if (seconds > 30)
                yield return new Finding("boot.slow", seconds > 60 ? Severity.Warning : Severity.Suggestion,
                    $"El último arranque tardó {seconds:F0} s hasta el escritorio",
                    $"La media de los últimos {Math.Min(10, boot.Boots.Count)} arranques es de {avg:F0} s, y después el equipo siguió " +
                    $"ocupado otros {last.PostBootMs / 1000.0:F0} s. Con Windows en un SSD lo normal son menos de 20-30 s.",
                    "Quita de las aplicaciones de arranque lo que no necesites y comprueba que Windows está instalado en un SSD. " +
                    "Si hay elementos que lo retrasan, aparecen en el siguiente aviso.",
                    $"Medido por Windows el {Date(last.Time)}",
                    new Impact(BootTime: TimeSpan.FromMilliseconds(last.MainPathMs)),
                    [Remedy.ChooseStartup, Remedy.StartupApps]);
        }

        var slow = boot.Culprits.Where(c => c.DegradationMs >= 2000).Take(6).ToList();
        if (slow.Count > 0)
            yield return new Finding("boot.culprits", Severity.Suggestion,
                slow.Count == 1 ? $"{slow[0].Name} retrasa el arranque" : $"{slow.Count} elementos retrasan el arranque",
                "Windows mide qué aplicaciones, controladores y servicios hacen que el arranque tarde más de lo normal. " +
                "Estos son los que más tiempo han añadido en el último mes.",
                "Las aplicaciones se desactivan en Administrador de tareas → Aplicaciones de arranque. Si es un controlador o un " +
                "servicio, actualiza o desinstala el programa al que pertenece.",
                string.Join(" · ", slow.Select(c => $"{c.Name} ({c.Kind.ToLowerInvariant()}, +{c.DegradationMs / 1000.0:F1} s en {c.Count} arranques)")),
                new Impact(BootTime: TimeSpan.FromMilliseconds(slow.Sum(c => c.DegradationMs) / Math.Max(1, slow.Max(c => c.Count)))),
                [Remedy.ChooseStartup, Remedy.StartupApps]);
    }
}

/// <summary>Programas que se abren al iniciar sesión y tareas que se ejecutan a menudo.</summary>
public sealed record StartupData(IReadOnlyList<AutostartEntry> Autostart, IReadOnlyList<ScheduledTaskInfo> Tasks);

public sealed partial class StartupCheck(Func<CancellationToken, StartupData>? source = null) : DataHealthCheck<StartupData>(source)
{
    /// <summary>Por encima de esto se sugiere hacer limpieza.</summary>
    public const int ManyPrograms = 12;

    public override string Id => "boot.startup";
    public override string Name => "Programas al iniciar sesión";
    public override DiagnosticCategory Category => DiagnosticCategory.Arranque;

    protected override StartupData Read(CancellationToken ct) => new(AutostartReader.Read(), ScheduledTaskReader.ReadThirdParty());

    protected override IEnumerable<Finding> Evaluate(StartupData data, DiagnosticContext ctx) => Evaluate(data);

    public static IEnumerable<Finding> Evaluate(StartupData data)
    {
        var all = data.Autostart.Where(a => a.Enabled)
            .Select(a => new StartupProgram(FriendlyName(a.Name), a.ExecutablePath ?? AutostartReader.ExecutableFromCommand(a.Command)))
            .Concat(data.Tasks.Where(t => t.AtLogon || t.AtBoot)
                .Select(t => new StartupProgram(t.DisplayName, t.Command is null ? null : AutostartReader.ExecutableFromCommand(t.Command))))
            .ToList();
        var windows = all.Where(p => IsWindowsComponent(p.Exe)).ToList();
        var programs = Group(all.Except(windows)).ToList();
        if (programs.Count > 0)
            yield return new Finding("boot.startup.programs", programs.Count > ManyPrograms ? Severity.Suggestion : Severity.Info,
                programs.Count == 1 ? "1 programa se abre al iniciar sesión" : $"{programs.Count} programas se abren al iniciar sesión",
                "Cada uno compite por el disco y el procesador justo al arrancar, y muchos se quedan después en segundo plano. " +
                "En un equipo limpio suelen ser unos pocos." +
                (windows.Count > 0
                    ? $" No se cuentan {(windows.Count == 1 ? "1 componente" : $"{windows.Count} componentes")} de Windows o de controladores " +
                      $"({string.Join(", ", windows.Select(w => w.Name).Distinct(StringComparer.OrdinalIgnoreCase))}), que conviene dejar."
                    : ""),
                "Desactiva los que no necesites en Administrador de tareas → Aplicaciones de arranque. Los que vienen de tareas " +
                "programadas se gestionan en el Programador de tareas.",
                string.Join(", ", programs),
                Remedies: data.Tasks.Any(t => t.AtLogon || t.AtBoot)
                    ? [Remedy.ChooseStartup, Remedy.StartupApps, TaskScheduler]
                    : [Remedy.ChooseStartup, Remedy.StartupApps]);

        var frequent = data.Tasks.Where(t => t.RepeatEvery is { } r && r <= TimeSpan.FromHours(1)).ToList();
        if (frequent.Count > 0)
            yield return new Finding("boot.startup.frequent-tasks", Severity.Info,
                frequent.Count == 1 ? "1 tarea de otro programa se ejecuta cada hora o menos" : $"{frequent.Count} tareas de otros programas se ejecutan cada hora o menos",
                "Suelen ser comprobadores de actualizaciones. Cada ejecución despierta el disco y la red; en portátiles también gasta batería.",
                "Si no necesitas que ese programa se actualice solo, desactiva la tarea en el Programador de tareas o la opción de actualización automática del programa.",
                string.Join(", ", frequent.Select(t => $"{t.DisplayName} (cada {Every(t.RepeatEvery!.Value)})")),
                Remedies: [TaskScheduler]);
    }

    private static readonly Remedy TaskScheduler = Remedy.Program("Abrir el Programador de tareas", "taskschd.msc");

    private sealed record StartupProgram(string Name, string? Exe);

    /// <summary>
    /// Un nombre por programa: se juntan las entradas con el mismo ejecutable o la misma carpeta de programa
    /// (la tarea por usuario y la general de HP, OneDrive.exe y su OneDriveLauncher.exe en una subcarpeta de versión…).
    /// Se queda el primer nombre, que es el del registro o la carpeta Inicio si lo hay.
    /// </summary>
    private static IEnumerable<string> Group(IEnumerable<StartupProgram> programs)
    {
        var groups = new List<(string Name, HashSet<string> Keys)>();
        foreach (var p in programs)
        {
            var keys = Keys(p).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var match = groups.FindIndex(g => g.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase) || g.Keys.Overlaps(keys));
            if (match < 0) groups.Add((p.Name, keys));
            else groups[match].Keys.UnionWith(keys);
        }
        return groups.Select(g => g.Name);
    }

    private static IEnumerable<string> Keys(StartupProgram p)
    {
        if (string.IsNullOrWhiteSpace(p.Exe)) yield break;
        yield return "exe:" + Path.GetFileName(p.Exe);
        var dir = Path.GetDirectoryName(p.Exe);
        while (!string.IsNullOrEmpty(dir) && VersionFolder().IsMatch(Path.GetFileName(dir)))
            dir = Path.GetDirectoryName(dir);
        if (!string.IsNullOrEmpty(dir)) yield return "dir:" + dir.TrimEnd('\\');
    }

    /// <summary>Programas de la carpeta de Windows (Seguridad de Windows, servicios de audio de los controladores…).</summary>
    public static bool IsWindowsComponent(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return false;
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return (windir.Length > 0 && exe.StartsWith(windir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
               || WindowsFolder().IsMatch(exe);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(\d+(\.\d+)+|app-\d+(\.\d+)+)$")]
    private static partial System.Text.RegularExpressions.Regex VersionFolder();

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z]:\\Windows\\", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex WindowsFolder();

    /// <summary>"electron.app.The iTero Coach" → "The iTero Coach"; "com.overwolf.curseforge" → "curseforge".</summary>
    public static string FriendlyName(string name)
    {
        if (name.StartsWith("electron.app.", StringComparison.OrdinalIgnoreCase)) return name["electron.app.".Length..];
        var parts = name.Split('.');
        return parts.Length >= 3 && !name.Contains(' ') && parts[0] is "com" or "org" or "net" or "io" ? parts[^1] : name;
    }

    private static string Every(TimeSpan t) => t.TotalMinutes >= 60 ? $"{t.TotalHours:0.#} h" : $"{t.TotalMinutes:0} min";
}

// ============================================================================ aplicaciones

public sealed class ReliabilityCheck(Func<CancellationToken, IReadOnlyList<AppCrashCount>>? source = null)
    : DataHealthCheck<IReadOnlyList<AppCrashCount>>(source)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);
    public const int MinFailures = 3;

    public override string Id => "apps.reliability";
    public override string Name => "Aplicaciones que fallan";
    public override DiagnosticCategory Category => DiagnosticCategory.Aplicaciones;

    protected override IReadOnlyList<AppCrashCount> Read(CancellationToken ct) => ReliabilityAnalysis.Read(Window);

    protected override IEnumerable<Finding> Evaluate(IReadOnlyList<AppCrashCount> data, DiagnosticContext ctx) => Evaluate(data);

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<AppCrashCount> apps)
    {
        var bad = apps.Where(a => a.Total >= MinFailures && !SystemHosts.Contains(a.App)).ToList();
        if (bad.Count == 0) yield break;
        yield return new Finding("apps.reliability.crashes", Severity.Suggestion,
            bad.Count == 1 ? $"{bad[0].App} se ha cerrado o colgado {bad[0].Total} veces este mes" : $"{bad.Count} aplicaciones se cierran o se cuelgan a menudo",
            "Según el historial de fiabilidad de Windows de los últimos 30 días. Los fallos repetidos suelen deberse a una versión " +
            "defectuosa, un complemento o un controlador.",
            "Actualiza o reinstala esas aplicaciones. El detalle de cada fallo está en el Monitor de confiabilidad (escribe «perfmon /rel» en Ejecutar).",
            string.Join(" · ", bad.Select(a => $"{a.App}: {Count(a.Crashes, "cierre", "cierres")}{(a.Hangs > 0 ? ", " + Count(a.Hangs, "bloqueo", "bloqueos") : "")}")),
            Remedies: [Remedy.ReliabilityMonitor, InstalledApps]);
    }

    internal static readonly Remedy InstalledApps = Remedy.Settings("Abrir Aplicaciones instaladas", "ms-settings:appsfeatures");

    /// <summary>Procesos de Windows que alojan código de otros: su nombre no dice qué falló.</summary>
    private static readonly HashSet<string> SystemHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "dllhost.exe", "svchost.exe", "rundll32.exe", "backgroundTaskHost.exe", "RuntimeBroker.exe", "WerFault.exe", "conhost.exe",
    };

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
}

public sealed class RuntimesCheck(Func<CancellationToken, IReadOnlyList<RuntimeInstall>>? source = null)
    : DataHealthCheck<IReadOnlyList<RuntimeInstall>>(source)
{
    public override string Id => "apps.runtimes";
    public override string Name => "Runtimes instalados (Python, Node.js, Java, .NET…)";
    public override DiagnosticCategory Category => DiagnosticCategory.Aplicaciones;

    protected override IReadOnlyList<RuntimeInstall> Read(CancellationToken ct) => RuntimeInventory.Read();

    protected override IEnumerable<Finding> Evaluate(IReadOnlyList<RuntimeInstall> data, DiagnosticContext ctx)
        => Evaluate(data, DateOnly.FromDateTime(DateTime.Today));

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<RuntimeInstall> runtimes, DateOnly today)
    {
        // .NET lo instalan los propios programas que lo necesitan, versión a versión: no se sabe cuál lo usa y quitarlo
        // puede romper alguno. Se informa, sin restar, y aparte de los runtimes que instala uno mismo (Python, Node.js…).
        var shared = runtimes.Where(r => r.Family == RuntimeInventory.DotNet && r.IsUnsupported(today)).ToList();
        if (shared.Count > 0)
        {
            var versions = shared.GroupBy(r => r.Version).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            var size = (ulong)shared.Sum(r => (decimal)(r.SizeBytes ?? 0));
            yield return new Finding("apps.runtimes.unsupported-shared", Severity.Info,
                versions.Count == 1 ? $".NET {versions[0].Key} ya no recibe parches de seguridad" : $"{versions.Count} versiones de .NET ya no reciben parches de seguridad",
                "Las instalan los programas que las necesitan, cada uno la suya. Mientras ese programa no pase a una versión nueva, " +
                "seguirá usando código sin parches, pero quitarla lo rompería.",
                "Mantén al día tus programas (pestaña Actualizaciones). Si sabes que ya no usas el programa que la instaló, " +
                "desinstálalo y después la versión de .NET desde Configuración → Aplicaciones.",
                string.Join(", ", versions.Select(g => $".NET {g.Key} (sin soporte desde {g.First().EndOfSupport!.Value.ToString("MMM yyyy", Es)})")),
                size > 0 ? new Impact(DiskBytes: size) : null,
                [ReliabilityCheck.InstalledApps]);
        }

        var unsupported = runtimes.Where(r => r.Family != RuntimeInventory.DotNet && r.IsUnsupported(today)).ToList();
        if (unsupported.Count > 0)
        {
            var size = (ulong)unsupported.Sum(r => (decimal)(r.SizeBytes ?? 0));
            yield return new Finding("apps.runtimes.unsupported", Severity.Suggestion,
                unsupported.Count == 1 ? $"{unsupported[0].Name} ya no recibe parches de seguridad" : $"{unsupported.Count} runtimes ya no reciben parches de seguridad",
                "Sus creadores dejaron de corregir fallos en estas versiones. Si algún programa los usa, ejecuta código con vulnerabilidades conocidas.",
                "Si ningún programa los necesita, desinstálalos desde Configuración → Aplicaciones. Si los usas para programar, pasa a una versión con soporte.",
                string.Join(", ", unsupported.Select(r => $"{r.Name} (sin soporte desde {r.EndOfSupport!.Value.ToString("MMM yyyy", Es)})")),
                size > 0 ? new Impact(DiskBytes: size) : null,
                [ReliabilityCheck.InstalledApps]);
        }

        // Varias versiones a la vez es normal en .NET y Visual C++ (cada programa pide la suya); en los demás suele sobrar alguna.
        var duplicated = runtimes.Where(r => r.Family is RuntimeInventory.Python or RuntimeInventory.Node or RuntimeInventory.Java)
            .GroupBy(r => r.Family)
            .Where(g => g.Count() > 1)
            .ToList();
        if (duplicated.Count > 0)
            yield return new Finding("apps.runtimes.duplicated", Severity.Info,
                duplicated.Count == 1 ? $"Hay {duplicated[0].Count()} versiones de {duplicated[0].Key} instaladas" : "Hay varias versiones del mismo runtime instaladas",
                "Cada versión ocupa espacio y puede confundir qué programa usa cuál. A veces hace falta tener varias, pero a menudo alguna sobra.",
                "Si no sabes si alguna se usa, déjalas: quitar una que sí se usa rompe el programa que la necesita.",
                string.Join(" · ", duplicated.Select(g => $"{g.Key}: {string.Join(", ", g.Select(r => r.Version))}")),
                new Impact(DiskBytes: (ulong)duplicated.SelectMany(g => g).Sum(r => (decimal)(r.SizeBytes ?? 0))),
                [ReliabilityCheck.InstalledApps]);
    }
}

// ============================================================================ sistema

public sealed class BatteryCheck(Func<CancellationToken, IReadOnlyList<BatteryHealth>>? source = null)
    : DataHealthCheck<IReadOnlyList<BatteryHealth>>(source)
{
    public override string Id => "system.battery";
    public override string Name => "Batería";
    public override DiagnosticCategory Category => DiagnosticCategory.Sistema;

    protected override IReadOnlyList<BatteryHealth> Read(CancellationToken ct) => BatteryReader.Read();

    protected override IEnumerable<Finding> Evaluate(IReadOnlyList<BatteryHealth> data, DiagnosticContext ctx) => Evaluate(data);

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<BatteryHealth> batteries)
    {
        foreach (var b in batteries.Where(b => b.WearPercent >= 20))
            yield return new Finding("system.battery.wear", b.WearPercent >= 40 ? Severity.Warning : Severity.Suggestion,
                $"La batería ha perdido un {b.WearPercent:F0} % de su capacidad",
                $"Ahora carga hasta {b.FullChargeCapacityMWh / 1000.0:F1} Wh de los {b.DesignedCapacityMWh / 1000.0:F1} Wh que tenía de fábrica" +
                (b.CycleCount is { } c ? $", tras {c} ciclos de carga." : ".") +
                " Todas las baterías se desgastan; a partir del 40 % la autonomía se nota mucho.",
                "Si el portátil lo permite, limita la carga al 80 % en la aplicación del fabricante para que dure más. Con un desgaste alto, la solución es cambiarla.",
                b.Name, Remedies: [Remedy.Settings("Abrir Batería", "ms-settings:batterysaver")]);
    }
}

/// <summary>Opciones de Windows y si el equipo tiene batería (para no sugerir lo mismo a un portátil).</summary>
public sealed record SettingsData(WindowsSettings Settings, bool HasBattery);

public sealed class WindowsSettingsCheck(Func<CancellationToken, SettingsData>? source = null) : DataHealthCheck<SettingsData>(source)
{
    public override string Id => "system.settings";
    public override string Name => "Opciones de rendimiento de Windows";
    public override DiagnosticCategory Category => DiagnosticCategory.Sistema;

    protected override SettingsData Read(CancellationToken ct) => new(WindowsSettingsReader.Read(), BatteryReader.Read().Count > 0);

    protected override IEnumerable<Finding> Evaluate(SettingsData data, DiagnosticContext ctx) => Evaluate(data);

    public static IEnumerable<Finding> Evaluate(SettingsData data)
    {
        var s = data.Settings;
        if (s.PowerPlan == PowerPlanKind.PowerSaver && !data.HasBattery)
            yield return new Finding("system.settings.power-saver", Severity.Suggestion,
                "El plan de energía es «Ahorro de energía» en un equipo de sobremesa",
                "Este plan limita la frecuencia del procesador para gastar menos. En un sobremesa casi no ahorra y hace que todo vaya más lento.",
                "Elige «Equilibrado» en Configuración → Sistema → Inicio/apagado y batería → Modo de energía (o en Panel de control → Opciones de energía).",
                s.PowerPlanName,
                Remedies: [new Remedy(RemedyKind.SetBalancedPower, "Cambiar a Equilibrado…"), Remedy.Settings("Abrir Modo de energía", "ms-settings:powersleep")]);

        if (s.HvciRunning == true)
            yield return new Finding("system.settings.hvci", Severity.Info,
                "La integridad de memoria (aislamiento del núcleo) está activada",
                "Protege el núcleo de Windows frente a controladores maliciosos o vulnerables usando virtualización. A cambio, en algunos " +
                "juegos cuesta unos pocos FPS (normalmente menos de un 5 %).",
                "Recomendamos dejarla activada. Solo si juegas y aceptas el riesgo, se desactiva en Seguridad de Windows → Seguridad del " +
                "dispositivo → Aislamiento del núcleo.",
                Remedies: [Remedy.Settings("Abrir Aislamiento del núcleo", "windowsdefender://coreisolation")]);

        if (s.GameModeEnabled == false)
            yield return new Finding("system.settings.game-mode", Severity.Info,
                "El Modo juego está desactivado",
                "Con el Modo juego, Windows da prioridad al juego y evita instalar actualizaciones o mostrar notificaciones mientras juegas.",
                "Se activa en Configuración → Juegos → Modo juego.",
                Remedies: [new Remedy(RemedyKind.EnableGameMode, "Activar el Modo juego…"), Remedy.Settings("Abrir Modo juego", "ms-settings:gaming-gamemode")]);

        if (s.HagsEnabled == false)
            yield return new Finding("system.settings.hags", Severity.Info,
                "La programación de GPU acelerada por hardware está desactivada",
                "Deja que la gráfica gestione su propia memoria de vídeo. Algunas funciones, como la generación de fotogramas de NVIDIA (DLSS 3), la necesitan.",
                "Se activa en Configuración → Sistema → Pantalla → Gráficos → Configuración de gráficos predeterminada (hace falta reiniciar).",
                Remedies: [Remedy.Settings("Abrir Gráficos", "ms-settings:display-advancedgraphics")]);
    }
}

public sealed class GpuDriverCheck : SyncHealthCheck
{
    public override string Id => "system.gpu-driver";
    public override string Name => "Controlador de la tarjeta gráfica";
    public override DiagnosticCategory Category => DiagnosticCategory.Sistema;

    protected override IEnumerable<Finding> Evaluate(DiagnosticContext ctx)
        => Evaluate(ctx.Inventory.Gpus, DateOnly.FromDateTime(DateTime.Today));

    private static IReadOnlyList<Remedy> DriverRemedies(string gpu) =>
        Remedy.GpuDriverPage(gpu) is { } page ? [page] : [Remedy.Settings("Abrir Windows Update", "ms-settings:windowsupdate")];

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<GpuInfo> gpus, DateOnly today)
    {
        var several = GpuKinds.IsHybrid(gpus);
        foreach (var g in gpus)
        {
            if (g.Kind == GpuKind.Basic)
            {
                yield return new Finding("system.gpu-driver.missing", Severity.Warning,
                    "La tarjeta gráfica funciona sin su controlador",
                    "Windows está usando el adaptador de pantalla básico: sin aceleración 3D, sin vídeo acelerado y con resoluciones limitadas.",
                    "Descarga e instala el controlador desde la web de NVIDIA, AMD o Intel (o la del fabricante del portátil).",
                    g.Name, Remedies: DriverRemedies(g.Name));
                continue;
            }
            if (g.DriverDate is not { } date) continue;
            var days = today.DayNumber - DateOnly.FromDateTime(date).DayNumber;
            if (days <= 365) continue;

            var age = ChromiumAge.Describe(days)["de hace ".Length..];
            var which = (several, g.Kind) switch
            {
                (true, GpuKind.Integrated) => "de la gráfica integrada",
                (true, GpuKind.Dedicated) => "de la gráfica dedicada",
                _ => "de la gráfica",
            };
            // Con dos gráficas, la integrada suele dibujar el escritorio, el navegador y el vídeo, y la dedicada entra en juegos
            // y programas pesados: las dos importan, pero para cosas distintas.
            var role = (several, g.Kind) switch
            {
                (true, GpuKind.Integrated) => " En tu equipo es la que dibuja el escritorio, el navegador y el vídeo; la dedicada entra en juegos y programas pesados.",
                (true, GpuKind.Dedicated) => " Es la que usan los juegos y los programas pesados.",
                _ => "",
            };
            yield return new Finding("system.gpu-driver.old", Severity.Suggestion,
                $"El controlador {which} es de hace {age}",
                $"Versión {g.DriverVersion} del {date.ToString("d MMM yyyy", CultureInfo.GetCultureInfo("es-ES"))}. Los controladores nuevos corrigen " +
                "fallos y cuelgues y mejoran el rendimiento en juegos recientes." + role,
                g.Kind == GpuKind.Integrated
                    ? "Descarga el último desde la web del fabricante de la gráfica. En portátiles, mira antes en la web del fabricante del " +
                      "equipo: a veces trae uno adaptado a tu modelo (brillo, ahorro de batería, cambio entre gráficas)."
                    : "Descarga el último desde la web de NVIDIA, AMD o Intel. En portátiles, a veces conviene usar el del fabricante del equipo.",
                GpuKinds.Describe(g, gpus), Remedies: DriverRemedies(g.Name));
        }
    }
}
