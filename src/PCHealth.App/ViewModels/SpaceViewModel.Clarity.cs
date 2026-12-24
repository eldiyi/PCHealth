using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Actions;
using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;

namespace PCHealth.App.ViewModels;

/// <summary>
/// Lo que ayuda a entender el análisis: el espacio que Windows da por ocupado y no se ve, los archivos de OneDrive
/// que solo están en la nube, volver a analizar una carpeta y abrir las limpiezas de Windows.
/// </summary>
public sealed partial class SpaceViewModel
{
    public const string StorageSettings = "ms-settings:storagesense";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(HasUnseen))]
    private string _unseenText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(HasCloud))]
    private string _cloudText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(HasGrowth))]
    private string _growthText = "";

    public bool HasUnseen => UnseenText.Length > 0;
    public bool HasCloud => CloudText.Length > 0;
    public bool HasGrowth => GrowthText.Length > 0;
    public bool HasNotice => HasUnseen || HasCloud || HasGrowth;

    private IReadOnlyList<string> _oneDriveRoots = [];

    /// <summary>Tras el análisis: añade el espacio que no se ve y prepara los avisos.</summary>
    private void ExplainResult(ScanResult r)
    {
        var unseen = r.Cancelled ? 0 : UnseenSpace.AddTo(r.Root, UnseenSpace.UsedBytes);
        UnseenText = unseen > 0
            ? $"{ByteSize.Format((ulong)unseen)} que Windows da por ocupados no aparecen en el análisis (el bloque gris del mapa). " +
              UnseenSpace.Explanation
            : "";
        CloudText = r.CloudOnlyBytes >= UnseenSpace.MinCloudBytes
            ? $"{ByteSize.Format((ulong)r.CloudOnlyBytes)} de OneDrive ({r.CloudOnlyFiles:N0} archivos) están solo en la nube: " +
              "se ven en el Explorador, pero no ocupan espacio en este equipo y no se cuentan."
            : "";
        _oneDriveRoots = CloudFiles.OneDriveRoots();
    }

    /// <summary>
    /// Compara con el último análisis de lo mismo («qué ha crecido») y guarda este para la próxima vez.
    /// Un análisis cancelado está incompleto: ni se compara ni se guarda.
    /// </summary>
    private void CompareWithLast(ScanResult r, string target)
    {
        GrowthText = "";
        if (r.Cancelled) return;
        var now = DateTime.Now;
        var current = ScanSnapshots.Take(r.Root, target, now);
        if (ScanSnapshots.Load(target) is { } previous)
            GrowthText = ScanSnapshots.Describe(ScanSnapshots.Compare(previous, current), now,
                target.Contains(';') ? null : target);
        ScanSnapshots.Save(current);
    }

    private static string? DescribeSpecial(FsNode n)
    {
        if (n.IsUnseen) return $"{UnseenSpace.NodeName}   ·   {ByteSize.Format((ulong)n.Size)}   ·   Windows lo da por ocupado, pero sin permisos de administrador no se puede ver qué hay";
        if (n.IsCloudOnly) return $"{n.FullPath}   ·   solo en la nube ({ByteSize.Format((ulong)n.CloudSize)}), no ocupa espacio en el equipo";
        return null;
    }

    [RelayCommand]
    private static void OpenRestorePoints() =>
        Launch(Path.Combine(Environment.SystemDirectory, "SystemPropertiesProtection.exe"));

    [RelayCommand]
    private static void OpenStorageSettings() => Launch(StorageSettings);

    private static void Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Si Windows no lo abre no hay nada más que hacer: el texto ya explica dónde está.
        }
    }

    // ================================================================= volver a analizar una carpeta

    private bool CanRescanSelected() => !IsScanning && SelectedNode is { IsDirectory: true, IsVirtual: false, IsAttached: true } n &&
                                        Directory.Exists(n.FullPath);

    /// <summary>Vuelve a leer solo la carpeta seleccionada (tras borrar o instalar algo fuera de la aplicación).</summary>
    [RelayCommand(CanExecute = nameof(CanRescanSelected))]
    private async Task RescanSelectedAsync()
    {
        if (SelectedNode is not { } node || !CanRescanSelected()) return;
        await RescanAsync(node);
    }

    private async Task RescanAsync(FsNode node)
    {
        var before = node.Size;
        IsScanning = true;
        ProgressText = $"Volviendo a analizar {node.FullPath}…";
        try
        {
            var scanner = new DiskScanner();
            var fresh = await Task.Run(() => scanner.Scan([node.FullPath]));
            if (fresh.Cancelled) return;
            node.ReplaceContents(fresh.Root);
            RefreshAfterTreeChange(node);
            var diff = node.Size - before;
            ProgressText = $"«{node.Name}» analizada de nuevo: {ByteSize.Format((ulong)node.Size)}" +
                           (diff == 0 ? ", igual que antes." : $" ({(diff > 0 ? "+" : "−")}{ByteSize.Format((ulong)Math.Abs(diff))}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ProgressText = $"No se pudo volver a analizar: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    // ================================================================= OneDrive: dejar solo en la nube

    private bool CanFreeUpSelected() => SelectedNode is { IsVirtual: false, IsCloudOnly: false, Size: > 0 } n &&
                                        _oneDriveRoots.Count > 0 && CloudFiles.IsInside(n.FullPath, _oneDriveRoots);

    /// <summary>Visible en el menú solo para lo que está dentro de OneDrive.</summary>
    public bool SelectedIsInOneDrive => CanFreeUpSelected();

    /// <summary>«Liberar espacio» de OneDrive: deja lo seleccionado solo en la nube.</summary>
    [RelayCommand(CanExecute = nameof(CanFreeUpSelected))]
    private async Task FreeUpSelectedAsync()
    {
        if (SelectedNode is not { } node || !CanFreeUpSelected()) return;
        var roots = _oneDriveRoots;
        var plan = CloudFiles.PlanFreeUp(node.FullPath, node.Size);
        var result = await Actions.RunAsync(plan, () => CloudFiles.Execute(plan, Actions.Log, roots));
        if (result is null) return;
        if (!result.Ok)
        {
            ProgressText = $"No se pudo: {result.Errors.FirstOrDefault()}";
            return;
        }
        var folder = node.IsDirectory ? node : node.Parent;
        if (folder is { IsVirtual: false }) await RescanAsync(folder);
        ProgressText = $"OneDrive está dejando «{node.Name}» solo en la nube. El espacio se libera en unos minutos; " +
                       "vuelve a analizar la carpeta para verlo.";
    }

    partial void OnSelectedNodeChanged(FsNode? value)
    {
        OnPropertyChanged(nameof(SelectedIsInOneDrive));
        RescanSelectedCommand.NotifyCanExecuteChanged();
        FreeUpSelectedCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsScanningChanged(bool value) => RescanSelectedCommand.NotifyCanExecuteChanged();

    /// <summary>El árbol ha cambiado (algo borrado o vuelto a analizar): refresca mapa, árbol, listas y duplicados.</summary>
    private void RefreshAfterTreeChange(FsNode fallback)
    {
        SelectedNode = null;
        var root = TreemapRoot;
        TreemapRoot = null;
        TreemapRoot = root is not null && root.IsAttached ? root : fallback;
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
        RefreshNodeModules();
    }
}
