using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PCHealth.Core.Network;

/// <summary>Resultado de varios ping a un mismo destino.</summary>
public sealed record PingStats(int Sent, int Received, double? AverageMs)
{
    public int LossPercent => Sent == 0 ? 0 : (int)Math.Round(100.0 * (Sent - Received) / Sent);
    public bool Reached => Received > 0;
}

/// <param name="Gateway">Del equipo al router.</param>
/// <param name="Internet">Del equipo a un servidor de Internet (1.1.1.1).</param>
/// <param name="DnsMs">Lo que tarda en encontrarse la dirección de una web.</param>
/// <param name="DownloadMbps">Velocidad de descarga, si se ha medido.</param>
public sealed record NetworkProbeResult(PingStats Gateway, PingStats Internet, double? DnsMs, double? DownloadMbps = null);

/// <summary>Conclusión para una persona sin conocimientos técnicos.</summary>
public sealed record NetworkVerdict(bool Bad, string Summary, string Detail);

/// <summary>
/// Prueba de conexión: ping al router y a Internet y tiempo de DNS; la descarga es aparte porque gasta datos.
/// Solo se ejecuta cuando la persona pulsa el botón: el diagnóstico automático no envía nada fuera del equipo.
/// </summary>
public static class NetworkProbe
{
    /// <summary>Servidor de Internet al que se hace ping (DNS público de Cloudflare, responde en todo el mundo).</summary>
    public const string InternetHost = "1.1.1.1";

    /// <summary>Archivo de prueba de descarga de Cloudflare (no guarda nada en el equipo).</summary>
    public const string DownloadUrl = "https://speed.cloudflare.com/__down?bytes=";

    public const int Pings = 10;

    /// <summary>Lo que se descarga como mucho: se para antes si pasan <see cref="DownloadSeconds"/>.</summary>
    public static long DownloadBytes(bool light) => light ? 25_000_000 : 100_000_000;

    public static readonly TimeSpan DownloadSeconds = TimeSpan.FromSeconds(8);

    public static async Task<NetworkProbeResult> RunAsync(string? gateway, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Comprobando la conexión con el router…");
        var toGateway = gateway is null ? new PingStats(0, 0, null) : await PingAsync(gateway, ct);
        progress?.Report("Comprobando la conexión con Internet…");
        var toInternet = await PingAsync(InternetHost, ct);
        progress?.Report("Midiendo lo que tardan en encontrarse las webs (DNS)…");
        var dns = toInternet.Reached ? await DnsAsync(ct) : null;
        return new NetworkProbeResult(toGateway, toInternet, dns);
    }

