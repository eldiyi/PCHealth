using PCHealth.Core.Formatting;
using PCHealth.Core.Models;

namespace PCHealth.Core.Diagnostics.Checks;

/// <summary>Velocidad (XMP/EXPO) y canales de la RAM.</summary>
public sealed class MemoryCheck : SyncHealthCheck
{
    public override string Id => "memory";
    public override string Name => "Configuración de la memoria";
    public override DiagnosticCategory Category => DiagnosticCategory.Memoria;

    protected override IEnumerable<Finding> Evaluate(DiagnosticContext ctx) =>
        ctx.Inventory.Memory is { } mem
            ? HardwareChecks.CheckMemorySpeed(mem).Concat(HardwareChecks.CheckMemoryChannels(mem))
            : [];
}

/// <summary>TRIM, modo SATA, Windows en HDD y alineación de particiones.</summary>
public sealed class StorageConfigCheck : SyncHealthCheck
{
    public override string Id => "storage.config";
    public override string Name => "Configuración del almacenamiento";
    public override DiagnosticCategory Category => DiagnosticCategory.Almacenamiento;

    protected override IEnumerable<Finding> Evaluate(DiagnosticContext ctx)
    {
        var disks = ctx.Inventory.Disks;
        return HardwareChecks.CheckTrim(disks, ctx.Storage)
            .Concat(HardwareChecks.CheckSataMode(disks, ctx.Storage))
            .Concat(HardwareChecks.CheckSystemOnHdd(disks, ctx.Storage))
            .Concat(HardwareChecks.CheckAlignment(disks, ctx.Storage));
    }
}

/// <summary>Generación y líneas PCIe de los SSD NVMe.</summary>
public sealed class PcieLinkCheck : SyncHealthCheck
{
    public override string Id => "storage.pcie";
    public override string Name => "Enlace PCIe de los SSD NVMe";
    public override DiagnosticCategory Category => DiagnosticCategory.Almacenamiento;

    protected override IEnumerable<Finding> Evaluate(DiagnosticContext ctx)
        => HardwareChecks.CheckPcieLinks(ctx.Inventory.Disks, ctx.Storage);
}

/// <summary>Veredicto SMART (o de Windows si no hay SMART) de cada disco físico.</summary>
public sealed class DiskHealthCheck : SyncHealthCheck
{
    private static readonly IReadOnlyList<Remedy> DiskRemedies =
        [Remedy.Settings("Abrir Copia de seguridad de Windows", "ms-settings:backup"), Remedy.Tab("Ver la salud del disco", "salud")];

    public override string Id => "disk.health";
    public override string Name => "Salud de los discos (SMART)";
    public override DiagnosticCategory Category => DiagnosticCategory.Discos;

    protected override IEnumerable<Finding> Evaluate(DiagnosticContext ctx)
    {
        foreach (var d in ctx.Inventory.Disks.Where(d => d.BusType != DiskBusType.Virtual))
        {
            var subject = $"Disco {d.DiskNumber} · {d.Model}";
            var smart = ctx.SmartFor(d.DiskNumber);

            if (smart is { IsAvailable: true })
            {
                var reasons = string.Join(". ", smart.Health.Reasons);
                switch (smart.Health.Level)
                {
                    case HealthLevel.Bad:
                        yield return new Finding("disk.health.bad", Severity.Critical,
                            "Un disco está fallando según sus datos SMART",
                            $"El propio disco informa de un fallo: {reasons}. Puede dejar de funcionar en cualquier momento.",
                            "Haz una copia de seguridad de ese disco cuanto antes y planifica sustituirlo.", subject, Remedies: DiskRemedies);
                        break;
                    case HealthLevel.Caution:
                        yield return new Finding("disk.health.caution", Severity.Warning,
                            "Un disco muestra señales de desgaste o daño",
                            $"{reasons}. Todavía funciona, pero conviene vigilarlo: estos valores no deberían crecer.",
                            "Asegúrate de tener copia de seguridad de lo importante y revisa si los valores aumentan.", subject, Remedies: DiskRemedies);
                        break;
                }
                continue;
            }

            switch (d.Health)
            {
                case WindowsHealthStatus.Unhealthy:
                    yield return new Finding("disk.health.windows", Severity.Critical,
                        "Windows marca un disco en mal estado",
                        "Windows ha detectado un fallo en el disco (no se han podido leer sus datos SMART para dar más detalle).",
                        "Haz una copia de seguridad de ese disco cuanto antes.", subject, Remedies: DiskRemedies);
                    break;
                case WindowsHealthStatus.Warning:
                    yield return new Finding("disk.health.windows", Severity.Warning,
                        "Windows da una advertencia sobre un disco",
                        "Windows informa de un posible problema en el disco (sin datos SMART para dar más detalle).",
                        "Asegúrate de tener copia de seguridad de lo importante.", subject, Remedies: DiskRemedies);
                    break;
                default:
                    if (!ctx.HasElevatedData && d.BusType is DiskBusType.SATA or DiskBusType.SAS or DiskBusType.SCSI)
                        yield return new Finding("disk.health.no-admin", Severity.Info,
                            "No se han podido leer los datos SMART de un disco",
                            "Leer SMART de los discos SATA necesita permisos de administrador, así que su salud no se ha comprobado a fondo.",
                            "Reinicia PCHealth como administrador, o instala el servicio en segundo plano (pchealth servicio instalar) para no tener que hacerlo.", subject);
                    break;
            }
        }
    }
}

