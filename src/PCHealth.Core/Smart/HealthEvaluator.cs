using PCHealth.Core.Models;
using static PCHealth.Core.Smart.AtaAttributeNames;

namespace PCHealth.Core.Smart;

/// <summary>
/// Convierte los datos SMART crudos en un veredicto Bueno / Precaución / Malo.
/// Los criterios siguen la misma filosofía que CrystalDiskInfo:
///  - Malo: el propio disco dice que falla (umbral superado, aviso crítico NVMe).
///  - Precaución: hay daño físico que todavía no es fallo (sectores reasignados/pendientes, errores de medio).
/// </summary>
public static class HealthEvaluator
{
    public static HealthAssessment EvaluateAta(IReadOnlyList<AtaSmartAttribute> attrs, bool isSsd)
    {
        var level = HealthLevel.Good;
        var reasons = new List<string>();

        void Raise(HealthLevel l, string reason)
        {
            if (l > level) level = l;
            reasons.Add(reason);
        }

        foreach (var a in attrs.Where(a => a.IsFailing))
            Raise(HealthLevel.Bad, $"{a.Name} (0x{a.Id:X2}) por debajo del umbral: {a.Current} ≤ {a.Threshold}");

        // Estos contadores deberían estar a 0 en un disco sano. El raw puede llevar
        // datos de fabricante en los bytes altos, así que solo usamos los 32 bits bajos.
        foreach (var id in new[] { ReallocatedSectors, CurrentPendingSectors, OfflineUncorrectable })
        {
            var a = attrs.FirstOrDefault(x => x.Id == id);
            var count = a is null ? 0 : a.Raw & 0xFFFF_FFFF;
            if (count > 0) Raise(HealthLevel.Caution, $"{a!.Name}: {count}");
        }

        int? healthPercent = null;
        if (isSsd)
        {
            // Vida restante normalizada que exponen muchos SSD SATA.
            var life = attrs.FirstOrDefault(x => x.Id is SsdLifeLeft or 0xA9);
            if (life is not null && life.Current <= 100)
            {
                healthPercent = life.Current;
                if (life.Current <= 10) Raise(HealthLevel.Caution, $"Vida restante del SSD: {life.Current}%");
            }
        }

        var temp = GetAtaTemperature(attrs);
        var limits = isSsd ? TemperatureThresholds.SataSsd : TemperatureThresholds.Hdd;
        if (temp >= limits.Hot) Raise(HealthLevel.Caution, $"Temperatura alta: {temp} °C (límite {limits.Hot} °C)");

        return new HealthAssessment(level, healthPercent, reasons);
    }

    public static HealthAssessment EvaluateNvme(NvmeHealthLog log)
    {
        var level = HealthLevel.Good;
        var reasons = new List<string>();

        void Raise(HealthLevel l, string reason)
        {
            if (l > level) level = l;
            reasons.Add(reason);
        }

        // Bits del Critical Warning definidos por la especificación NVMe.
        var w = log.CriticalWarning;
        if ((w & 0x01) != 0) Raise(HealthLevel.Bad, "La reserva disponible está por debajo del umbral");
        if ((w & 0x02) != 0) Raise(HealthLevel.Caution, "Temperatura fuera de rango");
        if ((w & 0x04) != 0) Raise(HealthLevel.Bad, "Fiabilidad degradada por errores del medio");
        if ((w & 0x08) != 0) Raise(HealthLevel.Bad, "El disco ha pasado a solo lectura");
        if ((w & 0x10) != 0) Raise(HealthLevel.Bad, "Falló la memoria de respaldo volátil");

        if (log.AvailableSparePercent < log.AvailableSpareThresholdPercent && (w & 0x01) == 0)
            Raise(HealthLevel.Bad, $"Reserva disponible {log.AvailableSparePercent}% < umbral {log.AvailableSpareThresholdPercent}%");

        if (log.PercentageUsed >= 100) Raise(HealthLevel.Bad, $"Vida útil estimada agotada ({log.PercentageUsed}% usado)");
        else if (log.PercentageUsed >= 90) Raise(HealthLevel.Caution, $"Vida útil casi agotada ({log.PercentageUsed}% usado)");

        if (log.MediaErrors > 0) Raise(HealthLevel.Caution, $"Errores de integridad del medio: {log.MediaErrors}");
        var limits = TemperatureThresholds.Nvme;
        if (log.TemperatureCelsius >= limits.Hot)
            Raise(HealthLevel.Caution, $"Temperatura alta: {log.TemperatureCelsius} °C (límite {limits.Hot} °C)");

        var healthPercent = Math.Max(0, 100 - log.PercentageUsed);
        return new HealthAssessment(level, healthPercent, reasons);
    }

    /// <summary>La temperatura suele estar en el byte bajo del raw de 0xC2 (o 0xBE).</summary>
    public static int? GetAtaTemperature(IReadOnlyList<AtaSmartAttribute> attrs)
    {
        var a = attrs.FirstOrDefault(x => x.Id == Temperature) ?? attrs.FirstOrDefault(x => x.Id == AirflowTemperature);
        if (a is null) return null;
        var t = (int)(a.Raw & 0xFF);
        return t is > 0 and < 120 ? t : null;
    }
}
