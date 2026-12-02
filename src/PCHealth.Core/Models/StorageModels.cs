namespace PCHealth.Core.Models;

/// <summary>Enlace PCI Express de un controlador (generación 1-5 y número de líneas).</summary>
public sealed record PcieLink(int CurrentGen, int CurrentWidth, int MaxGen, int MaxWidth)
{
    public static string Describe(int gen, int width) => $"PCIe {gen}.0 x{width}";
    public override string ToString() => $"{Describe(CurrentGen, CurrentWidth)} (máx. {Describe(MaxGen, MaxWidth)})";
}

/// <summary>Controladora de almacenamiento y el controlador (servicio) de Windows que la maneja.</summary>
public sealed record StorageController(string Name, string Service);

public sealed record PartitionInfo(int DiskNumber, int Index, ulong StartingOffset, ulong SizeBytes);

/// <summary>Datos de configuración del almacenamiento que no forman parte del inventario básico.</summary>
public sealed record StorageEnvironment(
    bool? TrimDisabled,
    IReadOnlyList<StorageController> Controllers,
    IReadOnlyList<PartitionInfo> Partitions,
    IReadOnlyDictionary<int, PcieLink> PcieLinks,
    int? SystemDiskNumber)
{
    public static StorageEnvironment Empty { get; } =
        new(null, [], [], new Dictionary<int, PcieLink>(), null);
}
