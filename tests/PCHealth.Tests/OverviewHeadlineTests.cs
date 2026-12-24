using PCHealth.Core.Diagnostics;
using PCHealth.Core.Reporting;
using PCHealth.Core.Models;

namespace PCHealth.Tests;

public class OverviewHeadlineTests
{
    private static StatusCard Card(string title, HealthLevel level) => new(title.ToLowerInvariant(), title, "", "", level);

    private static Finding F(Severity s, string title = "Algo") => new("x." + title, s, title, "Porque sí", "Hazlo");

    private static readonly StatusCard[] AllGood =
        [Card("Discos", HealthLevel.Good), Card("Temperatura", HealthLevel.Good), Card("Memoria", HealthLevel.Good)];

    [Fact]
    public void AllGood_NoActions()
    {
        var text = Overview.Headline(new Overview(AllGood, []), []);
        Assert.Equal("Tu equipo está bien en lo importante: discos, temperatura y memoria sin problemas. No hace falta hacer nada.", text);
    }

    [Fact]
    public void AllGood_WithActions_CountsThem()
    {
        var actions = new[] { F(Severity.Warning), F(Severity.Suggestion) };
        var text = Overview.Headline(new Overview(AllGood, actions), actions);
        Assert.EndsWith("Abajo tienes las 2 cosas que más lo mejorarían.", text);
    }

    [Fact]
    public void Caution_IsNamed_WorstFirst()
    {
        StatusCard[] cards = [Card("Discos", HealthLevel.Good), Card("Espacio", HealthLevel.Caution), Card("Temperatura", HealthLevel.Bad)];
        var actions = new[] { F(Severity.Warning) };
        var text = Overview.Headline(new Overview(cards, actions), actions);
        Assert.Equal("Conviene mirar temperatura y espacio; lo demás está bien. Abajo tienes una cosa que lo mejoraría.", text);
    }

    [Fact]
    public void Unknown_IsNotPraised()
    {
        StatusCard[] cards = [Card("Discos", HealthLevel.Good), Card("Temperatura", HealthLevel.Unknown)];
        var text = Overview.Headline(new Overview(cards, []), []);
        Assert.StartsWith("No se ve nada preocupante: discos sin problemas.", text);
    }

    [Fact]
    public void Critical_GoesFirst_AndSkipsTheCount()
    {
        var crash = F(Severity.Critical, "El disco está fallando");
        var text = Overview.Headline(new Overview(AllGood, [crash]), [crash, F(Severity.Critical, "Otra")]);
        Assert.Equal("Hay 2 cosas urgentes; la primera: «El disco está fallando».", text);
    }
}