/// <summary>Volúmenes casi llenos, con umbrales más estrictos para la unidad de Windows.</summary>
public sealed class FreeSpaceCheck : SyncHealthCheck
{
    private const ulong GB = 1UL << 30;

    private static readonly IReadOnlyList<Remedy> SpaceRemedies =
        [Remedy.Tab("Ver qué ocupa más", "espacio"), Remedy.Settings("Abrir Almacenamiento", JunkCheck.StorageSettings)];

    public override string Id => "space.free";
    public override string Name => "Espacio libre en las unidades";
    public override DiagnosticCategory Category => DiagnosticCategory.Espacio;

    protected override IEnumerable<Finding> Evaluate(DiagnosticContext ctx)
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
        return ctx.Inventory.Volumes.Select(v => Check(v, string.Equals(v.DriveLetter, systemRoot, StringComparison.OrdinalIgnoreCase)))
            .OfType<Finding>();
    }

    /// <summary>Umbrales: el porcentaje se limita en GB para que los discos grandes no avisen con cientos de GB libres.</summary>
    public static Finding? Check(VolumeInfo v, bool isSystem)
    {
        if (v.TotalBytes == 0) return null;
        var free = v.FreeBytes;
        var name = string.IsNullOrEmpty(v.Label) ? v.DriveLetter : $"{v.DriveLetter} ({v.Label})";
        var detail = $"Quedan {ByteSize.Format(free)} libres de {ByteSize.Format(v.TotalBytes)} ({100 - v.UsedPercent:F0} %).";
        const string fix = "Usa la pestaña Espacio en disco para ver qué ocupa más.";

        if (isSystem)
        {
            if (free < 10 * GB)
                return new Finding("space.system-critical", Severity.Critical, $"La unidad de Windows ({v.DriveLetter}) está casi llena",
                    detail + " Con tan poco espacio Windows no puede instalar actualizaciones, el archivo de paginación " +
                    "no puede crecer y los programas pueden fallar al guardar.", fix, name, Remedies: SpaceRemedies);
            if (free < Math.Min(25 * GB, Math.Max(15 * GB, v.TotalBytes / 10)))
                return new Finding("space.system-low", Severity.Warning, $"Queda poco espacio en la unidad de Windows ({v.DriveLetter})",
                    detail + " Windows necesita margen para actualizaciones, archivos temporales y memoria virtual.", fix, name, Remedies: SpaceRemedies);
            return null;
        }

        if (free < Math.Min(20 * GB, v.TotalBytes / 20))
            return new Finding("space.low", Severity.Warning, $"La unidad {v.DriveLetter} está casi llena", detail +
                " Un disco muy lleno se fragmenta más (HDD) o pierde velocidad de escritura (SSD).", fix, name, Remedies: SpaceRemedies);
        if (free < Math.Min(50 * GB, v.TotalBytes / 10))
            return new Finding("space.low", Severity.Suggestion, $"La unidad {v.DriveLetter} tiene poco espacio libre", detail, fix, name, Remedies: SpaceRemedies);
        return null;
    }
}
