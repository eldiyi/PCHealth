using PCHealth.Core.Models;

namespace PCHealth.Core.Sensors;

/// <summary>Un aviso de temperatura o de limitación térmica.</summary>
public sealed record ThermalAlert(HealthLevel Level, string Title, string Detail);

/// <summary>Los sensores que se muestran en grande: temperatura y carga de CPU y GPU.</summary>
public sealed record KeySensors(SensorReading? CpuTemp, SensorReading? CpuLoad, SensorReading? CpuClock,
    SensorReading? GpuTemp, SensorReading? GpuHotSpot, SensorReading? GpuLoad, IReadOnlyList<SensorReading> Fans)
{
    /// <summary>
    /// Elige el sensor representativo de cada cosa. Los nombres son los de LibreHardwareMonitor:
    /// «CPU Package» (Intel), «Core (Tctl/Tdie)» (AMD), «CPU Total», «GPU Core», «GPU Hot Spot».
    /// </summary>
    public static KeySensors From(SensorSnapshot s)
    {
        var cpu = s.Readings.Where(r => r.DeviceKind == DeviceKind.Cpu).ToList();
        var gpus = s.Readings.Where(r => r.DeviceKind == DeviceKind.Gpu).GroupBy(r => r.Device).ToList();
        // Con varias gráficas (integrada + dedicada) va primero la dedicada: es la de los juegos y la que se calienta.
        // Después, la que tenga temperatura y, a igualdad, la más cargada.
        var gpu = gpus.OrderBy(g => GpuKinds.Classify(g.Key) switch { GpuKind.Dedicated => 0, GpuKind.Unknown => 1, _ => 2 })
            .ThenByDescending(g => g.Any(r => r.Kind == SensorKind.Temperature))
            .ThenByDescending(g => g.FirstOrDefault(r => r.Kind == SensorKind.Load && r.Name == "GPU Core")?.Value ?? 0)
            .FirstOrDefault()?.ToList() ?? [];

        var cpuTemps = cpu.Where(r => r.Kind == SensorKind.Temperature && !r.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase)).ToList();
        var cpuTemp = cpuTemps.FirstOrDefault(r => r.Name is "CPU Package" or "Core (Tctl/Tdie)" or "Core (Tctl)" or "Tctl" or "Package")
                      ?? cpuTemps.MaxBy(r => r.Value);
        var cpuLoad = cpu.FirstOrDefault(r => r.Kind == SensorKind.Load && r.Name == "CPU Total");
        var cpuClock = cpu.Where(r => r.Kind == SensorKind.Clock && r.Name.StartsWith("Core #", StringComparison.Ordinal))
            .MaxBy(r => r.Value);

        var gpuTemp = gpu.FirstOrDefault(r => r.Kind == SensorKind.Temperature && r.Name == "GPU Core")
                      ?? gpu.FirstOrDefault(r => r.Kind == SensorKind.Temperature && !r.Name.Contains("Hot Spot") && !r.Name.Contains("Memory"));
        var hotSpot = gpu.FirstOrDefault(r => r.Kind == SensorKind.Temperature && r.Name.Contains("Hot Spot"));
        var gpuLoad = gpu.FirstOrDefault(r => r.Kind == SensorKind.Load && r.Name is "GPU Core" or "D3D 3D")
                      ?? gpu.FirstOrDefault(r => r.Kind == SensorKind.Load);
        var fans = s.Readings.Where(r => r.Kind == SensorKind.Fan).ToList();
        return new KeySensors(cpuTemp, cpuLoad, cpuClock, gpuTemp, hotSpot, gpuLoad, fans);
    }
}

/// <summary>
/// Avisos de temperatura y de limitación térmica (throttling: el procesador baja su velocidad
/// para no quemarse, y el equipo va más lento sin que se note por qué).
/// </summary>
public static class ThermalAnalyzer
{
    // Límites prudentes; la mayoría de CPU se protegen a 95–105 °C y las GPU a 90 °C (núcleo) o 105–110 °C (punto caliente).
    public const float CpuCaution = 85, CpuBad = 95;
    public const float GpuCaution = 83, GpuBad = 90;
    public const float HotSpotCaution = 95, HotSpotBad = 105;

