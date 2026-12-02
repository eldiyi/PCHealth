using System.Text.RegularExpressions;
using PCHealth.Core.Models;

namespace PCHealth.Core.Diagnostics;

/// <summary>
/// Comprobaciones de configuración del hardware (fase 5). Son funciones puras sobre los datos
/// ya recogidos, así que se pueden probar sin el equipo real.
/// </summary>
public static partial class HardwareChecks
{
    public static IReadOnlyList<Finding> Evaluate(SystemInventory inv, StorageEnvironment storage)
    {
        var findings = new List<Finding>();
        if (inv.Memory is { } mem)
        {
            findings.AddRange(CheckMemorySpeed(mem));
            findings.AddRange(CheckMemoryChannels(mem));
        }
        findings.AddRange(CheckTrim(inv.Disks, storage));
        findings.AddRange(CheckPcieLinks(inv.Disks, storage));
        findings.AddRange(CheckSataMode(inv.Disks, storage));
        findings.AddRange(CheckSystemOnHdd(inv.Disks, storage));
        findings.AddRange(CheckAlignment(inv.Disks, storage));
        return findings.OrderByDescending(f => f.Severity).ToList();
    }

    // ---------------------------------------------------------------- Memoria

    /// <summary>
    /// Módulos que funcionan por debajo de la velocidad que declaran (XMP/EXPO sin activar).
    /// Ojo: muchos kits solo declaran en SMBIOS su velocidad JEDEC, así que si las dos coinciden
    /// no podemos asegurar que XMP esté activo; solo avisamos cuando la diferencia es segura.
    /// </summary>
    public static IEnumerable<Finding> CheckMemorySpeed(MemoryInfo mem)
    {
        var slow = mem.Modules
            .Where(m => m.IsSocketed && m.RatedSpeedMHz > 0 && m.ConfiguredSpeedMHz > 0)
            .Where(m => m.ConfiguredSpeedMHz < m.RatedSpeedMHz)
            // Algunas BIOS antiguas dan una en MHz y otra en MT/s (exactamente la mitad): no es un fallo.
            .Where(m => m.ConfiguredSpeedMHz * 2 != m.RatedSpeedMHz)
            .ToList();
        if (slow.Count == 0) yield break;

        var conf = slow.Min(m => m.ConfiguredSpeedMHz);
        var rated = slow.Max(m => m.RatedSpeedMHz);
        yield return new Finding(
            "memory.speed", Severity.Suggestion,
            $"La RAM funciona a {conf} MT/s, por debajo de sus {rated} MT/s",
            "Los módulos admiten más velocidad de la que están usando. Suele pasar porque el perfil " +
            "XMP (Intel) o EXPO/DOCP (AMD) está desactivado, que es lo que viene de fábrica. " +
            "Más velocidad de RAM se nota sobre todo en juegos y con gráficos integrados.",
            "Entra en la BIOS/UEFI y activa el perfil XMP, EXPO o DOCP. Si después el equipo se vuelve " +
            "inestable, vuelve a desactivarlo.",
            string.Join(", ", slow.Select(m => m.Slot)));
    }

    /// <summary>RAM en un solo canal: un único módulo, o varios pero todos en el mismo canal.</summary>
    public static IEnumerable<Finding> CheckMemoryChannels(MemoryInfo mem)
    {
        // Solo módulos enchufables: la memoria soldada (LPDDR) suele ir en varios canales
        // aunque Windows la muestre como un único módulo.
        var modules = mem.Modules.Where(m => m.CapacityBytes > 0).ToList();
        if (modules.Count == 0 || !modules.All(m => m.IsSocketed)) yield break;

        const string why =
            "Con la memoria en un solo canal el procesador tiene la mitad de ancho de banda hacia la RAM. " +
            "Se nota en juegos (menos FPS mínimos) y mucho con gráficos integrados.";

        if (modules.Count == 1)
        {
            var freeSlots = mem.SlotCount is { } s && s > 1 ? $" La placa tiene {s} ranuras." : "";
            yield return new Finding(
                "memory.channels", Severity.Suggestion,
                "La RAM funciona en un solo canal (un único módulo)",
                why,
                "Añade un segundo módulo igual (misma capacidad y velocidad) en la ranura que indica el manual " +
                "para doble canal, normalmente A2 y B2." + freeSlots,
                modules[0].Slot);
            yield break;
        }

        var channels = modules.Select(m => ParseChannel(m.BankLabel, m.DeviceLocator)).ToList();
        if (channels.Any(c => c is null)) yield break; // nombres que no sabemos interpretar: no arriesgamos
        if (channels.Distinct().Count() > 1) yield break;

        yield return new Finding(
            "memory.channels", Severity.Warning,
            $"Los {modules.Count} módulos de RAM están en el mismo canal",
            why,
            "Mueve uno de los módulos a una ranura del otro canal. El manual de la placa indica qué ranuras " +
            "usar con dos módulos (normalmente A2 y B2).",
            string.Join(", ", modules.Select(m => m.Slot)));
    }

