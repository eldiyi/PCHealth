using PCHealth.Core.Diagnostics;

namespace PCHealth.Core.Actions;

/// <summary>Una acción lista para enseñar (vista previa) y ejecutar.</summary>
public sealed record PreparedAction(ActionPlan Plan, Func<ActionResult> Execute)
{
    /// <summary>
    /// Junta varias acciones en una sola vista previa («Arreglar todo lo seguro»). Se ejecutan en orden
    /// y un fallo en una no impide las demás.
    /// </summary>
    public static PreparedAction Combine(string title, IReadOnlyList<PreparedAction> actions)
    {
        if (actions.Count == 1) return actions[0];
        var plan = new ActionPlan(title,
            "Se hará lo siguiente:\n" + string.Join("\n", actions.Select(a => "• " + a.Plan.Title)),
            string.Join(" ", actions.Select(a => a.Plan.Undo).Distinct()),
            "Hacerlo todo",
            actions.SelectMany(a => a.Plan.Items).ToList())
        {
            ChangesSystem = actions.Any(a => a.Plan.ChangesSystem),
        };
        return new PreparedAction(plan, () =>
        {
            var results = actions.Select(a =>
            {
                try { return a.Execute(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    return new ActionResult(0, a.Plan.Items.Count, 0, [$"{a.Plan.Title}: {ex.Message}"]);
                }
            }).ToList();
            return new ActionResult(results.Sum(r => r.Done), results.Sum(r => r.Failed), results.Sum(r => r.FreedBytes),
                results.SelectMany(r => r.Errors).ToList());
        });
    }
}

/// <summary>Convierte los atajos de los hallazgos que cambian algo en acciones con vista previa.</summary>
public static class RemedyActions
{
    /// <summary>
    /// Prepara la acción de un atajo (puede tardar: mide carpetas). Null si el atajo no cambia nada
    /// o necesita que el usuario elija antes (programas de inicio).
    /// </summary>
    public static PreparedAction? Prepare(Remedy remedy, ActionLog log)
    {
        switch (remedy.Kind)
        {
            case RemedyKind.EmptyFolders:
                var plan = CacheCleaner.PlanEmpty(remedy.Target ?? remedy.Label, remedy.Paths ?? []);
                return new PreparedAction(plan, () => CacheCleaner.Execute(plan, log));
            case RemedyKind.EmptyRecycleBin:
                return new PreparedAction(RecycleBin.PlanEmpty(), () => RecycleBin.Empty(log));
            case RemedyKind.SetBalancedPower:
                return new PreparedAction(SystemTweaks.PlanBalancedPower(), () => SystemTweaks.SetBalancedPower(log));
            case RemedyKind.EnableGameMode:
                return new PreparedAction(SystemTweaks.PlanGameMode(), () => SystemTweaks.EnableGameMode(log));
            default:
                return null;
        }
    }

    /// <summary>Los arreglos seguros de un diagnóstico: uno por hallazgo, sin repetir el mismo atajo.</summary>
    public static IReadOnlyList<(Finding Finding, Remedy Remedy)> SafeFixes(IEnumerable<Finding> findings) =>
        findings.SelectMany(f => (f.Remedies ?? []).Where(r => r.IsSafeFix).Take(1).Select(r => (f, r)))
            .DistinctBy(x => (x.r.Kind, x.r.Target))
            .ToList();

    /// <summary>La puntuación que quedaría si se resolvieran esos hallazgos.</summary>
    public static int ScoreWithout(IEnumerable<CheckOutcome> outcomes, IEnumerable<Finding> resolved)
    {
        var gone = resolved.ToHashSet();
        return HealthScore.Compute(outcomes.Select(o => o with { Findings = o.Findings.Where(f => !gone.Contains(f)).ToList() })).Value;
    }
}
