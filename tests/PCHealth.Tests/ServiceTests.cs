using PCHealth.Core.Diagnostics;
using PCHealth.Core.History;
using PCHealth.Core.Models;
using PCHealth.Core.Service;
using PCHealth.Core.SystemHealth;
using Xunit;

namespace PCHealth.Tests;

public class ServiceTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);

    private static HistorySnapshot Snap(int daysAgo, int? score, double? boot = null, IReadOnlyList<SmartSample>? smart = null,
        IReadOnlyList<VolumeSample>? volumes = null)
    {
        var day = Today.AddDays(-daysAgo);
        return new HistorySnapshot(day, day.ToDateTime(new TimeOnly(9, 0)), score, boot,
            volumes ?? [new VolumeSample("C:", "Windows", 1000, 500)], smart ?? [], []);
    }

    private static SmartReport Ata(int disk) => new(disk, SmartSource.AtaSmart, new HealthAssessment(HealthLevel.Good, 100, []),
        30, 1234, 10, [new AtaSmartAttribute(5, "Reasignados", 100, 100, 10, 0x0001_0000_0007, 3)], null, null);

    [Fact]
    public async Task Pipe_RoundTripsSmartAndBoot()
    {
        var name = $"PCHealth.Test.{Guid.NewGuid():N}";
        var boot = new BootPerformance([new BootRecord(new DateTime(2026, 12, 1, 8, 0, 0), 30000, 21000, 5000)],
            [new BootCulprit("Servicio", "Algo", 2, 4000)]);
        using var cts = new CancellationTokenSource();
        var server = new ServicePipeServer(name, (command, _) => command switch
        {
            ServiceProtocol.Smart => new ServiceSmart([Ata(0), SmartReport.Unavailable(1, "USB")]),
            ServiceProtocol.Boot => new ServiceBoot(boot),
            _ => throw new InvalidOperationException($"Orden desconocida: {command}"),
        });
        var running = server.RunAsync(cts.Token);
        try
        {
            var client = new ServiceClient(name, requireServiceSession: false, TimeSpan.FromSeconds(5));
            var smart = await Task.Run(client.TryGetSmart);
            Assert.NotNull(smart);
            Assert.Equal(2, smart!.Count);
            Assert.Equal(0x0001_0000_0007UL, smart[0].AtaAttributes.Single().Raw);
            Assert.True(smart[0].IsAvailable);
            Assert.Equal("USB", smart[1].Error);

            var readBoot = await Task.Run(client.TryGetBoot);
            Assert.Equal(21000, readBoot!.Latest!.MainPathMs);
            Assert.Equal("Algo", readBoot.Culprits.Single().Name);

            // Varias peticiones seguidas y una orden desconocida: el error llega y el servidor sigue.
            Assert.Null(await Task.Run(client.TryGetStatus));
            Assert.Contains("desconocida", client.LastError);
            Assert.NotNull(await Task.Run(client.TryGetSmart));
        }
        finally
        {
            cts.Cancel();
            await running;
        }
    }

    [Fact]
    public void Client_WithoutServer_ReturnsNullQuickly()
    {
        var client = new ServiceClient($"PCHealth.Nadie.{Guid.NewGuid():N}", requireServiceSession: false, TimeSpan.FromMilliseconds(100));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(client.TryGetSmart());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));
        Assert.Equal("El servicio no está en marcha", client.LastError);
    }

    [Fact]
    public async Task ReadLine_RejectsHugeRequests()
    {
        using var stream = new MemoryStream(new byte[5000]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ServicePipeServer.ReadLineAsync(stream, CancellationToken.None));
        using var ok = new MemoryStream("{\"command\":\"x\"}\nresto"u8.ToArray());
        Assert.Equal("{\"command\":\"x\"}", await ServicePipeServer.ReadLineAsync(ok, CancellationToken.None));
    }

    [Fact]
    public void MergeSmart_FillsOnlyMissingDisks()
    {
        var local = new Dictionary<int, SmartReport> { [0] = SmartReport.Unavailable(0, "Acceso denegado"), [1] = Ata(1) with { TemperatureCelsius = 40 } };
        DiagnosticContext.MergeSmart(local, [Ata(0), Ata(1) with { TemperatureCelsius = 99 }, SmartReport.Unavailable(2, "x")]);
        Assert.True(local[0].IsAvailable);
        Assert.Equal(40, local[1].TemperatureCelsius); // lo leído aquí no se sustituye
        Assert.False(local.ContainsKey(2));
    }

    [Fact]
    public void HistoryMerge_CombinesUserAndServiceDays()
    {
        var user = new[]
        {
            Snap(2, 80, smart: [new SmartSample("S1", "HDD", SmartMetrics.Temperature, 35)]),
            Snap(0, 70),
        };
        var service = new[]
        {
            Snap(3, null, boot: 20),
            Snap(2, null, boot: 25, smart: [new SmartSample("S1", "HDD", SmartMetrics.Temperature, 33), new SmartSample("S1", "HDD", SmartMetrics.Ata(5), 0)],
                volumes: [new VolumeSample("C:", "Windows", 1000, 400), new VolumeSample("D:", "Datos", 2000, 1000)]),
        };
        var merged = HistoryMerge.Merge(user, service);
        Assert.Equal([Today.AddDays(-3), Today.AddDays(-2), Today], merged.Select(s => s.Day));
        Assert.Null(merged[0].Score);

        var both = merged[1];
        Assert.Equal(80, both.Score);
        Assert.Equal(25, both.BootSeconds);
        Assert.Equal(33, both.Smart.Single(m => m.Metric == SmartMetrics.Temperature).Value); // el del servicio
        Assert.Equal(2, both.Smart.Count);
        Assert.Equal(500UL, both.Volumes.Single(v => v.Drive == "C:").FreeBytes); // la del usuario
        Assert.Contains(both.Volumes, v => v.Drive == "D:");
    }

    [Fact]
    public void ScoreDrop_IgnoresServiceDaysWithoutScore()
    {
        var history = new[] { Snap(9, 90), Snap(5, null), Snap(0, 60) };
        Assert.StartsWith("La puntuación ha bajado de 90 a 60", Assert.Single(TrendAnalyzer.Analyze(history, Today)).Title);
        Assert.Empty(TrendAnalyzer.Analyze([Snap(9, null), Snap(0, 60)], Today));
        Assert.Equal([60], TrendAnalyzer.ScoreSeries([Snap(1, null), Snap(0, 60)], Today));
    }

    [Fact]
    public void SharedStore_SavesNullScoreAndOpensReadOnly()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pchealth-shared-{Guid.NewGuid():N}.db");
        try
        {
            using (var store = new HistoryStore(path, HistoryAccess.Shared))
            {
                store.Save(Snap(1, null, boot: 30));
                Assert.True(store.Has(Today.AddDays(-1)));
                Assert.False(store.Has(Today));
            }
            Assert.False(File.Exists(path + "-wal")); // diario clásico: lo pueden leer usuarios sin permiso de escritura
            using var ro = new HistoryStore(path, HistoryAccess.ReadOnly);
            var s = Assert.Single(ro.Load(Today.AddDays(-30)));
            Assert.Null(s.Score);
            Assert.Equal(30, s.BootSeconds);
            Assert.ThrowsAny<Exception>(() => ro.Save(Snap(0, 50)));
        }
        finally
        {
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(f);
        }
    }
}
