using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.Models;

namespace PCHealth.Tests;

public class DiagnosticRunnerTests
{
    private const ulong GB = 1UL << 30;

    private static DiagnosticContext Context(
        bool isAdmin = true,
        PhysicalDiskInfo[]? disks = null,
        Dictionary<int, SmartReport>? smart = null,
        VolumeInfo[]? volumes = null)
        => new(
            new SystemInventory("PC", "Windows", null, null, [], disks ?? [], volumes ?? [], DateTime.Now),
            smart ?? [], StorageEnvironment.Empty, isAdmin, []);

    private static Finding F(Severity s, string id = "x") => new(id, s, "título", "porque");

    /// <summary>Comprobación configurable para probar el runner.</summary>
    private sealed class FakeCheck(
        string id,
        Func<CancellationToken, Task<IReadOnlyList<Finding>>> run,
        DiagnosticCategory category = DiagnosticCategory.Sistema,
        bool requiresAdmin = false) : IHealthCheck
    {
        public string Id => id;
        public string Name => id;
        public DiagnosticCategory Category => category;
        public bool RequiresAdmin => requiresAdmin;
        public Task<IReadOnlyList<Finding>> RunAsync(DiagnosticContext ctx, CancellationToken ct) => run(ct);
    }

    private static FakeCheck Returning(string id, params Finding[] findings)
        => new(id, _ => Task.FromResult<IReadOnlyList<Finding>>(findings));

    // ------------------------------------------------------------ Runner

