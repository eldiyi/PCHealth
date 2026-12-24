using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.History;
using PCHealth.Core.Actions;
using PCHealth.Core.Service;
using PCHealth.Core.Updates;

namespace PCHealth.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>Índices de las pestañas, en el orden del XAML.</summary>
    public const int OverviewTab = 0, DiagnosticsTab = 1, HealthTab = 2, SensorsTab = 3, ChromiumTab = 4, SpaceTab = 5, UpdatesTab = 6, SettingsTab = 7;

    public OverviewViewModel Overview { get; } = new();
    public DiagnosticsViewModel Diagnostics { get; } = new();
    public HealthViewModel Health { get; } = new();
    public SensorsViewModel Sensors { get; } = new();
    public ChromiumAppsViewModel Chromium { get; } = new();
    public SpaceViewModel Space { get; } = new();
    public UpdatesViewModel Updates { get; } = new();
    public SettingsViewModel Settings { get; } = new();
    public ActionsService Actions => ActionsService.Instance;

    public MainViewModel()
    {
        Actions.CleanupDone += async (_, _) =>
        {
            if (RefreshCommand.CanExecute(null)) await RefreshAsync();
        };
        Actions.NavigateRequested += (_, tab) => SelectedTab = TabIndex(tab);
        Actions.DismissedChanged += (_, _) => ShowReport();
    }

    private DiagnosticContext? _ctx;
    private DiagnosticReport? _fullReport;

    /// <summary>Enseña el último informe sin los avisos dados por solucionados. Devuelve el informe filtrado.</summary>
    private DiagnosticReport? ShowReport()
    {
        if (_ctx is null || _fullReport is null) return null;
        var report = _fullReport.WithoutDismissed(AppSettings.Load().DismissedFindings, out var hidden);
        Diagnostics.Load(report, hidden);
        Overview.Load(_ctx, report);
        return report;
    }

    /// <summary>Olvida los «Ya lo he solucionado» cuyo aviso ya no sale (el suceso ha salido del periodo que se mira).</summary>
    private static void PruneDismissed(DiagnosticReport full)
    {
        var settings = AppSettings.Load();
        var current = full.Findings.SelectMany(DiagnosticReport.DismissKeys).ToHashSet();
        var kept = settings.DismissedFindings.Where(current.Contains).ToList();
        if (kept.Count == settings.DismissedFindings.Count) return;
        try { (settings with { DismissedFindings = kept }).Save(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Nombre de pestaña (como en --pestana) → índice.</summary>
    public static int TabIndex(string? tab) => tab?.ToLowerInvariant() switch
    {
        "diagnostico" => DiagnosticsTab,
        "salud" => HealthTab,
        "sensores" => SensorsTab,
        "navegadores" => ChromiumTab,
        "espacio" => SpaceTab,
        "actualizaciones" => UpdatesTab,
        "ajustes" => SettingsTab,
        _ => OverviewTab,
    };

    [ObservableProperty] private int _selectedTab;

    /// <summary>La ventana se ve (no está minimizada ni escondida en la bandeja).</summary>
    [ObservableProperty] private bool _windowVisible = true;

    partial void OnWindowVisibleChanged(bool value) => Sensors.SetVisible(value && SelectedTab == SensorsTab);

    /// <summary>Desde la tarjeta Memoria del Resumen: qué aplicaciones la están gastando.</summary>
    [RelayCommand]
    private void ShowMemoryUsage()
    {
        Sensors.SubTab = 0;
        SelectedTab = SensorsTab;
    }

    /// <summary>Versión nueva publicada en GitHub, si la hay (se mira una vez al abrir).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateText))]
    private UpdateInfo? _update;

    public bool HasUpdate => Update is not null;
    public string UpdateText => Update is { } u ? $"Nueva versión {u.Version.ToString(3)}" : "";
    public string VersionText => $"PCHealth {UpdateChecker.CurrentText}";

    /// <summary>Sin repositorio configurado al compilar, o desactivado en ajustes.json, no se conecta a nada.</summary>
    public async Task CheckForUpdatesAsync()
    {
        if (UpdateChecker.Repository is null || !AppSettings.Load().CheckForUpdates) return;
        try
        {
            Update = await UpdateChecker.CheckAsync();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                       or InvalidOperationException or KeyNotFoundException)
        {
            // Sin conexión o respuesta rara: ya se mirará la próxima vez.
        }
    }

    [RelayCommand]
    private void OpenUpdate()
    {
        if (Update is { } u) Process.Start(new ProcessStartInfo(u.PageUrl) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Si hay icono en la bandeja para avisar. Sin él (o con los avisos apagados en Ajustes), los avisos nuevos no se dan por notificados.</summary>
    public bool NotificationsEnabled { get; set; }

    /// <summary>Cuándo terminó la última revisión del equipo (para las revisiones desde la bandeja).</summary>
    public DateTime? LastRefresh { get; private set; }

    /// <summary>Atajos Ctrl+1 … Ctrl+7: salta a la pestaña con ese número (empezando en 1).</summary>
    [RelayCommand]
    private void SelectTab(string? number)
    {
        if (int.TryParse(number, out var n) && n >= 1 && n <= SettingsTab) SelectedTab = n - 1;
    }

    [RelayCommand]
    private void OpenSettings()
    {
        Settings.Refresh();
        SelectedTab = SettingsTab;
    }

    /// <summary>Tras guardar el historial; la ventana lo usa para las notificaciones.</summary>
    public event EventHandler<HistoryResult>? HistoryUpdated;

    /// <summary>Los sensores empiezan a leerse la primera vez que se abre su pestaña.</summary>
    partial void OnSelectedTabChanged(int value)
    {
        Sensors.SetVisible(WindowVisible && value == SensorsTab);
        if (value == SensorsTab) _ = Sensors.StartAsync();
        if (value == SettingsTab) Settings.Refresh();
        // Buscar no instala nada: la primera vez que se abre la pestaña se pregunta a winget sin esperar a que se pulse.
        if (value == UpdatesTab && !Updates.HasChecked && Updates.CheckCommand.CanExecute(null)) Updates.CheckCommand.Execute(null);
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isLoading;

    private bool CanRefresh() => !IsLoading;
    private bool _firstLoad = true;

    /// <summary>
    /// Recoge los datos del equipo una sola vez y alimenta con ellos la pestaña Salud
    /// y el diagnóstico.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            // WMI y SMART pueden tardar un poco: fuera del hilo de la interfaz.
            Chromium.BeginLoading();
            // Al abrir, la lista de apps con Chromium de las últimas 24 h vale si sus carpetas no han cambiado;
            // «Volver a analizar» siempre busca de nuevo.
            var reuse = _firstLoad ? TimeSpan.FromHours(24) : (TimeSpan?)null;
            _firstLoad = false;
            var ctx = await Task.Run(() => DiagnosticContext.Collect(reuseChromiumInstalls: reuse));
            Overview.ServiceStatus = ServiceText(ctx, await Task.Run(ServiceInstallation.Query));
            Health.Load(ctx);
            Health.LoadMemoryTest(await Task.Run(() => PCHealth.Core.SystemHealth.MemoryDiagnostics.ReadLast()));

            // El análisis de apps con Chromium lo comparten la comprobación y su pestaña.
            var chromium = LoadChromiumAsync(ctx);
            _fullReport = await DiagnosticRunner.CreateDefault().RunAsync(ctx);
            _ctx = ctx;
            PruneDismissed(_fullReport);
            var report = ShowReport()!;

            // Medición del día en el historial (SQLite) y tendencias de los últimos 30 días.
            var history = await Task.Run(() => HistoryService.RecordAndAnalyze(ctx, report,
                markNotified: NotificationsEnabled && AppSettings.Load().TrayNotifications));
            Overview.LoadHistory(history);
            Health.LoadHistory(history);
            HistoryUpdated?.Invoke(this, history);
            await chromium;
        }
        finally
        {
            LastRefresh = DateTime.Now;
            IsLoading = false;
        }
    }

    /// <summary>Una línea sobre el servicio en segundo plano para la tarjeta del historial.</summary>
    internal static string ServiceText(DiagnosticContext ctx, ServiceState state) => state switch
    {
        _ when ctx.ServiceConnected =>
            "Servicio en segundo plano en marcha: guarda una medición al día aunque no abras PCHealth y lee SMART y arranques sin pedir administrador.",
        ServiceState.Running => "Servicio en segundo plano en marcha, pero no ha respondido" + (ServiceClient.Default.LastError is { } e ? $" ({e})." : "."),
        ServiceState.NotInstalled =>
            "Con el servicio en segundo plano, PCHealth mediría a diario aunque no lo abras y leería todo sin pedir administrador. " +
            "Puedes instalarlo en Ajustes.",
        _ => $"Servicio en segundo plano {ServiceInstallation.Describe(state)}.",
    };

    [RelayCommand]
    private void GoToDiagnostics() => SelectedTab = DiagnosticsTab;

    [RelayCommand]
    private void ExplainScore()
    {
        Diagnostics.ShowScoreInfo = true;
        SelectedTab = DiagnosticsTab;
    }

    private async Task LoadChromiumAsync(DiagnosticContext ctx)
    {
        try
        {
            Chromium.Load(await ctx.GetChromiumScanAsync());
        }
        catch (Exception ex)
        {
            Chromium.ShowError(ex.Message);
        }
    }

    /// <summary>Vuelve a abrir la aplicación con permisos de administrador (aparece el aviso UAC).</summary>
    [RelayCommand]
    private static void RestartAsAdmin()
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            psi.ArgumentList.Add(App.RestartArgument); // espera a que se cierre esta para no chocar con «solo una a la vez»
            Process.Start(psi)?.Dispose();
            if (Application.Current.MainWindow is MainWindow window) window.AllowExit(); // aunque esté puesto seguir en la bandeja
            Application.Current.Shutdown();
        }
        catch (Win32Exception)
        {
            // El usuario ha cancelado el aviso UAC: seguimos como estábamos.
        }
    }
}
