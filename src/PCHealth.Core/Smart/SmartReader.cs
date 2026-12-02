using System.ComponentModel;
using System.Security.Principal;
using PCHealth.Core.Models;

namespace PCHealth.Core.Smart;

/// <summary>Punto de entrada para leer la salud SMART de los discos físicos.</summary>
public static class SmartReader
{
    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static IReadOnlyList<SmartReport> ReadAll(IEnumerable<PhysicalDiskInfo> disks)
        => disks.Where(d => d.DiskNumber >= 0).Select(Read).ToList();

    public static SmartReport Read(PhysicalDiskInfo disk)
    {
        try
        {
            return disk.BusType switch
            {
                DiskBusType.NVMe => ReadNvme(disk),
                DiskBusType.Virtual => SmartReport.Unavailable(disk.DiskNumber, "Disco virtual: no tiene SMART"),
                _ => ReadAta(disk),
            };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Native.ERROR_ACCESS_DENIED)
        {
            return SmartReport.Unavailable(disk.DiskNumber, "Acceso denegado: ejecuta como administrador");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
        {
            var hint = disk.BusType == DiskBusType.USB ? " (muchos adaptadores USB no dejan pasar SMART)" : "";
            return SmartReport.Unavailable(disk.DiskNumber, ex.Message + hint);
        }
    }

    private static SmartReport ReadNvme(PhysicalDiskInfo disk)
    {
        using var h = Native.OpenPhysicalDrive(disk.DiskNumber, readWrite: IsAdministrator());
        var log = NvmeHealthReader.Read(h);
        return new SmartReport(
            DiskNumber: disk.DiskNumber,
            Source: SmartSource.Nvme,
            Health: HealthEvaluator.EvaluateNvme(log),
            TemperatureCelsius: log.TemperatureCelsius,
            PowerOnHours: log.PowerOnHours,
            PowerCycles: log.PowerCycles,
            AtaAttributes: [],
            Nvme: log,
            Error: null);
    }

    private static SmartReport ReadAta(PhysicalDiskInfo disk)
    {
        using var h = Native.OpenPhysicalDrive(disk.DiskNumber, readWrite: true);
        var attrs = AtaSmartReader.Read(h);
        if (attrs.Count == 0) throw new InvalidDataException("El disco no devolvió atributos SMART");

        ulong? Raw32(byte id) => attrs.FirstOrDefault(a => a.Id == id)?.Raw & 0xFFFF_FFFF;

        return new SmartReport(
            DiskNumber: disk.DiskNumber,
            Source: SmartSource.AtaSmart,
            Health: HealthEvaluator.EvaluateAta(attrs, disk.MediaType == DiskMediaType.SSD),
            TemperatureCelsius: HealthEvaluator.GetAtaTemperature(attrs),
            PowerOnHours: Raw32(AtaAttributeNames.PowerOnHours),
            PowerCycles: Raw32(AtaAttributeNames.PowerCycleCount),
            AtaAttributes: attrs,
            Nvme: null,
            Error: null);
    }
}
