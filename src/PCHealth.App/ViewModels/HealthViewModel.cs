using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Formatting;
using PCHealth.Core.Inventory;
using PCHealth.Core.Smart;

namespace PCHealth.App.ViewModels;

public sealed partial class HealthViewModel : ObservableObject
{
    public ObservableCollection<DiskCardViewModel> Disks { get; } = [];

    [ObservableProperty] private DiskCardViewModel? _selectedDisk;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _systemText = "";
    [ObservableProperty] private string _cpuText = "";
    [ObservableProperty] private string _memoryText = "";
    [ObservableProperty] private string _gpuText = "";

    public bool IsAdmin { get; } = SmartReader.IsAdministrator();
    public bool ShowAdminBanner => !IsAdmin;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            // WMI y SMART pueden tardar un poco: fuera del hilo de la interfaz.
            var (inv, smart) = await Task.Run(() =>
            {
                var i = new InventoryCollector().Collect();
                return (i, SmartReader.ReadAll(i.Disks).ToDictionary(r => r.DiskNumber));
            });

            SystemText = $"{inv.ComputerName}\n{inv.OperatingSystem}";
            CpuText = inv.Cpu is { } c ? $"{c.Name}\n{c.Cores} núcleos / {c.LogicalProcessors} hilos · {c.MaxClockMHz} MHz" : "—";
            MemoryText = inv.Memory is { } m
                ? $"{ByteSize.Format(m.TotalBytes)} ({m.Modules.Count} módulos)\n{m.UsedPercent:F0} % en uso"
                : "—";
            GpuText = string.Join("\n", inv.Gpus.Select(g => g.Name));

            var previous = SelectedDisk?.Number;
            Disks.Clear();
            foreach (var d in inv.Disks)
                Disks.Add(new DiskCardViewModel(d, smart.GetValueOrDefault(d.DiskNumber),
                    inv.Volumes.Where(v => v.DiskNumber == d.DiskNumber)));
            SelectedDisk = Disks.FirstOrDefault(d => d.Number == previous) ?? Disks.FirstOrDefault();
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
