using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Theme;
using PCHealth.Core.Diagnostics;

namespace PCHealth.App.ViewModels;

/// <summary>Un hallazgo ya preparado para mostrarse.</summary>
public sealed record FindingRow(string SeverityText, Brush Brush, string Title, string WhyItMatters, string? HowToFix, string? Subject,
    IReadOnlyList<Remedy> Remedies)
{
    public bool HasRemedies => Remedies.Count > 0;
    public bool HasHowToFix => !string.IsNullOrEmpty(HowToFix);
    public bool HasSubject => !string.IsNullOrEmpty(Subject);

    public static string SeverityLabel(Severity s) => s switch
    {
        Severity.Critical => "Crítico",
        Severity.Warning => "Aviso",
        Severity.Suggestion => "Sugerencia",
        _ => "Información",
    };

    public static FindingRow From(Finding f) => new(
        SeverityLabel(f.Severity), Palette.Brush(Palette.ForSeverity(f.Severity)),
        f.Title, f.WhyItMatters, f.HowToFix, f.Subject, f.Remedies ?? []);
}

/// <summary>Una comprobación que no ha dado hallazgos, o que no se pudo hacer.</summary>
public sealed record CheckRow(string Icon, Brush Brush, string Text);

/// <summary>Una línea de «¿Cómo se calcula la nota?»: lo que resta una categoría.</summary>
public sealed record ScoreLine(string Name, string Detail, string Points, string CapNote)
{
    public bool HasCapNote => CapNote.Length > 0;
}

/// <summary>Una categoría del diagnóstico con sus hallazgos y comprobaciones.</summary>
public sealed record CategoryGroup(string Name, string Icon, Brush StatusBrush, string StatusText,
    IReadOnlyList<FindingRow> Findings, IReadOnlyList<CheckRow> Checks);

/// <summary>Pestaña Diagnóstico: puntuación del equipo y hallazgos por categoría.</summary>
public sealed partial class DiagnosticsViewModel : ObservableObject
{
    public ObservableCollection<CategoryGroup> Groups { get; } = [];

