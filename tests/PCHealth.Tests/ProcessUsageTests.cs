using PCHealth.Core.Processes;

namespace PCHealth.Tests;

public class ProcessUsageTests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private const ulong MB = 1024 * 1024;

    private static ProcessSample P(int pid, string name, ulong mb, double cpuSeconds) =>
        new(pid, name, mb * MB, TimeSpan.FromSeconds(cpuSeconds));

    [Fact]
    public void Group_SumsEveryProcessOfAnAppAndSortsByMemory()
    {
        var now = new ProcessSnapshot(T0, [
            P(0, "Idle", 0, 1000),
            P(10, "chrome.exe", 300, 5), P(11, "chrome.exe", 200, 1), P(12, "CHROME.EXE", 100, 0),
            P(20, "Discord.exe", 400, 2),
            P(30, "Memory Compression", 50, 0),
        ]);

        var apps = ProcessUsageReader.Group(now, null, cores: 8);

        Assert.Equal(["chrome.exe", "discord.exe", "memory compression"], apps.Select(a => a.Key));
        Assert.Equal(600 * MB, apps[0].MemoryBytes);
        Assert.Equal(3, apps[0].Count);
        Assert.Equal("Chrome", apps[0].Name);
        Assert.DoesNotContain(apps, a => a.Key == "idle"); // el tiempo libre de la CPU no es una aplicación
        Assert.All(apps, a => Assert.Equal(0, a.CpuPercent)); // sin lectura anterior no hay CPU
        Assert.Equal("Memoria comprimida de Windows", apps[2].Name);
        Assert.NotNull(apps[2].Note);
    }

    [Fact]
    public void Group_CpuIsTheShareOfAllCoresSinceTheLastReading()
    {
        var before = new ProcessSnapshot(T0, [P(10, "game.exe", 100, 10), P(20, "app.exe", 100, 3), P(30, "old.exe", 10, 50)]);
        var now = new ProcessSnapshot(T0.AddSeconds(2), [
            P(10, "game.exe", 100, 14),  // 4 s de CPU en 2 s con 4 núcleos → 50 %
            P(20, "app.exe", 100, 3.4),  // 0,4 s → 5 %
            P(40, "new.exe", 10, 100),   // proceso nuevo: no se sabe cuánto ha gastado en estos 2 s
            P(30, "old.exe", 10, 1),     // otro proceso que reutiliza el número: no puede bajar
        ]);

        var cpu = ProcessUsageReader.Group(now, before, cores: 4).ToDictionary(a => a.Key, a => a.CpuPercent);

        Assert.Equal(50, cpu["game.exe"], 3);
        Assert.Equal(5, cpu["app.exe"], 3);
        Assert.Equal(0, cpu["new.exe"]);
        Assert.Equal(0, cpu["old.exe"]);
    }

    [Fact]
    public void Group_NamesAppsByTheirDescriptionWhenThereIsOne()
    {
        var now = new ProcessSnapshot(T0, [P(10, "msedge.exe", 100, 0), P(20, "tool.exe", 50, 0), P(30, "svchost.exe", 20, 0)]);
        var apps = ProcessUsageReader.Group(now, null, 8,
            p => p.ImageName == "msedge.exe" ? @"C:\Program Files\Edge\msedge.exe" : null,
            path => path.EndsWith("msedge.exe") ? "Microsoft Edge" : null);

        Assert.Equal("Microsoft Edge", apps.Single(a => a.Key == "msedge.exe").Name);
        Assert.Equal(@"C:\Program Files\Edge\msedge.exe", apps.Single(a => a.Key == "msedge.exe").Path);
        Assert.Equal("Tool", apps.Single(a => a.Key == "tool.exe").Name);
        Assert.Equal("Servicios de Windows", apps.Single(a => a.Key == "svchost.exe").Name); // los de Windows, con nombre claro
    }

    [Fact]
    public void ReadSnapshot_SeesThisProcessWithItsMemory()
    {
        var snap = ProcessUsageReader.ReadSnapshot();
        var me = snap.Processes.Single(p => p.Pid == Environment.ProcessId);
        Assert.True(me.PrivateBytes > MB);
        Assert.True(me.CpuTime > TimeSpan.Zero);
        Assert.True(snap.Processes.Count > 10);

        var memory = ProcessUsageReader.ReadMemory();
        Assert.True(memory.TotalBytes > memory.AvailableBytes);
        Assert.InRange(memory.UsedPercent, 1, 100);
    }
}
