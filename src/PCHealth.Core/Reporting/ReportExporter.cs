using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;

namespace PCHealth.Core.Reporting;

public enum ReportFormat { Markdown, Html }

/// <summary>Opciones del informe.</summary>
/// <param name="HidePrivate">
/// Oculta números de serie, nombre del equipo y nombre de usuario en las rutas,
/// para poder pegar el informe en un foro sin dar datos que identifiquen el equipo.
/// </param>
public sealed record ReportOptions(bool HidePrivate = false);

/// <summary>
/// Genera el informe del equipo (Markdown o HTML autocontenido) y un resumen corto para el portapapeles.
/// </summary>
public static partial class ReportExporter
{
    public static string Export(DiagnosticContext ctx, DiagnosticReport report, ReportFormat format, ReportOptions? options = null)
    {
        var doc = BuildDocument(ctx, report, options ?? new ReportOptions());
        return format == ReportFormat.Html ? ToHtml(doc) : ToMarkdown(doc);
    }

    /// <summary>Unas pocas líneas: puntuación, lo más importante y el hardware básico.</summary>
    public static string Summary(DiagnosticContext ctx, DiagnosticReport report, ReportOptions? options = null)
    {
        var o = options ?? new ReportOptions();
        var inv = ctx.Inventory;
        var sb = new StringBuilder();
        sb.AppendLine($"PCHealth · {report.Score.Value}/100 ({report.Score.Label}) · {report.CreatedAt.ToLocalTime():dd/MM/yyyy HH:mm}");
        sb.AppendLine($"{inv.OperatingSystem} · {inv.Cpu?.Name ?? "CPU desconocida"} · {(inv.Memory is { } m ? ByteSize.Format(m.TotalBytes) + " RAM" : "")}");
        foreach (var d in inv.Disks)
        {
            var smart = ctx.SmartFor(d.DiskNumber);
            var health = smart is { IsAvailable: true } ? Overview.LevelText(smart.Health.Level) + (smart.Health.HealthPercent is { } p ? $" {p} %" : "") : "sin SMART";
            var temp = smart?.TemperatureCelsius is { } t ? $" · {t} °C" : "";
            sb.AppendLine($"Disco {d.DiskNumber}: {d.Model} ({d.BusType}, {ByteSize.Format(d.SizeBytes)}) · {health}{temp}");
        }
        var findings = report.Findings.Where(f => f.Severity > Severity.Info).OrderByDescending(f => f.Severity).ToList();
        if (findings.Count == 0) sb.AppendLine("Sin problemas detectados.");
        foreach (var f in findings.Take(8))
            sb.AppendLine($"- [{SeverityText(f.Severity)}] {f.Title}{(f.Subject is { } s ? $" ({s})" : "")}");
        if (findings.Count > 8) sb.AppendLine($"- … y {findings.Count - 8} más");
        return Scrub(sb.ToString().TrimEnd(), ctx, o);
    }

    // ------------------------------------------------------------ modelo intermedio

    private sealed record Section(string Title, List<(string Label, string Value)> Rows, List<Finding>? Findings = null, string? Text = null);

    private sealed record Document(string Title, string Subtitle, int Score, string ScoreLabel, List<Section> Sections, Func<string, string> Scrub);

