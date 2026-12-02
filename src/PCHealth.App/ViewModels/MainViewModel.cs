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
    public const int DiagnosticsTab = 0, HealthTab = 1, SpaceTab = 2;

    public DiagnosticsViewModel Diagnostics { get; } = new();
    public HealthViewModel Health { get; } = new();
    public SpaceViewModel Space { get; } = new();

    [ObservableProperty] private int _selectedTab;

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
            var ctx = await Task.Run(DiagnosticContext.Collect);
            Health.Load(ctx);
            var report = await DiagnosticRunner.CreateDefault().RunAsync(ctx);
            Diagnostics.Load(report);
        }
        finally
        {
            IsLoading = false;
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
