using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;
using PCHealth.Core.Reporting;
using PCHealth.Core.Smart;
using Xunit;

namespace PCHealth.Tests;

public class ReportingTests
{
    private const string Serial = "S5GXNF0R123456";

    private static readonly PhysicalDiskInfo Nvme = new(0, "Samsung SSD 980 PRO 1TB", Serial + ".", "5B2QGXA7",
        DiskMediaType.SSD, DiskBusType.NVMe, 1_000_000_000_000, WindowsHealthStatus.Healthy, "OK");

    private static readonly PhysicalDiskInfo Hdd = new(1, "WDC WD40EZRZ", "WD-WCC7K1234567", "80.00A80",
        DiskMediaType.HDD, DiskBusType.SATA, 4_000_000_000_000, WindowsHealthStatus.Healthy, "OK");

    private static SmartReport Smart(int disk, HealthLevel level, int? percent, int? temp) =>
        new(disk, SmartSource.AtaSmart, new HealthAssessment(level, percent, level == HealthLevel.Good ? [] : ["Sectores reasignados: 8"]),
            temp, 12000, 900, [], null, null);

    private static DiagnosticContext Context(Dictionary<int, SmartReport>? smart = null, MemoryInfo? memory = null) => new(
        new SystemInventory("PC-DE-ANA", "Windows 11 Pro", new CpuInfo("AMD Ryzen 7 5800X", "AMD", 8, 16, 3800, 5), memory,
            [new GpuInfo("Radeon RX 6800", "31.0", 16UL << 30)],
            [Nvme, Hdd],
            [
                new VolumeInfo("C:", "Sistema", "NTFS", 1000UL << 30, 50UL << 30, 0),
                new VolumeInfo("D:", "Datos", "NTFS", 4000UL << 30, 2000UL << 30, 1),
            ], DateTime.Now),
        smart ?? new Dictionary<int, SmartReport>
        {
            [0] = Smart(0, HealthLevel.Good, 97, 48),
            [1] = Smart(1, HealthLevel.Caution, null, 52),
        },
        StorageEnvironment.Empty, true, []);

    private static DiagnosticReport Report(params (DiagnosticCategory Cat, Finding F)[] findings)
    {
        var outcomes = findings.GroupBy(x => x.Cat).Select(g => new CheckOutcome(
            g.Key.ToString(), g.Key.ToString(), g.Key, CheckStatus.HasFindings, g.Select(x => x.F).ToList(), null, TimeSpan.Zero)).ToList();
        outcomes.Add(new CheckOutcome("boot", "Arranque", DiagnosticCategory.Arranque, CheckStatus.Passed, [], null, TimeSpan.Zero));
        return new DiagnosticReport(outcomes, HealthScore.Compute(outcomes), TimeSpan.FromSeconds(2), DateTime.UtcNow);
    }

    private static Finding F(Severity s, string title, Impact? impact = null, string fix = "Haz esto") =>
        new(title, s, title, "Porque sí.", fix, Impact: impact);

    [Fact]
    public void TopActions_OrdersBySeverityThenGain_AndSkipsInfoAndUnfixable()
    {
        var findings = new[]
        {
            F(Severity.Suggestion, "poco", new Impact(DiskBytes: 1UL << 30)),
            F(Severity.Suggestion, "mucho", new Impact(BootTime: TimeSpan.FromSeconds(8))),
            F(Severity.Info, "info"),
            F(Severity.Warning, "aviso"),
            F(Severity.Critical, "sin arreglo", fix: ""),
            F(Severity.Suggestion, "medio", new Impact(RamBytes: 600UL << 20)),
        };
        var top = Overview.TopActionsOf(findings);
        Assert.Equal(["aviso", "mucho", "medio"], top.Select(f => f.Title));
    }

    [Fact]
    public void Overview_Cards_ReflectWorstDiskHottestDriveAndSystemVolume()
    {
        var memory = new MemoryInfo(32UL << 30, 4UL << 30, []);
        var report = Report((DiagnosticCategory.Arranque, F(Severity.Warning, "Demasiados programas al iniciar")));
        var o = Overview.Build(Context(memory: memory), report, "C:");
        var cards = o.Cards.ToDictionary(c => c.Key);

        Assert.Equal(HealthLevel.Caution, cards["disks"].Level);
        Assert.Contains("WDC", cards["disks"].Detail);
        // 52 °C en un HDD es «templado»: gana al NVMe a 48 °C aunque esté más frío.
        Assert.Equal(("52 °C", HealthLevel.Caution), (cards["temperature"].Value, cards["temperature"].Level));
        Assert.Equal(HealthLevel.Caution, cards["memory"].Level); // 28 GB de 32 = 87,5 % en uso
        Assert.Equal(HealthLevel.Bad, cards["space"].Level); // C: al 95 %
        Assert.StartsWith("50", cards["space"].Value);
        Assert.Equal(("Demasiados programas al iniciar", HealthLevel.Caution), (cards["startup"].Detail, cards["startup"].Level));
    }

