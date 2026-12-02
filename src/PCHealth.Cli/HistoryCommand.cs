using PCHealth.Core.Formatting;
using PCHealth.Core.History;
using PCHealth.Core.Models;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth historial: las mediciones de los últimos 30 días y las tendencias.</summary>
internal static class HistoryCommand
{
    public static int Run()
    {
        var result = HistoryService.Load();
        Header("Historial · últimos 30 días");
        if (result.Error is { } error)
        {
            WriteColored($"  {error}\n", ConsoleColor.Red);
            return 1;
        }
        if (result.History.Count == 0)
        {
            Console.WriteLine("  Aún no hay mediciones. Se guarda una al día al abrir PCHealth o al ejecutar «pchealth diagnostico».");
            Console.WriteLine($"  Archivo: {HistoryStore.DefaultPath}");
            return 0;
        }

        var drives = result.History.SelectMany(s => s.Volumes.Select(v => v.Drive)).Distinct().Order().ToList();
        Console.WriteLine("  " + "Día".PadRight(12) + "Puntos".PadLeft(7) + string.Concat(drives.Select(d => $"{d + " libre",14}")));
        foreach (var s in result.History)
        {
            Console.Write($"  {s.Day:dd/MM/yyyy}  {(s.Score?.ToString() ?? "—"),6}");
            foreach (var d in drives)
                Console.Write($"{(s.Volumes.FirstOrDefault(v => v.Drive == d) is { } v ? ByteSize.Format(v.FreeBytes) : "—"),14}");
            Console.WriteLine();
        }
        WriteColored($"  {result.History.Count} días con medición · {HistoryStore.DefaultPath}\n", ConsoleColor.DarkGray);
        PrintTrends(result);
        return 0;
    }

    public static void PrintTrends(HistoryResult result)
    {
        Header("Tendencias");
        if (result.Error is { } error) WriteColored($"  {error}\n", ConsoleColor.DarkYellow);
        else if (result.Alerts.Count == 0)
            Console.WriteLine(result.History.Count < TrendAnalyzer.MinPoints
                ? $"  Hacen falta mediciones de varios días (hay {result.History.Count})."
                : "  Sin tendencias preocupantes.");
        foreach (var a in result.Alerts)
        {
            WriteColored($"  {a.Title}\n", a.Level == HealthLevel.Bad ? ConsoleColor.Red : ConsoleColor.Yellow);
            Console.WriteLine($"    {a.Detail}");
        }
    }
}
