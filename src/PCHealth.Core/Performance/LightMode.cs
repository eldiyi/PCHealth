using PCHealth.Core.Processes;

namespace PCHealth.Core.Performance;

/// <summary>
/// Modo ligero para equipos modestos (8 GB de RAM o menos, o Windows en un disco mecánico): la app refresca los
/// sensores y la lista de procesos con menos frecuencia y no anima nada, para que mirarla no ralentice el equipo.
/// </summary>
public sealed record LightMode(bool Enabled, string Reason)
{
    /// <summary>Un equipo de «8 GB» informa de algo menos (parte la reserva Windows o la gráfica integrada).</summary>
    public const ulong RamLimitBytes = 8UL * 1024 * 1024 * 1024 + 512UL * 1024 * 1024;

    public static readonly LightMode Off = new(false, "");

    public TimeSpan SensorInterval => TimeSpan.FromSeconds(Enabled ? 2 : 1);
    public TimeSpan ProcessInterval => TimeSpan.FromSeconds(Enabled ? 5 : 2);
    public bool Animations => !Enabled;

    /// <param name="totalRamBytes">0 si no se ha podido leer (no cuenta).</param>
    /// <param name="systemDiskRotational">null si no se sabe (no cuenta).</param>
    public static LightMode Decide(ulong totalRamBytes, bool? systemDiskRotational)
    {
        if (totalRamBytes is > 0 and <= RamLimitBytes) return new(true, "el equipo tiene 8 GB de memoria o menos");
        if (systemDiskRotational == true) return new(true, "Windows está en un disco duro mecánico");
        return Off;
    }

    public static LightMode Detect()
        => Decide(ProcessUsageReader.ReadMemory().TotalBytes, DriveSpeed.IsRotational(Environment.SystemDirectory));
}
