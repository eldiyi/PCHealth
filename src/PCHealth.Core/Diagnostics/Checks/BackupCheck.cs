using PCHealth.Core.SystemHealth;

namespace PCHealth.Core.Diagnostics.Checks;

// ============================================================================ copias de seguridad

/// <summary>
/// ¿Se perderían tus archivos si el disco muere mañana? Se mira si Documentos, Escritorio e Imágenes se suben a OneDrive
/// o los copia el Historial de archivos, y si Windows guarda puntos de restauración.
/// Otros programas de copias no se pueden detectar: por eso el aviso se puede dar por solucionado.
/// </summary>
public sealed class BackupCheck(Func<CancellationToken, BackupState>? source = null) : DataHealthCheck<BackupState>(source)
{
    /// <summary>Una copia del Historial de archivos más antigua que esto ya no protege lo reciente.</summary>
    public const int FileHistoryStaleDays = 30;

    /// <summary>Sin puntos de restauración en este tiempo (y con registro que llega tan atrás), la protección está apagada.</summary>
    public const int RestoreStaleDays = 60;

    public override string Id => "security.backup";
    public override string Name => "Copias de seguridad";
    public override DiagnosticCategory Category => DiagnosticCategory.Seguridad;

    protected override BackupState Read(CancellationToken ct) => BackupReader.Read();

    protected override IEnumerable<Finding> Evaluate(BackupState data, DiagnosticContext ctx) => Evaluate(data, DateTime.Now);

    private static readonly Remedy OpenWindowsBackup = Remedy.Settings("Abrir Copia de seguridad de Windows", "ms-settings:backup");
    private static readonly Remedy OpenFileHistory = Remedy.Program("Abrir Historial de archivos", "control.exe", "/name Microsoft.FileHistory");
    private static readonly Remedy OpenProtection = Remedy.Program("Abrir Protección del sistema", "SystemPropertiesProtection.exe");

    /// <summary>«Ya tengo otra copia»: se oculta hasta que cambie qué carpetas quedan sin copia.</summary>
    private static Remedy OtherBackup(IEnumerable<PersonalFolder> unprotected) =>
        new(RemedyKind.Dismiss, "Ya tengo otra copia", "security.backup.files@" + string.Join("+", unprotected.Select(f => f.Name)));

    public static IEnumerable<Finding> Evaluate(BackupState s, DateTime now)
    {
        var fileHistoryRecent = s.FileHistoryConfigured && s.FileHistoryLastBackup is { } fh && (now - fh).TotalDays <= FileHistoryStaleDays;
        var unprotected = fileHistoryRecent ? [] : s.Folders.Where(f => !f.InOneDrive).ToList();

        if (s.Folders.Count > 0 && unprotected.Count == s.Folders.Count)
            yield return new Finding("security.backup.files", Severity.Warning,
                "Tus documentos y fotos no tienen copia de seguridad",
                "Documentos, Escritorio e Imágenes solo están en este disco. Si el disco falla, te roban el equipo o un virus " +
                "cifra los archivos, se pierden sin remedio. Los discos no avisan antes de morir.",
                (s.OneDriveSignedIn
                    ? "Ya tienes OneDrive: en «Copia de seguridad de Windows» activa la copia de Documentos, Escritorio e Imágenes y se subirán solas. "
                    : "Lo más sencillo es «Copia de seguridad de Windows», que sube estas carpetas a OneDrive (5 GB gratis). ") +
                "Si prefieres no usar la nube, el Historial de archivos copia en un disco externo cada hora.",
                Remedies: [OpenWindowsBackup, OpenFileHistory, OtherBackup(unprotected)]);
        else if (unprotected.Count > 0)
            yield return new Finding("security.backup.partial", Severity.Suggestion,
                unprotected.Count == 1 ? $"La carpeta {unprotected[0].Name} no tiene copia de seguridad"
                                       : $"{Join(unprotected.Select(f => f.Name))} no tienen copia de seguridad",
                $"El resto de tus carpetas se sube a OneDrive, pero {Join(unprotected.Select(f => f.Path))} solo está en este disco.",
                "En «Copia de seguridad de Windows» puedes añadir las carpetas que faltan.",
                Remedies: [OpenWindowsBackup, OtherBackup(unprotected)]);

        if (s.FileHistoryConfigured && s.FileHistoryLastBackup is { } last && (now - last).TotalDays > FileHistoryStaleDays)
            yield return new Finding("security.backup.filehistory-stale", Severity.Suggestion,
                $"El Historial de archivos no copia nada desde el {Date(last)}",
                "Está configurado, pero lleva más de un mes sin hacer copias: lo que hayas cambiado desde entonces no está protegido. " +
                "Suele pasar porque el disco externo no se ha vuelto a conectar.",
                "Conecta el disco de las copias y, en Historial de archivos, pulsa «Ejecutar ahora».",
                Remedies: [OpenFileHistory]);

        if (s.RestoreDisabledByPolicy)
            yield return new Finding("security.backup.restore-policy", Severity.Info,
                "Los puntos de restauración están desactivados por una directiva",
                "Una directiva de grupo (de tu empresa o de algún programa de «optimización») impide que Windows guarde puntos de restauración, " +
                "así que no se puede deshacer una actualización o un controlador que dé problemas.",
                "Si el equipo es tuyo, revisa en el Editor de directivas: Plantillas administrativas → Sistema → Restaurar sistema.");
        else if (s.EventLogSpan is { } span && span.TotalDays >= RestoreStaleDays &&
                 (s.LastRestorePoint is not { } rp || (now - rp).TotalDays > RestoreStaleDays))
            yield return new Finding("security.backup.restore-off", Severity.Suggestion,
                s.LastRestorePoint is { } r ? $"No hay puntos de restauración desde el {Date(r)}" : "Windows no está guardando puntos de restauración",
                "Windows crea un punto de restauración antes de cada actualización o controlador nuevo, para poder volver atrás si algo falla. " +
                "Que no haya ninguno reciente suele significar que la «Protección del sistema» está desactivada en la unidad C:.",
                "En Protección del sistema, elige la unidad C:, pulsa «Configurar» y marca «Activar protección del sistema» con un 5 % de espacio.",
                Remedies: [OpenProtection]);
    }

    private static string Join(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count <= 1 ? string.Join("", list) : string.Join(", ", list[..^1]) + " y " + list[^1];
    }
}