    [Fact]
    public async Task Failures_and_timeouts_do_not_stop_the_other_checks()
    {
        var checks = new IHealthCheck[]
        {
            Returning("ok"),
            Returning("findings", F(Severity.Warning)),
            new FakeCheck("throws", _ => throw new InvalidOperationException("boom")),
            new FakeCheck("hangs", async ct => { await Task.Delay(Timeout.Infinite, ct); return []; }),
            // Ignora el token: el runner no debe esperarla más allá del límite.
            new FakeCheck("stubborn", _ => { Thread.Sleep(30_000); return Task.FromResult<IReadOnlyList<Finding>>([]); }),
        };

        var started = DateTime.UtcNow;
        // Límite holgado: en un servidor de CI saturado (las demás pruebas van en paralelo), hasta lanzar una
        // comprobación puede tardar varios segundos. Lo que importa es que no se espera a la que ignora el token (30 s).
        var report = await new DiagnosticRunner(checks, TimeSpan.FromSeconds(6)).RunAsync(Context());

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20));
        var byId = report.Outcomes.ToDictionary(o => o.Id);
        Assert.Equal(CheckStatus.Passed, byId["ok"].Status);
        Assert.Equal(CheckStatus.HasFindings, byId["findings"].Status);
        Assert.Equal(CheckStatus.Failed, byId["throws"].Status);
        Assert.Equal("boom", byId["throws"].Error);
        Assert.Equal(CheckStatus.TimedOut, byId["hangs"].Status);
        Assert.Equal(CheckStatus.TimedOut, byId["stubborn"].Status);
        Assert.Single(report.Findings);
    }

    [Fact]
    public async Task Admin_only_checks_are_skipped_without_admin()
    {
        var ran = false;
        var check = new FakeCheck("admin", _ => { ran = true; return Task.FromResult<IReadOnlyList<Finding>>([]); }, requiresAdmin: true);

        var report = await new DiagnosticRunner([check]).RunAsync(Context(isAdmin: false));

        Assert.False(ran);
        Assert.Equal(CheckStatus.Skipped, Assert.Single(report.Outcomes).Status);
    }

    [Fact]
    public async Task Cancelling_the_whole_run_throws()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var check = new FakeCheck("hangs", async ct => { await Task.Delay(Timeout.Infinite, ct); return []; });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new DiagnosticRunner([check], TimeSpan.FromSeconds(30)).RunAsync(Context(), cts.Token));
    }

    // ------------------------------------------------------------ Puntuación

    private static CheckOutcome Outcome(DiagnosticCategory c, params Finding[] f)
        => new("id", "n", c, f.Length > 0 ? CheckStatus.HasFindings : CheckStatus.Passed, f, null, TimeSpan.Zero);

    [Fact]
    public void Score_subtracts_by_severity()
    {
        Assert.Equal(100, HealthScore.Compute([Outcome(DiagnosticCategory.Memoria)]).Value);
        Assert.Equal(100, HealthScore.Compute([Outcome(DiagnosticCategory.Discos, F(Severity.Info))]).Value);
        Assert.Equal(95, HealthScore.Compute([Outcome(DiagnosticCategory.Almacenamiento, F(Severity.Suggestion))]).Value);
        Assert.Equal(45, HealthScore.Compute([
            Outcome(DiagnosticCategory.Discos, F(Severity.Critical)),
            Outcome(DiagnosticCategory.Memoria, F(Severity.Warning)),
        ]).Value);
    }

    [Fact]
    public void Score_penalty_is_capped_per_category_and_never_negative()
    {
        var manyWarnings = Enumerable.Repeat(F(Severity.Warning), 10).ToArray();
        Assert.Equal(100 - HealthScore.MaxPenaltyPerCategory,
            HealthScore.Compute([Outcome(DiagnosticCategory.Espacio, manyWarnings)]).Value);

        var everything = Enum.GetValues<DiagnosticCategory>().Select(c => Outcome(c, F(Severity.Critical), F(Severity.Critical)));
        var score = HealthScore.Compute(everything);
        Assert.Equal(0, score.Value);
        Assert.Equal("Necesita atención", score.Label);
    }

    [Fact]
    public void Breakdown_explains_what_each_category_subtracts()
    {
        var outcomes = new[]
        {
            Outcome(DiagnosticCategory.Espacio, Enumerable.Repeat(F(Severity.Warning), 4).ToArray()), // 60 → tope de 50
            Outcome(DiagnosticCategory.Memoria, F(Severity.Suggestion), F(Severity.Info)),
            Outcome(DiagnosticCategory.Discos),
        };
        var parts = HealthScore.Breakdown(outcomes);

        Assert.Equal([DiagnosticCategory.Espacio, DiagnosticCategory.Memoria], parts.Select(p => p.Category));
        Assert.Equal(new CategoryPenalty(DiagnosticCategory.Espacio, 0, 4, 0, 60, 50), parts[0]);
        Assert.True(parts[0].IsCapped);
        Assert.Equal(5, parts[1].Applied);
        Assert.Equal(100 - 55, HealthScore.Compute(outcomes).Value);
    }

    [Fact]
    public void Score_suggestions_together_cost_at_most_their_cap()
    {
        // Seis sugerencias en categorías distintas restarían 30; entre todas cuentan como mucho 15.
        var suggestions = new[]
        {
            DiagnosticCategory.Espacio, DiagnosticCategory.Arranque, DiagnosticCategory.Aplicaciones,
            DiagnosticCategory.Sistema, DiagnosticCategory.Memoria, DiagnosticCategory.Almacenamiento,
        }.Select(c => Outcome(c, F(Severity.Suggestion))).ToList();
        Assert.Equal(100 - HealthScore.MaxSuggestionPenalty, HealthScore.Compute(suggestions).Value);
        Assert.Equal(30 - HealthScore.MaxSuggestionPenalty, HealthScore.SuggestionRefund(suggestions));

        // Los avisos siguen restando todo lo suyo.
        var withWarning = suggestions.Append(Outcome(DiagnosticCategory.Discos, F(Severity.Warning))).ToList();
        Assert.Equal(100 - HealthScore.MaxSuggestionPenalty - HealthScore.WarningPenalty, HealthScore.Compute(withWarning).Value);

        // Con pocas sugerencias no cambia nada.
        Assert.Equal(0, HealthScore.SuggestionRefund([Outcome(DiagnosticCategory.Espacio, F(Severity.Suggestion), F(Severity.Suggestion))]));
    }

    [Fact]
    public void Score_suggestion_cap_counts_the_category_cap_first()
    {
        // Espacio: 3 avisos (45) + 2 sugerencias (10) = 55 → tope de 50, de los que solo 5 son de sugerencias.
        // Sistema: 3 sugerencias (15). En total, 20 de sugerencias → se devuelven 5.
        var outcomes = new[]
        {
            Outcome(DiagnosticCategory.Espacio, F(Severity.Warning), F(Severity.Warning), F(Severity.Warning), F(Severity.Suggestion), F(Severity.Suggestion)),
            Outcome(DiagnosticCategory.Sistema, F(Severity.Suggestion), F(Severity.Suggestion), F(Severity.Suggestion)),
        };
        Assert.Equal(5, HealthScore.SuggestionRefund(outcomes));
        Assert.Equal(100 - 50 - 15 + 5, HealthScore.Compute(outcomes).Value);
    }

    [Fact]
    public void Score_embedded_chromium_only_costs_a_few_points()
    {
        // Un aviso y dos sugerencias restarían 25; el Chromium de dentro de las apps no lo controla el usuario.
        var chromium = Outcome(DiagnosticCategory.Aplicaciones, F(Severity.Warning), F(Severity.Suggestion), F(Severity.Suggestion)) with { Id = "apps.chromium" };
        Assert.Equal(100 - HealthScore.MaxPenaltyPerCheck["apps.chromium"], HealthScore.Compute([chromium]).Value);

        // Otra comprobación de la misma categoría sigue restando lo suyo.
        var other = Outcome(DiagnosticCategory.Aplicaciones, F(Severity.Warning));
        Assert.Equal(100 - 8 - 15, HealthScore.Compute([chromium, other]).Value);
    }

    // ------------------------------------------------------------ Comprobaciones

    [Fact]
    public void Free_space_is_stricter_for_the_windows_drive()
    {
        VolumeInfo Vol(ulong totalGb, ulong freeGb) => new("D:", "", "NTFS", totalGb * GB, freeGb * GB, 0);

        Assert.Equal(Severity.Critical, FreeSpaceCheck.Check(Vol(500, 8), isSystem: true)!.Severity);
        Assert.Equal(Severity.Warning, FreeSpaceCheck.Check(Vol(500, 20), isSystem: true)!.Severity);
        Assert.Null(FreeSpaceCheck.Check(Vol(500, 60), isSystem: true));

        // Un disco de datos de 4 TB con 300 GB libres (7 %) está bien: el porcentaje se limita en GB.
        Assert.Null(FreeSpaceCheck.Check(Vol(4000, 300), isSystem: false));
        Assert.Equal(Severity.Warning, FreeSpaceCheck.Check(Vol(1000, 10), isSystem: false)!.Severity);
        Assert.Equal(Severity.Suggestion, FreeSpaceCheck.Check(Vol(1000, 40), isSystem: false)!.Severity);
    }

    [Fact]
    public async Task Disk_health_uses_smart_first_and_windows_as_fallback()
    {
        var sata = new PhysicalDiskInfo(0, "HDD", "S", "F", DiskMediaType.HDD, DiskBusType.SATA, 1000 * GB, WindowsHealthStatus.Healthy, "OK");
        var nvme = new PhysicalDiskInfo(1, "NVMe", "S", "F", DiskMediaType.SSD, DiskBusType.NVMe, 1000 * GB, WindowsHealthStatus.Unhealthy, "OK");
        var badSmart = new SmartReport(0, SmartSource.AtaSmart,
            new HealthAssessment(HealthLevel.Bad, null, ["Sectores reasignados (0x05) por debajo del umbral"]),
            40, null, null, [], null, null);

        var withSmart = await new DiskHealthCheck().RunAsync(
            Context(disks: [sata, nvme], smart: new() { [0] = badSmart }), CancellationToken.None);
        Assert.Equal(2, withSmart.Count);
        Assert.All(withSmart, f => Assert.Equal(Severity.Critical, f.Severity));
        Assert.Contains(withSmart, f => f.CheckId == "disk.health.windows");

        // Sin admin y sin SMART en el SATA: solo un aviso informativo (no resta puntos).
        var noAdmin = await new DiskHealthCheck().RunAsync(
            Context(isAdmin: false, disks: [sata], smart: new() { [0] = SmartReport.Unavailable(0, "Acceso denegado") }),
            CancellationToken.None);
        Assert.Equal(Severity.Info, Assert.Single(noAdmin).Severity);
    }
}
