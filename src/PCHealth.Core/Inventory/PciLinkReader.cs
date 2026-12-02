using System.Runtime.InteropServices;
using PCHealth.Core.Models;

namespace PCHealth.Core.Inventory;

/// <summary>
/// Lee la velocidad y anchura del enlace PCI Express de la controladora de un disco
/// (propiedades DEVPKEY_PciDevice_* del Configuration Manager). No necesita administrador.
/// </summary>
internal static class PciLinkReader
{
    // {3ab22e31-8264-4b4e-9af5-a8d2d8e33e62}: conjunto de propiedades DEVPKEY_PciDevice_*.
    private static readonly Guid PciDeviceProps = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");
    private const uint PidCurrentLinkSpeed = 9, PidCurrentLinkWidth = 10, PidMaxLinkSpeed = 11, PidMaxLinkWidth = 12;

    private const int CR_SUCCESS = 0;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0;
    private const uint DEVPROP_TYPE_UINT32 = 0x7;

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint devInst, char[] buffer, int bufferLen, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(
        uint devInst, ref DEVPROPKEY key, out uint propertyType, out uint buffer, ref uint bufferSize, uint flags);

    /// <summary>
    /// Busca, a partir del identificador PnP del disco (Win32_DiskDrive.PNPDeviceID),
    /// el primer antecesor que sea un dispositivo PCI y devuelve su enlace.
    /// </summary>
    public static PcieLink? ForDisk(string diskPnpId)
    {
        if (CM_Locate_DevNodeW(out var node, diskPnpId, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS) return null;

        // Disco → (controladora NVMe | puerto SATA…) → … : subimos hasta 4 niveles.
        for (var i = 0; i < 4; i++)
        {
            if (CM_Get_Parent(out var parent, node, 0) != CR_SUCCESS) return null;
            node = parent;
            if (!(GetDeviceId(node)?.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) ?? false)) continue;

            var curSpeed = GetUInt32(node, PidCurrentLinkSpeed);
            var curWidth = GetUInt32(node, PidCurrentLinkWidth);
            var maxSpeed = GetUInt32(node, PidMaxLinkSpeed);
            var maxWidth = GetUInt32(node, PidMaxLinkWidth);
            if (curSpeed is null || curWidth is null || maxSpeed is null || maxWidth is null) return null;
            if (curWidth == 0 || maxWidth == 0) return null;
            return new PcieLink((int)curSpeed, (int)curWidth, (int)maxSpeed, (int)maxWidth);
        }
        return null;
    }

    private static string? GetDeviceId(uint node)
    {
        var buf = new char[512];
        return CM_Get_Device_IDW(node, buf, buf.Length, 0) == CR_SUCCESS ? new string(buf).TrimEnd('\0') : null;
    }

    private static uint? GetUInt32(uint node, uint pid)
    {
        var key = new DEVPROPKEY { fmtid = PciDeviceProps, pid = pid };
        uint size = sizeof(uint);
        return CM_Get_DevNode_PropertyW(node, ref key, out var type, out var value, ref size, 0) == CR_SUCCESS
               && type == DEVPROP_TYPE_UINT32
            ? value
            : null;
    }
}
