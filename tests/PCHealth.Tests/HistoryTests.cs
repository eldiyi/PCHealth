using PCHealth.Core.Diagnostics;
using PCHealth.Core.History;
using PCHealth.Core.Models;
using Xunit;

namespace PCHealth.Tests;

public class HistoryTests
{
    private const ulong GB = 1024UL * 1024 * 1024;
    private static readonly DateOnly Today = new(2026, 12, 2);

    private static HistorySnapshot Snap(int daysAgo, int score = 90, ulong freeC = 100 * GB, double? boot = null,
        IReadOnlyList<SmartSample>? smart = null, IReadOnlyList<FindingSample>? findings = null)
    {
        var day = Today.AddDays(-daysAgo);
        return new HistorySnapshot(day, day.ToDateTime(new TimeOnly(10, 0)), score, boot,
            [new VolumeSample("C:", "Windows", 500 * GB, freeC)], smart ?? [], findings ?? []);
    }

    [Fact]
    public void LinearFit_FindsSlopeAndIntercept()
    {
        var fit = LinearFit.Of([(0, 1), (1, 3), (2, 5)])!.Value;
        Assert.Equal(2, fit.Slope, 6);
        Assert.Equal(1, fit.Intercept, 6);
        Assert.Null(LinearFit.Of([(1, 1)]));
        Assert.Null(LinearFit.Of([(1, 1), (1, 2)]));
    }

