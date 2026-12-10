namespace PCHealth.Core.Diagnostics;

/// <summary>
/// Puntuación del equipo de 0 a 100. Se resta por cada hallazgo según su gravedad, con un
/// máximo por categoría: muchos avisos de lo mismo no deben hundir la nota entera.
/// </summary>
public sealed record HealthScore(int Value, string Label)
{
    public const int CriticalPenalty = 40;
    public const int WarningPenalty = 15;
    public const int SuggestionPenalty = 5;
    public const int MaxPenaltyPerCategory = 50;

    /// <summary>
    /// Entre todas, las sugerencias restan como mucho esto: son mejoras, no problemas, y muchas pequeñas no deben
    /// dejar en «Necesita atención» un equipo que funciona bien. La nota la marcan sobre todo los críticos y los avisos.
    /// </summary>
    public const int MaxSuggestionPenalty = 15;

    /// <summary>
    /// Comprobaciones que restan menos que el resto. El Chromium de dentro de Discord, Spotify… depende de quien hace
    /// la aplicación: conviene saberlo y actualizarlas, pero el usuario no puede arreglar el motor y no debe hundir la nota.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> MaxPenaltyPerCheck = new Dictionary<string, int>
    {
        ["apps.chromium"] = 8,
        // Sin copia de seguridad se avisa (es grave si el disco falla), pero el equipo funciona igual de bien: resta algo menos.
        ["security.backup"] = 10,
    };

    public static int PenaltyOf(Severity s) => s switch
    {
        Severity.Critical => CriticalPenalty,
        Severity.Warning => WarningPenalty,
        Severity.Suggestion => SuggestionPenalty,
        _ => 0,
    };

    public static HealthScore Compute(IEnumerable<CheckOutcome> outcomes)
    {
        var list = outcomes as IReadOnlyCollection<CheckOutcome> ?? outcomes.ToList();
        var value = Math.Clamp(100 - Breakdown(list).Sum(c => c.Applied) + SuggestionRefund(list), 0, 100);
        return new HealthScore(value, LabelFor(value));
    }

    /// <summary>
    /// Puntos que se devuelven porque las sugerencias, sumadas, pasan de <see cref="MaxSuggestionPenalty"/>.
    /// Se cuenta lo que resta cada categoría ya con sus topes, tomando primero los críticos y avisos como parte de ese tope.
    /// </summary>
    public static int SuggestionRefund(IEnumerable<CheckOutcome> outcomes)
    {
        var suggestions = outcomes
            .GroupBy(o => o.Category)
            .Sum(g =>
            {
                var applied = Math.Min(MaxPenaltyPerCategory, g.Sum(PenaltyOf));
                var serious = Math.Min(applied, g.Sum(SeriousPenaltyOf));
                return applied - serious;
            });
        return Math.Max(0, suggestions - MaxSuggestionPenalty);
    }

    /// <summary>
    /// Lo que resta cada categoría, para explicar la nota: cuántos hallazgos de cada gravedad tiene, lo que sumarían
    /// sin límites y lo que de verdad se resta. Solo las categorías que restan algo, de más a menos.
    /// </summary>
    public static IReadOnlyList<CategoryPenalty> Breakdown(IEnumerable<CheckOutcome> outcomes)
        => outcomes
            .GroupBy(o => o.Category)
            .Select(g =>
            {
                var findings = g.SelectMany(o => o.Findings).ToList();
                return new CategoryPenalty(
                    g.Key,
                    findings.Count(f => f.Severity == Severity.Critical),
                    findings.Count(f => f.Severity == Severity.Warning),
                    findings.Count(f => f.Severity == Severity.Suggestion),
                    findings.Sum(f => PenaltyOf(f.Severity)),
                    Math.Min(MaxPenaltyPerCategory, g.Sum(PenaltyOf)));
            })
            .Where(c => c.Raw > 0)
            .OrderByDescending(c => c.Applied)
            .ToList();

    private static int PenaltyOf(CheckOutcome o)
    {
        var sum = o.Findings.Sum(f => PenaltyOf(f.Severity));
        return MaxPenaltyPerCheck.TryGetValue(o.Id, out var cap) ? Math.Min(cap, sum) : sum;
    }

    /// <summary>Lo que resta una comprobación solo por sus críticos y avisos, con su tope.</summary>
    private static int SeriousPenaltyOf(CheckOutcome o)
    {
        var sum = o.Findings.Where(f => f.Severity >= Severity.Warning).Sum(f => PenaltyOf(f.Severity));
        return MaxPenaltyPerCheck.TryGetValue(o.Id, out var cap) ? Math.Min(cap, sum) : sum;
    }

    public static string LabelFor(int value) => value switch
    {
        >= 90 => "Excelente",
        >= 75 => "Bien",
        >= 50 => "Mejorable",
        _ => "Necesita atención",
    };
}

/// <summary>Lo que resta una categoría: <see cref="Raw"/> es la suma sin límites y <see cref="Applied"/> lo que cuenta.</summary>
public sealed record CategoryPenalty(DiagnosticCategory Category, int Critical, int Warnings, int Suggestions, int Raw, int Applied)
{
    public bool IsCapped => Applied < Raw;
}
