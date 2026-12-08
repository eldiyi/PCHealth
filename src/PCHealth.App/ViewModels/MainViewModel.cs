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
    public const int OverviewTab = 0, DiagnosticsTab = 1, HealthTab = 2, SensorsTab = 3, ChromiumTab = 4, SpaceTab = 5;

    public OverviewViewModel Overview { get; } = new();
    public DiagnosticsViewModel Diagnostics { get; } = new();
    public HealthViewModel Health { get; } = new();
    public SensorsViewModel Sensors { get; } = new();
    public ChromiumAppsViewModel Chromium { get; } = new();
    public SpaceViewModel Space { get; } = new();
    public ActionsService Actions => ActionsService.Instance;

    public MainViewModel()
    {
        Actions.CleanupDone += async (_, _) =>
        {
            if (RefreshCommand.CanExecute(null)) await RefreshAsync();
        };
        Actions.NavigateRequested += (_, tab) => SelectedTab = TabIndex(tab);
    }

    /// <summary>Nombre de pestaña (como en --pestana) → índice.</summary>
    public static int TabIndex(string? tab) => tab?.ToLowerInvariant() switch
    {
        "diagnostico" => DiagnosticsTab,
        "salud" => HealthTab,
        "sensores" => SensorsTab,
        "navegadores" => ChromiumTab,
        "espacio" => SpaceTab,
        _ => OverviewTab,
    };

    [ObservableProperty] private int _selectedTab;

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

    /// <summary>Si hay icono en la bandeja para avisar. Sin él, los avisos nuevos no se dan por notificados.</summary>
    public bool NotificationsEnabled { get; set; }

    /// <summary>Tras guardar el historial; la ventana lo usa para las notificaciones.</summary>
    public event EventHandler<HistoryResult>? HistoryUpdated;

    /// <summary>Los sensores empiezan a leerse la primera vez que se abre su pestaña.</summary>
    partial void OnSelectedTabChanged(int value)
    {
        if (value == SensorsTab) _ = Sensors.StartAsync();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isLoading;

    private bool CanRefresh() => !IsLoading;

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
            var ctx = await Task.Run(() => DiagnosticContext.Collect());
            Overview.ServiceStatus = ServiceText(ctx, await Task.Run(ServiceInstallation.Query));
            Health.Load(ctx);

            // El análisis de apps con Chromium lo comparten la comprobación y su pestaña.
            var chromium = LoadChromiumAsync(ctx);
            var report = await DiagnosticRunner.CreateDefault().RunAsync(ctx);
            Diagnostics.Load(report);
            Overview.Load(ctx, report);

            // Medición del día en el historial (SQLite) y tendencias de los últimos 30 días.
            var history = await Task.Run(() => HistoryService.RecordAndAnalyze(ctx, report, markNotified: NotificationsEnabled));
            Overview.LoadHistory(history);
            Health.LoadHistory(history);
            HistoryUpdated?.Invoke(this, history);
            await chromium;
        }
        finally
        {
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
            "Para instalarlo: «pchealth servicio instalar» en una consola de administrador.",
        _ => $"Servicio en segundo plano {ServiceInstallation.Describe(state)}.",
    };

    [RelayCommand]
    private void GoToDiagnostics() => SelectedTab = DiagnosticsTab;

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
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (Win32Exception)
        {
            // El usuario ha cancelado el aviso UAC: seguimos como estábamos.
        }
    }
}
