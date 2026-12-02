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

    public static int PenaltyOf(Severity s) => s switch
    {
        Severity.Critical => CriticalPenalty,
        Severity.Warning => WarningPenalty,
        Severity.Suggestion => SuggestionPenalty,
        _ => 0,
    };

    public static HealthScore Compute(IEnumerable<CheckOutcome> outcomes)
    {
        var penalty = outcomes
            .GroupBy(o => o.Category)
            .Sum(g => Math.Min(MaxPenaltyPerCategory, g.SelectMany(o => o.Findings).Sum(f => PenaltyOf(f.Severity))));
        var value = Math.Clamp(100 - penalty, 0, 100);
        return new HealthScore(value, LabelFor(value));
    }

    public static string LabelFor(int value) => value switch
    {
        >= 90 => "Excelente",
        >= 75 => "Bien",
        >= 50 => "Mejorable",
        _ => "Necesita atención",
    };
}
