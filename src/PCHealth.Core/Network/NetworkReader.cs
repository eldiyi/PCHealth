using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PCHealth.Core.Network;

public enum ConnectionKind { Cable, WiFi, Otra }

/// <summary>
/// Una conexión activa (con puerta de enlace, es decir, por la que sale Internet).
/// <paramref name="SpeedBitsPerSecond"/> es la velocidad del enlace con el router, no la de Internet.
/// </summary>
public sealed record NetworkConnection(
    string Name,
    string Description,
    ConnectionKind Kind,
    long SpeedBitsPerSecond,
    string? Gateway,
    WifiLink? Wifi = null);

/// <summary>Señal (0-100 %), red y estándar de una conexión Wi-Fi.</summary>
public sealed record WifiLink(int SignalPercent, string? Ssid, WifiStandard Standard)
{
    /// <summary>Nombre comercial del estándar («Wi-Fi 6») o el técnico si es antiguo («802.11g»).</summary>
    public string StandardText => Standard switch
    {
        WifiStandard.B => "802.11b",
        WifiStandard.A => "802.11a",
        WifiStandard.G => "802.11g",
        WifiStandard.N => "Wi-Fi 4 (802.11n)",
        WifiStandard.Ac => "Wi-Fi 5 (802.11ac)",
        WifiStandard.Ax => "Wi-Fi 6 (802.11ax)",
        WifiStandard.Be => "Wi-Fi 7 (802.11be)",
        _ => "",
    };

    /// <summary>Estándares de antes de 2009, que limitan la conexión a 54 Mb/s o menos.</summary>
    public bool IsOld => Standard is WifiStandard.A or WifiStandard.B or WifiStandard.G;
}

public enum WifiStandard { Desconocido, A, B, G, N, Ac, Ax, Be }

/// <summary>Lee las conexiones de red activas. Sin administrador y sin enviar nada fuera del equipo.</summary>
public static class NetworkReader
{
    public static IReadOnlyList<NetworkConnection> Read()
    {
        var wifi = WlanReader.TryRead();
        var list = new List<NetworkConnection>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            string? gateway;
            try
            {
                gateway = nic.GetIPProperties().GatewayAddresses
                    .Select(g => g.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any))
                    .Select(a => a.ToString())
                    .FirstOrDefault();
            }
            catch (NetworkInformationException) { continue; }
            // Sin puerta de enlace no sale Internet por ahí (adaptadores virtuales, Bluetooth, cables sin router).
            if (gateway is null) continue;

            var kind = nic.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Wireless80211 => ConnectionKind.WiFi,
                NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => ConnectionKind.Cable,
                _ => ConnectionKind.Otra,
            };
            var link = Guid.TryParse(nic.Id, out var id) ? wifi.GetValueOrDefault(id) : null;
            if (link is not null) kind = ConnectionKind.WiFi;
            long speed;
            try { speed = nic.Speed; } catch (PlatformNotSupportedException) { speed = 0; }
            list.Add(new NetworkConnection(nic.Name, nic.Description, kind, Math.Max(speed, 0), gateway, link));
        }
        // Primero el cable (si hay los dos, Windows lo prefiere) y después el Wi-Fi.
        return [.. list.OrderBy(c => c.Kind)];
    }
}

/// <summary>
/// La señal Wi-Fi sale de la API nativa de WLAN (la misma que usa Windows), no de «netsh», cuyo texto cambia con el idioma.
/// Desde Windows 11 24H2, el nombre de la red puede requerir el permiso de ubicación: si se niega, se queda vacío.
/// </summary>
internal static class WlanReader
{
    private const int CurrentConnection = 7; // wlan_intf_opcode_current_connection

    // WLAN_CONNECTION_ATTRIBUTES: estado y modo (4+4), nombre del perfil (WCHAR[256]) y después la asociación.
    internal const int SsidLengthOffset = 520, SsidOffset = 524, PhyTypeOffset = 568, SignalOffset = 576;

    public static Dictionary<Guid, WifiLink> TryRead()
    {
        var result = new Dictionary<Guid, WifiLink>();
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out var handle) != 0) return result;
            try
            {
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out var listPtr) != 0) return result;
                try
                {
                    var count = Marshal.ReadInt32(listPtr);
                    for (var i = 0; i < count; i++)
                    {
                        // WLAN_INTERFACE_INFO: GUID (16) + descripción WCHAR[256] (512) + estado (4) = 532 bytes, tras 8 de cabecera.
                        var item = listPtr + 8 + i * 532;
                        var guid = Marshal.PtrToStructure<Guid>(item);
                        if (WlanQueryInterface(handle, guid, CurrentConnection, IntPtr.Zero, out _, out var data, out _) != 0) continue;
                        try
                        {
                            var bytes = new byte[SignalOffset + 4];
                            Marshal.Copy(data, bytes, 0, bytes.Length);
                            result[guid] = Parse(bytes);
                        }
                        finally { WlanFreeMemory(data); }
                    }
                }
                finally { WlanFreeMemory(listPtr); }
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }
        catch (DllNotFoundException) { }      // Windows sin servicio WLAN (servidores, máquinas virtuales)
        catch (EntryPointNotFoundException) { }
        return result;
    }

    /// <summary>Interpreta los primeros bytes de WLAN_CONNECTION_ATTRIBUTES.</summary>
    internal static WifiLink Parse(byte[] attributes)
    {
        var ssidLength = Math.Clamp(BitConverter.ToInt32(attributes, SsidLengthOffset), 0, 32);
        var ssid = ssidLength > 0 ? System.Text.Encoding.UTF8.GetString(attributes, SsidOffset, ssidLength) : null;
        var signal = Math.Clamp(BitConverter.ToInt32(attributes, SignalOffset), 0, 100);
        var standard = BitConverter.ToInt32(attributes, PhyTypeOffset) switch
        {
            4 => WifiStandard.A,  // dot11_phy_type_ofdm
            5 => WifiStandard.B,  // hrdsss
            6 => WifiStandard.G,  // erp
            7 => WifiStandard.N,  // ht
            8 => WifiStandard.Ac, // vht
            10 => WifiStandard.Ax, // he
            11 => WifiStandard.Be, // eht
            _ => WifiStandard.Desconocido,
        };
        return new WifiLink(signal, ssid, standard);
    }

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(int clientVersion, IntPtr reserved, out int negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr handle, in Guid interfaceGuid, int opCode, IntPtr reserved,
        out int dataSize, out IntPtr data, out int valueType);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);
}
