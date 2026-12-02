using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.History;
using PCHealth.Core.Service;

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

    [ObservableProperty] private int _selectedTab;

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
