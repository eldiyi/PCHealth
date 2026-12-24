using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Theme;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Models;
using PCHealth.Core.Processes;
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

/// <summary>Una aplicación en «Qué consume ahora»; se actualiza en su sitio para no perder la fila ni el orden elegido.</summary>
public sealed partial class ProcessRow(string key) : ObservableObject
{
    public string Key { get; } = key;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string? _path;
    [ObservableProperty] private int _count;
    [ObservableProperty] private ulong _memoryBytes;
    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _memoryText = "";
    [ObservableProperty] private string _cpuText = "";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private double _memoryShare;

    public bool HasNote => Note is not null;
    partial void OnNoteChanged(string? value) => OnPropertyChanged(nameof(HasNote));

    /// <summary>Lo que sale al pasar el ratón: la explicación (si la hay) y la ruta del ejecutable.</summary>
    public string ToolTipText => string.Join("\n", new[] { Note, Path }.OfType<string>()) is { Length: > 0 } t ? t : Name;
    partial void OnPathChanged(string? value) => OnPropertyChanged(nameof(ToolTipText));
}

/// <summary>
/// Pestaña Sensores: lee una vez por segundo mientras la aplicación está abierta (desde que se
/// visita la pestaña por primera vez) y guarda los últimos 5 minutos para las gráficas.
/// </summary>
public sealed partial class SensorsViewModel : ObservableObject, IDisposable
{
    private readonly SensorHistory _history = new();
    private readonly DispatcherTimer _timer = new() { Interval = App.Light.SensorInterval };
    private readonly Dictionary<string, SensorRow> _rows = [];
    private HardwareSensors? _sensors;
    private bool _reading;

    /// <summary>Subpestaña «Red e Internet».</summary>
    public NetworkViewModel Network { get; } = new();
    public const int NetworkSubTab = 2;

