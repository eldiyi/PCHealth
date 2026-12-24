using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PCHealth.App.Theme;
using PCHealth.Core.Actions;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.History;
using PCHealth.Core.Reporting;

namespace PCHealth.App.ViewModels;

/// <summary>Una tarjeta de estado del panel general, ya con su color e icono.</summary>
public sealed record StatusCardRow(string Icon, string Title, string Value, string Detail, string LevelText, Brush Brush, string? LinkText = null)
{
    public bool HasLink => LinkText is not null;
}

/// <summary>Una de «las 3 cosas que deberías hacer».</summary>
public sealed record ActionRow(int Number, string Title, string HowToFix, string? Gain, Brush Brush, IReadOnlyList<Remedy> Remedies)
{
    public bool HasRemedies => Remedies.Count > 0;
    public bool HasGain => !string.IsNullOrEmpty(Gain);
}

/// <summary>Pestaña Resumen: estado de un vistazo, lo más importante que hacer y exportar el informe.</summary>
/// <summary>Un aviso de tendencia (historial de 30 días).</summary>
public sealed record TrendRow(string Title, string Detail, Brush Brush);

public sealed partial class OverviewViewModel : ObservableObject
{
    public ObservableCollection<TrendRow> Trends { get; } = [];

    [ObservableProperty] private IReadOnlyList<double> _scoreHistory = [];
    [ObservableProperty] private bool _hasScoreHistory;
    [ObservableProperty] private string _serviceStatus = "";
    [ObservableProperty] private bool _hasTrends;
    [ObservableProperty] private string _historyStatus = "El historial se guarda al terminar el análisis.";
    [ObservableProperty] private string? _progressText;
    [ObservableProperty] private bool _hasProgress;

    // ---- «Arreglar todo lo seguro»
    private IReadOnlyList<Remedy> _safeFixes = [];
    [ObservableProperty] private bool _hasSafeFixes;
    [ObservableProperty] private string _safeFixGain = "";
    [ObservableProperty] private string _safeFixDetail = "";

    /// <summary>Tendencias de los últimos 30 días y gráfica de la puntuación.</summary>
    public void LoadHistory(HistoryResult history)
    {
        ScoreHistory = TrendAnalyzer.ScoreSeries(history.History, history.Today);
        HasScoreHistory = ScoreHistory.Count >= 2;
        Trends.Clear();
        foreach (var a in history.Alerts)
            Trends.Add(new TrendRow(a.Title, a.Detail, Palette.Brush(Palette.ForLevel(a.Level))));
        HasTrends = Trends.Count > 0;
        var (freed, done) = ActionsService.Instance.Log.Summary(DateTime.Now.AddDays(-30));
        ProgressText = PCHealth.Core.History.Progress.Describe(history.History, freed, done);
        HasProgress = ProgressText is not null;
        HistoryStatus = history.Error ?? (history.Days switch
        {
            <= 1 => "Primer día de historial. PCHealth guarda una medición al día cada vez que lo abres; " +
                    "con unos días de datos avisará de unidades que se llenan, discos que se degradan o arranques más lentos.",
            _ when !HasTrends => $"{history.Days} días con medición en el último mes · sin tendencias preocupantes.",
            _ => $"{history.Days} días con medición en el último mes.",
        });
    }

    public ObservableCollection<StatusCardRow> Cards { get; } = [];
    public ObservableCollection<ActionRow> Actions { get; } = [];

    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private string _headline = "";
    /// <summary>Temperatura del disco más caliente, para el menú de la bandeja (null si no hay lectura).</summary>
    public string? Temperature { get; private set; }
    [ObservableProperty] private bool _hasActions;
    [ObservableProperty] private bool _hidePrivate;
    [ObservableProperty] private string _exportStatus = "";

    private DiagnosticContext? _ctx;
    private DiagnosticReport? _report;

    public OverviewViewModel()
    {
        ShowPlaceholders();
        ShowWelcome = !AppSettings.Load().WelcomeSeen;
    }

    /// <summary>Bienvenida del primer arranque: qué hace PCHealth y que no toca nada sin preguntar.</summary>
    [ObservableProperty] private bool _showWelcome;

    [RelayCommand]
    private void DismissWelcome()
    {
        ShowWelcome = false;
        try { (AppSettings.Load() with { WelcomeSeen = true }).Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sin poder guardar, la bienvenida volverá a salir la próxima vez; no es grave.
        }
    }

    /// <summary>Tarjetas vacías mientras se analiza (estado «esqueleto»).</summary>
    private void ShowPlaceholders()
    {
        Cards.Clear();
        foreach (var (key, title) in new[] { ("disks", "Discos"), ("temperature", "Temperatura"), ("memory", "Memoria"), ("space", "Espacio"), ("startup", "Arranque") })
            Cards.Add(new StatusCardRow(IconOf(key), title, "…", "Analizando…", "", Palette.Brush(Palette.Unknown)));
    }

