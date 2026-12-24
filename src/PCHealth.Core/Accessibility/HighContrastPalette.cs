namespace PCHealth.Core.Accessibility;

/// <summary>Los colores que da Windows con un tema de contraste alto (Configuración › Accesibilidad › Temas de contraste).</summary>
public enum ContrastRole
{
    /// <summary>Fondo.</summary>
    Window,
    /// <summary>Texto sobre el fondo.</summary>
    WindowText,
    /// <summary>Texto desactivado o secundario (se usa solo para líneas y fondos de barras).</summary>
    GrayText,
    /// <summary>Enlaces.</summary>
    HotTrack,
    /// <summary>Fondo de lo seleccionado o del botón principal.</summary>
    Highlight,
    /// <summary>Texto sobre <see cref="Highlight"/>.</summary>
    HighlightText,
    /// <summary>Nada (capas que solo oscurecen o aclaran un poco).</summary>
    Transparent,
}

/// <summary>
/// Con contraste alto, cada color del tema (Theme/Light.xaml y Theme/Dark.xaml, mismas claves) pasa a uno de los
/// colores que el usuario ha elegido en Windows. Así se respeta su elección en vez de pintar encima los nuestros.
/// </summary>
public static class HighContrastPalette
{
    public static IReadOnlyDictionary<string, ContrastRole> Roles { get; } = new Dictionary<string, ContrastRole>
    {
        ["BgBrush"] = ContrastRole.Window,
        ["CardBrush"] = ContrastRole.Window,
        ["InputBrush"] = ContrastRole.Window,
        ["HeaderBrush"] = ContrastRole.Window,
        ["WarnBgBrush"] = ContrastRole.Window,
        ["SkeletonBrush"] = ContrastRole.Window,
        ["HoverBrush"] = ContrastRole.Window,
        ["RowHoverBrush"] = ContrastRole.Window,
        // Lo seleccionado lleva texto normal o de acento encima: el mismo fondo y lo marca la negrita o la barra.
        ["AccentSoftBrush"] = ContrastRole.Window,

        ["TextBrush"] = ContrastRole.WindowText,
        ["MutedBrush"] = ContrastRole.WindowText,
        ["HeaderTextBrush"] = ContrastRole.WindowText,
        ["HeaderSelectedBrush"] = ContrastRole.WindowText,
        ["WarnTextBrush"] = ContrastRole.WindowText,
        ["GoodBrush"] = ContrastRole.WindowText,
        ["LineBrush"] = ContrastRole.WindowText,
        ["WarnLineBrush"] = ContrastRole.WindowText,

        ["SubtleLineBrush"] = ContrastRole.GrayText,
        ["HeaderLineBrush"] = ContrastRole.GrayText,
        ["TrackBrush"] = ContrastRole.GrayText,

        ["AccentBrush"] = ContrastRole.HotTrack,
        ["AccentFillBrush"] = ContrastRole.Highlight,
        ["TreemapBgBrush"] = ContrastRole.Highlight, // lleva encima texto OnAccentBrush mientras no hay mapa
        ["OnAccentBrush"] = ContrastRole.HighlightText,

        ["HoverOverlayBrush"] = ContrastRole.Transparent,
        ["PressedOverlayBrush"] = ContrastRole.Transparent,
    };

    /// <summary>
    /// «Acuático», uno de los temas de contraste de Windows 11. Solo para ver cómo queda (--tema contraste)
    /// cuando Windows no tiene el contraste alto puesto.
    /// </summary>
    public static IReadOnlyDictionary<ContrastRole, string> Aquatic { get; } = new Dictionary<ContrastRole, string>
    {
        [ContrastRole.Window] = "#202020",
        [ContrastRole.WindowText] = "#FFFFFF",
        [ContrastRole.GrayText] = "#A6A6A6",
        [ContrastRole.HotTrack] = "#75E9FC",
        [ContrastRole.Highlight] = "#8EE3F0",
        [ContrastRole.HighlightText] = "#263B50",
        [ContrastRole.Transparent] = "#00000000",
    };
}
