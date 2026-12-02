using PCHealth.Core.Actions;
using PCHealth.Core.Updates;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth version · pchealth acciones [--max N]</summary>
internal static class InfoCommands
{
    public static async Task<int> VersionAsync()
    {
        Console.WriteLine($"PCHealth {UpdateChecker.CurrentText}");
        if (UpdateChecker.Repository is null)
        {
            Console.WriteLine("  Esta compilación no tiene repositorio configurado: no se buscan versiones nuevas.");
            return 0;
        }
        try
        {
            if (await UpdateChecker.CheckAsync() is { } u)
            {
                WriteColored($"  Hay una versión nueva: {u.Version.ToString(3)}\n", ConsoleColor.Green);
                Console.WriteLine($"  {u.MsiUrl ?? u.PageUrl}");
                Console.WriteLine("  Con winget: winget upgrade PCHealth");
            }
            else Console.WriteLine("  Es la última versión publicada.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                       or InvalidOperationException or KeyNotFoundException)
        {
            WriteColored($"  No se ha podido comprobar si hay versión nueva: {ex.Message}\n", ConsoleColor.DarkYellow);
        }
        return 0;
    }

    public static int Actions(string[] args)
    {
        var max = args.Length > 1 && args[0] == "--max" && int.TryParse(args[1], out var n) ? n : 30;
        var log = new ActionLog();
        Header("Registro del modo de acciones");
        Console.WriteLine($"  {log.FilePath}");
        var entries = log.ReadRecent(max);
        if (entries.Count == 0)
        {
            Console.WriteLine("  Todavía no se ha hecho nada (el modo de acciones se activa en la app).");
            return 0;
        }
        foreach (var e in entries)
        {
            Console.Write($"  {e.Time:g}  {e.Action,-20} ");
            WriteColored(e.Ok ? "OK    " : "ERROR ", e.Ok ? ConsoleColor.Green : ConsoleColor.Red);
            Console.WriteLine($"{e.Target}  {e.Detail}");
        }
        return 0;
    }
}
