using PCHealth.Core.Apps;

namespace PCHealth.Tests;

public class WingetTests
{
    // Salida real de «winget upgrade», con la ruedecita del principio y los totales del final.
    private const string English =
        "   -    \\    |    /  \r\n" +
        "Name                                  Id                         Version  Available Source\n" +
        "------------------------------------------------------------------------------------------\n" +
        "Microsoft Visual Studio Code (User)   Microsoft.VisualStudioCode 1.145.3  1.149.0   winget\n" +
        "Discord                               Discord.Discord            1.0.9170 1.0.9180  winget\n" +
        "Ubisoft Connect                       Ubisoft.Connect            < 175.2  175.2.0   winget\n" +
        "\n" +
        "3 upgrades available.\n";

    private const string Spanish =
        "Nombre          Id                  Versión Disponible Origen\n" +
        "-------------------------------------------------------------\n" +
        "Spotify Música  Spotify.Spotify     1.2.40  1.2.52     winget\n" +
        "1 actualizaciones disponibles.\n";

    [Fact]
    public void Parse_ReadsTheTableWhateverTheLanguage()
    {
        var en = WingetUpdates.Parse(English);
        Assert.Equal(3, en.Count);
        Assert.Equal(new WingetUpgrade("Microsoft Visual Studio Code (User)", "Microsoft.VisualStudioCode", "1.145.3", "1.149.0"), en[0]);
        Assert.Equal("< 175.2", en[2].Version);

        var es = Assert.Single(WingetUpdates.Parse(Spanish));
        Assert.Equal("Spotify.Spotify", es.Id);
        Assert.Equal("1.2.52", es.Available);
    }

    [Fact]
    public void Parse_WithoutTable_IsEmpty()
        => Assert.Empty(WingetUpdates.Parse("No installed package found matching input criteria."));

    [Theory]
    [InlineData("Visual Studio Code", "Microsoft.VisualStudioCode")]
    [InlineData("Discord", "Discord.Discord")]
    [InlineData("discord", "Discord.Discord")]
    [InlineData("Spotify", "Spotify.Spotify")]
    public void Match_FindsTheAppByItsNameWords(string app, string id)
    {
        var all = WingetUpdates.Parse(English).Concat(WingetUpdates.Parse(Spanish));
        Assert.Equal(id, WingetUpdates.Match(app, all)?.Id);
    }

    [Theory]
    [InlineData("LGHUB")]
    [InlineData("Minecraft Launcher")]
    [InlineData("")]
    public void Match_DoesNotGuess(string app)
        => Assert.Null(WingetUpdates.Match(app, WingetUpdates.Parse(English)));

    [Theory]
    [InlineData("Discord.Discord", true)]
    [InlineData("Microsoft.VCRedist.2015+.x64", true)]
    [InlineData("Discord", false)]
    [InlineData("a.b & calc", false)]
    [InlineData("\"x.y\"", false)]
    public void IsSafeId_OnlyAcceptsPlainIds(string id, bool ok) => Assert.Equal(ok, WingetUpdates.IsSafeId(id));
    [Fact]
    public void BatchCommand_UpdatesOneAfterAnotherAndWaits()
    {
        var cmd = WingetUpdates.BatchCommand([
            new WingetUpgrade("Discord", "Discord.Discord", "1.0", "1.1"),
            new WingetUpgrade("7-Zip", "7zip.7zip", "24.0", "25.1"),
        ]);
        Assert.Equal("winget upgrade --id Discord.Discord --exact --source winget & " +
                     "winget upgrade --id 7zip.7zip --exact --source winget & pause", cmd);
    }

    [Fact]
    public void BatchCommand_RefusesUnsafeIds() => Assert.Throws<InvalidOperationException>(() =>
        WingetUpdates.BatchCommand([new WingetUpgrade("x", "a.b & calc", "1", "2")]));

    [Fact]
    public void PlanMany_ListsEveryProgramWithItsVersions()
    {
        var plan = WingetUpdates.PlanMany([
            new WingetUpgrade("Discord", "Discord.Discord", "1.0", "1.1"),
            new WingetUpgrade("7-Zip", "7zip.7zip", "24.0", "25.1"),
        ]);
        Assert.Equal("Actualizar 2 programas", plan.Title);
        Assert.True(plan.ChangesSystem);
        Assert.Equal(["Discord", "7-Zip"], plan.Items.Select(i => i.Path));
        Assert.Equal("24.0 → 25.1", plan.Items[1].Note);
    }
}
