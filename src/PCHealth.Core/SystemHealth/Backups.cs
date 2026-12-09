using System.Diagnostics.Eventing.Reader;
using Microsoft.Win32;

namespace PCHealth.Core.SystemHealth;

/// <summary>Una carpeta personal (Documentos, Escritorio, Imágenes) y si tiene copia.</summary>
/// <param name="InOneDrive">Está dentro de la carpeta de OneDrive, así que se sube a la nube.</param>
public sealed record PersonalFolder(string Name, string Path, bool InOneDrive);

/// <summary>Lo que se sabe de las copias de seguridad del equipo. Null en un campo = no se ha podido saber.</summary>
/// <param name="OneDriveSignedIn">Hay una cuenta de OneDrive configurada (personal o de trabajo).</param>
/// <param name="FileHistoryConfigured">El Historial de archivos está configurado para este usuario.</param>
/// <param name="FileHistoryLastBackup">Hasta cuándo ha copiado el Historial de archivos.</param>
/// <param name="RestoreDisabledByPolicy">Una directiva de grupo prohíbe los puntos de restauración.</param>
/// <param name="LastRestorePoint">Último punto de restauración que aparece en el registro de eventos.</param>
/// <param name="EventLogSpan">Cuánto tiempo atrás llega el registro de eventos de aplicación (para saber si «no hay ninguno» significa algo).</param>
public sealed record BackupState(
    IReadOnlyList<PersonalFolder> Folders,
    bool OneDriveSignedIn,
    bool FileHistoryConfigured,
    DateTime? FileHistoryLastBackup,
    bool RestoreDisabledByPolicy,
    DateTime? LastRestorePoint,
    TimeSpan? EventLogSpan);

/// <summary>Lee el estado de las copias sin permisos de administrador (registro de Windows, carpetas y eventos).</summary>
public static class BackupReader
{
    public static BackupState Read()
    {
        var oneDrive = OneDriveFolders();
        var folders = new (string Name, Environment.SpecialFolder Folder)[]
            {
                ("Documentos", Environment.SpecialFolder.MyDocuments),
                ("Escritorio", Environment.SpecialFolder.DesktopDirectory),
                ("Imágenes", Environment.SpecialFolder.MyPictures),
            }
            .Select(f => (f.Name, Path: Environment.GetFolderPath(f.Folder)))
            .Where(f => f.Path.Length > 0)
            .Select(f => new PersonalFolder(f.Name, f.Path, IsInside(f.Path, oneDrive)))
            .ToList();

        var fhConfig = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\Windows\FileHistory\Configuration");
        var fhConfigured = Directory.Exists(fhConfig) && Directory.EnumerateFiles(fhConfig, "Config*.xml").Any();

        var (lastRestore, span) = RestoreEvents();
        return new BackupState(folders, oneDrive.Count > 0, fhConfigured, FileHistoryLastBackup(), RestoreDisabledByPolicy(), lastRestore, span);
    }

    /// <summary>Las carpetas de OneDrive de las cuentas configuradas.</summary>
    public static List<string> OneDriveFolders()
    {
        var result = new List<string>();
        try
        {
            using var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            foreach (var name in accounts?.GetSubKeyNames() ?? [])
            {
                using var account = accounts!.OpenSubKey(name);
                if (account?.GetValue("UserFolder") is string folder && folder.Length > 0) result.Add(folder);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        foreach (var env in new[] { "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(env) is { Length: > 0 } v) result.Add(v);
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>¿Está <paramref name="path"/> dentro de alguna de las carpetas raíz?</summary>
    public static bool IsInside(string path, IEnumerable<string> roots)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        return roots.Any(r => p.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase));
    }

    private static DateTime? FileHistoryLastBackup()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\FileHistory");
            return key?.GetValue("ProtectedUpToTime") is long ft && ft > 0 ? DateTime.FromFileTime(ft) : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static bool RestoreDisabledByPolicy()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore");
            return key?.GetValue("DisableSR") is 1 || key?.GetValue("DisableConfig") is 1;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// El último «Punto de restauración creado» (evento 8194 de System Restore) y hasta dónde llega el registro de aplicación.
    /// Se puede leer sin ser administrador, al contrario que la lista de puntos.
    /// </summary>
    private static (DateTime? Last, TimeSpan? Span) RestoreEvents()
    {
        DateTime? last = null;
        TimeSpan? span = null;
        try
        {
            var created = EventLogSource.Read("Application", "*[System[Provider[@Name='System Restore'] and EventID=8194]]", 1);
            last = created.FirstOrDefault()?.Time;

            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, "*") { ReverseDirection = false });
            using var oldest = reader.ReadEvent();
            if (oldest?.TimeCreated is { } t) span = DateTime.Now - t;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { }
        return (last, span);
    }
}
