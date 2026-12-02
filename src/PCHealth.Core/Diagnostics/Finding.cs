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
public sealed record Finding(
    string CheckId,
    Severity Severity,
    string Title,
    string WhyItMatters,
    string? HowToFix = null,
    string? Subject = null,
    Impact? Impact = null);
