using System.Text.RegularExpressions;
using PCHealth.Core.Accessibility;

namespace PCHealth.Tests;

public class AccessibilityTests
{
    [Fact]
    public void Contrast_KnownValues()
    {
        Assert.Equal(21, ColorContrast.Ratio("#000000", "#FFFFFF"), 1);
        Assert.Equal(1, ColorContrast.Ratio("#0D6B73", "#0D6B73"), 3);
        Assert.Equal(ColorContrast.Ratio("#18262E", "#FFFFFF"), ColorContrast.Ratio("#FFFFFF", "#18262E"), 6);
    }

    [Fact]
    public void Contrast_BlendsTransparentColours()
    {
        Assert.Equal(new ColorContrast.Rgb(255, 255, 255), ColorContrast.Parse("#00000000"));
        Assert.Equal(new ColorContrast.Rgb(127, 127, 127), ColorContrast.Parse("#80000000", new(255, 255, 255)));
        Assert.Throws<FormatException>(() => ColorContrast.Parse("#12"));
    }

    // Pares que se ven en la app: texto sobre su fondo (4,5:1) y marcos, casillas e iconos (3:1).
    private static readonly (string Fore, string Back)[] TextPairs =
    [
        ("TextBrush", "BgBrush"), ("TextBrush", "CardBrush"), ("TextBrush", "InputBrush"), ("TextBrush", "AccentSoftBrush"),
        ("TextBrush", "RowHoverBrush"), ("TextBrush", "HoverBrush"),
        ("MutedBrush", "BgBrush"), ("MutedBrush", "CardBrush"), ("MutedBrush", "InputBrush"), ("MutedBrush", "RowHoverBrush"),
        ("MutedBrush", "HoverBrush"), ("MutedBrush", "AccentSoftBrush"),
        ("HeaderTextBrush", "HeaderBrush"), ("HeaderSelectedBrush", "HeaderBrush"), ("HeaderTextBrush", "HoverBrush"),
        ("AccentBrush", "CardBrush"), ("AccentBrush", "BgBrush"), ("AccentBrush", "AccentSoftBrush"), ("AccentBrush", "HoverBrush"),
        ("WarnTextBrush", "WarnBgBrush"), ("WarnTextBrush", "CardBrush"),
        ("GoodBrush", "CardBrush"), ("GoodBrush", "BgBrush"),
        ("OnAccentBrush", "AccentFillBrush"), ("OnAccentBrush", "TreemapBgBrush"),
    ];

    private static readonly (string Fore, string Back)[] GraphicPairs =
    [
        ("AccentBrush", "CardBrush"), ("AccentBrush", "BgBrush"), ("AccentBrush", "HeaderBrush"), // marco del foco
        ("MutedBrush", "InputBrush"), // borde de las casillas
        ("AccentFillBrush", "CardBrush"), // botón principal
    ];

    public static TheoryData<string> Themes => new() { "Light", "Dark" };

    [Theory]
    [MemberData(nameof(Themes))]
    public void Theme_TextIsReadable(string theme)
    {
        var colours = ReadTheme(theme);
        var failures = TextPairs
            .Select(p => (p, ratio: ColorContrast.Ratio(colours[p.Fore], colours[p.Back])))
            .Where(x => x.ratio < ColorContrast.Text)
            .Select(x => $"{x.p.Fore} sobre {x.p.Back}: {x.ratio:F2}")
            .ToList();
        Assert.True(failures.Count == 0, $"{theme}: " + string.Join("; ", failures));
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Theme_FocusAndControlsAreVisible(string theme)
    {
        var colours = ReadTheme(theme);
        foreach (var (fore, back) in GraphicPairs)
            Assert.True(ColorContrast.Ratio(colours[fore], colours[back]) >= ColorContrast.Graphics, $"{theme}: {fore} sobre {back}");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void StatusColours_StandOutOnBothThemes(string theme)
    {
        var colours = ReadTheme(theme);
        foreach (var status in StatusColors.All)
        foreach (var back in new[] { "CardBrush", "BgBrush" })
            Assert.True(ColorContrast.Ratio(status, colours[back]) >= ColorContrast.Graphics, $"{theme}: {status} sobre {back}");
    }

    [Fact]
    public void StatusColours_TextOnTopIsReadable()
    {
        foreach (var status in StatusColors.All)
            Assert.True(ColorContrast.Ratio(StatusColors.TextOn(status), status) >= ColorContrast.Text, status);
        Assert.Equal(StatusColors.White, StatusColors.TextOn(StatusColors.Bad));
        Assert.Equal(StatusColors.DarkText, StatusColors.TextOn(StatusColors.Caution));
    }

    [Fact]
    public void HighContrast_MapsEveryThemeColour()
    {
        var keys = ReadTheme("Light").Keys.Order().ToList();
        Assert.Equal(keys, HighContrastPalette.Roles.Keys.Order().ToList());
    }

    [Fact]
    public void HighContrast_PreviewIsReadable()
    {
        string C(string key) => HighContrastPalette.Aquatic[HighContrastPalette.Roles[key]];
        foreach (var (fg, bg) in TextPairs.Where(p => HighContrastPalette.Roles[p.Item2] != ContrastRole.Transparent))
            Assert.True(ColorContrast.Ratio(C(fg), C(bg)) >= ColorContrast.Text, $"{fg} sobre {bg}");
    }

    [Fact]
    public void Themes_HaveTheSameKeys()
    {
        Assert.Equal(ReadTheme("Light").Keys.Order(), ReadTheme("Dark").Keys.Order());
    }

    [Theory]
    [InlineData(null, 100, 1.0)]
    [InlineData(null, 125, 1.25)]
    [InlineData(null, 225, 1.5)]   // lo máximo de Windows se queda en el tope
    [InlineData("115", 200, 1.15)] // lo elegido en Ajustes manda sobre Windows
    [InlineData("130", null, 1.3)]
    [InlineData("80", 100, 1.0)]   // nunca más pequeño de lo normal
    [InlineData("otro", 110, 1.1)]
    public void TextScale_Resolve(string? setting, int? windows, double expected)
    {
        Assert.Equal(expected, TextScale.Resolve(setting, windows), 3);
    }

    [Fact]
    public void TextScale_IndexOf()
    {
        Assert.Equal(0, TextScale.IndexOf(null));
        Assert.Equal(2, TextScale.IndexOf("115"));
        Assert.Equal(0, TextScale.IndexOf("999"));
    }

    private static Dictionary<string, string> ReadTheme(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PCHealth.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var xaml = File.ReadAllText(Path.Combine(dir.FullName, "src", "PCHealth.App", "Theme", name + ".xaml"));
        return Regex.Matches(xaml, @"x:Key=""(\w+)"" Color=""(#[0-9A-Fa-f]{6,8})""")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
    }
}