    public SensorsViewModel()
    {
        _timer.Tick += async (_, _) => await TickAsync();
        _processTimer.Tick += async (_, _) => await ReadProcessesAsync();

        // Ordenado por memoria al principio; si se pulsa otra columna, el orden se mantiene mientras se actualiza.
        var view = (System.Windows.Data.ListCollectionView)System.Windows.Data.CollectionViewSource.GetDefaultView(Processes);
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(ProcessRow.MemoryBytes), System.ComponentModel.ListSortDirection.Descending));
        view.IsLiveSorting = true;
        foreach (var p in new[] { nameof(ProcessRow.MemoryBytes), nameof(ProcessRow.CpuPercent), nameof(ProcessRow.Count), nameof(ProcessRow.Name) })
            view.LiveSortingProperties.Add(p);
    }

    // ---------------------------------------------------------------- qué consume ahora (procesos)

    private readonly ProcessUsageReader _processReader = new();
    private readonly DispatcherTimer _processTimer = new() { Interval = App.Light.ProcessInterval };

    public bool LightMode => App.Light.Enabled;
    public string LightModeNote => $"Modo ligero: se actualiza cada {App.Light.ProcessInterval.TotalSeconds:0} s porque {App.Light.Reason}.";
    private readonly Dictionary<string, ProcessRow> _processRows = [];
    private bool _readingProcesses;

    public ObservableCollection<ProcessRow> Processes { get; } = [];

    /// <summary>0 = «Qué consume ahora», 1 = «Todos los sensores».</summary>
    [ObservableProperty] private int _subTab;
    [ObservableProperty] private string _memorySummary = "";
    [ObservableProperty] private string _processStatus = "Leyendo los procesos…";

    private async Task ReadProcessesAsync()
    {
        if (_readingProcesses) return;
        _readingProcesses = true;
        try
        {
            var (apps, memory) = await Task.Run(() => (_processReader.Read(), ProcessUsageReader.ReadMemory()));
            ShowProcesses(apps, memory);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            ProcessStatus = $"No se pudieron leer los procesos: {ex.Message}";
        }
        finally
        {
            _readingProcesses = false;
        }
    }

    private void ShowProcesses(IReadOnlyList<AppUsage> apps, MemoryStatus memory)
    {
        var seen = new HashSet<string>();
        foreach (var a in apps)
        {
            seen.Add(a.Key);
            if (!_processRows.TryGetValue(a.Key, out var row))
            {
                row = new ProcessRow(a.Key);
                _processRows[a.Key] = row;
                Processes.Add(row);
            }
            row.Name = a.Name;
            row.Note = a.Note;
            row.Path = a.Path;
            row.Count = a.Count;
            row.CountText = a.Count == 1 ? "" : $"{a.Count} procesos";
            row.MemoryBytes = a.MemoryBytes;
            row.MemoryText = PCHealth.Core.Formatting.ByteSize.Format(a.MemoryBytes);
            row.MemoryShare = memory.TotalBytes == 0 ? 0 : Math.Min(100, 100.0 * a.MemoryBytes / memory.TotalBytes);
            row.CpuPercent = a.CpuPercent;
            row.CpuText = a.CpuPercent >= 0.1 ? $"{a.CpuPercent:F1} %" : "0 %";
        }
        foreach (var gone in _processRows.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            Processes.Remove(_processRows[gone]);
            _processRows.Remove(gone);
        }

        MemorySummary = memory.TotalBytes == 0 ? "" :
            $"{PCHealth.Core.Formatting.ByteSize.Format(memory.UsedBytes)} de {PCHealth.Core.Formatting.ByteSize.Format(memory.TotalBytes)} en uso ({memory.UsedPercent:F0} %)";
        ProcessStatus = $"{apps.Count} aplicaciones · {apps.Sum(a => a.Count)} procesos · se actualiza cada 2 segundos";
    }

    [RelayCommand]
    private static void OpenTaskManager()
    {
        try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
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
    [ObservableProperty] private bool _showAccessNotice;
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
        _started = true;
        // Los procesos no dependen de los sensores: se leen aunque LibreHardwareMonitor falle.
        await ReadProcessesAsync();
        UpdateTimers();

        Status = "Detectando sensores…";
        try
        {
            _sensors = await Task.Run(HardwareSensors.Open);
            var access = _sensors.Access;
            AccessText = access.Explanation;
            _noticeKey = access.NoticeKey;
            LimitedAccess = !access.FullAccess;
            ShowAccessNotice = LimitedAccess && _noticeKey != PCHealth.Core.Actions.AppSettings.Load().HiddenSensorNotice;
            NeedsPawnIo = !access.PawnIoInstalled;
            IsRunning = true;
            await TickAsync();
            UpdateTimers();
        }
        catch (Exception ex)
        {
            // LibreHardwareMonitor toca mucho hardware distinto: cualquier fallo se muestra, sin cerrar la app.
            Status = $"No se pudieron leer los sensores: {ex.Message}";
        }
    }

    private bool _visible;
    private bool _started;

    /// <summary>
    /// Solo se lee mientras alguien mira: con la pestaña Sensores abierta y la ventana a la vista.
    /// En otra pestaña, minimizada o en la bandeja no gasta CPU; al volver, sigue donde estaba.
    /// </summary>
    public void SetVisible(bool visible)
    {
        _visible = visible;
        UpdateTimers();
    }

    partial void OnSubTabChanged(int value) => UpdateTimers();

    private void UpdateTimers()
    {
        if (_visible && IsRunning)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
                _ = TickAsync();
            }
        }
        else _timer.Stop();

        // La lista de procesos es lo más caro: solo con «Qué consume ahora» delante.
        if (_visible && _started && SubTab == 0)
        {
            if (!_processTimer.IsEnabled)
            {
                _processTimer.Start();
                _ = ReadProcessesAsync();
            }
        }
        else _processTimer.Stop();

        Network.SetActive(_visible && SubTab == NetworkSubTab);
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

    private string? _noticeKey;

    /// <summary>La «x» del aviso de acceso: no vuelve a salir mientras la situación sea la misma.
    /// La tarjeta de temperatura de la CPU sigue diciendo por qué no hay dato.</summary>
    [RelayCommand]
    private void HideAccessNotice()
    {
        ShowAccessNotice = false;
        try
        {
            var settings = PCHealth.Core.Actions.AppSettings.Load();
            (settings with { HiddenSensorNotice = _noticeKey }).Save();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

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
        _processTimer.Stop();
        _sensors?.Dispose();
    }
}
