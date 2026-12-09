using System.Globalization;

namespace PCHealth.Core.Formatting;

/// <summary>
/// Los textos de PCHealth están en español, así que los números y fechas también: «23,0 GB», «2,5 años», «4 dic».
/// Si Windows ya está en alguna variante de español se respeta (es-MX, es-AR…); si no, se usa es-ES,
/// para no mezclar «23.0 GB» o «Dec» con frases en español.
/// </summary>
public static class SpanishCulture
{
    public static CultureInfo For(CultureInfo current) =>
        current.TwoLetterISOLanguageName == "es" ? current : CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Se llama al arrancar la app, la CLI y el servicio (y en las pruebas).</summary>
    public static void Apply()
    {
        var culture = For(CultureInfo.CurrentCulture);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentCulture = culture;
    }
}