    /// <summary>Tiempo que se mira hacia atrás para decidir que hay limitación térmica.</summary>
    public static readonly TimeSpan ThrottleWindow = TimeSpan.FromSeconds(60);

    public static IReadOnlyList<ThermalAlert> Analyze(SensorSnapshot snapshot, SensorHistory? history = null)
    {
        var alerts = new List<ThermalAlert>();
        var k = KeySensors.From(snapshot);

        Check(alerts, k.CpuTemp, CpuCaution, CpuBad, "El procesador");
        Check(alerts, k.GpuTemp, GpuCaution, GpuBad, "La tarjeta gráfica");
        Check(alerts, k.GpuHotSpot, HotSpotCaution, HotSpotBad, "El punto más caliente de la gráfica");

        // Intel informa de lo que falta para su temperatura máxima (TjMax): a 5 °C ya está recortando.
        var distance = snapshot.Readings.Where(r => r.DeviceKind == DeviceKind.Cpu && r.Kind == SensorKind.Temperature &&
                                                    r.Name.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase))
            .Select(r => (float?)r.Value).Min();
        if (distance is <= 5)
            alerts.Add(new ThermalAlert(HealthLevel.Bad, "El procesador está limitando su velocidad por temperatura",
                $"Está a {distance:F0} °C de su máximo (TjMax) y reduce la frecuencia para protegerse. {CoolingAdvice}"));
        else if (history is not null && Throttling(k, history) is { } t)
            alerts.Add(t);

        // Un ventilador parado con la CPU caliente (parado en reposo es normal: muchos se detienen a propósito).
        if (k.CpuTemp is { Value: >= 70 } && k.Fans.FirstOrDefault(f => f.Value < 1) is { } stopped)
            alerts.Add(new ThermalAlert(HealthLevel.Caution, $"Ventilador parado: {stopped.Name}",
                $"Marca 0 RPM con el procesador a {k.CpuTemp.Value:F0} °C. Puede estar desconectado, atascado o mal configurado en la BIOS."));
        return alerts;
    }

    private const string CoolingAdvice =
        "Limpia el polvo de ventiladores y disipadores, comprueba que la caja tiene buena ventilación y, si el equipo tiene años, cambia la pasta térmica.";

    private static void Check(List<ThermalAlert> alerts, SensorReading? r, float caution, float bad, string what)
    {
        if (r is null) return;
        if (r.Value >= bad)
            alerts.Add(new ThermalAlert(HealthLevel.Bad, $"{what} está demasiado caliente ({r.Value:F0} °C)",
                $"A partir de {bad:F0} °C el componente se protege bajando su velocidad y, si sigue así, puede apagarse el equipo. {CoolingAdvice}"));
        else if (r.Value >= caution)
            alerts.Add(new ThermalAlert(HealthLevel.Caution, $"{what} está muy caliente ({r.Value:F0} °C)",
                $"Es normal durante un rato con mucha carga (juegos, render), pero no de forma continua. {CoolingAdvice}"));
    }

    /// <summary>
    /// Limitación térmica deducida: en el último minuto, con la CPU muy cargada y caliente,
    /// su frecuencia ha caído claramente por debajo de la máxima que alcanzó en la ventana.
    /// </summary>
    internal static ThermalAlert? Throttling(KeySensors k, SensorHistory history)
    {
        if (k.CpuTemp is null || k.CpuLoad is null || k.CpuClock is null) return null;
        var temps = history.Recent(k.CpuTemp.Id, ThrottleWindow);
        var loads = history.Recent(k.CpuLoad.Id, ThrottleWindow);
        var clocks = history.Recent(k.CpuClock.Id, ThrottleWindow);
        if (temps.Count < 10 || loads.Count < 10 || clocks.Count < 10) return null;
        if (loads.Average() < 80 || temps.Max() < CpuCaution) return null;

        var peak = history.Range(k.CpuClock.Id)?.Max ?? 0;
        var recent = clocks.TakeLast(10).Average();
        if (peak <= 0 || recent > peak * 0.8) return null;
        return new ThermalAlert(HealthLevel.Caution, "Posible limitación térmica del procesador",
            $"Con la CPU al {loads.Average():F0} % y a {temps.Max():F0} °C, su frecuencia ha bajado de {peak:F0} a {recent:F0} MHz. {CoolingAdvice}");
    }
}
