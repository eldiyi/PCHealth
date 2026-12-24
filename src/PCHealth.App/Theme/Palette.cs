using System.Windows.Media;
using PCHealth.Core.Accessibility;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.App.Theme;

/// <summary>Colores compartidos por toda la interfaz. Todos los pinceles se congelan (Freeze) para rendimiento.</summary>
public static class Palette
{
    // Los valores están en PCHealth.Core (StatusColors), donde las pruebas comprueban su contraste.
    public static readonly Color Good = Hex(StatusColors.Good);
    public static readonly Color Caution = Hex(StatusColors.Caution);
    public static readonly Color Bad = Hex(StatusColors.Bad);
    public static readonly Color Unknown = Hex(StatusColors.Unknown);

    /// <summary>Verde petróleo de la marca, en un tono que se lee en los dos temas (sugerencias, uso normal).</summary>
    public static readonly Color Accent = Hex(StatusColors.Accent);

    public static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>Colores para las extensiones más pesadas en el treemap (paleta Tableau 10 ampliada).</summary>
    public static readonly Color[] Extensions =
    [
        Color.FromRgb(0x4E, 0x79, 0xA7), Color.FromRgb(0xF2, 0x8E, 0x2B), Color.FromRgb(0xE1, 0x57, 0x59),
        Color.FromRgb(0x76, 0xB7, 0xB2), Color.FromRgb(0x59, 0xA1, 0x4F), Color.FromRgb(0xED, 0xC9, 0x48),
        Color.FromRgb(0xB0, 0x7A, 0xA1), Color.FromRgb(0xFF, 0x9D, 0xA7), Color.FromRgb(0x9C, 0x75, 0x5F),
        Color.FromRgb(0x8C, 0xD1, 0x7D), Color.FromRgb(0xA0, 0xCB, 0xE8), Color.FromRgb(0xD4, 0xA6, 0xC8),
    ];

    public static readonly Color OtherExtension = Color.FromRgb(0xBA, 0xB0, 0xAC);
    public static readonly Color Folder = Color.FromRgb(0x7F, 0x8C, 0x9A);

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static SolidColorBrush Brush(Color c, byte alpha) => Brush(Color.FromArgb(alpha, c.R, c.G, c.B));

    public static Color ForLevel(HealthLevel level) => level switch
    {
        HealthLevel.Good => Good,
        HealthLevel.Caution => Caution,
        HealthLevel.Bad => Bad,
        _ => Unknown,
    };

    /// <summary>Color de una temperatura según los umbrales de ese tipo de disco.</summary>
    public static Color ForTemperature(int? celsius, TemperatureThresholds limits) => ForLevel(limits.Classify(celsius));

    public static Color ForSeverity(Severity s) => s switch
    {
        Severity.Critical => Bad,
        Severity.Warning => Caution,
        Severity.Suggestion => Accent,
        _ => Unknown,
    };

    public static Color ForUsage(double percent) => percent switch
    {
        >= 90 => Bad,
        >= 75 => Caution,
        _ => Accent,
    };
}
