using Microsoft.Win32;

namespace PCHealth.Core.Accessibility;

/// <summary>
/// Tamaño del texto de la ventana. Por defecto sigue a «Tamaño del texto» de Windows
/// (Configuración › Accesibilidad), que WPF no aplica por sí solo; en Ajustes se puede fijar.
/// </summary>
public static class TextScale
{
    /// <summary>Más allá de esto las tarjetas ya no caben en una pantalla normal.</summary>
    public const double Max = 1.5;

    /// <summary>Lo que se guarda en ajustes.json (<c>null</c> = como Windows) y lo que se ve en Ajustes.</summary>
    public static IReadOnlyList<(string? Setting, string Label)> Options { get; } =
    [
        (null, "Como Windows"),
        ("100", "Normal"),
        ("115", "Grande"),
        ("130", "Muy grande"),
    ];

    /// <summary>
    /// Escala que se aplica: la elegida en Ajustes o, si no hay, la de Windows (en %, de 100 a 225).
    /// Siempre entre 1 y <see cref="Max"/>.
    /// </summary>
    public static double Resolve(string? setting, int? windowsPercent)
    {
        var percent = int.TryParse(setting, out var chosen) ? chosen : windowsPercent ?? 100;
        return Math.Clamp(percent / 100.0, 1.0, Max);
    }

    /// <summary>Posición en <see cref="Options"/> de lo guardado (0 si no se reconoce).</summary>
    public static int IndexOf(string? setting)
    {
        for (var i = 0; i < Options.Count; i++)
            if (Options[i].Setting == setting) return i;
        return 0;
    }

    /// <summary>«Tamaño del texto» de Windows en % (100 si no está puesto o no se puede leer).</summary>
    public static int ReadWindowsPercent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
            return key?.GetValue("TextScaleFactor") is int v && v is >= 100 and <= 225 ? v : 100;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return 100;
        }
    }
}
