using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PCHealth.App.Theme;
using PCHealth.Core.Formatting;
using PCHealth.Core.History;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.App.ViewModels;

public sealed record InfoRow(string Label, string Value);

public sealed record VolumeRow(string Drive, string Name, double UsedPercent, string Detail, Brush BarBrush,
    IReadOnlyList<double>? History = null, string? Trend = null, Brush? TrendBrush = null)
{
    /// <summary>Con dos días o más ya se puede dibujar la evolución.</summary>
    public bool HasHistory => History is { Count: >= 2 };
    public bool HasTrend => Trend is not null;
}

public sealed record AttributeRow(string Id, string Name, byte Current, byte Worst, byte Threshold, string RawDecimal, string RawHex,
    Brush RowBrush, string? Help, bool IsImportant)
{
    public string Tooltip => Help ?? "Atributo propio del fabricante; no tiene una interpretación estándar.";
}

/// <summary>Todo lo que la pestaña Salud muestra de un disco físico, ya formateado.</summary>
public sealed partial class DiskCardViewModel : ObservableObject
{
    public DiskCardViewModel(PhysicalDiskInfo disk, SmartReport? smart, IEnumerable<VolumeInfo> volumes)
    {
        Number = disk.DiskNumber;
        Model = disk.Model;
        Kind = $"{disk.BusType} · {disk.MediaType} · {ByteSize.Format(disk.SizeBytes)}";

        var vols = volumes.ToList();
        Letters = vols.Count > 0 ? string.Join(" ", vols.Select(v => v.DriveLetter)) : "—";
        Volumes = vols.Select(v => new VolumeRow(
            v.DriveLetter,
            string.IsNullOrEmpty(v.Label) ? v.DriveLetter : $"{v.DriveLetter} {v.Label}",
            v.UsedPercent,
            $"{ByteSize.Format(v.FreeBytes)} libres de {ByteSize.Format(v.TotalBytes)}",
            Palette.Brush(Palette.ForUsage(v.UsedPercent)))).ToList();

        if (smart is { IsAvailable: true })
        {
            var h = smart.Health;
            HealthLabel = h.Level switch
            {
                HealthLevel.Good => "Bueno",
                HealthLevel.Caution => "Precaución",
                HealthLevel.Bad => "Malo",
                _ => "Desconocido",
            };
            HealthPercent = h.HealthPercent is { } p ? $"{p} % de vida" : "";
            LifePercent = h.HealthPercent ?? (h.Level == HealthLevel.Good ? 100 : -1);
            HealthBrush = Palette.Brush(Palette.ForLevel(h.Level));
            Reasons = h.Reasons;
        }
        else
        {
            // Sin SMART nos quedamos con lo que dice Windows.
            (HealthLabel, var level) = disk.Health switch
            {
                WindowsHealthStatus.Healthy => ("Correcto*", HealthLevel.Good),
                WindowsHealthStatus.Warning => ("Advertencia*", HealthLevel.Caution),
                WindowsHealthStatus.Unhealthy => ("Mal estado*", HealthLevel.Bad),
                _ => ("Desconocido", HealthLevel.Unknown),
            };
            HealthPercent = "";
            LifePercent = -1;
            HealthBrush = Palette.Brush(Palette.ForLevel(level));
            Reasons = [];
            SmartError = $"* Estado según Windows. SMART no disponible: {smart?.Error ?? "sin datos"}";
        }

        var temp = smart?.TemperatureCelsius;
        Temperature = temp is { } t ? $"{t} °C" : "— °C";
        TemperatureBrush = Palette.Brush(Palette.ForTemperature(temp, TemperatureThresholds.For(disk.MediaType, disk.BusType)));

        var details = new List<InfoRow>
        {
            new("Interfaz", $"{disk.BusType} ({disk.MediaType})"),
            new("Capacidad", ByteSize.Format(disk.SizeBytes)),
            new("Firmware", disk.FirmwareVersion),
            new("Nº de serie", disk.SerialNumber.TrimEnd('.')),
            new("Unidades", Letters),
        };
        if (smart?.PowerOnHours is { } hours)
            details.Add(new("Horas encendido", $"{hours:N0} h ({hours / 24.0 / 365:F1} años)"));
        if (smart?.PowerCycles is { } cycles)
            details.Add(new("Encendidos", cycles.ToString("N0")));
        Details = details;

        if (smart?.Nvme is { } n)
        {
            NvmeRows =
            [
                new("Aviso crítico", n.CriticalWarning == 0 ? "Ninguno" : $"0x{n.CriticalWarning:X2}"),
                new("Temperatura", $"{n.TemperatureCelsius} °C"),
                new("Vida usada", $"{n.PercentageUsed} %"),
                new("Reserva disponible", $"{n.AvailableSparePercent} % (umbral {n.AvailableSpareThresholdPercent} %)"),
                new("Datos leídos", ByteSize.Format(n.BytesRead)),
                new("Datos escritos", ByteSize.Format(n.BytesWritten)),
                new("Horas encendido", n.PowerOnHours.ToString("N0")),
                new("Ciclos de encendido", n.PowerCycles.ToString("N0")),
                new("Apagados inseguros", n.UnsafeShutdowns.ToString("N0")),
                new("Errores de integridad del medio", n.MediaErrors.ToString("N0")),
                new("Entradas en el log de errores", n.ErrorLogEntries.ToString("N0")),
                new("Minutos a temperatura de aviso", n.WarningTempMinutes.ToString("N0")),
                new("Minutos a temperatura crítica", n.CriticalTempMinutes.ToString("N0")),
            ];
        }

        var warnBrush = Palette.Brush(Palette.Caution, 0x40);
        var badBrush = Palette.Brush(Palette.Bad, 0x40);
        Attributes = (smart?.AtaAttributes ?? []).Select(a =>
        {
            var counter = a.Id is 0x05 or 0xC5 or 0xC6 && (a.Raw & 0xFFFF_FFFF) > 0;
            var brush = a.IsFailing ? badBrush : counter ? warnBrush : Brushes.Transparent;
            return new AttributeRow($"{a.Id:X2}", a.Name, a.Current, a.Worst, a.Threshold, a.Raw.ToString("N0"), $"0x{a.Raw:X12}",
                brush, AtaAttributeHelp.Explain(a.Id), AtaAttributeHelp.IsImportant(a.Id) || a.IsFailing || counter);
        }).ToList();
    }

