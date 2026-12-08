using System.Globalization;

namespace PCHealth.Core.Actions;

/// <summary>Una línea del registro de acciones.</summary>
/// <param name="FreedBytes">Espacio liberado de verdad (borrado, no enviado a la Papelera), si lo hubo.</param>
public sealed record ActionLogEntry(DateTime Time, string Action, string Target, bool Ok, string Detail, long? FreedBytes = null)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public string ToLine() =>
        string.Join('\t', Time.ToString("yyyy-MM-dd HH:mm:ss", Inv), Action, Clean(Target), Ok ? "OK" : "ERROR", Clean(Detail)) +
        (FreedBytes is { } b ? "\t" + b.ToString(Inv) : "");

    public static ActionLogEntry? Parse(string line)
    {
        var p = line.Split('\t');
        if (p.Length < 5 || !DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out var t)) return null;
        // La sexta columna (bytes liberados) es nueva: las líneas antiguas no la tienen.
        long? freed = p.Length > 5 && long.TryParse(p[5], NumberStyles.Integer, Inv, out var b) ? b : null;
        return new ActionLogEntry(t, p[1], p[2], p[3] == "OK", p[4], freed);
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}

/// <summary>
/// Registro de todo lo que ha hecho el modo de acciones (<c>%LOCALAPPDATA%\PCHealth\acciones.log</c>):
/// una línea por elemento, separada por tabuladores, para poder revisarlo y deshacer a mano.
/// </summary>
public sealed class ActionLog(string? path = null)
{
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("PCHEALTH_ACTION_LOG") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCHealth", "acciones.log");

    public string FilePath { get; } = path ?? DefaultPath;

    private static readonly object Gate = new();

    public void Write(IEnumerable<ActionLogEntry> entries)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
            File.AppendAllLines(FilePath, entries.Select(e => e.ToLine()));
        }
    }

    public void Write(ActionLogEntry entry) => Write([entry]);

    /// <summary>Espacio liberado y acciones hechas desde una fecha.</summary>
    public (long FreedBytes, int Actions) Summary(DateTime since)
    {
        lock (Gate)
        {
            if (!File.Exists(FilePath)) return (0, 0);
            var entries = File.ReadLines(FilePath).Select(ActionLogEntry.Parse).OfType<ActionLogEntry>()
                .Where(e => e.Time >= since).ToList();
            return (entries.Sum(e => e.FreedBytes ?? 0), entries.Count(e => e.Ok));
        }
    }

    /// <summary>Las últimas entradas, de la más reciente a la más antigua.</summary>
    public IReadOnlyList<ActionLogEntry> ReadRecent(int max = 200)
    {
        lock (Gate)
        {
            if (!File.Exists(FilePath)) return [];
            return File.ReadLines(FilePath).Select(ActionLogEntry.Parse).OfType<ActionLogEntry>()
                .TakeLast(max).Reverse().ToList();
        }
    }
}
