namespace PCHealth.Core.Sensors;

public enum SensorKind { Temperature, Load, Fan, Voltage, Clock, Power, Other }

public enum DeviceKind { Cpu, Gpu, Motherboard, Memory, Other }

/// <summary>Una lectura de un sensor en un instante.</summary>
/// <param name="Id">Identificador estable (el de LibreHardwareMonitor), para seguirlo en el tiempo.</param>
public sealed record SensorReading(string Id, string Device, DeviceKind DeviceKind, string Name, SensorKind Kind, float Value)
{
    public string ValueText => Format(Kind, Value);

    public static string Unit(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => "°C",
        SensorKind.Load => "%",
        SensorKind.Fan => "RPM",
        SensorKind.Voltage => "V",
        SensorKind.Clock => "MHz",
        SensorKind.Power => "W",
        _ => "",
    };

    public static string Format(SensorKind kind, float value) => kind switch
    {
        SensorKind.Temperature => $"{value:F0} °C",
        SensorKind.Load => $"{value:F0} %",
        SensorKind.Fan => $"{value:F0} RPM",
        SensorKind.Voltage => $"{value:F3} V",
        SensorKind.Clock => $"{value:F0} MHz",
        SensorKind.Power => $"{value:F1} W",
        _ => $"{value:F1}",
    };
}

/// <summary>Todas las lecturas tomadas a la vez.</summary>
public sealed record SensorSnapshot(DateTime Time, IReadOnlyList<SensorReading> Readings)
{
    public static readonly SensorSnapshot Empty = new(DateTime.MinValue, []);

    public SensorReading? Find(string id) => Readings.FirstOrDefault(r => r.Id == id);
}

/// <summary>
/// Qué se puede leer en este equipo. Las temperaturas de CPU, los ventiladores y los voltajes de la
/// placa necesitan acceso directo al hardware: LibreHardwareMonitor lo hace con el controlador PawnIO
/// (firmado y de código abierto, se instala aparte). No usamos WinRing0, el controlador antiguo,
/// porque tiene una vulnerabilidad conocida y Microsoft Defender lo bloquea.
/// Las gráficas (NVIDIA, AMD, Intel) se leen con las bibliotecas del fabricante, sin controlador.
/// </summary>
public sealed record SensorAccess(bool IsAdmin, bool PawnIoInstalled, string? PawnIoVersion)
{
    /// <summary>Instalador oficial de PawnIO (última versión, en el GitHub de su autor).</summary>
    public const string PawnIoDownloadUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest";

    public bool FullAccess => IsAdmin && PawnIoInstalled;

    /// <summary>Qué aviso toca enseñar; sirve para recordar que se cerró ese y no otro. Null si no hace falta ninguno.</summary>
    public string? NoticeKey => (IsAdmin, PawnIoInstalled) switch
    {
        (true, true) => null,
        (false, true) => "sin-administrador",
        (_, false) => "sin-pawnio",
    };

    public string Explanation => (IsAdmin, PawnIoInstalled) switch
    {
        (true, true) => $"Lectura completa con el controlador PawnIO {PawnIoVersion}.",
        (false, true) => "PawnIO está instalado, pero hace falta abrir PCHealth como administrador para leer la CPU, los ventiladores y los voltajes.",
        (_, false) => "Sin el controlador PawnIO solo se ven la gráfica y la carga de la CPU. Para ver temperaturas de CPU, ventiladores y voltajes, " +
                      "instala PawnIO (gratuito, firmado y de código abierto) y abre PCHealth como administrador. " +
                      "PCHealth no instala controladores por su cuenta ni usa WinRing0, que los antivirus bloquean por ser inseguro.",
    };
}