    [Fact]
    public void Store_SavesLoadsAndReplacesSameDay()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pchealth-test-{Guid.NewGuid():N}.db");
        try
        {
            using (var store = new HistoryStore(path))
            {
                store.Save(Snap(2, score: 70, boot: 25.5,
                    smart: [new SmartSample("S1", "Disco", SmartMetrics.Ata(5), 3)],
                    findings: [new FindingSample("disk.smart", Severity.Warning, "Algo")]));
                store.Save(Snap(0, score: 80));
                store.Save(Snap(0, score: 85)); // mismo día: sustituye
                Assert.Equal(2, store.Count);

                var all = store.Load(Today.AddDays(-30));
                Assert.Equal([70, 85], all.Select(s => s.Score));
                Assert.Equal(25.5, all[0].BootSeconds);
                Assert.Equal(3, all[0].Smart.Single().Value);
                Assert.Equal(Severity.Warning, all[0].Findings.Single().Severity);
                Assert.Equal(100 * GB, all[1].Volumes.Single().FreeBytes);
                Assert.Single(store.Load(Today));

                Assert.True(store.MarkNotified("k", Today));
                Assert.False(store.MarkNotified("k", Today));
            }
            using var reopened = new HistoryStore(path);
            Assert.Equal(2, reopened.Count);
        }
        finally
        {
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(f);
        }
    }

    [Fact]
    public void VolumeFillingUp_IsForecast()
    {
        // 2 GB menos cada día durante 10 días; quedan 60 GB → ~30 días.
        var history = Enumerable.Range(0, 11).Reverse().Select(d => Snap(d, freeC: (60 + 2 * (ulong)d) * GB)).ToList();
        var alert = Assert.Single(TrendAnalyzer.Analyze(history, Today));
        Assert.StartsWith("C: se llenará en ~4 semanas", alert.Title);
        Assert.Equal(HealthLevel.Bad, alert.Level);
        Assert.Equal("C:", alert.Subject);
    }

    [Fact]
    public void StableOrFewPoints_NoVolumeAlert()
    {
        var stable = Enumerable.Range(0, 10).Select(d => Snap(d, freeC: 100 * GB)).ToList();
        Assert.Empty(TrendAnalyzer.Analyze(stable, Today));
        // Dos puntos no bastan aunque la caída sea enorme.
        Assert.Empty(TrendAnalyzer.Analyze([Snap(6, freeC: 200 * GB), Snap(0, freeC: 10 * GB)], Today));
        // Crece muy despacio: no se avisa.
        var slow = Enumerable.Range(0, 20).Reverse().Select(d => Snap(d, freeC: 10 * GB + (ulong)d * 50 * 1024 * 1024)).ToList();
        Assert.Empty(TrendAnalyzer.Analyze(slow, Today));
    }

    [Fact]
    public void SmartCounterRising_IsReported()
    {
        SmartSample S(double v) => new("S1", "ST1000", SmartMetrics.Ata(5), v);
        var history = new[] { Snap(10, smart: [S(0)]), Snap(3, smart: [S(2)]), Snap(0, smart: [S(8)]) };
        var alert = Assert.Single(TrendAnalyzer.Analyze(history, Today));
        Assert.Equal("Sectores reasignados han subido de 0 a 8 en 10 días", alert.Title);
        Assert.Equal(HealthLevel.Bad, alert.Level);
        Assert.Equal("smart:S1:ata.5:8", alert.Key);
    }

    [Fact]
    public void SmartCounter_WithinWeek_SaysThisWeek()
    {
        SmartSample S(double v) => new("S1", "ST1000", SmartMetrics.Ata(199), v);
        var alert = Assert.Single(TrendAnalyzer.Analyze([Snap(4, smart: [S(1)]), Snap(0, smart: [S(5)])], Today));
        Assert.EndsWith("esta semana", alert.Title);
        Assert.Equal(HealthLevel.Caution, alert.Level);
    }

    [Fact]
    public void SsdWear_ForecastsEndOfLife()
    {
        // +1 % al día con 90 % usado → ~10 días.
        var history = Enumerable.Range(0, 8).Reverse()
            .Select(d => Snap(d, smart: [new SmartSample("N1", "WD SN7100", SmartMetrics.NvmeUsed, 90 - d)])).ToList();
        var alert = Assert.Single(TrendAnalyzer.Analyze(history, Today));
        Assert.Contains("WD SN7100", alert.Title);
        Assert.Equal(HealthLevel.Bad, alert.Level);
    }

    [Fact]
    public void ScoreDrop_ListsNewFindings()
    {
        var old = new FindingSample("a", Severity.Suggestion, "Antiguo");
        var neu = new FindingSample("b", Severity.Warning, "Pantallazo azul");
        var alert = Assert.Single(TrendAnalyzer.Analyze([Snap(9, score: 90, findings: [old]), Snap(0, score: 60, findings: [old, neu])], Today));
        Assert.StartsWith("La puntuación ha bajado de 90 a 60", alert.Title);
        Assert.Contains("Pantallazo azul", alert.Detail);
        Assert.DoesNotContain("Antiguo", alert.Detail);
    }

    [Fact]
    public void SlowerBoot_IsReported()
    {
        var alert = Assert.Single(TrendAnalyzer.Analyze([Snap(5, boot: 20), Snap(3, boot: 22), Snap(0, boot: 45)], Today));
        Assert.StartsWith("El último arranque tardó 45 s", alert.Title);
    }

    [Fact]
    public void OldSnapshots_AreIgnored()
    {
        var history = new[] { Snap(60, score: 100), Snap(0, score: 50) };
        Assert.Empty(TrendAnalyzer.Analyze(history, Today));
    }

    [Theory]
    [InlineData(1, "~1 día")]
    [InlineData(10, "~10 días")]
    [InlineData(28, "~4 semanas")]
    [InlineData(91, "~3 meses")]
    [InlineData(800, "~2,2 años")]
    public void Duration_IsHuman(double days, string expected)
    {
        var text = TrendAnalyzer.Duration(days);
        Assert.Equal(expected.Replace(",", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator), text);
    }

    [Fact]
    public void Metrics_TakesKeyAtaAttributesAndNvme()
    {
        var ata = new SmartReport(0, SmartSource.AtaSmart, new HealthAssessment(HealthLevel.Good, null, []), 35, 1000, 10,
            [new AtaSmartAttribute(5, "Reasignados", 100, 100, 10, 0x0001_0000_0003, 0), new AtaSmartAttribute(1, "Read error", 100, 100, 0, 7, 0)],
            null, null);
        var m = HistoryRecorder.Metrics(ata).ToDictionary(x => x.Metric, x => x.Value);
        Assert.Equal(3, m[SmartMetrics.Ata(5)]);
        Assert.False(m.ContainsKey(SmartMetrics.Ata(1)));
        Assert.Equal(35, m[SmartMetrics.Temperature]);

        var nvme = new SmartReport(1, SmartSource.Nvme, new HealthAssessment(HealthLevel.Good, 99, []), 40, 5, 5, [],
            new NvmeHealthLog(0, 40, 100, 10, 1, 0, 0, 0, 0, 0, 2, 0, 0, 0), null);
        var n = HistoryRecorder.Metrics(nvme).ToDictionary(x => x.Metric, x => x.Value);
        Assert.Equal(1, n[SmartMetrics.NvmeUsed]);
        Assert.Equal(2, n[SmartMetrics.NvmeMediaErrors]);
    }

    [Fact]
    public void DailySeries_FillsGapsUpToToday()
    {
        var series = TrendAnalyzer.ScoreSeries([Snap(40, score: 10), Snap(4, score: 50), Snap(2, score: 70)], Today);
        Assert.Equal([50, 50, 70, 70, 70], series);
        Assert.Empty(TrendAnalyzer.ScoreSeries([], Today));
    }
}
