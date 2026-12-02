using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Theme;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;
using PCHealth.Core.Sensors;

namespace PCHealth.App.ViewModels;

/// <summary>Una gráfica grande: temperatura o carga de CPU o GPU.</summary>
public sealed partial class ChartTile(string title, string icon, double maximum) : ObservableObject
{
    public string Title { get; } = title;
    public string Icon { get; } = icon;
    public double Maximum { get; } = maximum;

    [ObservableProperty] private string _valueText = "—";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private IReadOnlyList<double> _values = [];
    [ObservableProperty] private Brush _brush = Palette.Brush(Palette.Unknown);
    [ObservableProperty] private bool _isAvailable;
}

/// <summary>Una fila de la tabla de todos los sensores; se actualiza en su sitio para no perder el desplazamiento.</summary>
public sealed partial class SensorRow(string id, string device, string name, SensorKind kind) : ObservableObject
{
    public string Id { get; } = id;
    public string Device { get; } = device;
    public string Name { get; } = name;
    public SensorKind Kind { get; } = kind;
    public string KindText => Kind switch
    {
        SensorKind.Temperature => "Temperatura",
        SensorKind.Load => "Carga",
        SensorKind.Fan => "Ventilador",
        SensorKind.Voltage => "Voltaje",
        SensorKind.Clock => "Frecuencia",
        SensorKind.Power => "Consumo",
        _ => "",
    };

    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _min = "";
    [ObservableProperty] private string _max = "";
}

public sealed record AlertRow(string Title, string Detail, Brush Brush);

/// <summary>
/// Pestaña Sensores: lee una vez por segundo mientras la aplicación está abierta (desde que se
/// visita la pestaña por primera vez) y guarda los últimos 5 minutos para las gráficas.
/// </summary>
public sealed partial class SensorsViewModel : ObservableObject, IDisposable
{
    private readonly SensorHistory _history = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, SensorRow> _rows = [];
    private HardwareSensors? _sensors;
    private bool _reading;

