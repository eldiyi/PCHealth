using System.Text.Json;

namespace PCHealth.Core.Apps;

/// <summary>
/// Recuerda dónde están las copias de Chromium para no recorrer Archivos de programa y AppData en cada arranque
/// (unos segundos de CPU y disco, mucho más en un equipo modesto). Solo se reutiliza si es reciente y ninguna
/// de las carpetas encontradas ha cambiado: al actualizar o desinstalar una app, su carpeta cambia o desaparece
/// y se vuelve a buscar. Una app recién instalada en otro sitio aparece al pulsar «Volver a analizar» o al día siguiente.
/// </summary>
internal static class InstallsCache
{
    internal sealed record Entry(ChromiumInstall Install, long DirectoryWriteTicks);
    internal sealed record Snapshot(DateTime ScannedAtUtc, List<Entry> Entries);

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCHealth", "chromium-installs.json");

    /// <summary>Las copias guardadas, o null si no hay caché válida y hay que buscar en el disco.</summary>
    public static List<ChromiumInstall>? TryLoad(string path, TimeSpan maxAge, DateTime nowUtc)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
            return snapshot is not null && IsValid(snapshot, maxAge, nowUtc, WriteTicks)
                ? snapshot.Entries.Select(e => e.Install).ToList()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public static void Save(string path, IEnumerable<ChromiumInstall> installs, DateTime nowUtc)
    {
        try
        {
            var entries = installs.Select(i => new Entry(i, WriteTicks(i.Directory) ?? 0)).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new Snapshot(nowUtc, entries)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Es una optimización: si no se puede guardar, la próxima vez se busca de nuevo.
        }
    }

    /// <summary>Reciente (ni caducada ni con fecha futura) y con todas sus carpetas iguales que entonces.</summary>
    internal static bool IsValid(Snapshot snapshot, TimeSpan maxAge, DateTime nowUtc, Func<string, long?> writeTicks)
    {
        var age = nowUtc - snapshot.ScannedAtUtc;
        if (age < TimeSpan.Zero || age > maxAge) return false;
        return snapshot.Entries.All(e => writeTicks(e.Install.Directory) == e.DirectoryWriteTicks);
    }

    private static long? WriteTicks(string directory)
    {
        try
        {
            return Directory.Exists(directory) ? Directory.GetLastWriteTimeUtc(directory).Ticks : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