    public int Number { get; }
    public string Model { get; }
    public string Kind { get; }
    public string Letters { get; }

    public string HealthLabel { get; }
    public string HealthPercent { get; }
    public Brush HealthBrush { get; }
    public string Temperature { get; }
    public Brush TemperatureBrush { get; }

    public IReadOnlyList<string> Reasons { get; }
    public bool HasReasons => Reasons.Count > 0;
    public string? SmartError { get; }
    public bool HasSmartError => SmartError is not null;

    public IReadOnlyList<InfoRow> Details { get; }
    [ObservableProperty] private IReadOnlyList<VolumeRow> _volumes;

    /// <summary>Añade a cada volumen su evolución de los últimos 30 días y el aviso de llenado, si lo hay.</summary>
    public void ApplyHistory(HistoryResult history)
    {
        Volumes = Volumes.Select(v =>
        {
            var alert = history.Alerts.FirstOrDefault(a => a.Subject is { } s && s.Equals(v.Drive, StringComparison.OrdinalIgnoreCase));
            return v with
            {
                History = TrendAnalyzer.VolumeUsedSeries(history.History, history.Today, v.Drive),
                Trend = alert?.Title,
                TrendBrush = alert is null ? null : Palette.Brush(Palette.ForLevel(alert.Level)),
            };
        }).ToList();
    }

    public IReadOnlyList<InfoRow> NvmeRows { get; } = [];
    public bool HasNvme => NvmeRows.Count > 0;

    public IReadOnlyList<AttributeRow> Attributes { get; }
    public bool HasAttributes => Attributes.Count > 0;

    /// <summary>Vida restante para el anillo (0–100) o -1 si no se sabe.</summary>
    public int LifePercent { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleAttributes))]
    private bool _onlyImportant;

    [ObservableProperty] private bool _rawInHex;

    public IReadOnlyList<AttributeRow> VisibleAttributes =>
        OnlyImportant ? Attributes.Where(a => a.IsImportant).ToList() : Attributes;
    public bool NoSmartData => !HasAttributes && !HasNvme;
}
