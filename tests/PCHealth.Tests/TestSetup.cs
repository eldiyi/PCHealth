using System.Runtime.CompilerServices;
using PCHealth.Core.Formatting;

namespace PCHealth.Tests;

internal static class TestSetup
{
    /// <summary>Igual que la app al arrancar: formato español aunque el equipo (o el servidor de CI) esté en inglés.</summary>
    [ModuleInitializer]
    internal static void Init() => SpanishCulture.Apply();
}

public class SpanishCultureTests
{
    [Theory]
    [InlineData("en-US", "es-ES")]
    [InlineData("fr-FR", "es-ES")]
    [InlineData("es-ES", "es-ES")]
    [InlineData("es-MX", "es-MX")]
    public void Spanish_IsKept_AnythingElseBecomesSpain(string windows, string expected)
        => Assert.Equal(expected, SpanishCulture.For(new System.Globalization.CultureInfo(windows)).Name);

    [Fact]
    public void English_Windows_StillWritesSpanishNumbers()
    {
        var culture = SpanishCulture.For(new System.Globalization.CultureInfo("en-US"));
        Assert.Equal("23,0", 23.0.ToString("F1", culture));
    }
}
