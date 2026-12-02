using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;

namespace PCHealth.Core.History;

/// <summary>Ocupación de un volumen el día de la medición.</summary>
public sealed record VolumeSample(string Drive, string Label, ulong TotalBytes, ulong FreeBytes)
{
    public ulong UsedBytes => TotalBytes - FreeBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
}

/// <summary>Un valor SMART clave de un disco (identificado por su número de serie).</summary>
/// <param name="Metric">Clave de <see cref="SmartMetrics"/> (p. ej. "ata.5" o "nvme.used").</param>
public sealed record SmartSample(string Serial, string Model, string Metric, double Value);

/// <summary>Un hallazgo del diagnóstico de ese día.</summary>
public sealed record FindingSample(string CheckId, Severity Severity, string Title);

/// <summary>Una medición diaria: lo que se guarda en el historial.</summary>
/// <param name="Score">Null en las mediciones del servicio, que no hace el diagnóstico completo.</param>
public sealed record HistorySnapshot(
    DateOnly Day,
    DateTime TakenAt,
    int? Score,
    double? BootSeconds,
    IReadOnlyList<VolumeSample> Volumes,
    IReadOnlyList<SmartSample> Smart,
    IReadOnlyList<FindingSample> Findings);

/// <summary>Un aviso calculado a partir del historial.</summary>
/// <param name="Key">Identifica el aviso para no notificarlo dos veces (cambia si cambia el dato).</param>
/// <param name="Subject">A qué se refiere (una unidad, un disco), para mostrarlo junto a él.</param>
public sealed record TrendAlert(string Key, HealthLevel Level, string Title, string Detail, string? Subject = null);

/// <summary>Los valores SMART que se guardan cada día y cómo se llaman.</summary>
public static class SmartMetrics
{
    public const string Temperature = "temp";
    public const string PowerOnHours = "hours";
    public const string NvmeUsed = "nvme.used";
    public const string NvmeSpare = "nvme.spare";
    public const string NvmeMediaErrors = "nvme.media_errors";

    /// <summary>Atributos ATA que se guardan: los que anticipan fallos.</summary>
    public static readonly byte[] AtaIds = [5, 187, 188, 197, 198, 199];

    public static string Ata(byte id) => $"ata.{id}";

    /// <summary>Contadores que nunca deberían subir; si suben, el disco se está degradando.</summary>
    public static readonly IReadOnlyDictionary<string, (string Name, HealthLevel Level)> Counters =
        new Dictionary<string, (string, HealthLevel)>
        {
            [Ata(5)] = ("sectores reasignados", HealthLevel.Bad),
            [Ata(187)] = ("errores no corregibles", HealthLevel.Bad),
            [Ata(188)] = ("tiempos de espera de comandos", HealthLevel.Caution),
            [Ata(197)] = ("sectores pendientes", HealthLevel.Bad),
            [Ata(198)] = ("sectores irrecuperables", HealthLevel.Bad),
            [Ata(199)] = ("errores de transmisión (cable SATA)", HealthLevel.Caution),
            [NvmeMediaErrors] = ("errores de datos", HealthLevel.Bad),
        };
}
