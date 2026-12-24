using System.Text;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Formatting;
using PCHealth.Core.Inventory;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;
using PCHealth.Cli;
using static PCHealth.Cli.ConsoleUi;

Console.OutputEncoding = Encoding.UTF8;
SpanishCulture.Apply();

// Comandos:  pchealth [salud]                      → inventario + SMART + diagnóstico (por defecto)
//            pchealth diagnostico [--json]         → solo el diagnóstico
//            pchealth navegadores [--json]         → apps con su propia copia de Chromium
//            pchealth espacio <ruta> [--top N] [--profundidad N] [--antiguos MESES] [--duplicados] [--comparar]
//            pchealth sensores [--segundos N]       → temperaturas, cargas, ventiladores y voltajes
//            pchealth historial                    → puntuación y ocupación de los últimos 30 días y tendencias
//            pchealth servicio estado|instalar|desinstalar [--ruta CARPETA] → servicio en segundo plano
//            pchealth basura                       → temporales, cachés y otros sitios que crecen sin avisar
//            pchealth acciones [--max N]           → lo último que ha hecho el modo de acciones
//            pchealth velocidad <unidad> [--ligero] → prueba de velocidad del disco
//            pchealth red [--descarga] [--ligero] → conexiones activas y prueba de conexión
//            pchealth version                      → versión instalada y si hay una nueva
if (args.Length > 0 && args[0].Equals("espacio", StringComparison.OrdinalIgnoreCase))
    return await SpaceCommand.RunAsync(args[1..]);

if (args.Length > 0 && args[0] is var cmd &&
    (cmd.Equals("diagnostico", StringComparison.OrdinalIgnoreCase) || cmd.Equals("diagnóstico", StringComparison.OrdinalIgnoreCase)))
    return await DiagnosticsCommand.RunAsync(args[1..]);

if (args.Length > 0 && args[0].Equals("sensores", StringComparison.OrdinalIgnoreCase))
    return await SensorsCommand.RunAsync(args[1..]);

if (args.Length > 0 && args[0].Equals("historial", StringComparison.OrdinalIgnoreCase))
    return HistoryCommand.Run();

if (args.Length > 0 && args[0].Equals("servicio", StringComparison.OrdinalIgnoreCase))
    return ServiceCommand.Run(args[1..]);

if (args.Length > 0 && args[0].Equals("basura", StringComparison.OrdinalIgnoreCase))
    return JunkCommand.Run();

if (args.Length > 0 && args[0].Equals("velocidad", StringComparison.OrdinalIgnoreCase))
    return await SpeedCommand.RunAsync(args[1..]);
if (args.Length > 0 && args[0].Equals("red", StringComparison.OrdinalIgnoreCase))
    return await NetCommand.RunAsync(args[1..]);

if (args.Length > 0 && args[0] is "version" or "versión" or "--version")
    return await InfoCommands.VersionAsync();

if (args.Length > 0 && args[0].Equals("acciones", StringComparison.OrdinalIgnoreCase))
    return InfoCommands.Actions(args[1..]);

if (args.Length > 0 && args[0].Equals("navegadores", StringComparison.OrdinalIgnoreCase))
    return ChromiumCommand.Run(args[1..]);