    /// <summary>
    /// Extrae el canal de los textos de SMBIOS. Ejemplos reales: "P0 CHANNEL A" / "DIMM 1" (AMD),
    /// "BANK 0" / "ChannelA-DIMM1" (Intel), "Controller1-ChannelA-DIMM0" (DDR5 portátil), "DIMM_B2".
    /// Devuelve null si no se reconoce.
    /// </summary>
    public static string? ParseChannel(string bankLabel, string deviceLocator)
    {
        var text = $"{bankLabel} {deviceLocator}";
        var controller = ControllerRegex().Match(text) is { Success: true } c ? c.Groups[1].Value : "0";
        var m = ChannelRegex().Match(text);
        if (!m.Success) m = DimmLetterRegex().Match(text);
        return m.Success ? $"{controller}{char.ToUpperInvariant(m.Groups[1].Value[0])}" : null;
    }

    [GeneratedRegex(@"CONTROLLER\s*(\d)", RegexOptions.IgnoreCase)]
    private static partial Regex ControllerRegex();

    [GeneratedRegex(@"CHANNEL\s*([A-H])(?![A-Z])", RegexOptions.IgnoreCase)]
    private static partial Regex ChannelRegex();

    [GeneratedRegex(@"DIMM[\s_-]?([A-H])\d", RegexOptions.IgnoreCase)]
    private static partial Regex DimmLetterRegex();

    // ---------------------------------------------------------------- Almacenamiento

    private static bool IsSolidState(PhysicalDiskInfo d) => d.MediaType == DiskMediaType.SSD || d.BusType == DiskBusType.NVMe;

    private static string DiskName(PhysicalDiskInfo d) => $"Disco {d.DiskNumber} · {d.Model}";

    public static IEnumerable<Finding> CheckTrim(IReadOnlyList<PhysicalDiskInfo> disks, StorageEnvironment storage)
    {
        if (storage.TrimDisabled != true || !disks.Any(IsSolidState)) yield break;
        yield return new Finding(
            "storage.trim", Severity.Warning,
            "TRIM está desactivado y tienes un SSD",
            "TRIM avisa al SSD de qué bloques ya no se usan. Sin él, el SSD pierde velocidad de escritura " +
            "con el tiempo y se desgasta más.",
            "En una terminal de administrador: fsutil behavior set DisableDeleteNotify 0",
            string.Join(", ", disks.Where(IsSolidState).Select(DiskName)));
    }

    public static IEnumerable<Finding> CheckPcieLinks(IReadOnlyList<PhysicalDiskInfo> disks, StorageEnvironment storage)
    {
        foreach (var d in disks.Where(d => d.BusType == DiskBusType.NVMe))
        {
            if (!storage.PcieLinks.TryGetValue(d.DiskNumber, out var link)) continue;
            var current = PcieLink.Describe(link.CurrentGen, link.CurrentWidth);
            var max = PcieLink.Describe(link.MaxGen, link.MaxWidth);

            if (link.CurrentWidth < link.MaxWidth)
            {
                yield return new Finding(
                    "storage.pcie-width", Severity.Warning,
                    $"El SSD NVMe funciona con {link.CurrentWidth} líneas PCIe de las {link.MaxWidth} que admite",
                    $"Ahora va a {current} y podría ir a {max}. Con menos líneas el ancho de banda máximo " +
                    "baja en proporción. Suele ser porque la ranura M.2 comparte líneas con otra ranura o puerto SATA.",
                    "Consulta en el manual de la placa qué comparte líneas con esa ranura M.2, o mueve el SSD a " +
                    "la ranura M.2 principal (la conectada al procesador).",
                    DiskName(d));
            }
            else if (link.CurrentGen < link.MaxGen)
            {
                yield return new Finding(
                    "storage.pcie-gen", Severity.Suggestion,
                    $"El SSD NVMe admite PCIe {link.MaxGen}.0 pero funciona en PCIe {link.CurrentGen}.0",
                    $"Ahora va a {current} y el disco admite {max}. La ranura M.2 (o la placa o el procesador) " +
                    "solo da esa generación, así que el SSD no alcanza su velocidad secuencial máxima. " +
                    "En el uso diario (arrancar, abrir programas) apenas se nota; en copias grandes sí.",
                    "Mira en el manual de la placa si hay otra ranura M.2 con la generación del SSD (suele ser la " +
                    "conectada al procesador) y muévelo allí. Algunos equipos bajan la velocidad del enlace en " +
                    "reposo para ahorrar energía: si este aviso aparece y desaparece, no es un problema.",
                    DiskName(d));
            }
        }
    }

