namespace PCHealth.Core.SystemHealth;

/// <summary>Resultado de una pasada del Diagnóstico de memoria de Windows (mdsched).</summary>
public sealed record MemoryTestResult(DateTime Time, bool ErrorsFound);

/// <summary>
/// El Diagnóstico de memoria de Windows prueba la RAM al reiniciar y deja el resultado en el registro Sistema
/// (origen MemoryDiagnostics-Results). Se lee sin administrador.
/// </summary>
public static class MemoryDiagnostics
{
    public const string Provider = "Microsoft-Windows-MemoryDiagnostics-Results";

    /// <summary>1101 y 1201: sin errores; 1102 y 1202: ha encontrado errores.</summary>
    private static readonly int[] OkIds = [1101, 1201];
    private static readonly int[] ErrorIds = [1102, 1202];

    /// <summary>El programa de Windows que programa la prueba (pide administrador y la hace al reiniciar).</summary>
    public const string Program = "mdsched.exe";

    /// <summary>La última prueba, o null si nunca se ha hecho o no se puede leer el registro.</summary>
    public static MemoryTestResult? ReadLast(CancellationToken ct = default)
    {
        var ids = string.Join(" or ", OkIds.Concat(ErrorIds).Select(i => $"EventID={i}"));
        try
        {
            var events = EventLogSource.Read("System", $"*[System[Provider[@Name='{Provider}'] and ({ids})]]", max: 1, ct);
            return events.Count == 0 ? null : FromEvent(events[0]);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Diagnostics.Eventing.Reader.EventLogException)
        {
            return null;
        }
    }

    internal static MemoryTestResult? FromEvent(EventEntry e) =>
        OkIds.Contains(e.Id) ? new(e.Time, false)
        : ErrorIds.Contains(e.Id) ? new(e.Time, true)
        : null;
}
