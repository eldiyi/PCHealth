using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth espacio &lt;ruta&gt; [--top N] [--profundidad N] [--antiguos MESES] [--min MB] [--duplicados] [--comparar]</summary>
internal static class SpaceCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var path = args.FirstOrDefault(a => !a.StartsWith("--"));
        var top = IntOption(args, "--top", 15);
        var depth = IntOption(args, "--profundidad", 2);
        var olderMonths = IntOption(args, "--antiguos", 0);
        var minMb = IntOption(args, "--min", 0);
        var duplicates = args.Contains("--duplicados", StringComparer.OrdinalIgnoreCase);
        var compare = args.Contains("--comparar", StringComparer.OrdinalIgnoreCase);
        if (path is null)
        {
            Console.WriteLine("Uso: pchealth espacio <ruta> [--top N] [--profundidad N] [--antiguos MESES] [--min MB] [--duplicados] [--comparar]");
            Console.WriteLine("  --antiguos 12   solo archivos sin modificar en el último año");
            Console.WriteLine("  --duplicados    busca archivos de más de 1 MB con el mismo contenido");
            Console.WriteLine("  --comparar      en la raíz de una unidad NTFS, mide la MFT frente al recorrido normal (administrador)");
            return 1;
        }
        // "C:" a secas significa "carpeta actual de C:"; el usuario casi siempre quiere la raíz.
        if (path.Length == 2 && path[1] == ':') path += "\\";

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var scanner = new DiskScanner { PreferMft = true };
        Header($"Analizando {Path.GetFullPath(path)}");
        Console.WriteLine("  (Ctrl+C para detener y ver lo escaneado hasta ahora)");

        var scanTask = scanner.ScanAsync(path, cts.Token);
        await ShowProgressAsync(scanner, scanTask);
        ScanResult result;
        try
        {
            result = await scanTask;
        }
        catch (DirectoryNotFoundException)
        {
            WriteColored($"  No existe la carpeta: {path}\n", ConsoleColor.Red);
            return 1;
        }

        PrintSummary(result);
        if (scanner.UsedMft) WriteColored("  Leído directamente de la MFT\n", ConsoleColor.DarkGray);
        else if (scanner.MftFallbackReason is { } why) WriteColored($"  Sin lectura de la MFT: {why}\n", ConsoleColor.DarkGray);
        PrintTree(result.Root, depth);
        PrintExtensions(result.Root, top);
        PrintLargestFiles(result.Root, top, minMb * 1024L * 1024, olderMonths);
        if (duplicates) await PrintDuplicatesAsync(result.Root, top, cts.Token);
        if (compare) await CompareAsync(path, result, scanner, cts.Token);
        Console.WriteLine();
        return 0;
    }

    private static async Task ShowProgressAsync(DiskScanner s, Task scan)
    {
        if (Console.IsOutputRedirected)
        {
            await Task.WhenAny(scan);
            return;
        }

        var width = Math.Max(40, Console.WindowWidth - 1);
        while (!scan.IsCompleted)
        {
            var line = $"  {s.FilesScanned:N0} archivos · {s.DirectoriesScanned:N0} carpetas · {ByteSize.Format((ulong)s.BytesScanned)} · ";
            line += Ellipsis(s.CurrentPath, Math.Max(10, width - line.Length));
            Console.Write("\r" + line.PadRight(width));
            await Task.WhenAny(scan, Task.Delay(150));
        }
        Console.Write("\r" + new string(' ', width) + "\r");
    }

    private static void PrintSummary(ScanResult r)
    {
        if (r.Cancelled) WriteColored("  ⚠ Escaneo detenido: los datos son parciales.\n", ConsoleColor.Yellow);

        var speed = r.Elapsed.TotalSeconds > 0 ? r.Files / r.Elapsed.TotalSeconds : 0;
        Console.WriteLine($"  Total: {ByteSize.Format((ulong)r.Root.Size)} en {r.Files:N0} archivos y {r.Directories:N0} carpetas");
        Console.WriteLine($"  Tiempo: {r.Elapsed.TotalSeconds:F1} s ({speed:N0} archivos/s)");
        if (r.InaccessibleDirectories > 0)
            WriteColored($"  {r.InaccessibleDirectories:N0} carpetas sin permiso de lectura (ejecuta como administrador para incluirlas)\n",
                ConsoleColor.DarkYellow);

        // Si es la raíz de una unidad, comparamos con lo que dice Windows que está ocupado.
        var root = r.Root.FullPath;
        if (Path.GetPathRoot(root) is { } driveRoot && string.Equals(driveRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            var drive = new DriveInfo(driveRoot);
            var used = drive.TotalSize - drive.TotalFreeSpace;
            var gap = used - r.Root.Size;
            Console.WriteLine($"  Ocupado según Windows: {ByteSize.Format((ulong)used)}" +
                              (gap > 0 ? $" · sin contabilizar: {ByteSize.Format((ulong)gap)} (metadatos NTFS, puntos de restauración, carpetas protegidas)" : ""));
        }
    }

    private static void PrintTree(FsNode root, int maxDepth)
    {
        Header("Carpetas y archivos más grandes");
        PrintChildren(root, 1, maxDepth);
    }

    private static void PrintChildren(FsNode node, int level, int maxDepth)
    {
        var limit = level == 1 ? 12 : 6;
        var indent = new string(' ', 2 + (level - 1) * 4);
        var shown = node.Children.Take(limit).ToList();

        foreach (var c in shown)
        {
            var name = c.IsDirectory ? c.Name + "\\" : c.Name;
            if (c.IsLink) name += "  (enlace, no recorrido)";
            if (c.IsInaccessible) name += "  (sin acceso)";

            Console.Write($"{indent}{Bar(c.PercentOfParent, 10)} {ByteSize.Format((ulong)c.Size),9} {c.PercentOfParent,5:F1}%  ");
            WriteColored(name + "\n", c.IsDirectory ? ConsoleColor.White : ConsoleColor.Gray);

            if (c.IsDirectory && level < maxDepth && c.Children.Count > 0)
                PrintChildren(c, level + 1, maxDepth);
        }

        var rest = node.Children.Skip(limit).ToList();
        if (rest.Count > 0)
        {
            var restSize = rest.Sum(x => x.Size);
            WriteColored($"{indent}{"",12} {ByteSize.Format((ulong)restSize),9}         … y {rest.Count:N0} {(rest.Count == 1 ? "elemento" : "elementos")} más\n", ConsoleColor.DarkGray);
        }
    }

    private static void PrintExtensions(FsNode root, int top)
    {
        Header("Espacio por tipo de archivo");
        var stats = SpaceAnalysis.ByExtension(root);
        foreach (var s in stats.Take(top))
        {
            var pct = root.Size > 0 ? 100.0 * s.TotalBytes / root.Size : 0;
            Console.WriteLine($"  {Bar(pct, 10)} {ByteSize.Format((ulong)s.TotalBytes),9} {pct,5:F1}%  {s.Extension,-16} {s.FileCount,10:N0} archivos");
        }
    }

    private static void PrintLargestFiles(FsNode root, int top, long minBytes, int olderMonths)
    {
        DateTime? since = olderMonths > 0 ? DateTime.UtcNow.AddMonths(-olderMonths) : null;
        Header(since is null ? $"Los {top} archivos más grandes" : $"Los {top} archivos más grandes sin tocar en {olderMonths} meses");
        var width = Console.IsOutputRedirected ? 200 : Math.Max(40, Console.WindowWidth - 30);
        var files = SpaceAnalysis.LargestFiles(root, top, minBytes, since);
        if (files.Count == 0) Console.WriteLine("  Ningún archivo cumple el filtro.");
        foreach (var f in files)
            Console.WriteLine($"  {ByteSize.Format((ulong)f.Size),9}  {f.LastWriteUtc.ToLocalTime():dd/MM/yyyy}  {Ellipsis(f.FullPath, width)}");
    }

    private static async Task PrintDuplicatesAsync(FsNode root, int top, CancellationToken ct)
    {
        Header("Archivos duplicados (más de 1 MB)");
        var finder = new DuplicateFinder();
        var task = finder.FindAsync(root, ct);
        if (!Console.IsOutputRedirected)
            while (!task.IsCompleted)
            {
                Console.Write($"\r  {finder.Stage}: {finder.FilesDone:N0}/{finder.FilesTotal:N0} · {ByteSize.Format((ulong)finder.BytesRead)} leídos   ");
                await Task.WhenAny(task, Task.Delay(200));
            }
        var r = await task;
        if (!Console.IsOutputRedirected) Console.Write("\r" + new string(' ', 70) + "\r");
        if (r.Cancelled) WriteColored("  ⚠ Búsqueda detenida: resultados parciales.\n", ConsoleColor.Yellow);
        Console.WriteLine($"  {r.Groups.Count:N0} grupos · se liberarían {ByteSize.Format((ulong)r.WastedBytes)} · {r.Elapsed.TotalSeconds:F1} s" +
                          (r.HardLinksSkipped > 0 ? $" · {r.HardLinksSkipped:N0} enlaces duros descartados" : "") +
                          (r.Unreadable > 0 ? $" · {r.Unreadable:N0} sin leer" : ""));
        var width = Console.IsOutputRedirected ? 200 : Math.Max(40, Console.WindowWidth - 8);
        foreach (var g in r.Groups.Take(top))
        {
            WriteColored($"  {g.Files.Count} × {ByteSize.Format((ulong)g.Size)} (sobran {ByteSize.Format((ulong)g.WastedBytes)})\n", ConsoleColor.White);
            foreach (var f in g.Files.Take(6)) Console.WriteLine($"      {Ellipsis(f.FullPath, width)}");
            if (g.Files.Count > 6) WriteColored($"      … y {g.Files.Count - 6} más\n", ConsoleColor.DarkGray);
        }
    }

    /// <summary>Mide el recorrido normal frente a la lectura de la MFT sobre la misma unidad.</summary>
    private static async Task CompareAsync(string path, ScanResult first, DiskScanner firstScanner, CancellationToken ct)
    {
        Header("Comparación MFT / recorrido normal");
        if (!MftScanner.IsNtfsVolumeRoot(path))
        {
            Console.WriteLine("  Solo se puede comparar en la raíz de una unidad NTFS (p. ej. C:\\).");
            return;
        }
        var other = new DiskScanner { PreferMft = !firstScanner.UsedMft };
        var second = await other.ScanAsync(path, ct);
        var (mft, normal) = firstScanner.UsedMft ? (first, second) : other.UsedMft ? (second, first) : (null, first);
        if (mft is null)
        {
            Console.WriteLine($"  No se pudo leer la MFT: {other.MftFallbackReason ?? firstScanner.MftFallbackReason}");
            return;
        }
        Console.WriteLine($"  MFT:       {mft.Elapsed.TotalSeconds,6:F1} s · {mft.Files,12:N0} archivos · {ByteSize.Format((ulong)mft.Root.Size)}");
        Console.WriteLine($"  Recorrido: {normal.Elapsed.TotalSeconds,6:F1} s · {normal.Files,12:N0} archivos · {ByteSize.Format((ulong)normal.Root.Size)}");
        Console.WriteLine("  (la MFT cuenta una vez los archivos con varios enlaces duros y ve carpetas protegidas;");
        Console.WriteLine("   si esto se lanza desde una app empaquetada (MSIX), el recorrido ve AppData virtualizado y cuenta doble)");

        // Dónde están las diferencias: bajamos por el árbol hasta la carpeta que concentra cada una.
        var spots = new List<(string Path, long Diff)>();
        DiffHotspots(mft.Root, normal.Root, mft.Root.FullPath, spots);
        if (spots.Count == 0) return;
        Console.WriteLine("  Dónde se separan (archivos MFT − recorrido):");
        foreach (var (p, d) in spots.OrderByDescending(s => Math.Abs(s.Diff)).Take(12))
            Console.WriteLine($"    {d,10:+#,0;-#,0}  {p}");
    }

    private static void DiffHotspots(FsNode? m, FsNode? n, string path, List<(string, long)> spots)
    {
        var diff = (m?.FileCount ?? 0) - (n?.FileCount ?? 0);
        if (Math.Abs(diff) < 500) return;
        var names = (m?.Children ?? []).Concat(n?.Children ?? []).Where(c => c.IsDirectory)
            .Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase);
        var children = names.Select(name => (
            Name: name,
            M: m?.Children.FirstOrDefault(c => c.IsDirectory && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)),
            N: n?.Children.FirstOrDefault(c => c.IsDirectory && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
            .Select(c => (c.Name, c.M, c.N, Diff: (c.M?.FileCount ?? 0) - (c.N?.FileCount ?? 0)))
            .Where(c => Math.Abs(c.Diff) * 2 >= Math.Abs(diff) / 4 && Math.Abs(c.Diff) >= 500)
            .ToList();
        // Si ninguna subcarpeta explica una parte importante, la diferencia está aquí mismo (o muy repartida).
        if (children.Count == 0 || children.Sum(c => Math.Abs(c.Diff)) * 2 < Math.Abs(diff))
        {
            spots.Add((path, diff));
            return;
        }
        foreach (var c in children) DiffHotspots(c.M, c.N, Path.Combine(path, c.Name), spots);
    }

    private static int IntOption(string[] args, string name, int fallback)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var v) && v > 0 ? v : fallback;
    }
}
