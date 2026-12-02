using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCHealth.Core.Apps;
using PCHealth.Core.Formatting;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth navegadores [--json]: aplicaciones que llevan su propia copia de Chromium.</summary>
internal static class ChromiumCommand
{
    public static int Run(string[] args)
    {
        var scan = ChromiumScanner.Scan();
        if (args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine(JsonSerializer.Serialize(scan, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Converters = { new JsonStringEnumConverter() },
            }));
            return 0;
        }

        Print(scan);
        return 0;
    }

    public static void Print(ChromiumScan scan)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var hidden = scan.HiddenCopies.ToList();

        Header("Navegadores escondidos (copias propias de Chromium)");
        if (hidden.Count == 0)
        {
            Console.WriteLine("  No se ha encontrado ninguna aplicación con su propio Chromium.");
        }
        else
        {
            var disk = (ulong)hidden.Sum(a => (decimal)a.SizeBytes);
            var ram = (ulong)hidden.Sum(a => (decimal)a.PrivateBytes);
            var running = hidden.Count(a => a.IsRunning);
            Console.WriteLine($"  {hidden.Count} aplicaciones · {ByteSize.Format(disk)} en disco · {running} abiertas usando {ByteSize.Format(ram)} de RAM");
            if (scan.CurrentChromiumMajor is { } cur)
                WriteColored($"  Versión actual de Chromium en este equipo (Edge/WebView2): {cur}\n", ConsoleColor.DarkGray);
            Console.WriteLine();

            foreach (var app in hidden)
            {
                Console.Write($"  {app.Name}");
                WriteColored($"  {EngineText(app)}", ConsoleColor.DarkGray);
                Console.WriteLine();

                var parts = new List<string> { $"{ByteSize.Format(app.SizeBytes)} en disco" };
                if (app.Installs.Count > 1) parts.Add($"{app.Installs.Count} copias");
                if (app.IsRunning) parts.Add($"{app.ProcessCount} procesos, {ByteSize.Format(app.PrivateBytes)} de RAM");
                if (app.Autostart is { Enabled: true }) parts.Add("se abre al iniciar Windows");
                Console.Write($"      {string.Join(" · ", parts)}");
                if (app.AgeDays(today) is { } age)
                {
                    Console.Write(" · ");
                    WriteColored(AgeText(age, app.EngineReleaseDate!.Value), age > 365 ? ConsoleColor.Red : age > 180 ? ConsoleColor.Yellow : ConsoleColor.Green);
                }
                Console.WriteLine();
                if (app.Alternative is { } alt)
                    WriteColored($"      Alternativa web: {alt.Name} ({alt.Url})\n", ConsoleColor.Cyan);
                foreach (var i in app.Installs)
                    WriteColored($"      {i.Directory}\n", ConsoleColor.DarkGray);
            }
        }

        var others = scan.Apps.Where(a => !a.IsHiddenCopy).ToList();
        if (others.Count > 0)
        {
            Header("Navegadores y runtime compartido (no cuentan como copias escondidas)");
            foreach (var app in others)
                Console.WriteLine($"  {app.Name}  {app.Primary.ChromiumVersion}" +
                                  (app.IsRunning ? $" · {app.ProcessCount} procesos, {ByteSize.Format(app.PrivateBytes)}" : ""));
        }

        if (scan.WebView2Hosts.Count > 0)
        {
            Header("Aplicaciones que usan WebView2 ahora mismo");
            foreach (var h in scan.WebView2Hosts)
                Console.WriteLine($"  {h.Name,-40} {h.ProcessCount} procesos · {ByteSize.Format(h.PrivateBytes)}");
        }

        WriteColored($"\n  Análisis en {scan.Elapsed.TotalSeconds:F1} s{(scan.Partial ? " (incompleto)" : "")}\n", ConsoleColor.DarkGray);
        foreach (var e in scan.Errors) WriteColored($"  {e}\n", ConsoleColor.DarkYellow);
    }

    public static string EngineText(ChromiumApp app)
    {
        var chromium = app.ChromiumMajor is { } m ? $"Chromium {m}" : "Chromium (versión desconocida)";
        return app.Primary.EngineVersion is { } e && app.Engine != ChromiumEngine.Browser ? $"{e} · {chromium}" : chromium;
    }

    public static string AgeText(int days, DateOnly release) => $"motor {ChromiumAge.Describe(days)}" +
        (days >= 365 ? $" ({release:MMM yyyy})" : "");
}
