using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth espacio &lt;ruta&gt; [--top N] [--profundidad N]</summary>
internal static class SpaceCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var path = args.FirstOrDefault(a => !a.StartsWith("--"));
        var top = IntOption(args, "--top", 15);
        var depth = IntOption(args, "--profundidad", 2);
        if (path is null)
        {
            Console.WriteLine("Uso: pchealth espacio <ruta> [--top N] [--profundidad N]");
            return 1;
        }
        // "C:" a secas significa "carpeta actual de C:"; el usuario casi siempre quiere la raíz.
        if (path.Length == 2 && path[1] == ':') path += "\\";

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var scanner = new DiskScanner();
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
        PrintTree(result.Root, depth);
        PrintExtensions(result.Root, top);
        PrintLargestFiles(result.Root, top);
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

    private static void PrintLargestFiles(FsNode root, int top)
    {
        Header($"Los {top} archivos más grandes");
        var width = Console.IsOutputRedirected ? 200 : Math.Max(40, Console.WindowWidth - 16);
        foreach (var f in SpaceAnalysis.LargestFiles(root, top))
            Console.WriteLine($"  {ByteSize.Format((ulong)f.Size),9}  {Ellipsis(f.FullPath, width)}");
    }

    private static int IntOption(string[] args, string name, int fallback)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var v) && v > 0 ? v : fallback;
    }
}
