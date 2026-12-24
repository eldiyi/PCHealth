namespace PCHealth.Core.Scanning;

/// <summary>
/// El espacio que Windows da por ocupado en una unidad y que el análisis no encuentra (WinDirStat lo llama
/// «Desconocido»): puntos de restauración, carpetas protegidas del sistema y de otros usuarios, y datos internos
/// del disco. Sin ser administrador no se puede leer, pero sí calcular: es lo ocupado menos lo que suma el análisis.
/// </summary>
public static class UnseenSpace
{
    public const string NodeName = "Espacio que no se ve";

    /// <summary>Por debajo de esto no se enseña: son datos internos del disco y redondeos.</summary>
    public const long MinBytes = 256L << 20;

    public const string Explanation =
        "Suelen ser puntos de restauración, carpetas protegidas del sistema y de otros usuarios, y datos internos del disco, " +
        "que sin permisos de administrador no se pueden leer.";

    /// <summary>Por debajo de esto no se avisa de los archivos que solo están en la nube.</summary>
    public const long MinCloudBytes = 10L << 20;

    /// <summary>Lo ocupado según Windows que no ha aparecido en el análisis (0 si el análisis encuentra más).</summary>
    public static long Gap(long usedByWindows, long found) => usedByWindows > found ? usedByWindows - found : 0;

    /// <summary>
    /// Añade un bloque «Espacio que no se ve» a cada unidad entera del análisis: la raíz o, si se analizaron varias,
    /// cada una. Una carpeta suelta no lo lleva (no se sabe cuánto debería ocupar).
    /// </summary>
    /// <param name="usedBytes">Espacio ocupado según Windows de una unidad («C:\»); null si no se sabe.</param>
    /// <returns>Lo que se ha añadido en total.</returns>
    public static long AddTo(FsNode root, Func<string, long?> usedBytes)
    {
        var drives = root.IsVirtual ? root.Children.ToList() : [root];
        long added = 0;
        foreach (var drive in drives)
        {
            if (drive.IsVirtual || !IsDriveRoot(drive.FullPath) || drive.Children.Any(c => c.IsUnseen)) continue;
            if (usedBytes(drive.FullPath) is not { } used) continue;
            var gap = Gap(used, drive.Size);
            if (gap < MinBytes) continue;

            var node = new FsNode(NodeName, drive, isDirectory: false, gap, DateTime.MinValue) { IsVirtual = true };
            (drive.ChildList ??= []).Add(node);
            drive.ChildList.Sort(static (a, b) => b.Size.CompareTo(a.Size));
            for (var p = drive; p is not null; p = p.Parent) p.Size += gap;
            added += gap;
        }
        root.ChildList?.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        return added;
    }

    /// <summary>La ruta es una unidad entera («C:\»), no una carpeta.</summary>
    public static bool IsDriveRoot(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Espacio ocupado de una unidad según Windows; null si no se puede leer.</summary>
    public static long? UsedBytes(string driveRoot)
    {
        try
        {
            var d = new DriveInfo(driveRoot);
            return d.IsReady ? d.TotalSize - d.TotalFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
