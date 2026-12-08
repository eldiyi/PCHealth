using PCHealth.Core.Actions;
using PCHealth.Core.Apps;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.History;
using PCHealth.Core.SystemHealth;
using Xunit;

namespace PCHealth.Tests;

/// <summary>Atajos de los hallazgos, «Arreglar todo lo seguro» y el progreso.</summary>
public sealed class RemedyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"pchealth-remedy-{Guid.NewGuid():N}");

    public RemedyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void Remedy_Flags()
    {
        Assert.True(new Remedy(RemedyKind.EmptyFolders, "x").IsSafeFix);
        Assert.True(new Remedy(RemedyKind.SetBalancedPower, "x").IsSafeFix);
        Assert.False(new Remedy(RemedyKind.EmptyRecycleBin, "x").IsSafeFix); // puede haber algo que recuperar
        Assert.True(new Remedy(RemedyKind.EmptyRecycleBin, "x").IsDestructive);
        Assert.True(Remedy.ChooseStartup.IsDestructive);
        Assert.False(Remedy.ChooseStartup.IsSafeFix); // hay que elegir
        Assert.False(Remedy.ReliabilityMonitor.IsDestructive);
        Assert.Equal("/rel", Remedy.ReliabilityMonitor.Arguments);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070", "nvidia.com")]
    [InlineData("AMD Radeon RX 7800 XT", "amd.com")]
    [InlineData("Intel(R) Arc(TM) A770", "intel.")]
    [InlineData("Microsoft Basic Display Adapter", null)]
    public void GpuDriverPage_ByVendor(string gpu, string? host)
    {
        var page = Remedy.GpuDriverPage(gpu);
        if (host is null) Assert.Null(page);
        else Assert.Contains(host, page!.Target);
    }

    [Fact]
    public void Settings_RemediesIncludeSafeFixes()
    {
        var f = WindowsSettingsCheck.Evaluate(new SettingsData(
            new WindowsSettings(true, true, PowerPlanKind.PowerSaver, "Ahorro de energía", false, false), HasBattery: false)).ToList();

        Assert.Contains(f.Single(x => x.CheckId == "system.settings.power-saver").Remedies!, r => r.Kind == RemedyKind.SetBalancedPower);
        Assert.Contains(f.Single(x => x.CheckId == "system.settings.game-mode").Remedies!, r => r.Kind == RemedyKind.EnableGameMode);
        Assert.All(f, x => Assert.NotEmpty(x.Remedies!)); // todos llevan al menos un atajo
    }

    [Fact]
    public void Startup_RemediesOfferPicker()
    {
        var entries = Enumerable.Range(0, 14).Select(i => new AutostartEntry($"App{i}", $"app{i}.exe", null, "Registro (usuario)", true)).ToList();
        var f = StartupCheck.Evaluate(new StartupData(entries, [])).Single();
        Assert.Equal(RemedyKind.ManageStartup, f.Remedies![0].Kind);
    }

    [Fact]
    public void SafeFixes_OnePerFindingAndScoreGain()
    {
        var caches = new Finding("space.junk.caches", Severity.Suggestion, "cachés", "", Impact: new Impact(DiskBytes: 5UL << 30),
            Remedies: [new Remedy(RemedyKind.EmptyFolders, "Vaciar…", "c", ["a"]), new Remedy(RemedyKind.OpenSettings, "Abrir", "ms-settings:x")]);
        var power = new Finding("system.settings.power-saver", Severity.Suggestion, "energía", "",
            Remedies: [new Remedy(RemedyKind.SetBalancedPower, "Equilibrado")]);
        var bin = new Finding("space.junk.review", Severity.Info, "papelera", "", Remedies: [new Remedy(RemedyKind.EmptyRecycleBin, "Vaciar")]);
        var other = new Finding("x", Severity.Warning, "otro", "");
        var outcomes = new List<CheckOutcome>
        {
            new("space.junk", "Basura", DiagnosticCategory.Espacio, CheckStatus.HasFindings, [caches, bin], null, TimeSpan.Zero),
            new("system.settings", "Opciones", DiagnosticCategory.Sistema, CheckStatus.HasFindings, [power, other], null, TimeSpan.Zero),
        };

        var fixes = RemedyActions.SafeFixes(outcomes.SelectMany(o => o.Findings));
        Assert.Equal([RemedyKind.EmptyFolders, RemedyKind.SetBalancedPower], fixes.Select(x => x.Remedy.Kind));

        var before = HealthScore.Compute(outcomes).Value;
        Assert.Equal(before + 2 * HealthScore.SuggestionPenalty, RemedyActions.ScoreWithout(outcomes, fixes.Select(x => x.Finding)));
    }

    [Fact]
    public void Prepare_EmptyFolders_DeletesContents()
    {
        var cache = Directory.CreateDirectory(Path.Combine(_dir, "a", "b", "cache")).FullName;
        File.WriteAllBytes(Path.Combine(cache, "f.bin"), new byte[1000]);
        var log = new ActionLog(Path.Combine(_dir, "acciones.log"));

        var prepared = RemedyActions.Prepare(new Remedy(RemedyKind.EmptyFolders, "Vaciar…", "caché", [cache]), log)!;
        Assert.Equal(1000, prepared.Plan.TotalBytes);
        var result = prepared.Execute();

        Assert.Equal(1000, result.FreedBytes);
        Assert.True(Directory.Exists(cache));
        Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
        Assert.Equal((1000L, 1), log.Summary(DateTime.Now.AddMinutes(-1)));
        Assert.Null(RemedyActions.Prepare(Remedy.ReliabilityMonitor, log)); // no cambia nada
    }

    [Fact]
    public void Combine_RunsAllAndAddsUp()
    {
        PreparedAction A(string t, Func<ActionResult> run) => new(new ActionPlan(t, "", "deshacer " + t, "ok", [new PlannedItem(t, 10)]), run);
        var combined = PreparedAction.Combine("Todo",
        [
            A("uno", () => new ActionResult(1, 0, 100, [])),
            A("dos", () => throw new IOException("en uso")),
            A("tres", () => new ActionResult(2, 1, 50, ["x"])),
        ]);

        Assert.Equal(3, combined.Plan.Items.Count);
        Assert.Contains("• dos", combined.Plan.Description);
        var r = combined.Execute();
        Assert.Equal(3, r.Done);
        Assert.Equal(2, r.Failed);
        Assert.Equal(150, r.FreedBytes);
        Assert.Contains(r.Errors, e => e.Contains("dos: en uso"));
    }

    [Fact]
    public void LogEntry_FreedBytesRoundTripAndOldLines()
    {
        var e = new ActionLogEntry(new DateTime(2026, 12, 8, 10, 0, 0), "Borrar", @"C:\x", true, "1 KB", 1024);
        Assert.Equal(1024, ActionLogEntry.Parse(e.ToLine())!.FreedBytes);
        Assert.Null(ActionLogEntry.Parse("2026-12-01 10:00:00\tPapelera\tC:\\a\tOK\t1 KB")!.FreedBytes);
    }

    [Fact]
    public void StartupPlanDisable_ListsAll()
    {
        var plan = StartupManager.PlanDisable([new AutostartEntry("A", "a.exe", null, "s", true), new AutostartEntry("B", "b.exe", null, "s", true)]);
        Assert.Equal(2, plan.Items.Count);
        Assert.Contains("2 programas", plan.Title);
    }

    [Fact]
    public void Progress_Describe()
    {
        HistorySnapshot S(int day, int? score) => new(new DateOnly(2026, 11, day), new DateTime(2026, 11, day), score, null, [], [], []);

        Assert.Null(Progress.Describe([S(1, 50)], 0, 0));
        Assert.Equal("Has liberado 23,0 GB con PCHealth en el último mes y la puntuación ha subido de 45 (2 nov) a 78.",
            Progress.Describe([S(5, null), S(2, 45), S(20, 78)], 23L << 30, 4));
        Assert.Equal("Has hecho 1 arreglo con PCHealth en el último mes.", Progress.Describe([], 0, 1));
        Assert.Equal("La puntuación ha bajado de 80 (1 nov) a 70.", Progress.Describe([S(1, 80), S(3, 70)], 0, 0));
    }
}
