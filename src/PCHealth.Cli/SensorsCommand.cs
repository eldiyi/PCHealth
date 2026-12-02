using PCHealth.Core.Models;
using PCHealth.Core.Sensors;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>pchealth sensores [--segundos N]: temperaturas, cargas, ventiladores y voltajes.</summary>
internal static class SensorsCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var seconds = 3;
        var i = Array.FindIndex(args, a => a.Equals("--segundos", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var s)) seconds = Math.Clamp(s, 1, 600);

        var access = HardwareSensors.CheckAccess();
        Header("Sensores");
        WriteColored("  " + access.Explanation + "\n", access.FullAccess ? ConsoleColor.DarkGray : ConsoleColor.DarkYellow);
        if (!access.PawnIoInstalled) Console.WriteLine($"  Descarga: {SensorAccess.PawnIoDownloadUrl}");

        using var sensors = HardwareSensors.Open();
        var history = new SensorHistory();
        // Varias lecturas: la primera de carga sale a 0 y la limitación térmica necesita historia.
        for (var n = 0; n < seconds; n++)
        {
            history.Add(sensors.Read());
            if (n < seconds - 1) await Task.Delay(1000);
        }
        var snap = history.Latest;

        foreach (var device in snap.Readings.GroupBy(r => (r.DeviceKind, r.Device)).OrderBy(g => g.Key.DeviceKind))
        {
            Header(device.Key.Device);
            foreach (var kind in device.GroupBy(r => r.Kind).OrderBy(g => g.Key))
            foreach (var r in kind)
            {
                var range = history.Range(r.Id);
                Console.WriteLine($"  {Ellipsis(r.Name, 34),-34} {r.ValueText,12}" +
                                  (range is { } m && seconds > 1 ? $"   (mín {SensorReading.Format(r.Kind, m.Min)}, máx {SensorReading.Format(r.Kind, m.Max)})" : ""));
            }
        }

        Header("Avisos");
        var alerts = ThermalAnalyzer.Analyze(snap, history);
        if (alerts.Count == 0) Console.WriteLine("  Temperaturas normales.");
        foreach (var a in alerts)
        {
            WriteColored($"  {a.Title}\n", a.Level == HealthLevel.Bad ? ConsoleColor.Red : ConsoleColor.Yellow);
            Console.WriteLine($"    {a.Detail}");
        }
        return 0;
    }
}