    /// <summary>Desglose de la nota: de 100 se resta lo de cada categoría.</summary>
    public ObservableCollection<ScoreLine> ScoreLines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScoreInfoToggleText))]
    private bool _showScoreInfo;

    public string ScoreInfoToggleText => ShowScoreInfo ? "Ocultar cómo se calcula" : "¿Cómo se calcula la nota?";

    [ObservableProperty] private bool _hasScoreLines;
    [ObservableProperty] private string _scoreTotalText = "";

    [RelayCommand]
    private void ToggleScoreInfo() => ShowScoreInfo = !ShowScoreInfo;

    public static string Rules =>
        $"Crítico −{HealthScore.CriticalPenalty} · Aviso −{HealthScore.WarningPenalty} · Sugerencia −{HealthScore.SuggestionPenalty} · Información no resta";
    public static string CategoryCapRule =>
        $"Cada categoría resta como mucho {HealthScore.MaxPenaltyPerCategory} puntos: un mismo problema repetido no hunde la nota entera. " +
        $"Entre todas, las sugerencias restan como mucho {HealthScore.MaxSuggestionPenalty}: son mejoras, no problemas.";
    public static string ChromiumCapRule =>
        $"Las aplicaciones con su propio Chromium restan como mucho {HealthScore.MaxPenaltyPerCheck["apps.chromium"]}: el motor depende de quien hace la aplicación, no de ti. " +
        $"Las copias de seguridad restan como mucho {HealthScore.MaxPenaltyPerCheck["security.backup"]}: no tenerlas no hace el equipo más lento, aunque conviene arreglarlo.";
    public static string LabelsRule => "90–100 Excelente · 75–89 Bien · 50–74 Mejorable · menos de 50 Necesita atención";

    [ObservableProperty] private bool _hasReport;
    [ObservableProperty] private int _score;
    [ObservableProperty] private string _scoreLabel = "";
    [ObservableProperty] private Brush _scoreBrush = Palette.Brush(Palette.Unknown);
    [ObservableProperty] private string _summaryText = "Analizando el equipo…";
    [ObservableProperty] private string _skippedText = "";
    [ObservableProperty] private bool _hasSkipped;

    /// <summary>Avisos dados por solucionados («Ya lo he solucionado») que no se muestran.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHidden), nameof(HiddenText))]
    private int _hiddenCount;

    public bool HasHidden => HiddenCount > 0;
    public string HiddenText => HiddenCount == 1 ? "1 aviso ocultado porque ya lo solucionaste" : $"{HiddenCount} avisos ocultados porque ya los solucionaste";

    [RelayCommand]
    private static void RestoreHidden() => ActionsService.Instance.RestoreDismissed();

    private static readonly Brush GoodBrush = Palette.Brush(Palette.Good);
    private static readonly Brush MutedBrush = Palette.Brush(Palette.Unknown);

    public void Load(DiagnosticReport report, int hidden = 0)
    {
        HiddenCount = hidden;
        Score = report.Score.Value;
        ScoreLabel = report.Score.Label;
        ScoreBrush = Palette.Brush(report.Score.Value switch
        {
            >= 90 => Palette.Good,
            >= 75 => Palette.ForSeverity(Severity.Suggestion),
            >= 50 => Palette.Caution,
            _ => Palette.Bad,
        });

        LoadScoreLines(report);

        var findings = report.Findings.ToList();
        var counts = findings.GroupBy(f => f.Severity).OrderByDescending(g => g.Key)
            .Where(g => g.Key > Severity.Info)
            .Select(g => $"{g.Count()} {Plural(g.Key, g.Count())}");
        var passed = report.Outcomes.Count(o => o.Status == CheckStatus.Passed);
        SummaryText = (findings.Any(f => f.Severity > Severity.Info)
                          ? string.Join(" · ", counts)
                          : "No hay nada que corregir") +
                      $"\n{report.Outcomes.Count} comprobaciones ({passed} sin problemas) en {report.Elapsed.TotalSeconds:F1} s";

        var skipped = report.Outcomes.Where(o => o.Status == CheckStatus.Skipped).ToList();
        HasSkipped = skipped.Count > 0;
        SkippedText = HasSkipped
            ? $"{skipped.Count} comprobación(es) necesitan permisos de administrador: {string.Join(", ", skipped.Select(o => o.Name))}."
            : "";

        Groups.Clear();
        foreach (var cat in report.Outcomes.GroupBy(o => o.Category).OrderBy(g => g.Key))
        {
            var rows = cat.SelectMany(o => o.Findings)
                .OrderByDescending(f => f.Severity)
                .Select(FindingRow.From)
                .ToList();
            var worst = cat.SelectMany(o => o.Findings).Select(f => (Severity?)f.Severity).Max();
            var checks = cat.Select(o => o.Status switch
            {
                CheckStatus.Passed => new CheckRow("", GoodBrush, $"{o.Name}: sin problemas"),
                CheckStatus.HasFindings => null,
                CheckStatus.Skipped => new CheckRow("", MutedBrush, $"{o.Name}: {o.Error}"),
                _ => new CheckRow("", MutedBrush, $"{o.Name}: no se pudo comprobar ({o.Error})"),
            }).OfType<CheckRow>().ToList();

            var (statusBrush, statusText) = worst switch
            {
                null => (GoodBrush, "Correcto"),
                Severity.Info => (MutedBrush, "Información"),
                var w => (Palette.Brush(Palette.ForSeverity(w.Value)),
                    $"{cat.SelectMany(o => o.Findings).Count(f => f.Severity > Severity.Info)} por revisar"),
            };
            Groups.Add(new CategoryGroup(CategoryName(cat.Key), CategoryIcon(cat.Key), statusBrush, statusText, rows, checks));
        }
        HasReport = true;
    }

    private void LoadScoreLines(DiagnosticReport report)
    {
        ScoreLines.Clear();
        foreach (var p in HealthScore.Breakdown(report.Outcomes))
        {
            var parts = new List<string>();
            if (p.Critical > 0) parts.Add($"{p.Critical} {Plural(Severity.Critical, p.Critical)}");
            if (p.Warnings > 0) parts.Add($"{p.Warnings} {Plural(Severity.Warning, p.Warnings)}");
            if (p.Suggestions > 0) parts.Add($"{p.Suggestions} {Plural(Severity.Suggestion, p.Suggestions)}");
            ScoreLines.Add(new ScoreLine(
                CategoryName(p.Category),
                string.Join(", ", parts),
                $"−{p.Applied}",
                p.IsCapped ? $"sumaría −{p.Raw}; cuenta hasta su tope" : ""));
        }
        var refund = HealthScore.SuggestionRefund(report.Outcomes);
        if (refund > 0)
            ScoreLines.Add(new ScoreLine(
                "Tope de sugerencias",
                $"entre todas restan como mucho {HealthScore.MaxSuggestionPenalty}",
                $"+{refund}",
                ""));
        HasScoreLines = ScoreLines.Count > 0;
        var lost = 100 - report.Score.Value;
        ScoreTotalText = lost == 0
            ? $"Nada resta: {report.Score.Value} de 100, {report.Score.Label.ToLowerInvariant()}."
            : $"100 − {lost} = {report.Score.Value}, que se valora como «{report.Score.Label}».";
    }

    private static string Plural(Severity s, int n) => (s, n == 1) switch
    {
        (Severity.Critical, true) => "crítico",
        (Severity.Critical, false) => "críticos",
        (Severity.Warning, true) => "aviso",
        (Severity.Warning, false) => "avisos",
        (Severity.Suggestion, true) => "sugerencia",
        _ => "sugerencias",
    };

    private static string CategoryName(DiagnosticCategory c) => c switch
    {
        DiagnosticCategory.Discos => "Salud de los discos",
        DiagnosticCategory.Almacenamiento => "Almacenamiento",
        DiagnosticCategory.Memoria => "Memoria RAM",
        DiagnosticCategory.Espacio => "Espacio libre",
        DiagnosticCategory.Arranque => "Arranque",
        DiagnosticCategory.Aplicaciones => "Aplicaciones",
        DiagnosticCategory.Seguridad => "Seguridad y actualizaciones",
        _ => "Sistema",
    };

    /// <summary>Glifos de Segoe MDL2 Assets.</summary>
    private static string CategoryIcon(DiagnosticCategory c) => c switch
    {
        DiagnosticCategory.Discos => "",        // disco duro
        DiagnosticCategory.Almacenamiento => "", // componente
        DiagnosticCategory.Memoria => "",       // chip
        DiagnosticCategory.Espacio => "",       // carpeta
        DiagnosticCategory.Arranque => "",      // encendido
        DiagnosticCategory.Aplicaciones => "",  // apps
        DiagnosticCategory.Seguridad => "",     // escudo
        _ => "",                                // sistema
    };
}
