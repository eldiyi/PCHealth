using System.Globalization;

namespace PCHealth.Core.Accessibility;

/// <summary>
/// Contraste entre dos colores como lo mide WCAG 2.x: de 1 (iguales) a 21 (negro sobre blanco).
/// Las pruebas lo usan para comprobar que los colores de los temas se leen bien.
/// </summary>
public static class ColorContrast
{
    /// <summary>Mínimo para texto normal.</summary>
    public const double Text = 4.5;

    /// <summary>Mínimo para texto grande, iconos, bordes de las casillas y el marco del foco.</summary>
    public const double Graphics = 3.0;

    public readonly record struct Rgb(byte R, byte G, byte B);

    /// <summary>
    /// <c>#RRGGBB</c> o <c>#AARRGGBB</c> (como en XAML). Si es semitransparente se mezcla con
    /// <paramref name="background"/> (blanco si no se da).
    /// </summary>
    public static Rgb Parse(string hex, Rgb? background = null)
    {
        var h = hex.Trim().TrimStart('#');
        if (h.Length is not (6 or 8) || !uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            throw new FormatException($"Color no válido: {hex}");
        var r = (byte)(v >> 16); var g = (byte)(v >> 8); var b = (byte)v;
        if (h.Length == 6) return new Rgb(r, g, b);
        var a = (byte)(v >> 24) / 255.0;
        var bg = background ?? new Rgb(255, 255, 255);
        static byte Mix(byte c, byte under, double a) => (byte)Math.Round(a * c + (1 - a) * under);
        return new Rgb(Mix(r, bg.R, a), Mix(g, bg.G, a), Mix(b, bg.B, a));
    }

    /// <summary>Luminancia relativa (0 negro, 1 blanco).</summary>
    public static double Luminance(Rgb c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    public static double Ratio(Rgb a, Rgb b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Contraste de <paramref name="foreground"/> sobre <paramref name="background"/>, en texto (#RRGGBB o #AARRGGBB).</summary>
    public static double Ratio(string foreground, string background)
    {
        var bg = Parse(background);
        return Ratio(Parse(foreground, bg), bg);
    }
}
