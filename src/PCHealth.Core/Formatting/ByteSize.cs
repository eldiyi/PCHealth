using System.Globalization;

namespace PCHealth.Core.Formatting;

public static class ByteSize
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>Formatea bytes en unidades binarias (1 KB = 1024 B), como hace el Explorador.</summary>
    public static string Format(ulong bytes, int decimals = 1)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes} B"
            : value.ToString("F" + decimals, CultureInfo.CurrentCulture) + " " + Units[unit];
    }
}
