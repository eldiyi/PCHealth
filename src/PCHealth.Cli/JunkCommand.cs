using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth basura: temporales, cachés, Windows.old, papelera y discos virtuales.</summary>
internal static class JunkCommand
{
    public static int Run()
    {
        Header("Basura conocida");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var items = KnownLocations.Measure();
        if (items.Count == 0)
        {
            Console.WriteLine("  No se ha encontrado nada.");
            return 0;
        }

        foreach (var group in items.GroupBy(i => i.Location.Safety).OrderBy(g => g.Key))
        {
            WriteColored(group.Key switch
            {
                CleanupSafety.Safe => "\n  Se puede borrar (se regenera solo)\n",
                CleanupSafety.Review => "\n  Revisar antes de borrar\n",
                _ => "\n  Se reduce desde Windows o desde el programa\n",
            }, group.Key switch { CleanupSafety.Safe => ConsoleColor.Green, CleanupSafety.Review => ConsoleColor.Yellow, _ => ConsoleColor.Gray });
            foreach (var i in group)
            {
                Console.Write($"  {ByteSize.Format((ulong)i.Bytes),10}  ");
                WriteColored(i.Location.Name + "\n", ConsoleColor.White);
                WriteColored($"              {i.Location.HowTo}\n", ConsoleColor.DarkGray);
            }
        }

        var safe = items.Where(i => i.Location.Safety == CleanupSafety.Safe).Sum(i => i.Bytes);
        Console.WriteLine($"\n  Total: {ByteSize.Format((ulong)items.Sum(i => i.Bytes))} · sin riesgo: {ByteSize.Format((ulong)safe)} · {sw.Elapsed.TotalSeconds:F1} s\n");
        return 0;
    }
}
