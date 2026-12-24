using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.Network;

namespace PCHealth.Cli;

/// <summary>pchealth red [--descarga] [--ligero]: conexiones activas y prueba de conexión.</summary>
internal static class NetCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var download = args.Contains("--descarga", StringComparer.OrdinalIgnoreCase);
        var light = args.Contains("--ligero", StringComparer.OrdinalIgnoreCase);

        var connections = NetworkReader.Read();
        if (connections.Count == 0) Console.WriteLine("No hay ninguna conexión de red activa.");
        foreach (var c in connections)
        {
            var speed = c.SpeedBitsPerSecond > 0 ? $"{c.SpeedBitsPerSecond / 1_000_000} Mb/s con el router" : "velocidad desconocida";
            Console.WriteLine($"{c.Name} ({c.Description}): {(c.Kind == ConnectionKind.WiFi ? "Wi-Fi" : c.Kind == ConnectionKind.Cable ? "cable" : "otra")}, {speed}");
            if (c.Wifi is { } w)
                Console.WriteLine($"  Señal {w.SignalPercent} %{(w.Ssid is null ? "" : $" en «{w.Ssid}»")}{(w.StandardText.Length > 0 ? $", {w.StandardText}" : "")}");
        }
        foreach (var f in NetworkCheck.Evaluate(connections))
            Console.WriteLine($"  Sugerencia: {f.Title}. {f.HowToFix}");

        var main = connections.FirstOrDefault();
        Console.WriteLine();
        var result = await NetworkProbe.RunAsync(main?.Gateway, new Progress<string>(Console.WriteLine), CancellationToken.None);
        var verdict = NetworkProbe.Judge(result, main);
        Console.WriteLine();
        Console.WriteLine(verdict.Summary);
        Console.WriteLine("  " + verdict.Detail);

        if (download && result.Internet.Reached)
        {
            Console.WriteLine();
            Console.WriteLine("Midiendo la velocidad de descarga (unos segundos)…");
            using var http = new HttpClient();
            try
            {
                var mbps = await NetworkProbe.DownloadAsync(http, light, null, CancellationToken.None);
                Console.WriteLine($"Descarga: {mbps:F0} Mb/s. {NetworkProbe.DownloadMeaning(mbps, main)}");
            }
            catch (HttpRequestException ex) { Console.WriteLine("No se ha podido medir: " + ex.Message); }
        }
        return verdict.Bad ? 2 : 0;
    }
}
