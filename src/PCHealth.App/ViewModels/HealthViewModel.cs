using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Theme;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Formatting;
using PCHealth.Core.Inventory;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.App.ViewModels;

/// <summary>Un aviso de configuración ya preparado para mostrarse.</summary>
public sealed record FindingRow(string SeverityText, Brush Brush, string Title, string WhyItMatters, string? HowToFix, string? Subject)
{
    public bool HasHowToFix => !string.IsNullOrEmpty(HowToFix);
    public bool HasSubject => !string.IsNullOrEmpty(Subject);

    public static FindingRow From(Finding f) => new(
        f.Severity switch
        {
            Severity.Critical => "CRÍTICO",
            Severity.Warning => "AVISO",
            Severity.Suggestion => "SUGERENCIA",
            _ => "INFORMACIÓN",
        },
        Palette.Brush(Palette.ForSeverity(f.Severity)),
        f.Title, f.WhyItMatters, f.HowToFix, f.Subject);
}

public sealed partial class HealthViewModel : ObservableObject
{
    public ObservableCollection<DiskCardViewModel> Disks { get; } = [];
    public ObservableCollection<FindingRow> Findings { get; } = [];

    [ObservableProperty] private bool _hasFindings;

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
            var (inv, smart, findings) = await Task.Run(() =>
            {
                var i = new InventoryCollector().Collect();
                var storage = new StorageCollector().Collect(i.Volumes);
                return (i, SmartReader.ReadAll(i.Disks).ToDictionary(r => r.DiskNumber), HardwareChecks.Evaluate(i, storage));
            });

            SystemText = $"{inv.ComputerName}\n{inv.OperatingSystem}";
            CpuText = inv.Cpu is { } c ? $"{c.Name}\n{c.Cores} núcleos / {c.LogicalProcessors} hilos · {c.MaxClockMHz} MHz" : "—";
            MemoryText = inv.Memory is { } m ? FormatMemory(m) : "—";
            GpuText = string.Join("\n", inv.Gpus.Select(g =>
                g.AdapterRamBytes is { } vram ? $"{g.Name} · {ByteSize.Format(vram)}" : g.Name));

            Findings.Clear();
            foreach (var f in findings) Findings.Add(FindingRow.From(f));
            HasFindings = Findings.Count > 0;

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

    private static string FormatMemory(MemoryInfo m)
    {
        var speeds = m.Modules.Where(x => x.SpeedMHz > 0).Select(x => x.SpeedMHz).Distinct().ToList();
        var speed = speeds.Count == 1 ? $" · {speeds[0]} MT/s" : "";
        var slots = m.SlotCount is { } s ? $" de {s} ranuras" : "";
        return $"{ByteSize.Format(m.TotalBytes)}{speed}\n{m.Modules.Count} módulos{slots} · {m.UsedPercent:F0} % en uso";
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
