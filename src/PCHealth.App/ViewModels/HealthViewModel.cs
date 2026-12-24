using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Formatting;
using PCHealth.Core.History;
using PCHealth.Core.Models;

namespace PCHealth.App.ViewModels;

/// <summary>Pestaña Salud: resumen del equipo y detalle de cada disco.</summary>
public sealed partial class HealthViewModel : ObservableObject
{
    public ObservableCollection<DiskCardViewModel> Disks { get; } = [];

    [ObservableProperty] private DiskCardViewModel? _selectedDisk;
    [ObservableProperty] private string _systemText = "";
    [ObservableProperty] private string _cpuText = "";
    [ObservableProperty] private string _memoryText = "";
    [ObservableProperty] private string _gpuText = "";
    [ObservableProperty] private bool _showAdminBanner;

    /// <summary>Muestra los datos ya recogidos (se llama en el hilo de la interfaz).</summary>
    public void Load(DiagnosticContext ctx)
    {
        var inv = ctx.Inventory;
        ShowAdminBanner = !ctx.HasElevatedData;
        SystemText = $"{inv.ComputerName}\n{inv.OperatingSystem}";
        CpuText = inv.Cpu is { } c ? $"{c.Name}\n{c.Cores} núcleos / {c.LogicalProcessors} hilos · {c.MaxClockMHz} MHz" : "—";
        MemoryText = inv.Memory is { } m ? FormatMemory(m) : "—";
        GpuText = string.Join("\n", inv.Gpus.Select(g =>
            g.AdapterRamBytes is { } vram ? $"{g.Name} · {ByteSize.Format(vram)}" : g.Name));

        var previous = SelectedDisk?.Number;
        Disks.Clear();
        foreach (var d in inv.Disks)
            Disks.Add(new DiskCardViewModel(d, ctx.SmartFor(d.DiskNumber),
                inv.Volumes.Where(v => v.DiskNumber == d.DiskNumber), ctx.Storage.PcieLinks.GetValueOrDefault(d.DiskNumber)));
        SelectedDisk = Disks.FirstOrDefault(d => d.Number == previous) ?? Disks.FirstOrDefault();
        if (_history is not null) foreach (var d in Disks) d.ApplyHistory(_history);
    }

    private HistoryResult? _history;

    /// <summary>Historial de los últimos 30 días (llega después del análisis).</summary>
    public void LoadHistory(HistoryResult history)
    {
        _history = history;
        foreach (var d in Disks) d.ApplyHistory(history);
    }

    private static string FormatMemory(MemoryInfo m)
    {
        var speeds = m.Modules.Where(x => x.SpeedMHz > 0).Select(x => x.SpeedMHz).Distinct().ToList();
        var speed = speeds.Count == 1 ? $" · {speeds[0]} MT/s" : "";
        var slots = m.SlotCount is { } s ? $" de {s} ranuras" : "";
        return $"{ByteSize.Format(m.TotalBytes)}{speed}\n{m.Modules.Count} módulos{slots} · {m.UsedPercent:F0} % en uso";
    }
}
