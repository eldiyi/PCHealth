namespace PCHealth.Core.Diagnostics;

/// <summary>Gravedad de un hallazgo, de menor a mayor.</summary>
public enum Severity { Info, Suggestion, Warning, Critical }

/// <summary>
/// Algo que el diagnóstico ha encontrado y que merece contarse al usuario.
/// Es la unidad común de todas las comprobaciones (ver docs/PLAN.md, fase 6).
/// </summary>
/// <param name="CheckId">Identificador estable de la comprobación (p. ej. "memory.xmp").</param>
/// <param name="Subject">A qué afecta (un disco, un módulo…), o null si es al equipo entero.</param>
/// <param name="WhyItMatters">Explicación sencilla del problema.</param>
/// <param name="HowToFix">Qué puede hacer el usuario, si hay algo que hacer.</param>
public sealed record Finding(
    string CheckId,
    Severity Severity,
    string Title,
    string WhyItMatters,
    string? HowToFix = null,
    string? Subject = null);
