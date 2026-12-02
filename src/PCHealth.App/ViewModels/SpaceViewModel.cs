using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PCHealth.App.Theme;
using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;

namespace PCHealth.App.ViewModels;

public sealed record DriveOption(string Root, string Display);

public sealed record ExtensionRow(string Extension, string SizeText, double Percent, string CountText, Brush Brush);

public sealed partial class SpaceViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    public SpaceViewModel()
    {
        Drives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => new DriveOption(d.RootDirectory.FullName,
                $"{d.Name.TrimEnd('\\')}  {d.VolumeLabel}  ·  {ByteSize.Format((ulong)d.TotalFreeSpace)} libres"))
            .ToList();
        _selectedDrive = Drives.FirstOrDefault();
        _targetPath = _selectedDrive?.Root ?? @"C:\";
    }

    public IReadOnlyList<DriveOption> Drives { get; }
    public ObservableCollection<FolderItemViewModel> TreeRoots { get; } = [];
    public ObservableCollection<ExtensionRow> Extensions { get; } = [];

    [ObservableProperty] private DriveOption? _selectedDrive;
    [ObservableProperty] private string _targetPath;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(CancelCommand))]
    private bool _isScanning;

    [ObservableProperty] private string _progressText = "Elige una unidad o carpeta y pulsa Analizar.";
    [ObservableProperty] private string _summaryText = "";

    /// <summary>Carpeta que está mostrando el treemap (se puede hacer zoom dentro).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BreadcrumbText))]
    [NotifyCanExecuteChangedFor(nameof(ZoomOutCommand))]
    private FsNode? _treemapRoot;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoverText))]
    private FsNode? _hoveredNode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoverText))]
    private FsNode? _selectedNode;

    [ObservableProperty] private IReadOnlyDictionary<string, Color> _extensionColors = new Dictionary<string, Color>();

    public string BreadcrumbText => TreemapRoot?.FullPath ?? "";

    public string HoverText
    {
        get
        {
            var n = HoveredNode ?? SelectedNode;
            if (n is null) return "Pasa el ratón por el mapa. Doble clic: entrar en la carpeta · clic derecho: subir.";
            var kind = n.IsDirectory ? $"carpeta, {n.FileCount:N0} archivos" : n.Extension;
            return $"{n.FullPath}   ·   {ByteSize.Format((ulong)n.Size)}   ·   {kind}";
        }
    }

    partial void OnSelectedDriveChanged(DriveOption? value)
    {
        if (value is not null) TargetPath = value.Root;
    }

    [RelayCommand]
    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Carpeta a analizar", InitialDirectory = TargetPath };
        if (dialog.ShowDialog() == true) TargetPath = dialog.FolderName;
    }

    private bool CanScan() => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    public async Task ScanAsync()
    {
        if (!Directory.Exists(TargetPath))
        {
            ProgressText = $"No existe la carpeta: {TargetPath}";
            return;
        }

        IsScanning = true;
        _cts = new CancellationTokenSource();
        var scanner = new DiskScanner();

        // Refrescamos el progreso con un temporizador en vez de un evento por archivo.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => ProgressText =
            $"{scanner.FilesScanned:N0} archivos · {ByteSize.Format((ulong)scanner.BytesScanned)} · {scanner.CurrentPath}";
        timer.Start();

        try
        {
            var result = await scanner.ScanAsync(TargetPath, _cts.Token);
            ShowResult(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ProgressText = $"Error: {ex.Message}";
        }
        finally
        {
            timer.Stop();
            IsScanning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private bool CanCancel() => IsScanning;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    private bool CanZoomOut() => TreemapRoot?.Parent is not null;

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    public void ZoomOut()
    {
        if (TreemapRoot?.Parent is { } p) TreemapRoot = p;
    }

    public void ZoomInto(FsNode node)
    {
        if (node.IsDirectory && node.Children.Count > 0) TreemapRoot = node;
    }

    /// <summary>Al seleccionar en el árbol: el mapa muestra esa carpeta (o la de ese archivo).</summary>
    public void OnTreeSelection(FolderItemViewModel? item)
    {
        if (item?.Node is not { } node) return;
        SelectedNode = node;
        var folder = node.IsDirectory && node.Children.Count > 0 ? node : node.Parent;
        if (folder is not null) TreemapRoot = folder;
    }

    private void ShowResult(ScanResult r)
    {
        var root = r.Root;
        var stats = SpaceAnalysis.ByExtension(root);

        var colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Math.Min(Palette.Extensions.Length, stats.Count); i++)
            colors[stats[i].Extension] = Palette.Extensions[i];
        ExtensionColors = colors;

        Extensions.Clear();
        foreach (var s in stats.Take(40))
        {
            var pct = root.Size > 0 ? 100.0 * s.TotalBytes / root.Size : 0;
            var color = colors.TryGetValue(s.Extension, out var c) ? c : Palette.OtherExtension;
            Extensions.Add(new ExtensionRow(s.Extension, ByteSize.Format((ulong)s.TotalBytes), pct,
                $"{s.FileCount:N0}", Palette.Brush(color)));
        }

        TreeRoots.Clear();
        var rootItem = new FolderItemViewModel(root);
        TreeRoots.Add(rootItem);
        rootItem.IsExpanded = true;

        SelectedNode = null;
        TreemapRoot = root;

        var speed = r.Elapsed.TotalSeconds > 0 ? r.Files / r.Elapsed.TotalSeconds : 0;
        SummaryText = $"{ByteSize.Format((ulong)root.Size)} · {r.Files:N0} archivos · {r.Directories:N0} carpetas";
        ProgressText = (r.Cancelled ? "Detenido (datos parciales). " : "Completado. ") +
                       $"{r.Elapsed.TotalSeconds:F1} s ({speed:N0} archivos/s)" +
                       (r.InaccessibleDirectories > 0 ? $" · {r.InaccessibleDirectories:N0} carpetas sin permiso" : "");
    }
}
