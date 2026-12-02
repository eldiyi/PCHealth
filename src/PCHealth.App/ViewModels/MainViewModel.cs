using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Diagnostics;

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

    [ObservableProperty] private int _selectedTab;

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
            var ctx = await Task.Run(DiagnosticContext.Collect);
            Health.Load(ctx);

            // El análisis de apps con Chromium lo comparten la comprobación y su pestaña.
            var chromium = LoadChromiumAsync(ctx);
            var report = await DiagnosticRunner.CreateDefault().RunAsync(ctx);
            Diagnostics.Load(report);
            Overview.Load(ctx, report);
            await chromium;
        }
        finally
        {
            IsLoading = false;
        }
    }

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
