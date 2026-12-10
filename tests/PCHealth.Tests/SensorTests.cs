using PCHealth.Core.Models;
using PCHealth.Core.Sensors;
using Xunit;

namespace PCHealth.Tests;

public class SensorTests
{
    private static readonly DateTime T0 = new(2026, 12, 2, 12, 0, 0);

    private static SensorReading Cpu(string name, SensorKind kind, float v) =>
        new($"/cpu/{kind}/{name}", "AMD Ryzen 7 5800X", DeviceKind.Cpu, name, kind, v);

    private static SensorReading Gpu(string device, string name, SensorKind kind, float v) =>
        new($"/gpu/{device}/{kind}/{name}", device, DeviceKind.Gpu, name, kind, v);

    private static SensorSnapshot Snap(DateTime t, params SensorReading[] r) => new(t, r);

    [Fact]
    public void History_KeepsOnlyTheWindow()
    {
        var h = new SensorHistory(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 30; i++) h.Add(Snap(T0.AddSeconds(i), Cpu("CPU Total", SensorKind.Load, i)));
        var series = h.Series("/cpu/Load/CPU Total");
        Assert.Equal(11, series.Count); // de 19 a 29 s
        Assert.Equal(19, series[0].Value);
        Assert.Equal((19f, 29f), h.Range("/cpu/Load/CPU Total"));
        Assert.Equal([27f, 28f, 29f], h.Recent("/cpu/Load/CPU Total", TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void KeySensors_PicksPackageTempAndTheBusiestGpuWithTemperature()
    {
        var snap = Snap(T0,
            Cpu("CCD1 (Tdie)", SensorKind.Temperature, 70),
            Cpu("Core (Tctl/Tdie)", SensorKind.Temperature, 65),
            Cpu("CPU Total", SensorKind.Load, 40),
            Gpu("Intel UHD", "D3D 3D", SensorKind.Load, 5),
            Gpu("RX 9060 XT", "GPU Core", SensorKind.Temperature, 60),
            Gpu("RX 9060 XT", "GPU Hot Spot", SensorKind.Temperature, 75),
            Gpu("RX 9060 XT", "GPU Core", SensorKind.Load, 90));
        var k = KeySensors.From(snap);
        Assert.Equal(65, k.CpuTemp!.Value);
        Assert.Equal(40, k.CpuLoad!.Value);
        Assert.Equal(("RX 9060 XT", 60f), (k.GpuTemp!.Device, k.GpuTemp.Value));
        Assert.Equal(75, k.GpuHotSpot!.Value);
        Assert.Equal(90, k.GpuLoad!.Value);
    }

    [Fact]
    public void KeySensors_PrefersTheDedicatedGpuEvenWhenIdle()
    {
        // Portátil con AMD integrada (con temperatura del regulador) y NVIDIA dedicada en reposo.
        var snap = Snap(T0,
            Gpu("AMD Radeon(TM) Graphics", "GPU VR SoC", SensorKind.Temperature, 42),
            Gpu("AMD Radeon(TM) Graphics", "D3D 3D", SensorKind.Load, 3),
            Gpu("NVIDIA GeForce RTX 4050 Laptop GPU", "GPU Core", SensorKind.Temperature, 43),
            Gpu("NVIDIA GeForce RTX 4050 Laptop GPU", "GPU Hot Spot", SensorKind.Temperature, 49),
            Gpu("NVIDIA GeForce RTX 4050 Laptop GPU", "GPU Core", SensorKind.Load, 0));
        var k = KeySensors.From(snap);
        Assert.Equal("NVIDIA GeForce RTX 4050 Laptop GPU", k.GpuTemp!.Device);
        Assert.Equal(43, k.GpuTemp.Value);
        Assert.Equal(49, k.GpuHotSpot!.Value);
        Assert.Equal(0, k.GpuLoad!.Value);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4050 Laptop GPU", GpuKind.Dedicated)]
    [InlineData("AMD Radeon RX 7800 XT", GpuKind.Dedicated)]
    [InlineData("AMD Radeon(TM) RX 6600M", GpuKind.Dedicated)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", GpuKind.Dedicated)]
    [InlineData("AMD Radeon(TM) Graphics", GpuKind.Integrated)]
    [InlineData("AMD Radeon 780M Graphics", GpuKind.Integrated)]
    [InlineData("AMD Radeon(TM) Vega 8 Graphics", GpuKind.Integrated)]
    [InlineData("Intel(R) UHD Graphics 770", GpuKind.Integrated)]
    [InlineData("Intel(R) Iris(R) Xe Graphics", GpuKind.Integrated)]
    [InlineData("Intel(R) Arc(TM) Graphics", GpuKind.Integrated)]
    [InlineData("Microsoft Basic Display Adapter", GpuKind.Basic)]
    [InlineData("Adaptador de pantalla básico de Microsoft", GpuKind.Basic)]
    [InlineData("Matrox G200eR", GpuKind.Unknown)]
    public void GpuKinds_ClassifyByName(string name, GpuKind expected) => Assert.Equal(expected, GpuKinds.Classify(name));

    [Fact]
    public void GpuKinds_PrimaryIsTheDedicatedOne()
    {
        GpuInfo G(string n) => new(n, "1.0", null);
        Assert.Equal("NVIDIA GeForce RTX 4050 Laptop GPU",
            GpuKinds.Primary([G("AMD Radeon(TM) Graphics"), G("NVIDIA GeForce RTX 4050 Laptop GPU")])!.Name);
        Assert.Equal("Intel(R) UHD Graphics", GpuKinds.Primary([G("Microsoft Basic Display Adapter"), G("Intel(R) UHD Graphics")])!.Name);
        Assert.Equal("AMD Radeon(TM) Graphics (integrada)",
            GpuKinds.Describe(G("AMD Radeon(TM) Graphics"), [G("AMD Radeon(TM) Graphics"), G("NVIDIA GeForce RTX 4050")]));
        Assert.Equal("AMD Radeon(TM) Graphics", GpuKinds.Describe(G("AMD Radeon(TM) Graphics"), [G("AMD Radeon(TM) Graphics")]));
    }

    [Fact]
    public void Analyze_NormalTemperatures_NoAlerts()
    {
        var snap = Snap(T0, Cpu("CPU Package", SensorKind.Temperature, 55), Gpu("RTX", "GPU Core", SensorKind.Temperature, 65));
        Assert.Empty(ThermalAnalyzer.Analyze(snap));
    }

    [Theory]
    [InlineData(88, HealthLevel.Caution)]
    [InlineData(97, HealthLevel.Bad)]
    public void Analyze_HotCpu(float temp, HealthLevel expected)
    {
        var alert = Assert.Single(ThermalAnalyzer.Analyze(Snap(T0, Cpu("CPU Package", SensorKind.Temperature, temp))));
        Assert.Equal(expected, alert.Level);
        Assert.Contains("procesador", alert.Title);
    }

    [Fact]
    public void Analyze_HotSpotHasItsOwnLimits()
    {
        var snap = Snap(T0, Gpu("RX", "GPU Core", SensorKind.Temperature, 80), Gpu("RX", "GPU Hot Spot", SensorKind.Temperature, 100));
        var alert = Assert.Single(ThermalAnalyzer.Analyze(snap));
        Assert.Equal(HealthLevel.Caution, alert.Level);
        Assert.Contains("punto más caliente", alert.Title);
    }

    [Fact]
    public void Analyze_IntelDistanceToTjMax_IsThrottling()
    {
        var snap = Snap(T0, Cpu("CPU Package", SensorKind.Temperature, 96), Cpu("Core Max Distance to TjMax", SensorKind.Temperature, 4));
        var alerts = ThermalAnalyzer.Analyze(snap);
        Assert.Contains(alerts, a => a.Title.Contains("limitando") && a.Level == HealthLevel.Bad);
    }

    [Fact]
    public void Throttling_DetectedWhenClockDropsUnderHeatAndLoad()
    {
        var h = new SensorHistory();
        for (var i = 0; i < 40; i++)
        {
            var clock = i < 20 ? 4700f : 3300f; // cae un 30 % a mitad de la carga
            h.Add(Snap(T0.AddSeconds(i),
                Cpu("Core (Tctl/Tdie)", SensorKind.Temperature, 90),
                Cpu("CPU Total", SensorKind.Load, 100),
                Cpu("Core #1", SensorKind.Clock, clock)));
        }
        var alerts = ThermalAnalyzer.Analyze(h.Latest, h);
        Assert.Contains(alerts, a => a.Title == "Posible limitación térmica del procesador");
    }

    [Fact]
    public void Throttling_NotReportedWhenIdleOrCool()
    {
        foreach (var (temp, load) in new[] { (90f, 20f), (60f, 100f) })
        {
            var h = new SensorHistory();
            for (var i = 0; i < 40; i++)
                h.Add(Snap(T0.AddSeconds(i),
                    Cpu("Core (Tctl/Tdie)", SensorKind.Temperature, temp),
                    Cpu("CPU Total", SensorKind.Load, load),
                    Cpu("Core #1", SensorKind.Clock, i < 20 ? 4700f : 2000f)));
            Assert.DoesNotContain(ThermalAnalyzer.Analyze(h.Latest, h), a => a.Title.Contains("limitación"));
        }
    }

    [Fact]
    public void StoppedFan_OnlyMattersWhenHot()
    {
        var fan = new SensorReading("/lpc/fan/0", "Placa", DeviceKind.Motherboard, "CPU Fan", SensorKind.Fan, 0);
        Assert.Empty(ThermalAnalyzer.Analyze(Snap(T0, Cpu("CPU Package", SensorKind.Temperature, 45), fan)));
        Assert.Contains(ThermalAnalyzer.Analyze(Snap(T0, Cpu("CPU Package", SensorKind.Temperature, 78), fan)),
            a => a.Title.Contains("Ventilador parado"));
    }

    [Fact]
    public void Access_ExplainsWhatIsMissing()
    {
        Assert.Contains("PawnIO", new SensorAccess(false, false, null).Explanation);
        Assert.Contains("administrador", new SensorAccess(false, true, "2.0").Explanation);
        Assert.True(new SensorAccess(true, true, "2.0").FullAccess);
    }

    [Fact]
    public void Access_NoticeKeyChangesWithTheSituation()
    {
        // Cerrar el aviso de «falta PawnIO» no debe ocultar el de «falta administrador» cuando se instala.
        Assert.Equal("sin-pawnio", new SensorAccess(false, false, null).NoticeKey);
        Assert.Equal("sin-pawnio", new SensorAccess(true, false, null).NoticeKey);
        Assert.Equal("sin-administrador", new SensorAccess(false, true, "2.0").NoticeKey);
        Assert.Null(new SensorAccess(true, true, "2.0").NoticeKey);
    }
}
