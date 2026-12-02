using System.Management;

namespace PCHealth.Core.Inventory;

/// <summary>Utilidades de bajo nivel para consultar WMI/CIM de forma tolerante a fallos.</summary>
internal static class WmiHelper
{
    public const string CimV2 = @"root\cimv2";
    public const string Storage = @"root\Microsoft\Windows\Storage";

    /// <summary>
    /// Ejecuta una consulta WQL. Si la clase no existe o falla, devuelve una lista vacía
    /// en lugar de lanzar: un dato que falta no debe tumbar todo el inventario.
    /// </summary>
    public static List<ManagementBaseObject> Query(string scope, string wql, ICollection<string>? errors = null)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            errors?.Add($"{wql} → {ex.Message}");
            return [];
        }
    }

    public static string Str(this ManagementBaseObject o, string prop)
        => (o[prop]?.ToString() ?? string.Empty).Trim();

    public static ulong U64(this ManagementBaseObject o, string prop)
        => o[prop] is { } v ? Convert.ToUInt64(v) : 0UL;

    public static int I32(this ManagementBaseObject o, string prop)
        => o[prop] is { } v ? Convert.ToInt32(v) : 0;

    /// <summary>Fecha en formato CIM ("20261118000000.000000-000"), o null.</summary>
    public static DateTime? Date(this ManagementBaseObject o, string prop)
    {
        try
        {
            return o[prop] is string { Length: >= 14 } v ? ManagementDateTimeConverter.ToDateTime(v) : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static int? NullableI32(this ManagementBaseObject o, string prop)
        => o[prop] is { } v ? Convert.ToInt32(v) : null;
}