    /// <summary>Lo que se puede arreglar sin elegir nada ni perder nada, y lo que se ganaría.</summary>
    private void LoadSafeFixes(DiagnosticReport report)
    {
        var fixes = RemedyActions.SafeFixes(report.Findings);
        _safeFixes = fixes.Select(f => f.Remedy).ToList();
        HasSafeFixes = fixes.Count > 0;
        var points = RemedyActions.ScoreWithout(report.Outcomes, fixes.Select(f => f.Finding)) - report.Score.Value;
        var disk = fixes.Sum(f => (decimal)(f.Finding.Impact?.DiskBytes ?? 0));
        SafeFixGain = string.Join(" · ", new[]
        {
            points > 0 ? $"+{points} puntos" : null,
            disk > 0 ? $"{PCHealth.Core.Formatting.ByteSize.Format((ulong)disk)} libres" : null,
        }.OfType<string>());
        SafeFixDetail = string.Join("\n", fixes.Select(f => "• " + f.Remedy.Label.TrimEnd('…'))) +
                        "\nVerás la lista completa antes de confirmar.";
        RunSafeFixesCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(HasSafeFixes))]
    private Task RunSafeFixesAsync() => ActionsService.Instance.RunSafeFixesAsync(_safeFixes);

    public void Load(DiagnosticContext ctx, DiagnosticReport report)
    {
        _ctx = ctx;
        _report = report;
        var overview = Overview.Build(ctx, report);

        Cards.Clear();
        foreach (var c in overview.Cards)
            Cards.Add(new StatusCardRow(IconOf(c.Key), c.Title, c.Value, c.Detail, Overview.LevelText(c.Level),
                Palette.Brush(Palette.ForLevel(c.Level)), c.Key == "memory" ? "Ver qué la consume" : null));

        Headline = Overview.Headline(overview, report.Findings);
        Temperature = overview.Cards.FirstOrDefault(c => c.Key == "temperature" && c.Level != PCHealth.Core.Models.HealthLevel.Unknown)?.Value;

        Actions.Clear();
        var n = 1;
        foreach (var f in overview.TopActions)
            Actions.Add(new ActionRow(n++, f.Title, f.HowToFix ?? "", GainText(f.Impact), Palette.Brush(Palette.ForSeverity(f.Severity)),
                f.Remedies ?? []));
        HasActions = Actions.Count > 0;
        LoadSafeFixes(report);
        HasData = true;
        ExportStatus = "";
        ExportHtmlCommand.NotifyCanExecuteChanged();
        ExportMarkdownCommand.NotifyCanExecuteChanged();
        CopySummaryCommand.NotifyCanExecuteChanged();
    }

    private static string? GainText(Impact? i)
    {
        if (i is null) return null;
        var parts = new List<string>();
        if (i.BootTime is { TotalSeconds: >= 0.5 } t) parts.Add($"{t.TotalSeconds:F0} s menos de arranque");
        if (i.RamBytes is > 0 and var r) parts.Add($"{Core.Formatting.ByteSize.Format(r)} de RAM");
        if (i.DiskBytes is > 0 and var d) parts.Add($"{Core.Formatting.ByteSize.Format(d)} de disco");
        return parts.Count == 0 ? null : "Ganas: " + string.Join(" · ", parts);
    }

    private static string IconOf(string key) => key switch
    {
        "disks" => "",
        "temperature" => "",
        "memory" => "",
        "space" => "",
        _ => "",
    };

    private bool CanExport() => _report is not null;

    private ReportOptions Options => new(HidePrivate);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void ExportHtml() => Export(ReportFormat.Html, "Página web (*.html)|*.html", ".html");

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void ExportMarkdown() => Export(ReportFormat.Markdown, "Markdown (*.md)|*.md", ".md");

    private void Export(ReportFormat format, string filter, string ext)
    {
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            FileName = $"Informe PCHealth {DateTime.Now:yyyy-MM-dd}{ext}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, ReportExporter.Export(_ctx!, _report!, format, Options), new UTF8Encoding(false));
            ExportStatus = $"Guardado en {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ExportStatus = $"No se pudo guardar: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void CopySummary()
    {
        try
        {
            Clipboard.SetText(ReportExporter.Summary(_ctx!, _report!, Options));
            ExportStatus = "Resumen copiado al portapapeles";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            ExportStatus = "El portapapeles está ocupado; inténtalo de nuevo";
        }
    }

    /// <summary>Para las capturas y pruebas: escribe el informe sin preguntar.</summary>
    public void ExportTo(string path) =>
        File.WriteAllText(path, ReportExporter.Export(_ctx!, _report!,
            path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? ReportFormat.Markdown : ReportFormat.Html, Options), new UTF8Encoding(false));
}