    private static Document BuildDocument(DiagnosticContext ctx, DiagnosticReport report, ReportOptions o)
    {
        var inv = ctx.Inventory;
        string S(string text) => Scrub(text, ctx, o);
        var sections = new List<Section>();

        var system = new List<(string, string)>
        {
            ("Equipo", o.HidePrivate ? "(oculto)" : inv.ComputerName),
            ("Sistema", inv.OperatingSystem),
            ("Procesador", inv.Cpu is { } c ? $"{c.Name} · {c.Cores} núcleos / {c.LogicalProcessors} hilos" : "—"),
            ("Memoria", inv.Memory is { } m
                ? $"{ByteSize.Format(m.TotalBytes)} · {m.Modules.Count} módulos · {string.Join(", ", m.Modules.Select(x => x.SpeedMHz).Where(x => x > 0).Distinct().Select(x => x + " MT/s"))}"
                : "—"),
        };
        system.AddRange(inv.Gpus.Select(g => ("Gráficos", g.AdapterRamBytes is { } v ? $"{g.Name} · {ByteSize.Format(v)}" : g.Name)));
        sections.Add(new Section("Equipo", system));

        var overview = Overview.Build(ctx, report);
        sections.Add(new Section("Estado general", overview.Cards.Select(c => (c.Title, $"{c.Value} — {c.Detail}")).ToList()));

        foreach (var d in inv.Disks)
        {
            var smart = ctx.SmartFor(d.DiskNumber);
            var rows = new List<(string, string)>
            {
                ("Modelo", d.Model),
                ("Interfaz", $"{d.BusType} · {d.MediaType} · {ByteSize.Format(d.SizeBytes)}"),
                ("Firmware", d.FirmwareVersion),
                ("Nº de serie", o.HidePrivate ? "(oculto)" : d.SerialNumber.Trim().TrimEnd('.')),
                ("Salud", smart is { IsAvailable: true }
                    ? Overview.LevelText(smart.Health.Level) + (smart.Health.HealthPercent is { } p ? $" ({p} % de vida)" : "")
                    : $"Sin SMART ({smart?.Error ?? "sin datos"}) · Windows: {d.Health}"),
            };
            if (smart?.TemperatureCelsius is { } t) rows.Add(("Temperatura", $"{t} °C"));
            if (smart?.PowerOnHours is { } h) rows.Add(("Horas encendido", $"{h:N0}"));
            if (smart?.Nvme is { } n) rows.Add(("Escrito en total", ByteSize.Format(n.BytesWritten)));
            foreach (var v in inv.Volumes.Where(v => v.DiskNumber == d.DiskNumber))
                rows.Add(($"Unidad {v.DriveLetter}", $"{ByteSize.Format(v.FreeBytes)} libres de {ByteSize.Format(v.TotalBytes)} ({v.UsedPercent:F0} % usado)"));
            var reasons = smart?.Health.Reasons is { Count: > 0 } r ? string.Join(" ", r) : null;
            sections.Add(new Section($"Disco {d.DiskNumber}", rows, Text: reasons));
        }

        var findings = report.Findings.OrderByDescending(f => f.Severity).ToList();
        sections.Add(new Section("Hallazgos", [], findings));

        var skipped = report.Outcomes.Where(x => x.Status is CheckStatus.Skipped or CheckStatus.Failed or CheckStatus.TimedOut).ToList();
        if (skipped.Count > 0)
            sections.Add(new Section("No comprobado", skipped.Select(x => (x.Name, x.Error ?? x.Status.ToString())).ToList()));

        var subtitle = $"{report.CreatedAt.ToLocalTime():dd/MM/yyyy HH:mm} · {report.Outcomes.Count} comprobaciones en {report.Elapsed.TotalSeconds:F1} s" +
                       (ctx.HasElevatedData ? "" : " · sin permisos de administrador");
        return new Document("Informe de PCHealth", subtitle, report.Score.Value, report.Score.Label, sections, S);
    }

    // ------------------------------------------------------------ Markdown

    private static string ToMarkdown(Document doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {doc.Title}").AppendLine();
        sb.AppendLine($"_{doc.Subtitle}_").AppendLine();
        sb.AppendLine($"**Puntuación: {doc.Score}/100 — {doc.ScoreLabel}**").AppendLine();
        foreach (var s in doc.Sections)
        {
            sb.AppendLine($"## {s.Title}").AppendLine();
            if (s.Rows.Count > 0)
            {
                sb.AppendLine("| | |").AppendLine("|---|---|");
                foreach (var (l, v) in s.Rows) sb.AppendLine($"| {Md(l)} | {Md(doc.Scrub(v))} |");
                sb.AppendLine();
            }
            if (s.Text is { } t) sb.AppendLine(doc.Scrub(t)).AppendLine();
            if (s.Findings is { } fs)
            {
                if (fs.Count == 0) sb.AppendLine("Sin hallazgos.").AppendLine();
                foreach (var f in fs)
                {
                    sb.AppendLine($"### {SeverityText(f.Severity)}: {doc.Scrub(f.Title)}");
                    if (f.Subject is { } subj) sb.AppendLine($"_{doc.Scrub(subj)}_").AppendLine();
                    sb.AppendLine(doc.Scrub(f.WhyItMatters)).AppendLine();
                    if (f.HowToFix is { } fix) sb.AppendLine($"**Cómo arreglarlo:** {doc.Scrub(fix)}").AppendLine();
                }
            }
        }
        return sb.ToString();
    }

