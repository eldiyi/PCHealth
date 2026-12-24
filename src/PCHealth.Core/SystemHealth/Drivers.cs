using PCHealth.Core.Inventory;

namespace PCHealth.Core.SystemHealth;

/// <summary>Controlador instalado de un dispositivo (Win32_PnPSignedDriver).</summary>
/// <param name="DeviceClass">Clase de Windows: NET, MEDIA, BLUETOOTH, SYSTEM…</param>
public sealed record DriverInfo(string Device, string DeviceClass, string Provider, DateTime? Date, string Version);

public static class Drivers
{
    /// <summary>Lee los controladores de los dispositivos conectados (unos 2 segundos; sin administrador).</summary>
    public static IReadOnlyList<DriverInfo> Read() =>
        WmiHelper.Query(WmiHelper.CimV2,
                "SELECT DeviceName, DeviceClass, DriverProviderName, DriverDate, DriverVersion FROM Win32_PnPSignedDriver")
            .Select(o => new DriverInfo(o.Str("DeviceName"), o.Str("DeviceClass").ToUpperInvariant(), o.Str("DriverProviderName"),
                o.Date("DriverDate"), o.Str("DriverVersion")))
            .Where(d => d.Device.Length > 0)
            .ToList();
}
