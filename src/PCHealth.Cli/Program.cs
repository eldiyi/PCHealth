using System.Text;
using PCHealth.Core.Formatting;
using PCHealth.Core.Inventory;
using PCHealth.Core.Models;

Console.OutputEncoding = Encoding.UTF8;

var collector = new InventoryCollector();
var inv = collector.Collect();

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
    foreach (var m in mem.Modules)
        Console.WriteLine($"  · {m.Slot,-20} {ByteSize.Format(m.CapacityBytes),-9} {m.SpeedMHz} MHz  {m.Manufacturer} {m.PartNumber}");
}

Header("Gráficos");
foreach (var g in inv.Gpus)
    Console.WriteLine($"  {g.Name} · driver {g.DriverVersion}");

Header("Discos físicos");
foreach (var d in inv.Disks)
{
    Console.Write($"  [{d.DiskNumber}] {d.Model}  ");
    WriteColored(HealthText(d.Health), HealthColor(d.Health));
    Console.WriteLine();
    Console.WriteLine($"      {d.MediaType} · {d.BusType} · {ByteSize.Format(d.SizeBytes)} · firmware {d.FirmwareVersion} · estado {d.OperationalStatus}");
    Console.WriteLine($"      Nº serie: {d.SerialNumber}");
    foreach (var v in inv.Volumes.Where(v => v.DiskNumber == d.DiskNumber))
        PrintVolume(v, indent: "      ");
}

var orphanVolumes = inv.Volumes.Where(v => v.DiskNumber is null || inv.Disks.All(d => d.DiskNumber != v.DiskNumber)).ToList();
if (orphanVolumes.Count > 0)
{
    Header("Otras unidades");
    foreach (var v in orphanVolumes) PrintVolume(v, indent: "  ");
}

if (collector.Errors.Count > 0)
{
    Header("Avisos");
    foreach (var e in collector.Errors) WriteColored($"  {e}\n", ConsoleColor.DarkYellow);
}

Console.WriteLine();
return;

// ---------- utilidades de presentación ----------

static void Header(string title)
{
    Console.WriteLine();
    WriteColored($"== {title} ==\n", ConsoleColor.Cyan);
}

static void PrintVolume(VolumeInfo v, string indent)
{
    var name = string.IsNullOrEmpty(v.Label) ? v.DriveLetter : $"{v.DriveLetter} ({v.Label})";
    Console.Write($"{indent}{name,-22} ");
    WriteColored(Bar(v.UsedPercent), v.UsedPercent >= 90 ? ConsoleColor.Red : v.UsedPercent >= 75 ? ConsoleColor.Yellow : ConsoleColor.Green);
    Console.WriteLine($" {v.UsedPercent,5:F1}%  libres {ByteSize.Format(v.FreeBytes)} de {ByteSize.Format(v.TotalBytes)} · {v.FileSystem}");
}

static string Bar(double percent, int width = 20)
{
    var filled = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100 * width);
    return "[" + new string('█', filled) + new string('░', width - filled) + "]";
}

static void WriteColored(string text, ConsoleColor color)
{
    var previous = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.Write(text);
    Console.ForegroundColor = previous;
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
