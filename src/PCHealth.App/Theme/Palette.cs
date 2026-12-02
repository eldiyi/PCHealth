using System.Windows.Media;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.App.Theme;

/// <summary>Colores compartidos por toda la interfaz. Todos los pinceles se congelan (Freeze) para rendimiento.</summary>
public static class Palette
{
    public static readonly Color Good = Color.FromRgb(0x2E, 0x9E, 0x5B);
    public static readonly Color Caution = Color.FromRgb(0xE0, 0xA1, 0x00);
    public static readonly Color Bad = Color.FromRgb(0xD6, 0x45, 0x45);
    public static readonly Color Unknown = Color.FromRgb(0x8A, 0x8F, 0x98);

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
        Severity.Suggestion => Color.FromRgb(0x2F, 0x6F, 0xEB),
        _ => Unknown,
    };

    public static Color ForUsage(double percent) => percent switch
    {
        >= 90 => Bad,
        >= 75 => Caution,
        _ => Color.FromRgb(0x2F, 0x6F, 0xEB),
    };
}
