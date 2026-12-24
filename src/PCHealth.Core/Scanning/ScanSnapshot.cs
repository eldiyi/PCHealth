using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PCHealth.Core.Scanning;

/// <summary>Lo que ocupaba una carpeta en un análisis.</summary>
public sealed record FolderSize(string Path, long Size);

/// <summary>
/// Resumen de un análisis de espacio para compararlo con el siguiente: el total y las carpetas grandes de los
/// primeros niveles. Pesa unos KB; no guarda nombres de archivos.
/// </summary>
public sealed record ScanSnapshot(string Target, DateTime Time, long Total, IReadOnlyList<FolderSize> Folders);

/// <summary>Una carpeta que ha cambiado de tamaño entre dos análisis.</summary>
public sealed record FolderGrowth(string Path, long Before, long After)
{
    public long Delta => After - Before;
}

/// <summary>Qué ha cambiado desde el último análisis de la misma carpeta o unidad.</summary>
public sealed record ScanComparison(DateTime PreviousTime, long TotalDelta, IReadOnlyList<FolderGrowth> Grown);

public static class ScanSnapshots
{
    /// <summary>Niveles por debajo de la raíz que se guardan (C:\Users\nombre\Descargas es el 3).</summary>
    public const int Depth = 4;

    /// <summary>Carpetas más pequeñas no se guardan: no cambian lo bastante para importar.</summary>
    public const long MinFolderBytes = 20L * 1024 * 1024;

    /// <summary>Lo que tiene que crecer una carpeta para contarlo.</summary>
    public const long MinGrowthBytes = 300L * 1024 * 1024;

    public const int MaxGrown = 5;

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCHealth", "analisis");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Resume un análisis terminado. <paramref name="target"/> es lo que se analizó (una o varias rutas).</summary>
    public static ScanSnapshot Take(FsNode root, string target, DateTime now)
    {
        var folders = new List<FolderSize>();
        void Walk(FsNode node, int depth)
        {
            foreach (var child in node.Children)
            {
                if (!child.IsDirectory || child.IsLink || child.Size < MinFolderBytes) continue;
                if (!child.IsVirtual) folders.Add(new FolderSize(child.FullPath, child.Size));
                if (depth < Depth) Walk(child, depth + 1);
            }
        }
        Walk(root, 1);
        // El espacio que no se ve es una estimación de Windows: no cuenta como crecimiento real.
        // Con "Todos los discos" cuelga de cada unidad, un nivel más abajo.
        var unseen = root.Children.Where(c => c.IsUnseen).Sum(c => c.Size) +
                     root.Children.Where(c => c.IsDirectory).SelectMany(c => c.Children).Where(c => c.IsUnseen).Sum(c => c.Size);
        return new ScanSnapshot(Normalize(target), now, root.Size - unseen, folders);
    }

    /// <summary>
    /// Compara dos análisis de lo mismo. De cada rama que ha crecido se queda con la carpeta más concreta que explica
    /// casi todo el crecimiento: «Descargas +2 GB», no también «Usuarios +2 GB» y «C: +2 GB».
    /// </summary>
    public static ScanComparison Compare(ScanSnapshot before, ScanSnapshot after)
    {
        var old = before.Folders.ToDictionary(f => f.Path, f => f.Size, StringComparer.OrdinalIgnoreCase);
        var grown = after.Folders
            .Select(f => new FolderGrowth(f.Path, old.GetValueOrDefault(f.Path), f.Size))
            .Where(g => g.Delta >= MinGrowthBytes)
            .ToList();
        var explained = grown.Where(g => grown.Any(child =>
                IsInside(child.Path, g.Path) && child.Delta >= g.Delta * 0.8))
            .ToHashSet();
        var top = grown.Where(g => !explained.Contains(g)).OrderByDescending(g => g.Delta).Take(MaxGrown).ToList();
        return new ScanComparison(before.Time, after.Total - before.Total, top);
    }

    /// <summary>
    /// La frase que se enseña en Espacio en disco. Si se analizó una carpeta (<paramref name="baseFolder"/>), las rutas
    /// se acortan a lo que hay dentro de ella; con una unidad entera se dejan completas.
    /// </summary>
    public static string Describe(ScanComparison c, DateTime now, string? baseFolder = null)
    {
        var days = (now.Date - c.PreviousTime.Date).Days;
        var when = days switch { <= 0 => "hoy", 1 => "ayer", _ => $"hace {days} días" };
        var total = Math.Abs(c.TotalDelta) < MinGrowthBytes
            ? "lo ocupado apenas ha cambiado"
            : c.TotalDelta > 0
                ? $"hay {Formatting.ByteSize.Format((ulong)c.TotalDelta)} más ocupados"
                : $"hay {Formatting.ByteSize.Format((ulong)(-c.TotalDelta))} menos ocupados";
        var text = $"Desde el último análisis ({when}) {total}.";
        if (c.Grown.Count == 0) return text;
        var list = c.Grown.Select(g => Shorten(g.Path, baseFolder) + (g.Before == 0 ? " (nueva, " : " (+") +
                                      Formatting.ByteSize.Format((ulong)g.Delta) + ")");
        return text + " Lo que más ha crecido: " + string.Join(", ", list) + ".";
    }

    private static string Shorten(string path, string? baseFolder)
    {
        if (baseFolder is null) return path;
        var folder = baseFolder.TrimEnd('\\');
        return !folder.EndsWith(':') && IsInside(path, folder) ? path[(folder.Length + 1)..] : path;
    }

    private static bool IsInside(string path, string folder) =>
        path.Length > folder.Length && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
        (folder.EndsWith('\\') || path[folder.Length] == '\\');

    public static string Normalize(string target) =>
        string.Join(";", target.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.TrimEnd('\\') + (p.EndsWith(':') || p.EndsWith(":\\") ? "\\" : ""))
            .Order(StringComparer.OrdinalIgnoreCase)).ToLowerInvariant();

    /// <summary>Un archivo por cosa analizada, con un nombre sacado de la ruta (sin la ruta en claro).</summary>
    public static string FileFor(string target, string? directory = null)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(target))))[..16].ToLowerInvariant();
        return Path.Combine(directory ?? DefaultDirectory, hash + ".json");
    }

    public static ScanSnapshot? Load(string target, string? directory = null)
    {
        try
        {
            var file = FileFor(target, directory);
            if (!File.Exists(file)) return null;
            var snapshot = JsonSerializer.Deserialize<ScanSnapshot>(File.ReadAllText(file), Json);
            return snapshot?.Target == Normalize(target) ? snapshot : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Guarda el análisis para la próxima comparación. Si no se puede, no pasa nada.</summary>
    public static void Save(ScanSnapshot snapshot, string? directory = null)
    {
        try
        {
            var file = FileFor(snapshot.Target, directory);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(snapshot, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