    public SensorsViewModel()
    {
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public ChartTile CpuTemp { get; } = new("Temperatura de la CPU", "", 100);
    public ChartTile CpuLoad { get; } = new("Carga de la CPU", "", 100);
    public ChartTile GpuTemp { get; } = new("Temperatura de la GPU", "", 100);
    public ChartTile GpuLoad { get; } = new("Carga de la GPU", "", 100);

    public ObservableCollection<SensorRow> Rows { get; } = [];
    public ObservableCollection<AlertRow> Alerts { get; } = [];
    public ObservableCollection<SensorRow> Fans { get; } = [];

    [ObservableProperty] private string _status = "Los sensores se leen al abrir esta pestaña.";
    [ObservableProperty] private string _accessText = "";
    [ObservableProperty] private bool _limitedAccess;
    [ObservableProperty] private bool _needsPawnIo;
    [ObservableProperty] private bool _hasAlerts;
    [ObservableProperty] private bool _hasFans;
    [ObservableProperty] private bool _isRunning;

    private Task? _start;

    /// <summary>Arranca la lectura (abrir LibreHardwareMonitor tarda unos segundos; con PawnIO, algo más).
    /// Si ya se está arrancando, devuelve la misma tarea para poder esperarla.</summary>
    public Task StartAsync() => _start ??= StartCoreAsync();

    private async Task StartCoreAsync()
    {
        Status = "Detectando sensores…";
        try
        {
            _sensors = await Task.Run(HardwareSensors.Open);
            var access = _sensors.Access;
            AccessText = access.Explanation;
            LimitedAccess = !access.FullAccess;
            NeedsPawnIo = !access.PawnIoInstalled;
            IsRunning = true;
            await TickAsync();
            _timer.Start();
        }
        catch (Exception ex)
        {
            // LibreHardwareMonitor toca mucho hardware distinto: cualquier fallo se muestra, sin cerrar la app.
            Status = $"No se pudieron leer los sensores: {ex.Message}";
        }
    }

    /// <summary>Para las capturas: espera a tener unos segundos de datos.</summary>
    public async Task WarmUpAsync(int seconds)
    {
        await StartAsync();
        for (var i = 0; i < seconds && _sensors is not null; i++) await Task.Delay(1000);
    }

    private async Task TickAsync()
    {
        if (_sensors is null || _reading) return;
        _reading = true;
        try
        {
            var snap = await Task.Run(_sensors.Read);
            _history.Add(snap);
            Show(snap);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status = $"Error al leer los sensores: {ex.Message}";
        }
        finally
        {
            _reading = false;
        }
    }

    private void Show(SensorSnapshot snap)
    {
        var k = KeySensors.From(snap);
        Fill(CpuTemp, k.CpuTemp, TemperatureLevel(k.CpuTemp, ThermalAnalyzer.CpuCaution, ThermalAnalyzer.CpuBad),
            k.CpuTemp is null ? (!LimitedAccess ? "Sin sensor" : NeedsPawnIo ? "Necesita PawnIO y administrador" : "Necesita administrador") : k.CpuTemp.Name);
        Fill(CpuLoad, k.CpuLoad, LoadLevel(k.CpuLoad),
            k.CpuClock is { } clock ? $"{clock.Value:F0} MHz" : snap.Readings.FirstOrDefault(r => r.DeviceKind == DeviceKind.Cpu)?.Device ?? "");
        Fill(GpuTemp, k.GpuTemp, TemperatureLevel(k.GpuTemp, ThermalAnalyzer.GpuCaution, ThermalAnalyzer.GpuBad),
            k.GpuHotSpot is { } hs ? $"Punto caliente: {hs.Value:F0} °C" : k.GpuTemp?.Device ?? "Sin sensor");
        Fill(GpuLoad, k.GpuLoad, LoadLevel(k.GpuLoad), k.GpuLoad?.Device ?? "Sin sensor");

        // Primero lo que más se mira (temperaturas, ventiladores, voltajes); la carga de cada núcleo,
        // que son muchas filas, al final de toda la tabla.
        foreach (var r in snap.Readings.OrderBy(r => r.Name.StartsWith("CPU Core #", StringComparison.Ordinal) && r.Kind == SensorKind.Load)
                     .ThenBy(r => r.DeviceKind).ThenBy(r => r.Kind))
        {
            if (!_rows.TryGetValue(r.Id, out var row))
            {
                row = new SensorRow(r.Id, r.Device, r.Name, r.Kind);
                _rows[r.Id] = row;
                Rows.Add(row);
                if (r.Kind == SensorKind.Fan) Fans.Add(row);
            }
            row.Value = r.ValueText;
            if (_history.Range(r.Id) is { } range)
            {
                row.Min = SensorReading.Format(r.Kind, range.Min);
                row.Max = SensorReading.Format(r.Kind, range.Max);
            }
        }
        HasFans = Fans.Count > 0;

        Alerts.Clear();
        foreach (var a in ThermalAnalyzer.Analyze(snap, _history))
            Alerts.Add(new AlertRow(a.Title, a.Detail, Palette.Brush(Palette.ForLevel(a.Level))));
        HasAlerts = Alerts.Count > 0;
        Status = $"{snap.Readings.Count} sensores · actualizado a las {snap.Time:HH:mm:ss} · gráficas de los últimos 5 minutos";
    }

    private void Fill(ChartTile tile, SensorReading? r, HealthLevel level, string detail)
    {
        tile.IsAvailable = r is not null;
        tile.Detail = detail;
        if (r is null)
        {
            tile.ValueText = "—";
            tile.Values = [];
            tile.Brush = Palette.Brush(Palette.Unknown);
            return;
        }
        tile.ValueText = r.ValueText;
        tile.Values = _history.Series(r.Id).Select(p => (double)p.Value).ToArray();
        tile.Brush = Palette.Brush(level == HealthLevel.Good ? Palette.ForSeverity(Severity.Suggestion) : Palette.ForLevel(level));
    }

    private static HealthLevel TemperatureLevel(SensorReading? r, float caution, float bad) => r?.Value switch
    {
        null => HealthLevel.Unknown,
        var v when v >= bad => HealthLevel.Bad,
        var v when v >= caution => HealthLevel.Caution,
        _ => HealthLevel.Good,
    };

    private static HealthLevel LoadLevel(SensorReading? r) => r is null ? HealthLevel.Unknown : HealthLevel.Good;

    /// <summary>Última versión del instalador oficial (repositorio del autor de PawnIO en GitHub).</summary>
    public string PawnIoDownloadUrl => SensorAccess.PawnIoDownloadUrl;

    [RelayCommand]
    private static void OpenPawnIoSite() => OpenUrl("https://pawnio.eu/");

    [RelayCommand]
    private void OpenPawnIoDownload() => OpenUrl(PawnIoDownloadUrl);

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Sin navegador predeterminado: el enlace se ve en la descripción emergente.
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _sensors?.Dispose();
    }
}
