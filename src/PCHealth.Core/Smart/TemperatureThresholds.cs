using PCHealth.Core.Models;

namespace PCHealth.Core.Smart;

/// <summary>
/// Umbrales de temperatura según el tipo de disco. Los usan a la vez el veredicto de salud
/// y los colores de la interfaz, para que nunca se contradigan.
/// </summary>
/// <param name="Warm">Desde aquí se muestra en amarillo (templado, conviene vigilar).</param>
/// <param name="Hot">Desde aquí se muestra en rojo y el veredicto pasa a Precaución.</param>
public sealed record TemperatureThresholds(int Warm, int Hot)
{
    /// <summary>Discos mecánicos: por encima de ~50 °C se acorta su vida.</summary>
    public static TemperatureThresholds Hdd { get; } = new(45, 55);

    /// <summary>SSD SATA: aguantan más que un HDD, pero rara vez pasan de 60 °C en uso normal.</summary>
    public static TemperatureThresholds SataSsd { get; } = new(55, 70);

    /// <summary>NVMe: es normal verlos a 50-65 °C con carga; la mayoría empiezan a limitarse hacia 75-80 °C.</summary>
    public static TemperatureThresholds Nvme { get; } = new(65, 75);

    public static TemperatureThresholds For(DiskMediaType media, DiskBusType bus) =>
        bus == DiskBusType.NVMe ? Nvme
        : media == DiskMediaType.SSD ? SataSsd
        : Hdd;

    public HealthLevel Classify(int? celsius) => celsius switch
    {
        null => HealthLevel.Unknown,
        var t when t >= Hot => HealthLevel.Bad,
        var t when t >= Warm => HealthLevel.Caution,
        _ => HealthLevel.Good,
    };
}
