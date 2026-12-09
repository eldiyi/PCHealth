using PCHealth.Core.History;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCHealth.Core.Actions;
using PCHealth.Core.Diagnostics;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth diagnostico [--json]</summary>
internal static class DiagnosticsCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var json = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));
        var ctx = DiagnosticContext.Collect();
        // Sin los avisos dados por solucionados en la app («Ya lo he solucionado»).
        var report = (await DiagnosticRunner.CreateDefault().RunAsync(ctx)).WithoutDismissed(AppSettings.Load().DismissedFindings, out var hidden);
        // Cada diagnóstico es también la medición del día en el historial (la CLI no notifica).
        var history = HistoryService.RecordAndAnalyze(ctx, report, markNotified: false);

        if (json)
        {
            Console.WriteLine(ToJson(report));
            return 0;
        }

        Header($"Diagnóstico · {ctx.Inventory.ComputerName}");
        PrintReport(report);
        if (hidden > 0) Console.WriteLine($"\n  ({hidden} aviso(s) ocultos porque los diste por solucionados en la app)");
        HistoryCommand.PrintTrends(history);
        return 0;
    }

    public static void PrintReport(DiagnosticReport report)
    {
        var score = report.Score;
        Console.Write("  Puntuación: ");
        WriteColored($"{score.Value}/100 · {score.Label}\n", score.Value switch
        {
            >= 90 => ConsoleColor.Green,
            >= 75 => ConsoleColor.Cyan,
            >= 50 => ConsoleColor.Yellow,
            _ => ConsoleColor.Red,
        });
        WriteColored($"  {report.Outcomes.Count} comprobaciones en {report.Elapsed.TotalSeconds:F1} s\n\n", ConsoleColor.DarkGray);

        foreach (var cat in report.Outcomes.GroupBy(o => o.Category).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {cat.Key}");
            foreach (var f in cat.SelectMany(o => o.Findings).OrderByDescending(f => f.Severity))
            {
                var (label, color) = f.Severity switch
                {
                    Severity.Critical => ("CRÍTICO", ConsoleColor.Red),
                    Severity.Warning => ("AVISO", ConsoleColor.Yellow),
                    Severity.Suggestion => ("SUGERENCIA", ConsoleColor.Cyan),
                    _ => ("INFO", ConsoleColor.Gray),
                };
                WriteColored($"    [{label}] ", color);
                Console.WriteLine(f.Title);
                if (f.Subject is { } subject) WriteColored($"        {subject}\n", ConsoleColor.DarkGray);
                Console.WriteLine($"        {f.WhyItMatters}");
                if (f.HowToFix is { } fix) Console.WriteLine($"        → {fix}");
            }
            foreach (var o in cat.Where(o => o.Status != CheckStatus.HasFindings))
            {
                var (mark, color, text) = o.Status switch
                {
                    CheckStatus.Passed => ("✓", ConsoleColor.Green, "sin problemas"),
                    CheckStatus.Skipped => ("-", ConsoleColor.DarkGray, o.Error ?? "omitida"),
                    _ => ("✗", ConsoleColor.DarkYellow, $"no se pudo comprobar ({o.Error})"),
                };
                WriteColored($"    {mark} ", color);
                WriteColored($"{o.Name}: {text}\n", ConsoleColor.DarkGray);
            }
            Console.WriteLine();
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // tildes legibles; la salida va a consola o archivo, no a HTML
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(DiagnosticReport report) => JsonSerializer.Serialize(new
    {
        createdAt = report.CreatedAt,
        score = report.Score.Value,
        label = report.Score.Label,
        elapsedSeconds = Math.Round(report.Elapsed.TotalSeconds, 2),
        checks = report.Outcomes.Select(o => new
        {
            o.Id,
            o.Name,
            o.Category,
            o.Status,
            o.Error,
            o.Findings,
        }),
    }, JsonOptions);
}
