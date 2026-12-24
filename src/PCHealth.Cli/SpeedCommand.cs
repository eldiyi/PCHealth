using PCHealth.Core.Diagnostics;
using PCHealth.Core.Formatting;
using PCHealth.Core.Performance;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth velocidad &lt;unidad&gt; [--ligero]: prueba de velocidad del disco de esa unidad.</summary>
internal static class SpeedCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var drive = args.FirstOrDefault(a => !a.StartsWith("--"));
        var light = args.Contains("--ligero", StringComparer.OrdinalIgnoreCase);
        if (drive is null || drive.Length < 1 || !char.IsAsciiLetter(drive[0]))
        {
            Console.WriteLine("Uso: pchealth velocidad <unidad> [--ligero]   (por ejemplo: pchealth velocidad C:)");
            Console.WriteLine("  Escribe un archivo de prueba de 1 GB (256 MB con --ligero), lo lee y lo borra al terminar.");
            return 1;
        }
        var letter = char.ToUpperInvariant(drive[0]) + ":";

        var ctx = DiagnosticContext.Collect();
        var volume = ctx.Inventory.Volumes.FirstOrDefault(v => v.DriveLetter.StartsWith(letter, StringComparison.OrdinalIgnoreCase));
        if (volume is null)
        {
            Console.WriteLine($"No se encuentra la unidad {letter}.");
            return 1;
        }
        var disk = ctx.Inventory.Disks.FirstOrDefault(d => d.DiskNumber == volume.DiskNumber);
        Header($"Velocidad de {letter} · {disk?.Model ?? "disco desconocido"}");
        Console.WriteLine($"  Archivo de prueba: {ByteSize.Format((ulong)DiskBenchmark.SizeFor(volume.FreeBytes, light))} (se borra al terminar; Ctrl+C para cancelar)");

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        try
        {
            var r = await DiskBenchmark.RunAsync(letter + "\\", volume.FreeBytes, light, disk?.MediaType ?? Core.Models.DiskMediaType.Unknown,
                new Progress<string>(s => Console.WriteLine($"  {s}")), cts.Token);
            Console.WriteLine();
            Console.WriteLine($"  Leer archivos grandes     {r.ReadMBs,9:N0} MB/s");
            Console.WriteLine($"  Escribir archivos grandes {r.WriteMBs,9:N0} MB/s");
            Console.WriteLine($"  Leer archivos pequeños    {r.SmallReadMBs,9:N1} MB/s");
            if (disk is not null)
            {
                var v = DiskBenchmark.Judge(r, disk.BusType, disk.MediaType, ctx.Storage.PcieLinks.GetValueOrDefault(disk.DiskNumber));
                Console.WriteLine();
                Console.WriteLine($"  {v.Summary}");
                Console.WriteLine($"  {v.Detail}");
            }
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("  Prueba cancelada. El archivo de prueba se ha borrado.");
            return 2;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.WriteLine($"  {ex.Message}");
            return 1;
        }
    }
}