if (args.Length > 0 && !args[0].Equals("salud", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("Uso: pchealth [salud] | pchealth diagnostico [--json] | pchealth navegadores [--json] | pchealth sensores [--segundos N] | pchealth historial | pchealth servicio estado|instalar|desinstalar | pchealth basura | pchealth acciones [--max N] | pchealth velocidad <unidad> [--ligero] | pchealth red [--descarga] [--ligero] | pchealth version | pchealth espacio <ruta> [--top N] [--profundidad N] [--antiguos MESES] [--duplicados] [--comparar]");
    return 1;
}

var ctx = DiagnosticContext.Collect();
var inv = ctx.Inventory;

Header($"PCHealth · {inv.ComputerName}");
Console.WriteLine($"  Sistema: {inv.OperatingSystem}");
Console.WriteLine($"  Fecha:   {inv.CollectedAt:g}");

Header("Procesador");
if (inv.Cpu is { } cpu)
{
    Console.WriteLine($"  {cpu.Name}");
    Console.WriteLine($"  {cpu.Cores} núcleos / {cpu.LogicalProcessors} hilos · {cpu.MaxClockMHz} MHz" +
                      (cpu.LoadPercent is { } load ? $" · carga {load}%" : ""));
}

Header("Memoria");
if (inv.Memory is { } mem)
{
    Console.WriteLine($"  {Bar(mem.UsedPercent)} {ByteSize.Format(mem.UsedBytes)} de {ByteSize.Format(mem.TotalBytes)} en uso");
    if (mem.SlotCount is { } slots)
        Console.WriteLine($"  {mem.Modules.Count} de {slots} ranuras ocupadas");
    foreach (var m in mem.Modules)
    {
        var speed = m.RatedSpeedMHz > m.SpeedMHz ? $"{m.SpeedMHz} MT/s (admite {m.RatedSpeedMHz})" : $"{m.SpeedMHz} MT/s";
        Console.WriteLine($"  · {m.Slot,-20} {ByteSize.Format(m.CapacityBytes),-9} {speed}  {m.Manufacturer} {m.PartNumber}");
    }
}

Header("Gráficos");
foreach (var g in inv.Gpus)
    Console.WriteLine($"  {g.Name}" + (g.AdapterRamBytes is { } vram ? $" · {ByteSize.Format(vram)}" : "") +
                      $" · driver {g.DriverVersion}");

Header("Discos físicos");
if (!ctx.HasElevatedData)
    WriteColored("  ⚠ Sin permisos de administrador: la lectura SMART puede ser parcial o fallar.\n", ConsoleColor.DarkYellow);

foreach (var d in inv.Disks)
{
    var smart = ctx.SmartFor(d.DiskNumber);
    Console.Write($"  [{d.DiskNumber}] {d.Model}  ");
    if (smart is { IsAvailable: true })
        WriteColored(LevelText(smart.Health), LevelColor(smart.Health.Level));
    else
        WriteColored(HealthText(d.Health) + " (según Windows)", HealthColor(d.Health));
    Console.WriteLine();
    Console.WriteLine($"      {d.MediaType} · {d.BusType} · {ByteSize.Format(d.SizeBytes)} · firmware {d.FirmwareVersion} · estado {d.OperationalStatus}");
    Console.WriteLine($"      Nº serie: {d.SerialNumber}");
    foreach (var v in inv.Volumes.Where(v => v.DiskNumber == d.DiskNumber))
        PrintVolume(v, indent: "      ");

    if (smart is not null) PrintSmart(smart);
    Console.WriteLine();
}

var orphanVolumes = inv.Volumes.Where(v => v.DiskNumber is null || inv.Disks.All(d => d.DiskNumber != v.DiskNumber)).ToList();
if (orphanVolumes.Count > 0)
{
    Header("Otras unidades");
    foreach (var v in orphanVolumes) PrintVolume(v, indent: "  ");
}

Header("Diagnóstico");
DiagnosticsCommand.PrintReport((await DiagnosticRunner.CreateDefault().RunAsync(ctx))
    .WithoutDismissed(PCHealth.Core.Actions.AppSettings.Load().DismissedFindings, out _));

if (ctx.CollectionErrors.Count > 0)
{
    Header("Avisos");
    foreach (var e in ctx.CollectionErrors) WriteColored($"  {e}\n", ConsoleColor.DarkYellow);
}

Console.WriteLine();
return 0;

// ---------- utilidades de presentación ----------

static void PrintSmart(SmartReport r)
{
    const string ind = "      ";
    if (!r.IsAvailable)
    {
        WriteColored($"{ind}SMART no disponible: {r.Error}\n", ConsoleColor.DarkGray);
        return;
    }

    var parts = new List<string>();
    if (r.TemperatureCelsius is { } t) parts.Add($"{t} °C");
    if (r.PowerOnHours is { } h) parts.Add($"{h:N0} h encendido ({h / 24.0 / 365:F1} años)");
    if (r.PowerCycles is { } c) parts.Add($"{c:N0} encendidos");
    Console.WriteLine($"{ind}SMART: {string.Join(" · ", parts)}");

    foreach (var reason in r.Health.Reasons)
        WriteColored($"{ind}  ! {reason}\n", LevelColor(r.Health.Level));

    if (r.Nvme is { } n)
    {
        Console.WriteLine($"{ind}Vida usada {n.PercentageUsed}% · reserva {n.AvailableSparePercent}% (umbral {n.AvailableSpareThresholdPercent}%)");
        Console.WriteLine($"{ind}Leído {ByteSize.Format(n.BytesRead)} · escrito {ByteSize.Format(n.BytesWritten)}");
        Console.WriteLine($"{ind}Apagados inseguros {n.UnsafeShutdowns:N0} · errores de medio {n.MediaErrors:N0} · entradas de log de error {n.ErrorLogEntries:N0}");
    }

    if (r.AtaAttributes.Count > 0)
    {
        WriteColored($"{ind} ID  Atributo                            Actual  Peor  Umbral  Raw\n", ConsoleColor.DarkGray);
        foreach (var a in r.AtaAttributes)
        {
            var line = $"{ind} {a.Id:X2}  {a.Name,-34} {a.Current,6} {a.Worst,5} {a.Threshold,7}  {a.Raw}";
            var critical = a.Id is AtaAttributeNames.ReallocatedSectors or AtaAttributeNames.CurrentPendingSectors
                or AtaAttributeNames.OfflineUncorrectable;
            var color = a.IsFailing ? ConsoleColor.Red
                : critical && (a.Raw & 0xFFFF_FFFF) > 0 ? ConsoleColor.Yellow
                : Console.ForegroundColor;
            WriteColored(line + "\n", color);
        }
    }
}

static string LevelText(HealthAssessment h)
{
    var pct = h.HealthPercent is { } p ? $" ({p}%)" : "";
    return h.Level switch
    {
        HealthLevel.Good => $"● Bueno{pct}",
        HealthLevel.Caution => $"● Precaución{pct}",
        HealthLevel.Bad => $"● Malo{pct}",
        _ => "● Desconocido",
    };
}

static ConsoleColor LevelColor(HealthLevel l) => l switch
{
    HealthLevel.Good => ConsoleColor.Green,
    HealthLevel.Caution => ConsoleColor.Yellow,
    HealthLevel.Bad => ConsoleColor.Red,
    _ => ConsoleColor.Gray,
};

static void PrintVolume(VolumeInfo v, string indent)
{
    var name = string.IsNullOrEmpty(v.Label) ? v.DriveLetter : $"{v.DriveLetter} ({v.Label})";
    Console.Write($"{indent}{name,-22} ");
    WriteColored(Bar(v.UsedPercent), v.UsedPercent >= 90 ? ConsoleColor.Red : v.UsedPercent >= 75 ? ConsoleColor.Yellow : ConsoleColor.Green);
    Console.WriteLine($" {v.UsedPercent,5:F1}%  libres {ByteSize.Format(v.FreeBytes)} de {ByteSize.Format(v.TotalBytes)} · {v.FileSystem}");
}

static string HealthText(WindowsHealthStatus h) => h switch
{
    WindowsHealthStatus.Healthy => "● Correcto",
    WindowsHealthStatus.Warning => "● Advertencia",
    WindowsHealthStatus.Unhealthy => "● Mal estado",
    _ => "● Desconocido",
};

static ConsoleColor HealthColor(WindowsHealthStatus h) => h switch
{
    WindowsHealthStatus.Healthy => ConsoleColor.Green,
    WindowsHealthStatus.Warning => ConsoleColor.Yellow,
    WindowsHealthStatus.Unhealthy => ConsoleColor.Red,
    _ => ConsoleColor.Gray,
};
