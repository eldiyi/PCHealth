namespace PCHealth.Core.Models;

/// <summary>Veredicto de salud al estilo CrystalDiskInfo.</summary>
public enum HealthLevel { Unknown, Good, Caution, Bad }

public sealed record HealthAssessment(HealthLevel Level, int? HealthPercent, IReadOnlyList<string> Reasons);

/// <summary>Un atributo SMART de un disco ATA/SATA.</summary>
public sealed record AtaSmartAttribute(
    byte Id,
    string Name,
    byte Current,
    byte Worst,
    byte Threshold,
    ulong Raw,
    ushort Flags)
{
    /// <summary>Si el bit 0 está activo, superar el umbral implica fallo inminente.</summary>
    public bool IsPrefailure => (Flags & 0x1) != 0;

    /// <summary>El valor normalizado ha caído al umbral o por debajo (y el umbral es significativo).</summary>
    public bool IsFailing => Threshold > 0 && Current <= Threshold;
}

/// <summary>Log de salud NVMe (Get Log Page 02h, "SMART / Health Information").</summary>
public sealed record NvmeHealthLog(
    byte CriticalWarning,
    int TemperatureCelsius,
    byte AvailableSparePercent,
    byte AvailableSpareThresholdPercent,
    byte PercentageUsed,
    ulong DataUnitsRead,
    ulong DataUnitsWritten,
    ulong PowerCycles,
    ulong PowerOnHours,
    ulong UnsafeShutdowns,
    ulong MediaErrors,
    ulong ErrorLogEntries,
    uint WarningTempMinutes,
    uint CriticalTempMinutes)
{
    /// <summary>Una "data unit" NVMe equivale a 1000 sectores de 512 bytes.</summary>
    public ulong BytesRead => DataUnitsRead * 512_000UL;
    public ulong BytesWritten => DataUnitsWritten * 512_000UL;
}

public enum SmartSource { None, AtaSmart, Nvme }

/// <summary>Resultado de leer la salud de un disco físico.</summary>
public sealed record SmartReport(
    int DiskNumber,
    SmartSource Source,
    HealthAssessment Health,
    int? TemperatureCelsius,
    ulong? PowerOnHours,
    ulong? PowerCycles,
    IReadOnlyList<AtaSmartAttribute> AtaAttributes,
    NvmeHealthLog? Nvme,
    string? Error)
{
    public bool IsAvailable => Source != SmartSource.None;

    public static SmartReport Unavailable(int disk, string error) => new(
        disk, SmartSource.None, new HealthAssessment(HealthLevel.Unknown, null, []),
        null, null, null, [], null, error);
}
