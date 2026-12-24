using System.Diagnostics;

namespace PCHealth.Core.Diagnostics;

public enum CheckStatus { Passed, HasFindings, Skipped, Failed, TimedOut }

/// <summary>Resultado de una comprobación concreta.</summary>
public sealed record CheckOutcome(
    string Id,
    string Name,
    DiagnosticCategory Category,
    CheckStatus Status,
    IReadOnlyList<Finding> Findings,
    string? Error,
    TimeSpan Elapsed);

/// <summary>Resultado de un diagnóstico completo.</summary>
public sealed record DiagnosticReport(IReadOnlyList<CheckOutcome> Outcomes, HealthScore Score, TimeSpan Elapsed, DateTime CreatedAt)
{
    public IEnumerable<Finding> Findings => Outcomes.SelectMany(o => o.Findings);

    /// <summary>Claves de «Ya lo he solucionado» que tiene este hallazgo.</summary>
    public static IEnumerable<string> DismissKeys(Finding f)
        => (f.Remedies ?? []).Where(r => r.Kind == RemedyKind.Dismiss && r.Target is not null).Select(r => r.Target!);

    /// <summary>
    /// El informe sin los hallazgos que el usuario ha dado por solucionados (puntuación recalculada).
    /// <paramref name="hidden"/> dice cuántos se han quitado.
    /// </summary>
    public DiagnosticReport WithoutDismissed(IEnumerable<string> dismissed, out int hidden)
    {
        var keys = dismissed.ToHashSet(StringComparer.Ordinal);
        var count = 0;
        var outcomes = Outcomes.Select(o =>
        {
            var kept = o.Findings.Where(f => !DismissKeys(f).Any(keys.Contains)).ToList();
            if (kept.Count == o.Findings.Count) return o;
            count += o.Findings.Count - kept.Count;
            return o with
            {
                Findings = kept,
                Status = o.Status == CheckStatus.HasFindings && kept.Count == 0 ? CheckStatus.Passed : o.Status,
            };
        }).ToList();
        hidden = count;
        return count == 0 ? this : this with { Outcomes = outcomes, Score = HealthScore.Compute(outcomes) };
    }
}

/// <summary>
/// Ejecuta las comprobaciones en paralelo. Cada una tiene un tiempo límite y sus errores se
/// capturan: una comprobación que falla o se cuelga no tumba las demás.
/// </summary>
public sealed class DiagnosticRunner(IReadOnlyList<IHealthCheck> checks, TimeSpan? timeoutPerCheck = null)
{
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(20);

    private readonly TimeSpan _timeout = timeoutPerCheck ?? DefaultTimeout;

    /// <summary>Todas las comprobaciones disponibles, en el orden en que se muestran.</summary>
    public static IReadOnlyList<IHealthCheck> DefaultChecks { get; } =
    [
        new Checks.DiskHealthCheck(),
        new Checks.FreeSpaceCheck(),
        new Checks.JunkCheck(),
        new Checks.StorageConfigCheck(),
        new Checks.PcieLinkCheck(),
        new Checks.MemoryCheck(),
        new Checks.MemoryTestCheck(),
        new Checks.EmbeddedChromiumCheck(),
        new Checks.CrashCheck(),
        new Checks.WheaCheck(),
        new Checks.BootPerformanceCheck(),
        new Checks.StartupCheck(),
        new Checks.ReliabilityCheck(),
        new Checks.RuntimesCheck(),
        new Checks.BatteryCheck(),
        new Checks.WindowsSettingsCheck(),
        new Checks.NetworkCheck(),
        new Checks.GpuDriverCheck(),
        new Checks.DriverCheck(),
        new Checks.UpdatesCheck(),
        new Checks.SecurityCheck(),
        new Checks.BackupCheck(),
    ];

    public static DiagnosticRunner CreateDefault() => new(DefaultChecks);

    /// <exception cref="OperationCanceledException">Si se cancela <paramref name="ct"/>.</exception>
    public async Task<DiagnosticReport> RunAsync(DiagnosticContext ctx, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var outcomes = await Task.WhenAll(checks.Select(c => RunOneAsync(c, ctx, ct)));
        ct.ThrowIfCancellationRequested();
        return new DiagnosticReport(outcomes, HealthScore.Compute(outcomes), sw.Elapsed, DateTime.Now);
    }

    private async Task<CheckOutcome> RunOneAsync(IHealthCheck check, DiagnosticContext ctx, CancellationToken ct)
    {
        CheckOutcome Outcome(CheckStatus s, IReadOnlyList<Finding> f, string? error, TimeSpan t)
            => new(check.Id, check.Name, check.Category, s, f, error, t);

        if (check.RequiresAdmin && !ctx.HasElevatedData)
            return Outcome(CheckStatus.Skipped, [], "Necesita permisos de administrador", TimeSpan.Zero);

        var limit = check.Timeout ?? _timeout;
        var sw = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            // Task.Run: una comprobación síncrona y lenta no debe bloquear a las demás.
            var work = Task.Run(() => check.RunsInBackground
                ? Performance.LowPriority.Run(() => check.RunAsync(ctx, timeout.Token))
                : check.RunAsync(ctx, timeout.Token), timeout.Token);
            // Si la comprobación ignora el token, no la esperamos más allá del límite.
            var finished = await Task.WhenAny(work, Task.Delay(Timeout.InfiniteTimeSpan, timeout.Token));
            if (finished != work)
            {
                ct.ThrowIfCancellationRequested();
                ObserveLater(work);
                return Outcome(CheckStatus.TimedOut, [], $"Tardó más de {limit.TotalSeconds:F0} s", sw.Elapsed);
            }

            var findings = await work;
            return Outcome(findings.Count > 0 ? CheckStatus.HasFindings : CheckStatus.Passed, findings, null, sw.Elapsed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Outcome(CheckStatus.TimedOut, [], $"Tardó más de {limit.TotalSeconds:F0} s", sw.Elapsed);
        }
        catch (Exception ex)
        {
            return Outcome(CheckStatus.Failed, [], ex.Message, sw.Elapsed);
        }
    }

    /// <summary>Evita excepciones no observadas de una comprobación abandonada por tiempo.</summary>
    private static void ObserveLater(Task task) =>
        task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
}
