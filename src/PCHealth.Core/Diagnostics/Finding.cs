namespace PCHealth.Core.Diagnostics;

/// <summary>Gravedad de un hallazgo, de menor a mayor.</summary>
public enum Severity { Info, Suggestion, Warning, Critical }

/// <summary>Lo que se ganaría resolviendo un hallazgo (cuando se puede estimar).</summary>
public sealed record Impact(ulong? DiskBytes = null, ulong? RamBytes = null, TimeSpan? BootTime = null);

/// <summary>
/// Algo que el diagnóstico ha encontrado y que merece contarse al usuario.
/// Es la unidad común de todas las comprobaciones.
/// </summary>
/// <param name="CheckId">Identificador estable del hallazgo (p. ej. "memory.speed").</param>
/// <param name="Subject">A qué afecta (un disco, un módulo…), o null si es al equipo entero.</param>
/// <param name="WhyItMatters">Explicación sencilla del problema.</param>
/// <param name="HowToFix">Qué puede hacer el usuario, si hay algo que hacer.</param>
/// <param name="Remedies">Atajos para resolverlo desde la aplicación (abrir la carpeta, vaciarla…).</param>
public sealed record Finding(
    string CheckId,
    Severity Severity,
    string Title,
    string WhyItMatters,
    string? HowToFix = null,
    string? Subject = null,
    Impact? Impact = null,
    IReadOnlyList<Remedy>? Remedies = null);

/// <summary>Qué hace un atajo de un hallazgo.</summary>
public enum RemedyKind
{
    /// <summary>Abrir una carpeta (o señalar un archivo) en el Explorador.</summary>
    OpenFolder,
    /// <summary>Abrir la Papelera de reciclaje.</summary>
    OpenRecycleBin,
    /// <summary>Abrir una página de Configuración de Windows (Target es la URI ms-settings:).</summary>
    OpenSettings,
    /// <summary>Vaciar la Papelera (modo de acciones, con confirmación).</summary>
    EmptyRecycleBin,
    /// <summary>Vaciar el contenido de unas carpetas de cachés (modo de acciones, con vista previa).</summary>
    EmptyFolders,
}

/// <summary>Un atajo para resolver un hallazgo desde la aplicación.</summary>
/// <param name="Label">Texto del botón.</param>
/// <param name="Target">Carpeta, archivo o URI, según el tipo.</param>
/// <param name="Paths">Carpetas a vaciar (EmptyFolders).</param>
public sealed record Remedy(RemedyKind Kind, string Label, string? Target = null, IReadOnlyList<string>? Paths = null)
{
    /// <summary>Borra algo: necesita el modo de acciones y confirmación.</summary>
    public bool IsDestructive => Kind is RemedyKind.EmptyRecycleBin or RemedyKind.EmptyFolders;
}
