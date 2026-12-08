using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;

namespace PCHealth.Core.Actions;

/// <summary>
/// Vacía cachés y temporales del catálogo (solo los marcados como «se puede borrar») y borra
/// carpetas node_modules. Se borra de verdad, sin Papelera: es lo que regenera el propio programa,
/// y mandarlo a la Papelera no liberaría espacio. Lo que esté en uso se salta.
/// </summary>
public static class CacheCleaner
{
    /// <summary>Vaciar el contenido de las carpetas de una ubicación conocida (las carpetas se quedan).</summary>
    public static ActionPlan PlanEmpty(string name, IEnumerable<string> folders)
    {
        var items = new List<PlannedItem>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            Guard(folder);
            foreach (var entry in SafeEntries(folder))
                items.Add(new PlannedItem(entry, SizeOf(entry)));
        }
        return new ActionPlan($"Vaciar «{name}»",
            "Se borra el contenido de la carpeta; los programas lo vuelven a crear cuando lo necesiten. " +
            "Lo que esté en uso ahora mismo se deja.",
            "No se puede deshacer (no pasa por la Papelera), pero es una caché: no se pierde nada tuyo.",
            "Vaciar",
            items.OrderByDescending(i => i.Bytes).ToList());
    }

    /// <summary>Borrar carpetas enteras (p. ej. node_modules, que «npm install» vuelve a crear).</summary>
    public static ActionPlan PlanDeleteFolders(string name, IEnumerable<string> folders)
    {
        var items = folders.Where(Directory.Exists).Select(f =>
        {
            Guard(f);
            return new PlannedItem(f, SizeOf(f));
        }).ToList();
        return new ActionPlan($"Borrar «{name}»",
            "Se borra la carpeta completa. Para volver a tenerla basta con reinstalar las dependencias del proyecto (npm install).",
            "No se puede deshacer (no pasa por la Papelera).",
            "Borrar",
            items);
    }

    public static ActionResult Execute(ActionPlan plan, ActionLog log, CancellationToken ct = default)
    {
        var entries = new List<ActionLogEntry>();
        var errors = new List<string>();
        int done = 0, failed = 0;
        long freed = 0;
        foreach (var item in plan.Items)
        {
            ct.ThrowIfCancellationRequested();
            var (bytes, error) = Delete(item.Path, ct);
            freed += bytes;
            if (error is null) done++;
            else
            {
                failed++;
                errors.Add($"{item.Path}: {error}");
            }
            entries.Add(new ActionLogEntry(DateTime.Now, "Borrar", item.Path, error is null,
                error is null ? ByteSize.Format((ulong)bytes) : $"{error} ({ByteSize.Format((ulong)bytes)} borrados)", bytes));
        }
        log.Write(entries);
        return new ActionResult(done, failed, freed, errors);
    }

    /// <summary>
    /// Nunca se toca una unidad entera ni una carpeta de primer o segundo nivel (C:\, C:\Users, C:\Windows…).
    /// Las rutas vienen del catálogo, pero así un error en él no puede acabar en un desastre.
    /// </summary>
    internal static void Guard(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var depth = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length;
        var profile = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (depth < 3 || full.Equals(profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Ruta demasiado general para borrarla: {full}");
    }

    private static IEnumerable<string> SafeEntries(string folder)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(folder).ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private static bool IsLink(FileSystemInfo info) => info.Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Tamaño de un archivo o carpeta sin seguir enlaces (lo enlazado no se borra).</summary>
    internal static long SizeOf(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists) return new FileInfo(path) is { Exists: true } f && !IsLink(f) ? f.Length : 0;
            if (IsLink(info)) return 0;
            long total = 0;
            foreach (var entry in info.EnumerateFileSystemInfos())
                total += entry is FileInfo file ? (IsLink(file) ? 0 : file.Length) : SizeOf(entry.FullName);
            return total;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Borra un archivo o carpeta. Los enlaces (junctions, symlinks) se quitan sin entrar en ellos,
    /// para no borrar lo que haya al otro lado. Devuelve lo liberado y el primer error.
    /// </summary>
    internal static (long Freed, string? Error) Delete(string path, CancellationToken ct)
    {
        long freed = 0;
        string? error = null;

        void Visit(FileSystemInfo info)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (info is DirectoryInfo dir && !IsLink(dir))
                {
                    foreach (var child in dir.EnumerateFileSystemInfos()) Visit(child);
                    dir.Delete(recursive: false);
                }
                else if (info is DirectoryInfo link)
                    link.Delete(recursive: false); // solo el enlace
                else
                {
                    var length = IsLink(info) ? 0 : ((FileInfo)info).Length;
                    if (info.Attributes.HasFlag(FileAttributes.ReadOnly)) info.Attributes &= ~FileAttributes.ReadOnly;
                    info.Delete();
                    freed += length;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                error ??= ex is UnauthorizedAccessException ? "sin permisos" : "en uso";
            }
        }

        FileSystemInfo root = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!root.Exists) return (0, null);
        Visit(root);
        return (freed, error);
    }
}
