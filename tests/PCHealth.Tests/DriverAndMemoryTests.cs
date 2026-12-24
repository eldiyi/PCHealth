using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Tests;

public class DriverAndMemoryTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly Dictionary<string, string> NoData = [];

    private static DriverInfo Driver(string device, string cls, string provider, DateTime? date, string version = "1.0") =>
        new(device, cls, provider, date, version);

    [Fact]
    public void MemoryTest_ReadsEventIds()
    {
        var t = new DateTime(2026, 6, 1);
        Assert.Equal(new MemoryTestResult(t, false), MemoryDiagnostics.FromEvent(new EventEntry(1101, MemoryDiagnostics.Provider, t, 4, NoData)));
        Assert.Equal(new MemoryTestResult(t, false), MemoryDiagnostics.FromEvent(new EventEntry(1201, MemoryDiagnostics.Provider, t, 4, NoData)));
        Assert.Equal(new MemoryTestResult(t, true), MemoryDiagnostics.FromEvent(new EventEntry(1102, MemoryDiagnostics.Provider, t, 2, NoData)));
        Assert.Equal(new MemoryTestResult(t, true), MemoryDiagnostics.FromEvent(new EventEntry(1202, MemoryDiagnostics.Provider, t, 2, NoData)));
        Assert.Null(MemoryDiagnostics.FromEvent(new EventEntry(1001, MemoryDiagnostics.Provider, t, 4, NoData)));
    }

    [Fact]
    public void MemoryTestCheck_ErrorsAreCriticalAndOfferToRepeat()
    {
        var now = new DateTime(2026, 12, 24);
        var f = MemoryTestCheck.Evaluate(new MemoryTestResult(now.AddDays(-10), true), now).Single();
        Assert.Equal("memory.test.errors", f.CheckId);
        Assert.Equal(Severity.Critical, f.Severity);
        Assert.Contains(Remedy.MemoryTest, f.Remedies!);
        Assert.Contains(f.Remedies!, r => r.Kind == RemedyKind.Dismiss);
    }

    [Fact]
    public void MemoryTestCheck_OkIsInformation_OldOrMissingIsNothing()
    {
        var now = new DateTime(2026, 12, 24);
        Assert.Equal(Severity.Info, MemoryTestCheck.Evaluate(new MemoryTestResult(now.AddDays(-30), false), now).Single().Severity);
        Assert.Empty(MemoryTestCheck.Evaluate(new MemoryTestResult(now.AddDays(-400), true), now));
        Assert.Empty(MemoryTestCheck.Evaluate(null, now));
    }

    [Fact]
    public void MemoryStopCodes_OfferTheMemoryTest()
    {
        Assert.True(StopCodes.IsMemoryRelated(StopCodes.Lookup(0x1A)));
        Assert.False(StopCodes.IsMemoryRelated(StopCodes.Lookup(0x116)));

        var history = new CrashHistory([new BlueScreen(new DateTime(2026, 12, 20), 0x1A, null)], []);
        Assert.Contains(Remedy.MemoryTest, CrashCheck.Evaluate(history, []).Single().Remedies!);
        var graphics = new CrashHistory([new BlueScreen(new DateTime(2026, 12, 20), 0x116, null)], []);
        Assert.DoesNotContain(Remedy.MemoryTest, CrashCheck.Evaluate(graphics, []).Single().Remedies!);
    }

    [Fact]
    public void WheaMemoryErrors_OfferTheMemoryTest()
    {
        var findings = WheaCheck.Evaluate([
            new WheaSummary("Memoria", 3, 0, new DateTime(2026, 12, 1)),
            new WheaSummary("Procesador", 0, 1, new DateTime(2026, 12, 1)),
        ]).ToList();
        Assert.Contains(Remedy.MemoryTest, findings.Single(f => f.Title.Contains("Memoria") || f.Title.Contains("memoria")).Remedies!);
        Assert.DoesNotContain(Remedy.MemoryTest, findings.Single(f => f.Title.Contains("Procesador") || f.Title.Contains("procesador")).Remedies!);
    }

    [Fact]
    public void DriverCheck_KeepsOnlyOldThirdPartyDriversOfUsefulClasses()
    {
        var drivers = new[]
        {
            Driver("Realtek PCIe GbE", "NET", "Realtek", new DateTime(2019, 3, 1)),
            Driver("Realtek PCIe GbE", "NET", "Realtek", new DateTime(2019, 3, 1)),          // repetido
            Driver("Intel SMBus", "SYSTEM", "INTEL", new DateTime(1968, 7, 18)),              // fecha de mentira
            Driver("Puerto USB", "USB", "Microsoft", new DateTime(2006, 6, 21)),              // de Windows
            Driver("Teclado HID", "KEYBOARD", "Logitech", new DateTime(2015, 1, 1)),          // clase sin interés
            Driver("AMD Audio", "MEDIA", "Advanced Micro Devices", new DateTime(2025, 5, 6)), // reciente
            Driver("Intel Bluetooth", "BLUETOOTH", "Intel Corporation", new DateTime(2021, 1, 10)),
            Driver("Sin fecha", "NET", "Alguien", null),
        };

        var old = DriverCheck.Old(drivers, Today);
        Assert.Equal(["Intel Bluetooth", "Realtek PCIe GbE"], old.Select(d => d.Device).Order());

        var f = DriverCheck.Evaluate(drivers, Today).Single();
        Assert.Equal("system.drivers.old", f.CheckId);
        Assert.Equal(Severity.Suggestion, f.Severity);
        Assert.StartsWith("2 controladores tienen más de 3 años", f.Title);
        Assert.Contains("red", f.Title);
        Assert.Contains("Bluetooth", f.Title);
    }

    [Fact]
    public void DriverCheck_OneDriverIsNamed_NoneIsNothing()
    {
        var one = DriverCheck.Evaluate([Driver("Realtek PCIe GbE", "NET", "Realtek", new DateTime(2019, 3, 1))], Today).Single();
        Assert.StartsWith("El controlador de «Realtek PCIe GbE» es de hace", one.Title);
        Assert.Empty(DriverCheck.Evaluate([Driver("AMD Audio", "MEDIA", "AMD", new DateTime(2025, 5, 6))], Today));
    }
}