    [Fact]
    public void Overview_WithoutSmart_IsUnknownNotGood()
    {
        var o = Overview.Build(Context(smart: []), Report(), "C:");
        var cards = o.Cards.ToDictionary(c => c.Key);
        Assert.Equal(HealthLevel.Good, cards["disks"].Level); // Windows dice «Healthy»
        Assert.Equal(HealthLevel.Unknown, cards["temperature"].Level);
        Assert.Equal(("Correcto", HealthLevel.Good), (cards["startup"].Value, cards["startup"].Level));
    }

    [Theory]
    [InlineData(ReportFormat.Markdown)]
    [InlineData(ReportFormat.Html)]
    public void Export_ContainsScoreDisksAndFindings(ReportFormat format)
    {
        var report = Report((DiagnosticCategory.Espacio, F(Severity.Warning, "Queda poco espacio en C:")));
        var text = ReportExporter.Export(Context(), report, format);
        Assert.Contains("Samsung SSD 980 PRO 1TB", text);
        Assert.Contains(Serial, text);
        Assert.Contains("PC-DE-ANA", text);
        Assert.Contains("Queda poco espacio en C:", text);
        Assert.Contains($"{report.Score.Value}/100", format == ReportFormat.Markdown ? text : text.Replace("</div>", "/100"));
        if (format == ReportFormat.Html)
        {
            Assert.StartsWith("<!doctype html>", text);
            Assert.DoesNotContain("<script", text);
        }
    }

    [Fact]
    public void Export_HidePrivate_RemovesSerialsComputerNameAndUserFolders()
    {
        var finding = new Finding("x", Severity.Warning, "Caché grande en C:\\Users\\ana\\AppData\\Local\\Temp",
            $"El disco {Serial} del equipo PC-DE-ANA…", "Bórrala");
        var report = Report((DiagnosticCategory.Espacio, finding));
        var options = new ReportOptions(HidePrivate: true);
        foreach (var text in new[]
                 {
                     ReportExporter.Export(Context(), report, ReportFormat.Markdown, options),
                     ReportExporter.Export(Context(), report, ReportFormat.Html, options),
                     ReportExporter.Summary(Context(), report, options),
                 })
        {
            Assert.DoesNotContain(Serial, text);
            Assert.DoesNotContain("WCC7K1234567", text);
            Assert.DoesNotContain("PC-DE-ANA", text);
            Assert.DoesNotContain(@"Users\ana", text);
        }
        Assert.Contains(@"C:\Users\(usuario)\AppData", ReportExporter.Export(Context(), report, ReportFormat.Markdown, options));
    }

    [Fact]
    public void Export_Html_EscapesText()
    {
        var report = Report((DiagnosticCategory.Sistema, F(Severity.Warning, "<b>raro</b> & cosas")));
        var html = ReportExporter.Export(Context(), report, ReportFormat.Html);
        Assert.Contains("&lt;b&gt;raro&lt;/b&gt; &amp; cosas", html);
    }

    [Fact]
    public void Summary_IsShortAndListsDisks()
    {
        var report = Report((DiagnosticCategory.Espacio, F(Severity.Warning, "Queda poco espacio")));
        var s = ReportExporter.Summary(Context(), report);
        var lines = s.Split('\n');
        Assert.InRange(lines.Length, 4, 12);
        Assert.Contains("Disco 1: WDC WD40EZRZ", s);
        Assert.Contains("52 °C", s);
        Assert.Contains("[Aviso] Queda poco espacio", s);
    }

    [Fact]
    public void AttributeHelp_ExplainsTheCriticalOnes()
    {
        foreach (var id in new byte[] { 0x05, 0xC5, 0xC6, 0xC7, 0xBB })
        {
            Assert.True(AtaAttributeHelp.IsImportant(id) || id == 0xBB);
            Assert.False(string.IsNullOrWhiteSpace(AtaAttributeHelp.Explain(id)));
        }
        Assert.False(AtaAttributeHelp.IsImportant(0xC0));
        Assert.Null(AtaAttributeHelp.Explain(0x99));
    }
}
