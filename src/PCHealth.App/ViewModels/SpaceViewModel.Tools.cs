using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Actions;
using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;

namespace PCHealth.App.ViewModels;

/// <summary>Un archivo en una lista plana (filtro por tamaño y antigüedad, duplicados).</summary>
public sealed record FileRow(FsNode Node, string Name, string SizeText, string ModifiedText, string Folder)
{
    public static FileRow From(FsNode n) => new(n, n.Name, ByteSize.Format((ulong)n.Size),
        n.LastWriteUtc == DateTime.MinValue ? "" : n.LastWriteUtc.ToLocalTime().ToString("d MMM yyyy"),
        n.Parent?.FullPath ?? "");

    /// <summary>Ruta recortada por el medio: el principio y el final son lo que distingue una copia de otra.</summary>
    public string ShortPath => Compact(Node.FullPath, 64);

    internal static string Compact(string path, int max)
    {
        if (path.Length <= max) return path;
        var head = max / 3;
        return path[..head] + "…" + path[^(max - head - 1)..];
    }
}

public sealed record DuplicateGroupRow(string Header, string Detail, IReadOnlyList<FileRow> Files);

/// <summary>Una ubicación de basura conocida (o una carpeta node_modules) con lo que ocupa.</summary>
/// <param name="Folders">Lo que vaciaría (o borraría) el modo de acciones; vacío si no se limpia desde aquí.</param>
/// <param name="Node">La carpeta node_modules en el árbol analizado, para quitarla al borrarla.</param>
public sealed record JunkRow(string Name, string Category, string SizeText, string SafetyText, Brush SafetyBrush,
    string Description, string HowTo, string Path, string Detail,
    IReadOnlyList<string> Folders, bool DeleteWholeFolder = false, FsNode? Node = null)
{
    public bool CanClean => Folders.Count > 0;
    public string CleanText => DeleteWholeFolder ? "Borrar…" : "Vaciar…";
}

public sealed record FilterOption<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

public sealed partial class SpaceViewModel
{
    private FsNode? _scanRoot;

    // ================================================================= archivos grandes y antiguos

    public IReadOnlyList<FilterOption<long>> SizeFilters { get; } =
    [
        new("10 MB o más", 10L << 20), new("100 MB o más", 100L << 20), new("1 GB o más", 1L << 30), new("Cualquier tamaño", 0),
    ];

    public IReadOnlyList<FilterOption<int>> AgeFilters { get; } =
    [
        new("Cualquier fecha", 0), new("Sin tocar desde hace 6 meses", 6), new("Desde hace 1 año", 12),
        new("Desde hace 2 años", 24), new("Desde hace 5 años", 60),
    ];

    [ObservableProperty] private FilterOption<long> _selectedSizeFilter = null!;
    [ObservableProperty] private FilterOption<int> _selectedAgeFilter = null!;
    [ObservableProperty] private string _filesSummary = "Analiza una unidad o carpeta para ver sus archivos más grandes.";

    public ObservableCollection<FileRow> FilteredFiles { get; } = [];

    private const int MaxFileRows = 500;

    partial void OnSelectedSizeFilterChanged(FilterOption<long> value) => RefreshFiles();
    partial void OnSelectedAgeFilterChanged(FilterOption<int> value) => RefreshFiles();

    private void InitTools()
    {
        // Por las propiedades generadas: antes de analizar nada, RefreshFiles solo vacía una lista vacía.
        SelectedSizeFilter = SizeFilters[1];
        SelectedAgeFilter = AgeFilters[0];
    }

    private void RefreshFiles()
    {
        FilteredFiles.Clear();
        if (_scanRoot is null) return;
        DateTime? since = SelectedAgeFilter.Value > 0 ? DateTime.UtcNow.AddMonths(-SelectedAgeFilter.Value) : null;
        var files = SpaceAnalysis.LargestFiles(_scanRoot, MaxFileRows, SelectedSizeFilter.Value, since);
        foreach (var f in files) FilteredFiles.Add(FileRow.From(f));
        var total = files.Sum(f => f.Size);
        FilesSummary = files.Count == 0
            ? "Ningún archivo cumple el filtro."
            : $"{files.Count:N0} archivos{(files.Count == MaxFileRows ? " (los 500 más grandes)" : "")} · {ByteSize.Format((ulong)total)}";
    }

    /// <summary>Desde una lista: muestra el archivo en el árbol y en el mapa.</summary>
    [RelayCommand]
    private void SelectFile(FileRow? row)
    {
        if (row is null) return;
        if (row.Node.Parent is { } folder) TreemapRoot = folder;
        SelectedNode = row.Node;
        RevealInTree(row.Node);
    }

    [RelayCommand]
    private static void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
        else if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    // ================================================================= duplicados

    private CancellationTokenSource? _dupCts;