    public static async Task<PingStats> PingAsync(string host, CancellationToken ct)
    {
        using var ping = new Ping();
        var times = new List<long>();
        for (var i = 0; i < Pings; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(host, 1000);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
            }
            catch (PingException) { }
            await Task.Delay(150, ct);
        }
        return new PingStats(Pings, times.Count, times.Count > 0 ? times.Average() : null);
    }

    /// <summary>
    /// Busca tres nombres inventados (que no están en la memoria del equipo ni del router) y da la mediana.
    /// Que no existan da igual: lo que se mide es lo que tarda el servidor DNS en responder.
    /// </summary>
    public static async Task<double?> DnsAsync(CancellationToken ct)
    {
        var times = new List<double>();
        for (var i = 0; i < 3; i++)
        {
            var name = $"pchealth-{Guid.NewGuid():N}.example.com";
            var sw = Stopwatch.StartNew();
            try { await System.Net.Dns.GetHostAddressesAsync(name, ct); }
            catch (SocketException) { }
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        return times[1];
    }

    /// <summary>Descarga el archivo de prueba durante unos segundos y devuelve los megabits por segundo.</summary>
    public static async Task<double> DownloadAsync(HttpClient http, bool light, IProgress<double>? progress, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(DownloadSeconds + TimeSpan.FromSeconds(5)); // margen para conectar
        using var response = await http.GetAsync(DownloadUrl + DownloadBytes(light), HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);

        var buffer = new byte[81920];
        long total = 0;
        var sw = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        try
        {
            int read;
            while (sw.Elapsed < DownloadSeconds && (read = await stream.ReadAsync(buffer, limit.Token)) > 0)
            {
                total += read;
                if (sw.Elapsed - lastReport > TimeSpan.FromMilliseconds(500))
                {
                    lastReport = sw.Elapsed;
                    progress?.Report(Mbps(total, sw.Elapsed));
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && total > 0) { } // se acabó el tiempo
        if (total == 0) throw new HttpRequestException("No ha llegado nada de la descarga de prueba.");
        return Mbps(total, sw.Elapsed);
    }

    private static double Mbps(long bytes, TimeSpan elapsed) => bytes * 8 / Math.Max(elapsed.TotalSeconds, 0.001) / 1_000_000;

    // Umbrales: por encima de esto se nota (juegos, videollamadas, webs que tardan en empezar a cargar).
    public const double SlowGatewayWifiMs = 30, SlowGatewayCableMs = 5, SlowInternetMs = 100, SlowDnsMs = 200;
    public const int LossPercentLimit = 10;

    public static NetworkVerdict Judge(NetworkProbeResult r, NetworkConnection? connection)
    {
        var wifi = connection?.Kind == ConnectionKind.WiFi;
        var routerTip = wifi
            ? "Acércate al router, quita lo que haya en medio (paredes, muebles, el microondas) o conéctate por cable."
            : "Revisa que el cable esté bien encajado en el equipo y en el router, o prueba con otro.";

        if (r.Gateway.Sent > 0 && !r.Gateway.Reached && !r.Internet.Reached)
            return new(true, "No hay conexión con el router",
                "El equipo no consigue hablar con el router. " + routerTip + " Si sigue igual, reinicia el router.");
        if (!r.Internet.Reached)
            return new(true, "Llega al router, pero no a Internet",
                "Lo que falla está entre el router e Internet. Apaga el router, espera 30 segundos y enciéndelo. " +
                "Si sigue sin funcionar, puede ser una avería de tu compañía.");

        var problems = new List<(string Title, string Text)>();
        var gatewaySlow = wifi ? SlowGatewayWifiMs : SlowGatewayCableMs;
        if (r.Gateway.Reached && (r.Gateway.LossPercent >= LossPercentLimit || r.Gateway.AverageMs > gatewaySlow))
            problems.Add(("La conexión con el router falla",
                $"Hasta el router tarda {Ms(r.Gateway.AverageMs)} y se pierde un {r.Gateway.LossPercent} % de los paquetes. {routerTip}"));
        if (r.Internet.LossPercent >= LossPercentLimit)
            problems.Add(("Se pierde parte de lo que se envía a Internet",
                $"Se pierde un {r.Internet.LossPercent} % de los paquetes: se notan cortes en juegos y videollamadas. " +
                "Si el router va bien, reinícialo; si sigue, avisa a tu compañía."));
        if (r.Internet.AverageMs > SlowInternetMs)
            problems.Add(("Internet responde con retraso",
                $"Cada respuesta tarda {Ms(r.Internet.AverageMs)} (lo normal es menos de 50 ms). En juegos y videollamadas se notará. " +
                "Comprueba que nadie esté descargando mucho a la vez."));
        if (r.DnsMs > SlowDnsMs)
            problems.Add(("Las webs tardan en empezar a cargar",
                $"Encontrar la dirección de una web (DNS) tarda {Ms(r.DnsMs)}. Reiniciar el router suele arreglarlo; si no, " +
                "puedes usar un DNS público como 1.1.1.1 en la configuración de red de Windows."));

        var measures = $"Router: {Ms(r.Gateway.AverageMs)} · Internet: {Ms(r.Internet.AverageMs)} · DNS: {Ms(r.DnsMs)}.";
        if (problems.Count == 0)
            return new(false, "La conexión va bien",
                $"El router e Internet responden rápido y no se pierde nada. {measures}");
        return new(true, problems[0].Title, string.Join(" ", problems.Select(p => p.Text)) + " " + measures);
    }

    /// <summary>Qué significa la velocidad de descarga para el día a día.</summary>
    public static string DownloadMeaning(double mbps, NetworkConnection? connection)
    {
        var use = mbps switch
        {
            < 5 => "Da para navegar y mensajería, pero los vídeos se verán con poca calidad.",
            < 25 => "Da para vídeo en alta definición y videollamadas, pero se queda corta si varios lo usan a la vez.",
            < 100 => "Da para vídeo en 4K y varias personas a la vez.",
            _ => "Da para todo, incluso descargas grandes en pocos minutos.",
        };
        var hint = connection?.Kind == ConnectionKind.WiFi
            ? " Si tienes contratada mucha más velocidad, prueba por cable: el Wi-Fi suele ser el cuello de botella."
            : connection is { Kind: ConnectionKind.Cable, SpeedBitsPerSecond: > 0 and <= 100_000_000 } && mbps > 80
                ? " El cable va a 100 Mb/s y no deja pasar más: cámbialo por uno de categoría 5e o 6."
                : "";
        return use + hint;
    }

    private static string Ms(double? ms) => ms is { } v ? $"{v:F0} ms" : "sin respuesta";
}
