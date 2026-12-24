using PCHealth.Core.Smart;

namespace PCHealth.Core.Performance;

/// <summary>
/// Si una ruta está en un disco duro mecánico. En esos discos, leer muchas carpetas a la vez
/// hace saltar el cabezal de un lado a otro y es más lento que leerlas de una en una.
/// </summary>
public static class DriveSpeed
{
    private const int StorageDeviceSeekPenaltyProperty = 7;

    /// <summary>
    /// true = disco mecánico, false = SSD/NVMe, null = no se sabe (red, unidad virtual, sin acceso).
    /// Pregunta a Windows por la unidad (IOCTL_STORAGE_QUERY_PROPERTY), sin administrador.
    /// </summary>
    public static bool? IsRotational(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (root is not { Length: >= 2 } || root[1] != ':' || !char.IsAsciiLetter(root[0])) return null;
        try
        {
            using var volume = Native.TryOpenVolume(char.ToUpperInvariant(root[0]));
            if (volume is null) return null;

            // STORAGE_PROPERTY_QUERY: PropertyId, QueryType (0 = estándar), AdditionalParameters.
            var query = new byte[12];
            BitConverter.TryWriteBytes(query.AsSpan(0, 4), StorageDeviceSeekPenaltyProperty);
            // DEVICE_SEEK_PENALTY_DESCRIPTOR: Version, Size, IncursSeekPenalty (BOOLEAN).
            var answer = new byte[12];
            if (!Native.TryIoctl(volume, Native.IOCTL_STORAGE_QUERY_PROPERTY, query, answer, out _)) return null;
            return ParseSeekPenalty(answer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Lee DEVICE_SEEK_PENALTY_DESCRIPTOR; null si la respuesta no es válida.</summary>
    internal static bool? ParseSeekPenalty(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length < 9) return null;
        var size = BitConverter.ToInt32(descriptor[4..8]);
        return size >= 9 ? descriptor[8] != 0 : null;
    }

    /// <summary>
    /// Cuántos hilos usar para recorrer carpetas: uno en discos mecánicos y, en SSD, la mitad de los núcleos
    /// (al menos 2, como mucho 8) para que el equipo siga respondiendo mientras tanto.
    /// </summary>
    public static int ScanThreads(bool? rotational, int processors)
        => rotational == true ? 1 : Math.Clamp(processors / 2, 2, 8);
}