    private static string Md(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", "<br>");

    // ------------------------------------------------------------ HTML

    private static string ToHtml(Document doc)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var scoreColor = doc.Score switch { >= 90 => "#2e9e5b", >= 75 => "#2f6feb", >= 50 => "#e0a100", _ => "#d64545" };
        var sb = new StringBuilder();
        sb.Append($$"""
            <!doctype html>
            <html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{E(doc.Title)}}</title>
            <style>
            :root{--bg:#f4f5f7;--card:#fff;--text:#1f2430;--muted:#6b7280;--line:#e3e6eb}
            @media (prefers-color-scheme:dark){:root{--bg:#1b1d22;--card:#25282e;--text:#e8eaed;--muted:#9aa3b2;--line:#363a42} }
            body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 "Segoe UI",system-ui,sans-serif}
            main{max-width:900px;margin:0 auto;padding:24px}
            h1{margin:0 0 4px;font-size:24px} h2{font-size:17px;margin:0 0 10px} h3{font-size:14px;margin:0 0 4px}
            .muted{color:var(--muted)} .card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:16px 18px;margin:0 0 14px}
            .score{display:flex;gap:18px;align-items:center}
            .ring{width:76px;height:76px;border-radius:50%;border:7px solid {{scoreColor}};display:grid;place-items:center;font-size:26px;font-weight:700;color:{{scoreColor}}}
            table{border-collapse:collapse;width:100%} td{padding:5px 0;border-top:1px solid var(--line);vertical-align:top} td:first-child{color:var(--muted);width:30%;padding-right:12px}
            tr:first-child td{border-top:0}
            .f{border-left:3px solid var(--c);padding:6px 0 6px 12px;margin:10px 0}
            .tag{font-size:11px;font-weight:700;color:var(--c);letter-spacing:.03em}
            </style></head><body><main>
            """);
        sb.Append($"""<div class="card score"><div class="ring">{doc.Score}</div><div><h1>{E(doc.Title)}</h1><div style="color:{scoreColor};font-weight:600">{E(doc.ScoreLabel)}</div><div class="muted">{E(doc.Subtitle)}</div></div></div>""");
        foreach (var s in doc.Sections)
        {
            sb.Append($"""<section class="card"><h2>{E(s.Title)}</h2>""");
            if (s.Rows.Count > 0)
            {
                sb.Append("<table>");
                foreach (var (l, v) in s.Rows) sb.Append($"<tr><td>{E(l)}</td><td>{E(doc.Scrub(v))}</td></tr>");
                sb.Append("</table>");
            }
            if (s.Text is { } t) sb.Append($"""<p class="muted">{E(doc.Scrub(t))}</p>""");
            if (s.Findings is { } fs)
            {
                if (fs.Count == 0) sb.Append("<p>Sin hallazgos.</p>");
                foreach (var f in fs)
                {
                    sb.Append($"""<div class="f" style="--c:{SeverityColor(f.Severity)}"><div class="tag">{E(SeverityText(f.Severity).ToUpperInvariant())}</div><h3>{E(doc.Scrub(f.Title))}</h3>""");
                    if (f.Subject is { } subj) sb.Append($"""<div class="muted">{E(doc.Scrub(subj))}</div>""");
                    sb.Append($"<p>{E(doc.Scrub(f.WhyItMatters))}</p>");
                    if (f.HowToFix is { } fix) sb.Append($"<p><b>Cómo arreglarlo:</b> {E(doc.Scrub(fix))}</p>");
                    sb.Append("</div>");
                }
            }
            sb.Append("</section>");
        }
        sb.Append("""<p class="muted" style="text-align:center">Generado con PCHealth</p></main></body></html>""");
        return sb.ToString();
    }

    // ------------------------------------------------------------ utilidades

    public static string SeverityText(Severity s) => s switch
    {
        Severity.Critical => "Crítico",
        Severity.Warning => "Aviso",
        Severity.Suggestion => "Sugerencia",
        _ => "Información",
    };

    private static string SeverityColor(Severity s) => s switch
    {
        Severity.Critical => "#d64545",
        Severity.Warning => "#e0a100",
        Severity.Suggestion => "#2f6feb",
        _ => "#8a8f98",
    };

    /// <summary>Con la opción de privacidad, quita números de serie, nombre del equipo y usuario de cualquier texto.</summary>
    internal static string Scrub(string text, DiagnosticContext ctx, ReportOptions o)
    {
        if (!o.HidePrivate || string.IsNullOrEmpty(text)) return text;
        foreach (var serial in ctx.Inventory.Disks.Select(d => d.SerialNumber.Trim().TrimEnd('.')).Where(s => s.Length >= 4))
            text = text.Replace(serial, "(oculto)", StringComparison.OrdinalIgnoreCase);
        if (ctx.Inventory.ComputerName.Length >= 2)
            text = Regex.Replace(text, $@"\b{Regex.Escape(ctx.Inventory.ComputerName)}\b", "(equipo)", RegexOptions.IgnoreCase);
        return UserPath().Replace(text, @"$1\(usuario)");
    }

    [GeneratedRegex(@"([A-Za-z]:\\Users)\\[^\\/:*?""<>|\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserPath();
}
