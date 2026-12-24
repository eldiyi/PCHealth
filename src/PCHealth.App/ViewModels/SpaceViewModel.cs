using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PCHealth.App.Theme;
using PCHealth.Core.Formatting;
using PCHealth.Core.Inventory;
using PCHealth.Core.Scanning;

namespace PCHealth.App.ViewModels;

/// <summary>Una opción del desplegable: una unidad o "todos los discos físicos".</summary>
public sealed record DriveOption(IReadOnlyList<string> Roots, string Display)
{
    public string PathText => string.Join("; ", Roots);
}

/// <summary>Un tramo de la ruta del mapa.</summary>
public sealed record BreadcrumbItem(FsNode Node, string Name, bool IsCurrent);

public sealed record ExtensionRow(string Extension, string SizeText, double Percent, string CountText, Brush Brush);

public sealed partial class SpaceViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    public SpaceViewModel()
    {
        InitTools();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
            Drives.Add(new DriveOption([d.RootDirectory.FullName],
                $"{d.Name.TrimEnd('\\')}  {d.VolumeLabel}  ·  {ByteSize.Format((ulong)d.TotalFreeSpace)} libres"));
        _selectedDrive = Drives.FirstOrDefault();
        _targetPath = _selectedDrive?.PathText ?? @"C:\";
        _ = AddAllDrivesOptionAsync();
    }

    /// <summary>
    /// Añade "Todos los discos físicos" usando solo las letras que Windows asocia a un disco
    /// físico, para no incluir unidades virtuales como Google Drive o discos montados en red.
    /// </summary>
    private async Task AddAllDrivesOptionAsync()
    {
        try
        {
            var volumes = await Task.Run(() => new InventoryCollector().CollectVolumes());
            var physical = volumes.Where(v => v.DiskNumber is not null).ToList();
            if (physical.Count < 2) return;

            var free = physical.Aggregate(0UL, (acc, v) => acc + v.FreeBytes);
            var letters = string.Join(" ", physical.Select(v => v.DriveLetter));
            Drives.Insert(0, new DriveOption(physical.Select(v => v.DriveLetter + "\\").ToList(),
                $"Todos los discos físicos ({letters})  ·  {ByteSize.Format(free)} libres"));
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException)
        {
            // Sin WMI simplemente no ofrecemos la opción.
        }
    }

    public ObservableCollection<DriveOption> Drives { get; } = [];
    public ObservableCollection<FolderItemViewModel> TreeRoots { get; } = [];
    public ObservableCollection<ExtensionRow> Extensions { get; } = [];

    [ObservableProperty] private DriveOption? _selectedDrive;
    [ObservableProperty] private string _targetPath;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(CancelCommand), nameof(FindDuplicatesCommand))]
    private bool _isScanning;

    [ObservableProperty] private string _progressText = "Elige una unidad o carpeta y pulsa Analizar.";
    [ObservableProperty] private string _summaryText = "";

    /// <summary>Carpeta que está mostrando el treemap (se puede hacer zoom dentro).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BreadcrumbText), nameof(Breadcrumbs))]
    [NotifyCanExecuteChangedFor(nameof(ZoomOutCommand))]
    private FsNode? _treemapRoot;

    /// <summary>Progreso del análisis en % (bytes leídos frente al espacio usado); -1 si no se puede saber.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScanPercent))]
    private double _scanPercent = -1;

    public bool HasScanPercent => ScanPercent >= 0;

    /// <summary>Las extensiones con color propio, para la leyenda encima del mapa.</summary>
    [ObservableProperty] private IReadOnlyList<ExtensionRow> _legend = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoverText))]
    private FsNode? _hoveredNode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoverText))]
    [NotifyCanExecuteChangedFor(nameof(ShowInExplorerCommand), nameof(OpenSelectedCommand), nameof(CopySelectedPathCommand), nameof(ZoomIntoSelectedCommand), nameof(RecycleSelectedCommand))]
    private FsNode? _selectedNode;

    [ObservableProperty] private IReadOnlyDictionary<string, Color> _extensionColors = new Dictionary<string, Color>();

    public string BreadcrumbText => TreemapRoot?.FullPath ?? "";

    /// <summary>Ruta del mapa troceada en carpetas, para la barra de navegación clicable.</summary>
    public IReadOnlyList<BreadcrumbItem> Breadcrumbs
    {
        get
        {
            var chain = new List<BreadcrumbItem>();
            for (var n = TreemapRoot; n is not null; n = n.Parent)
                chain.Add(new BreadcrumbItem(n, n.Name.TrimEnd('\\'), ReferenceEquals(n, TreemapRoot)));
            chain.Reverse();
            return chain;
        }
    }

    [RelayCommand]
    private void NavigateTo(FsNode? node)
    {
        if (node is not null) TreemapRoot = node;
    }

    public string HoverText
    {
        get
        {
            var n = HoveredNode ?? SelectedNode;
            if (n is null) return "Pasa el ratón por el mapa. Doble clic: entrar en la carpeta · clic derecho: más opciones · Retroceso: subir.";
            if (DescribeSpecial(n) is { } special) return special;
            var kind = n.IsDirectory ? $"carpeta, {n.FileCount:N0} archivos" : n.Extension;
            return $"{n.FullPath}   ·   {ByteSize.Format((ulong)n.Size)}   ·   {kind}";
        }
    }

    partial void OnSelectedDriveChanged(DriveOption? value)
    {
        if (value is not null) TargetPath = value.PathText;
    }

    [RelayCommand]
    private void Browse()
    {
        var initial = TargetPath.Split(';')[0].Trim();
        var dialog = new OpenFolderDialog { Title = "Carpeta a analizar", InitialDirectory = initial };
        if (dialog.ShowDialog() == true) TargetPath = dialog.FolderName;
    }

    private bool CanScan() => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    public async Task ScanAsync()
    {
        // Se admiten varias rutas separadas por ";" (así funciona "Todos los discos físicos").
        var paths = TargetPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (paths.Length == 0) return;
        if (paths.FirstOrDefault(p => !Directory.Exists(p)) is { } missing)
        {
            ProgressText = $"No existe la carpeta: {missing}";
            return;
        }

        IsScanning = true;
        _cts = new CancellationTokenSource();
        var scanner = new DiskScanner { PreferMft = PCHealth.Core.Smart.SmartReader.IsAdministrator() };

        // Refrescamos el progreso con un temporizador en vez de un evento por archivo.
        var expected = ExpectedBytes(paths);
        ScanPercent = expected > 0 ? 0 : -1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            var done = scanner.BytesScanned;
            if (expected > 0) ScanPercent = Math.Min(99, 100.0 * done / expected);
            ProgressText = (expected > 0 ? $"{ScanPercent:F0} % · " : "") +
                           $"{scanner.FilesScanned:N0} archivos · {ByteSize.Format((ulong)done)} · {scanner.CurrentPath}";
        };
        timer.Start();

        try
        {
            var result = await scanner.ScanAsync(paths, _cts.Token);
            ShowResult(result, scanner);
            CompareWithLast(result, string.Join(";", paths));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ProgressText = $"Error: {ex.Message}";
        }
        finally
        {
            timer.Stop();
            ScanPercent = -1;
            IsScanning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    /// <summary>
    /// Espacio usado de las unidades a analizar: la referencia para el porcentaje.
    /// Solo cuando se analiza una unidad entera; para una carpeta no se sabe de antemano.
    /// </summary>
    private static long ExpectedBytes(IEnumerable<string> paths)
    {
        long total = 0;
        foreach (var p in paths)
        {
            var full = Path.GetFullPath(p);
            if (!string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase)) return -1;
            try
            {
                var d = new DriveInfo(full);
                total += d.TotalSize - d.TotalFreeSpace;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                return -1;
            }
        }
        return total;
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

    private FolderItemViewModel? _revealTarget;

    /// <summary>
    /// Clic en el mapa: despliega el árbol hasta ese elemento y lo selecciona.
    /// Si está entre los que no se listan (más de 500 en una carpeta) se queda en su carpeta.
    /// </summary>
    public void RevealInTree(FsNode node)
    {
        var chain = new List<FsNode>();
        for (var n = node; n is not null; n = n.Parent) chain.Add(n);
        chain.Reverse();

        var item = TreeRoots.FirstOrDefault();
        if (item is null || !ReferenceEquals(item.Node, chain[0])) return;
        for (var i = 1; i < chain.Count; i++)
        {
            var next = item.FindChild(chain[i]);
            if (next is null) break;
            item = next;
        }

        // Esta selección viene del mapa: no debe cambiar la carpeta que muestra el mapa.
        if (item.IsSelected) return;
        _revealTarget = item;
        item.IsSelected = true;
    }

    private bool CanShowInExplorer() => SelectedNode is { IsVirtual: false };

    /// <summary>Abre el Explorador de Windows con el elemento seleccionado marcado.</summary>
    [RelayCommand(CanExecute = nameof(CanShowInExplorer))]
    private void ShowInExplorer()
    {
        if (SelectedNode is not { } n) return;
        Process.Start("explorer.exe", $"/select,\"{n.FullPath}\"");
    }

    private bool HasRealSelection() => SelectedNode is { IsVirtual: false };

    /// <summary>Abre el archivo con su programa o la carpeta en el Explorador.</summary>
    [RelayCommand(CanExecute = nameof(HasRealSelection))]
    private void OpenSelected()
    {
        if (SelectedNode is not { } n) return;
        try
        {
            Process.Start(new ProcessStartInfo(n.FullPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ProgressText = $"No se pudo abrir: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(HasRealSelection))]
    private void CopySelectedPath()
    {
        if (SelectedNode is not { } n) return;
        try
        {
            System.Windows.Clipboard.SetText(n.FullPath);
            ProgressText = $"Ruta copiada: {n.FullPath}";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ProgressText = "El portapapeles está ocupado; inténtalo de nuevo.";
        }
    }

    private bool CanZoomIntoSelected() => SelectedNode is { IsDirectory: true, Children.Count: > 0 } n && !ReferenceEquals(n, TreemapRoot);

    [RelayCommand(CanExecute = nameof(CanZoomIntoSelected))]
    private void ZoomIntoSelected()
    {
        if (SelectedNode is { } n) ZoomInto(n);
    }

    /// <summary>Al seleccionar en el árbol: el mapa muestra esa carpeta (o la de ese archivo).</summary>
    public void OnTreeSelection(FolderItemViewModel? item)
    {
        if (item is not null && ReferenceEquals(item, _revealTarget))
        {
            _revealTarget = null;
            return;
        }
        if (item?.Node is not { } node) return;
        SelectedNode = node;
        var folder = node.IsDirectory && node.Children.Count > 0 ? node : node.Parent;
        if (folder is not null) TreemapRoot = folder;
    }

    private void ShowResult(ScanResult r, DiskScanner scanner)
    {
        var root = r.Root;
        ExplainResult(r);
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
        Legend = Extensions.Where(e => colors.ContainsKey(e.Extension)).Take(10).ToList();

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
                       (scanner.UsedMft ? " · lectura directa de la MFT" : "") +
                       (r.InaccessibleDirectories > 0 ? $" · {r.InaccessibleDirectories:N0} carpetas sin permiso" : "");
        OnScanFinished(root);
    }
}