    public ObservableCollection<DuplicateGroupRow> Duplicates { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FindDuplicatesCommand), nameof(CancelDuplicatesCommand))]
    private bool _isFindingDuplicates;

    [ObservableProperty] private string _duplicatesStatus = "Busca archivos de más de 1 MB con exactamente el mismo contenido dentro de lo analizado.";

    private bool CanFindDuplicates() => _scanRoot is not null && !IsFindingDuplicates && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanFindDuplicates))]
    private async Task FindDuplicatesAsync()
    {
        if (_scanRoot is not { } root) return;
        IsFindingDuplicates = true;
        Duplicates.Clear();
        _dupCts = new CancellationTokenSource();
        var finder = new DuplicateFinder();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => DuplicatesStatus =
            $"{finder.Stage}… {finder.FilesDone:N0} de {finder.FilesTotal:N0} archivos · {ByteSize.Format((ulong)finder.BytesRead)} leídos";
        timer.Start();
        try
        {
            var r = await finder.FindAsync(root, _dupCts.Token);
            foreach (var g in r.Groups.Take(300))
                Duplicates.Add(new DuplicateGroupRow(
                    $"{g.Files.Count} copias de {g.Files[0].Name}",
                    $"{ByteSize.Format((ulong)g.Size)} cada una · sobran {ByteSize.Format((ulong)g.WastedBytes)}",
                    g.Files.Select(FileRow.From).ToList()));
            DuplicatesStatus = (r.Cancelled ? "Detenido (resultados parciales). " : "") +
                (r.Groups.Count == 0
                    ? "No hay archivos duplicados de más de 1 MB."
                    : $"{r.Groups.Count:N0} grupos de duplicados · se liberarían {ByteSize.Format((ulong)r.WastedBytes)} dejando una copia de cada") +
                $" · {r.Elapsed.TotalSeconds:F1} s" +
                (r.HardLinksSkipped > 0 ? $" · {r.HardLinksSkipped:N0} enlaces duros no cuentan (son el mismo archivo)" : "") +
                (r.Unreadable > 0 ? $" · {r.Unreadable:N0} no se pudieron leer" : "");
        }
        finally
        {
            timer.Stop();
            IsFindingDuplicates = false;
            _dupCts.Dispose();
            _dupCts = null;
        }
    }

    private bool CanCancelDuplicates() => IsFindingDuplicates;

    [RelayCommand(CanExecute = nameof(CanCancelDuplicates))]
    private void CancelDuplicates() => _dupCts?.Cancel();

    // ================================================================= basura conocida

    public ObservableCollection<JunkRow> Junk { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MeasureJunkCommand))]
    private bool _isMeasuringJunk;

    [ObservableProperty] private string _junkStatus = "Mide temporales, cachés, Windows.old, papelera y discos virtuales de todo el equipo.";

    private List<JunkRow> _junkRows = [];
    private List<JunkRow> _nodeModuleRows = [];

    private bool CanMeasureJunk() => !IsMeasuringJunk;

    [RelayCommand(CanExecute = nameof(CanMeasureJunk))]
    private async Task MeasureJunkAsync()
    {
        IsMeasuringJunk = true;
        JunkStatus = "Midiendo…";
        try
        {
            var sw = Stopwatch.StartNew();
            var items = await Task.Run(() => KnownLocations.Measure());
            _junkRows = items.Select(i => new JunkRow(i.Location.Name, i.Location.Category, ByteSize.Format((ulong)i.Bytes),
                SafetyLabel(i.Location.Safety), SafetyBrush(i.Location.Safety), i.Location.Description, i.Location.HowTo,
                i.Paths[0], $"{i.Files:N0} archivos · {i.PathText}",
                i.Location.Safety == CleanupSafety.Safe
                    ? i.Paths.Select(p => Environment.ExpandEnvironmentVariables(p)).Where(Directory.Exists).ToList()
                    : [])).ToList();
            ShowJunk();
            var safe = items.Where(i => i.Location.Safety == CleanupSafety.Safe).Sum(i => i.Bytes);
            JunkStatus = $"{ByteSize.Format((ulong)items.Sum(i => i.Bytes))} en {items.Count} ubicaciones · " +
                         $"{ByteSize.Format((ulong)safe)} son cachés y temporales que se pueden borrar sin riesgo · {sw.Elapsed.TotalSeconds:F1} s";
        }
        finally
        {
            IsMeasuringJunk = false;
        }
    }

    /// <summary>node_modules de 50 MB o más dentro de lo analizado.</summary>
    private void RefreshNodeModules()
    {
        _nodeModuleRows = _scanRoot is null
            ? []
            : KnownLocations.FindNodeModules(_scanRoot, 50L << 20).Take(20).Select(n => new JunkRow(
                $"node_modules de {n.Parent?.Name}", KnownLocations.Development, ByteSize.Format((ulong)n.Size),
                SafetyLabel(CleanupSafety.Safe), SafetyBrush(CleanupSafety.Safe),
                "Dependencias de un proyecto de Node.js. Si no estás trabajando en él, sobran.",
                "Borra la carpeta; «npm install» la vuelve a crear cuando la necesites.",
                n.FullPath, $"{n.FileCount:N0} archivos · {n.FullPath}", [n.FullPath], DeleteWholeFolder: true, Node: n)).ToList();
        ShowJunk();
    }

    private void ShowJunk()
    {
        Junk.Clear();
        foreach (var r in _junkRows.Concat(_nodeModuleRows)) Junk.Add(r);
    }

    private static string SafetyLabel(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => "Se puede borrar",
        CleanupSafety.Review => "Revisar antes",
        _ => "Desde Windows o el programa",
    };

    private static Brush SafetyBrush(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => Frozen("#1E8E3E"),
        CleanupSafety.Review => Frozen("#B26A00"),
        _ => Frozen("#5B6B80"),
    };

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    // ================================================================= modo de acciones

    public ActionsService Actions => ActionsService.Instance;

    [RelayCommand]
    private async Task CleanJunkAsync(JunkRow? row)
    {
        if (row is not { CanClean: true }) return;
        JunkStatus = "Preparando la vista previa…";
        var result = await Actions.RunAsync(
            () => row.DeleteWholeFolder ? CacheCleaner.PlanDeleteFolders(row.Name, row.Folders) : CacheCleaner.PlanEmpty(row.Name, row.Folders),
            plan => CacheCleaner.Execute(plan, Actions.Log));
        if (result is null)
        {
            JunkStatus = "Cancelado: no se ha borrado nada.";
            return;
        }
        if (row.Node is { } node && !Directory.Exists(node.FullPath)) RemoveNode(node);
        var summary = result.Summary(row.DeleteWholeFolder ? "Borrado" : "Vaciado");
        if (!row.DeleteWholeFolder) await MeasureJunkAsync();
        else RefreshNodeModules();
        JunkStatus = summary;
    }

    private bool CanRecycleSelected() => HasRealSelection() && SelectedNode?.Parent is { IsVirtual: false };

    /// <summary>Envía a la Papelera lo seleccionado (en el mapa, el árbol, la lista de archivos o los duplicados).</summary>
    [RelayCommand(CanExecute = nameof(CanRecycleSelected))]
    private async Task RecycleSelectedAsync()
    {
        if (!CanRecycleSelected() || SelectedNode is not { } node) return;
        var result = await Actions.RunAsync(RecycleBin.Plan([(node.FullPath, node.Size)]), () =>
            RecycleBin.Execute(RecycleBin.Plan([(node.FullPath, node.Size)]), Actions.Log));
        if (result is null) return;
        if (result.Ok) RemoveNode(node);
        ProgressText = result.Ok
            ? $"«{node.Name}» está en la Papelera ({ByteSize.Format((ulong)node.Size)}). Vacía la Papelera para liberar el espacio."
            : $"No se pudo: {result.Errors.FirstOrDefault()}";
    }

    /// <summary>Quita del árbol algo que ya no está en el disco y refresca mapa, listas y duplicados.</summary>
    private void RemoveNode(FsNode node)
    {
        var parent = node.Parent;
        node.Detach();
        SelectedNode = null;
        var root = TreemapRoot;
        TreemapRoot = null;
        TreemapRoot = root is not null && root.IsAttached ? root : parent;
        foreach (var group in Duplicates.ToList())
        {
            var left = group.Files.Where(f => f.Node.IsAttached).ToList();
            if (left.Count == group.Files.Count) continue;
            var i = Duplicates.IndexOf(group);
            if (left.Count < 2) Duplicates.RemoveAt(i);
            else Duplicates[i] = group with { Files = left };
        }
        if (_scanRoot is { } scanRoot)
        {
            TreeRoots.Clear();
            var item = new FolderItemViewModel(scanRoot);
            TreeRoots.Add(item);
            item.IsExpanded = true;
        }
        RefreshFiles();
        _nodeModuleRows = _nodeModuleRows.Where(r => r.Node is null || r.Node.IsAttached).ToList();
        ShowJunk();
    }

    /// <summary>Al terminar un análisis: rellena las listas que dependen del árbol.</summary>
    private void OnScanFinished(FsNode root)
    {
        _scanRoot = root;
        Duplicates.Clear();
        DuplicatesStatus = "Busca archivos de más de 1 MB con exactamente el mismo contenido dentro de lo analizado.";
        FindDuplicatesCommand.NotifyCanExecuteChanged();
        RefreshFiles();
        RefreshNodeModules();
    }
}
