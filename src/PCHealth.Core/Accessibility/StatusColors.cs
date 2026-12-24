namespace PCHealth.Core.Accessibility;

/// <summary>
/// Colores de estado (anillos, barras, puntos y etiquetas de color). Se ven en los dos temas, así que deben
/// destacar 3:1 tanto sobre fondo claro como oscuro; el texto que va encima elige blanco o casi negro con
/// <see cref="TextOn"/> para llegar a 4,5:1.
/// </summary>
public static class StatusColors
{
    public const string Good = "#24805A";
    public const string Caution = "#B67F0A";
    public const string Bad = "#C4473F";
    public const string Unknown = "#7C878E";

    /// <summary>Verde petróleo de la marca en un tono que se ve en los dos temas (sugerencias, uso normal).</summary>
    public const string Accent = "#16808A";

    public static IReadOnlyList<string> All { get; } = [Good, Caution, Bad, Unknown, Accent];

    public const string White = "#FFFFFF";
    public const string DarkText = "#111A1F";

    /// <summary>Blanco si se lee bien encima de <paramref name="background"/>; si no, casi negro.</summary>
    public static string TextOn(string background) =>
        ColorContrast.Ratio(White, background) >= ColorContrast.Text ? White : DarkText;
}
