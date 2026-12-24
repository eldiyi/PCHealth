using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Theme;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.Network;

namespace PCHealth.App.ViewModels;

/// <summary>Una conexión activa tal como se muestra: icono, nombre, velocidad con el router y señal.</summary>
public sealed record ConnectionRow(string Icon, string Title, string Detail, string SignalText, Brush SignalBrush, bool HasSignal);

/// <summary>Consejo de la comprobación de red (lo mismo que sale en el diagnóstico).</summary>
public sealed record NetworkTip(string Title, string HowToFix);

/// <summary>
/// «Red e Internet» en Sensores: la conexión se relee cada pocos segundos solo mientras la subpestaña está delante;
/// la prueba de conexión y la descarga solo se lanzan con su botón.
/// </summary>
public sealed partial class NetworkViewModel : ObservableObject
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private IReadOnlyList<NetworkConnection> _connections = [];
    private Task? _read;

    public NetworkViewModel() => _timer.Tick += async (_, _) => await RefreshAsync();

    public ObservableCollection<ConnectionRow> Connections { get; } = [];
    public ObservableCollection<NetworkTip> Tips { get; } = [];

    [ObservableProperty] private bool _hasConnections = true;

    public string ProbeIntro =>
        "Comprueba si el router e Internet responden rápido y si se pierde algo por el camino. Tarda unos 10 segundos " +
        "y envía unos pocos paquetes pequeños a 1.1.1.1 (Cloudflare). La velocidad de descarga es aparte: baja un archivo " +
        $"de prueba de Cloudflare durante unos segundos (como mucho {NetworkProbe.DownloadBytes(App.Light.Enabled) / 1_000_000} MB).";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVerdict), nameof(VerdictBrush))]
    private NetworkVerdict? _verdict;

    public bool HasVerdict => Verdict is not null;
    public Brush VerdictBrush => Palette.Brush(Verdict?.Bad == true ? Palette.Caution : Palette.Good);

    [ObservableProperty] private string _routerText = "";
    [ObservableProperty] private string _internetText = "";
    [ObservableProperty] private string _dnsText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownload))]
    private string? _downloadText;

    [ObservableProperty] private string? _downloadMeaning;
    public bool HasDownload => DownloadText is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _status;

    public bool HasStatus => !string.IsNullOrEmpty(Status);

    /// <summary>La subpestaña está delante y la ventana a la vista.</summary>
    public void SetActive(bool active)
    {
        if (active && !_timer.IsEnabled)
        {
            _timer.Start();
            _ = RefreshAsync();
        }
        else if (!active) _timer.Stop();
    }

    /// <summary>Relee la conexión; si ya se está leyendo, espera a esa lectura en vez de lanzar otra.</summary>
    public Task RefreshAsync() => _read is { IsCompleted: false } ? _read : _read = ReadAsync();

    private async Task ReadAsync()
    {
        try
        {
            _connections = await Task.Run(NetworkReader.Read);
            Connections.Clear();
            foreach (var c in _connections) Connections.Add(ToRow(c));
            HasConnections = _connections.Count > 0;
            Tips.Clear();
            foreach (var f in NetworkCheck.Evaluate(_connections)) Tips.Add(new NetworkTip(f.Title, f.HowToFix ?? ""));
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
    }

    private static ConnectionRow ToRow(NetworkConnection c)
    {
        var speed = c.SpeedBitsPerSecond > 0 ? $"{c.SpeedBitsPerSecond / 1_000_000:N0} Mb/s con el router" : "";
        if (c.Wifi is { } w)
        {
            var title = w.Ssid is { Length: > 0 } ssid ? $"Wi-Fi «{ssid}»" : "Wi-Fi";
            var detail = string.Join(" · ", new[] { speed, w.StandardText, c.Description }.Where(s => s.Length > 0));
            var color = w.SignalPercent switch { < NetworkCheck.WeakSignalPercent => Palette.Caution, _ => Palette.Good };
            return new ConnectionRow("\uE701", title, detail, $"{w.SignalPercent} %", Palette.Brush(color), true);
        }
        var kind = c.Kind == ConnectionKind.Cable ? "Cable de red" : c.Name;
        var info = string.Join(" · ", new[] { speed, c.Description }.Where(s => s.Length > 0));
        return new ConnectionRow(c.Kind == ConnectionKind.Cable ? "\uE839" : "\uE774", kind, info, "", Palette.Brush(Palette.Good), false);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task CheckConnectionAsync(CancellationToken ct)
    {
        Verdict = null;
        await RefreshAsync();
        var main = _connections.FirstOrDefault();
        try
        {
            var r = await NetworkProbe.RunAsync(main?.Gateway, new Progress<string>(s => Status = s), ct);
            RouterText = Ms(r.Gateway);
            InternetText = Ms(r.Internet);
            DnsText = r.DnsMs is { } d ? $"{d:F0} ms" : "–";
            Verdict = NetworkProbe.Judge(r, main);
            Status = null;
        }
        catch (OperationCanceledException) { Status = "Prueba cancelada."; }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task MeasureDownloadAsync(CancellationToken ct)
    {
        DownloadText = null;
        DownloadMeaning = null;
        Status = "Midiendo la velocidad de descarga…";
        try
        {
            var progress = new Progress<double>(m => Status = $"Midiendo la velocidad de descarga… {m:N0} Mb/s");
            var mbps = await NetworkProbe.DownloadAsync(Http, App.Light.Enabled, progress, ct);
            DownloadText = $"{mbps:N0} Mb/s";
            DownloadMeaning = NetworkProbe.DownloadMeaning(mbps, _connections.FirstOrDefault());
            Status = null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Status = "Medición cancelada."; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.IOException)
        {
            Status = "No se ha podido medir la descarga: comprueba que hay conexión a Internet y vuelve a probar.";
        }
    }

    private static string Ms(PingStats p) => p.AverageMs is { } ms
        ? p.LossPercent > 0 ? $"{ms:F0} ms ({p.LossPercent} % perdido)" : $"{ms:F0} ms"
        : "Sin respuesta";
}
