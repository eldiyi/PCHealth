using System.Globalization;
using PCHealth.Core.Formatting;

namespace PCHealth.Core.History;

/// <summary>Lo que ha mejorado el equipo en el último mes: espacio liberado con PCHealth y la puntuación.</summary>
public static class Progress
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Null si todavía no hay nada que contar.</summary>
    /// <param name="history">Mediciones del último mes (las del servicio no tienen puntuación).</param>
    /// <param name="freedBytes">Espacio liberado por el modo de acciones en ese tiempo.</param>
    /// <param name="actions">Acciones que han ido bien en ese tiempo.</param>
    public static string? Describe(IReadOnlyList<HistorySnapshot> history, long freedBytes, int actions)
    {
        var parts = new List<string>();
        if (freedBytes > 0)
            parts.Add($"Has liberado {ByteSize.Format((ulong)freedBytes)} con PCHealth en el último mes");
        else if (actions > 0)
            parts.Add(actions == 1 ? "Has hecho 1 arreglo con PCHealth en el último mes" : $"Has hecho {actions} arreglos con PCHealth en el último mes");

        var scored = history.Where(h => h.Score is not null).OrderBy(h => h.Day).ToList();
        if (scored.Count >= 2 && scored[0].Score != scored[^1].Score)
        {
            var (from, to) = (scored[0].Score!.Value, scored[^1].Score!.Value);
            parts.Add((to > from ? "la puntuación ha subido" : "la puntuación ha bajado") +
                      $" de {from} ({scored[0].Day.ToString("d MMM", Es)}) a {to}");
        }
        if (parts.Count == 0) return null;
        var text = string.Join(" y ", parts);
        return char.ToUpper(text[0], Es) + text[1..] + ".";
    }
}