    /// <summary>Servicios de Windows que indican controladora SATA en modo IDE heredado.</summary>
    private static readonly HashSet<string> IdeServices = new(StringComparer.OrdinalIgnoreCase)
        { "pciide", "intelide", "viaide", "cmdide", "amdide" };

    public static IEnumerable<Finding> CheckSataMode(IReadOnlyList<PhysicalDiskInfo> disks, StorageEnvironment storage)
    {
        if (!disks.Any(d => d.BusType == DiskBusType.SATA)) yield break;
        var ide = storage.Controllers.Where(c => IdeServices.Contains(c.Service)).ToList();
        if (ide.Count == 0) yield break;

        yield return new Finding(
            "storage.ahci", Severity.Warning,
            "La controladora SATA está en modo IDE",
            "El modo IDE es de compatibilidad con equipos antiguos: desactiva NCQ y TRIM en muchos casos, " +
            "y los discos SATA (sobre todo los SSD) rinden bastante menos que en modo AHCI.",
            "Cambiar a AHCI en la BIOS con Windows ya instalado puede impedir que arranque. Antes hay que " +
            "preparar Windows (arranque en modo seguro una vez) siguiendo una guía para tu versión.",
            string.Join(", ", ide.Select(c => c.Name)));
    }

    public static IEnumerable<Finding> CheckSystemOnHdd(IReadOnlyList<PhysicalDiskInfo> disks, StorageEnvironment storage)
    {
        if (storage.SystemDiskNumber is not { } n) yield break;
        var disk = disks.FirstOrDefault(d => d.DiskNumber == n);
        if (disk is not { MediaType: DiskMediaType.HDD }) yield break;

        var ssdAvailable = disks.Any(IsSolidState)
            ? " Ya tienes un SSD en el equipo: clonar o reinstalar Windows en él es la mejora más notable que puedes hacer."
            : "";
        yield return new Finding(
            "storage.system-hdd", Severity.Warning,
            "Windows está instalado en un disco duro mecánico",
            "Un disco mecánico es entre 50 y 100 veces más lento que un SSD en accesos aleatorios, que es lo " +
            "que hace Windows al arrancar y al abrir programas. Es la causa más habitual de un PC que va lento.",
            "Pasa Windows a un SSD (clonando el disco o con una instalación limpia)." + ssdAvailable,
            DiskName(disk));
    }

    public static IEnumerable<Finding> CheckAlignment(IReadOnlyList<PhysicalDiskInfo> disks, StorageEnvironment storage)
    {
        foreach (var group in storage.Partitions
                     .Where(p => p.StartingOffset > 0 && p.StartingOffset % 4096 != 0)
                     .GroupBy(p => p.DiskNumber))
        {
            var disk = disks.FirstOrDefault(d => d.DiskNumber == group.Key);
            if (disk is null || disk.BusType == DiskBusType.Virtual) continue;
            yield return new Finding(
                "storage.alignment", Severity.Warning,
                $"Hay {group.Count()} partición(es) desalineada(s)",
                "La partición no empieza en un múltiplo de 4 KB. Cada escritura puede tocar dos bloques físicos " +
                "en lugar de uno: el disco rinde menos y, si es un SSD, se desgasta más. Suele venir de " +
                "particiones creadas con herramientas antiguas (Windows XP) o clonadas sin ajustar.",
                "Se corrige moviendo la partición con una herramienta de particiones que alinee a 1 MB, o al " +
                "clonar el disco. Haz una copia de seguridad antes.",
                DiskName(disk));
        }
    }
}
