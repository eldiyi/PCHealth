using Microsoft.Win32;

namespace PCHealth.Core.Inventory;

/// <summary>
/// Lee la memoria dedicada de cada tarjeta gráfica desde la clave de clase de dispositivos
/// de pantalla del registro. Allí el controlador la guarda en 64 bits, al contrario que
/// <c>Win32_VideoController.AdapterRAM</c>, que se queda en 4 GB como máximo.
/// </summary>
internal static class GpuMemoryReader
{
    private const string DisplayClassKey =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>Memoria en bytes por nombre de adaptador (DriverDesc, que coincide con el Name de WMI).</summary>
    public static IReadOnlyDictionary<string, ulong> ReadDedicatedMemory()
    {
        var result = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
            if (cls is null) return result;

            foreach (var sub in cls.GetSubKeyNames())
            {
                if (!int.TryParse(sub, out _)) continue; // "0000", "0001"… (se salta "Properties")
                try
                {
                    using var key = cls.OpenSubKey(sub);
                    if (key?.GetValue("DriverDesc") is not string desc) continue;
                    var bytes = ToUInt64(key.GetValue("HardwareInformation.qwMemorySize"))
                                ?? ToUInt64(key.GetValue("HardwareInformation.MemorySize"));
                    if (bytes is > 0 && (!result.TryGetValue(desc, out var prev) || bytes > prev))
                        result[desc] = bytes.Value;
                }
                catch (System.Security.SecurityException)
                {
                    // Algunas subclaves están protegidas: seguimos con las demás.
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Sin acceso al registro nos quedamos con el valor de WMI.
        }
        return result;
    }

    /// <summary>El valor puede venir como QWORD, DWORD o binario de 4/8 bytes según el controlador.</summary>
    internal static ulong? ToUInt64(object? value) => value switch
    {
        long l => (ulong)l,
        int i => (uint)i,
        byte[] { Length: >= 8 } b => BitConverter.ToUInt64(b, 0),
        byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b, 0),
        _ => null,
    };
}
