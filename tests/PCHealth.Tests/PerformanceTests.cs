using PCHealth.Core.Apps;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Performance;
using PCHealth.Core.Scanning;

namespace PCHealth.Tests;

public sealed class PerformanceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pchealth-perf-" + Guid.NewGuid().ToString("N"));

    public PerformanceTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData(true, 16, 1)]   // disco mecánico: de una en una, tenga los núcleos que tenga
    [InlineData(false, 16, 8)]  // SSD: la mitad, como mucho 8
    [InlineData(false, 32, 8)]
    [InlineData(false, 4, 2)]
    [InlineData(false, 2, 2)]   // al menos 2
    [InlineData(null, 8, 4)]    // no se sabe: como un SSD
    public void Scan_threads_depend_on_the_disk(bool? rotational, int processors, int expected)
        => Assert.Equal(expected, DriveSpeed.ScanThreads(rotational, processors));

    [Fact]
    public void Seek_penalty_descriptor_is_parsed()
    {
        byte[] Descriptor(int size, byte penalty)
        {
            var d = new byte[12];
            BitConverter.TryWriteBytes(d.AsSpan(0, 4), 12);
            BitConverter.TryWriteBytes(d.AsSpan(4, 4), size);
            d[8] = penalty;
            return d;
        }

        Assert.True(DriveSpeed.ParseSeekPenalty(Descriptor(12, 1)));
        Assert.False(DriveSpeed.ParseSeekPenalty(Descriptor(12, 0)));
        Assert.Null(DriveSpeed.ParseSeekPenalty(Descriptor(0, 1)));   // Windows no rellenó la respuesta
        Assert.Null(DriveSpeed.ParseSeekPenalty(new byte[4]));
    }

    [Fact]
    public void Unknown_paths_do_not_throw()
    {
        Assert.Null(DriveSpeed.IsRotational(@"\\servidor\carpeta"));
        _ = DriveSpeed.IsRotational(_dir);   // el disco de las pruebas: true, false o null, pero sin excepción
    }

    [Fact]
    public void Low_priority_is_active_only_inside_and_supports_nesting()
    {
        Assert.False(LowPriority.IsActive);
        var inner = LowPriority.Run(() =>
        {
            Assert.True(LowPriority.IsActive);
            var nested = LowPriority.Run(() => LowPriority.IsActive);
            Assert.True(LowPriority.IsActive);   // salir del anidado no quita el modo de fondo
            return nested;
        });
        Assert.True(inner);
        Assert.False(LowPriority.IsActive);
    }

    [Fact]
    public void Low_priority_is_restored_after_an_exception()
    {
        Assert.Throws<InvalidOperationException>(() => LowPriority.Run(() => throw new InvalidOperationException()));
        Assert.False(LowPriority.IsActive);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Scanner_gives_the_same_result_with_any_number_of_threads(int threads)
    {
        for (var i = 0; i < 6; i++)
            for (var j = 0; j < 3; j++)
            {
                var file = Path.Combine(_dir, $"d{i}", $"s{j}", "f.bin");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, new byte[100 + i * 10 + j]);
            }

        var scanner = new DiskScanner { Threads = threads };
        var r = scanner.Scan(_dir);

        Assert.Equal(threads, scanner.ThreadsUsed);
        Assert.Equal(18, r.Root.FileCount);
        Assert.Equal(6 * 3 * 100 + 3 * (0 + 10 + 20 + 30 + 40 + 50) + 6 * (0 + 1 + 2), r.Root.Size);
    }

    [Fact]
    public void Scanner_works_in_background_mode()
    {
        File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[50]);
        var r = LowPriority.Run(() => new DiskScanner { Threads = 4 }.Scan(_dir));
        Assert.Equal(50, r.Root.Size);
    }

    [Fact]
    public void Heavy_automatic_checks_run_in_background()
    {
        var heavy = DiagnosticRunner.DefaultChecks.Where(c => c.RunsInBackground).Select(c => c.Id).ToList();
        Assert.Contains("space.junk", heavy);
    }

    private static ChromiumInstall Install(string dir)
        => new("App", dir, dir, ChromiumEngine.Electron, "Electron 30.0.0", "124.0.6367.0", 124, 1234, Path.Combine(dir, "app.exe"));

    [Fact]
    public void Installs_cache_is_valid_only_if_recent_and_unchanged()
    {
        var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var snap = new InstallsCache.Snapshot(now.AddHours(-2), [new(Install(@"C:"), 100), new(Install(@"C:"), 200)]);
        var ticks = new Dictionary<string, long?> { [@"C:"] = 100, [@"C:"] = 200 };
        long? Ticks(string d) => ticks.GetValueOrDefault(d);

        Assert.True(InstallsCache.IsValid(snap, TimeSpan.FromHours(24), now, Ticks));
        Assert.False(InstallsCache.IsValid(snap, TimeSpan.FromHours(1), now, Ticks));                  // caducada
        Assert.False(InstallsCache.IsValid(snap, TimeSpan.FromHours(24), now.AddHours(-3), Ticks));    // reloj hacia atrás

        ticks[@"C:"] = 201;                                                                           // se actualizó
        Assert.False(InstallsCache.IsValid(snap, TimeSpan.FromHours(24), now, Ticks));
        ticks[@"C:"] = null;                                                                          // se desinstaló
        Assert.False(InstallsCache.IsValid(snap, TimeSpan.FromHours(24), now, Ticks));
    }

    [Fact]
    public void Installs_cache_round_trips_and_notices_changes()
    {
        var app = Directory.CreateDirectory(Path.Combine(_dir, "app")).FullName;
        var file = Path.Combine(_dir, "cache.json");
        var now = DateTime.UtcNow;

        InstallsCache.Save(file, [Install(app)], now);
        var loaded = InstallsCache.TryLoad(file, TimeSpan.FromHours(24), now);
        Assert.Equal([Install(app)], loaded!);

        File.WriteAllText(Path.Combine(app, "nuevo.dll"), "");   // una actualización crea archivos: cambia la fecha de la carpeta
        Directory.SetLastWriteTimeUtc(app, now.AddMinutes(5));
        Assert.Null(InstallsCache.TryLoad(file, TimeSpan.FromHours(24), now));

        File.WriteAllText(file, "{ no es json");
        Assert.Null(InstallsCache.TryLoad(file, TimeSpan.FromHours(24), now));
        Assert.Null(InstallsCache.TryLoad(Path.Combine(_dir, "no-existe.json"), TimeSpan.FromHours(24), now));
    }

    [Theory]
    [InlineData(4UL << 30, false, true)]      // 4 GB
    [InlineData(8_500_000_000UL, false, true)] // un equipo de «8 GB» que informa de 7,9 GiB
    [InlineData(16UL << 30, true, true)]      // Windows en disco mecánico
    [InlineData(16UL << 30, false, false)]
    [InlineData(16UL << 30, null, false)]     // disco desconocido: no cuenta
    [InlineData(0UL, null, false)]            // memoria sin leer: no cuenta
    public void Light_mode_for_modest_machines(ulong ram, bool? rotational, bool expected)
    {
        var mode = LightMode.Decide(ram, rotational);
        Assert.Equal(expected, mode.Enabled);
        Assert.Equal(expected, mode.Reason.Length > 0);
        Assert.Equal(!expected, mode.Animations);
        Assert.True(mode.SensorInterval >= TimeSpan.FromSeconds(1) && mode.ProcessInterval >= mode.SensorInterval);
    }
}
