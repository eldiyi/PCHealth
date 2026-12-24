using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCHealth.App.ViewModels;
using PCHealth.Core.Scanning;

namespace PCHealth.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        // Minimizada o escondida no se gasta CPU en lo que solo sirve para mirarlo (sensores, procesos).
        StateChanged += (_, _) => UpdateWindowVisible();
        IsVisibleChanged += (_, _) => UpdateWindowVisible();
        Closed += (_, _) =>
        {
            _vm.Sensors.Dispose();
            _tray?.Dispose();
        };
    }

    private TrayNotifier? _tray;

    private void UpdateWindowVisible() => _vm.WindowVisible = IsVisible && WindowState != WindowState.Minimized;

    /// <summary>Icono en la bandeja y notificaciones de las tendencias nuevas (no en las capturas).</summary>
    public void EnableTray()
    {
        _tray = new TrayNotifier(ShowFromTray, CheckFromTray, Close, TraySummary);
        _vm.NotificationsEnabled = true;
        _vm.HistoryUpdated += (_, history) =>
        {
            _tray.SetStatus($"PCHealth · puntuación {_vm.Diagnostics.Score} de 100" +
                            (history.Alerts.Count > 0 ? $" · {history.Alerts.Count} tendencia(s)" : ""));
            _tray.Notify(history.NewAlerts);
        };
    }

    /// <summary>Lo esencial en el menú de la bandeja: la nota y la temperatura del último diagnóstico y el espacio libre del disco de Windows.</summary>
    private IReadOnlyList<string> TraySummary()
    {
        var lines = new List<string>();
        if (_vm.Diagnostics.Score is var score and > 0)
            lines.Add($"Puntuación: {score} de 100");
        if (_vm.Overview.Temperature is { } temperature)
            lines.Add($"Disco más caliente: {temperature}");
        try
        {
            var system = new System.IO.DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            if (system.IsReady)
                lines.Add($"Libre en {system.Name.TrimEnd('\\')}: {PCHealth.Core.Formatting.ByteSize.Format((ulong)system.AvailableFreeSpace)} " +
                          $"de {PCHealth.Core.Formatting.ByteSize.Format((ulong)system.TotalSize)}");
        }
        catch (System.IO.IOException)
        {
            // Sin datos del disco: el menú enseña solo la nota.
        }
        return lines;
    }

    /// <summary>«Revisar mi PC» desde la bandeja: abre la ventana en Diagnóstico y lo vuelve a hacer.</summary>
    private void CheckFromTray()
    {
        ShowFromTray();
        _vm.SelectedTab = MainViewModel.DiagnosticsTab;
        if (_vm.RefreshCommand.CanExecute(null)) _vm.RefreshCommand.Execute(null);
    }

    private void ShowFromTray()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        _vm.SelectedTab = MainViewModel.OverviewTab;
    }

    /// <summary>Retroceso en la pestaña Espacio sube un nivel en el mapa (salvo escribiendo en un cuadro de texto).</summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == System.Windows.Input.Key.Back && _vm.SelectedTab == MainViewModel.SpaceTab &&
            System.Windows.Input.Keyboard.FocusedElement is not TextBox and not ComboBox &&
            _vm.Space.ZoomOutCommand.CanExecute(null))
        {
            _vm.Space.ZoomOut();
            e.Handled = true;
        }
    }

    /// <summary>Carga inicial: diagnóstico y salud de los discos y, opcionalmente, un análisis de espacio.</summary>
    public async Task StartupAsync(string? tab, string? scanPath)
    {
        _vm.SelectedTab = MainViewModel.TabIndex(tab);

        var refresh = _vm.RefreshAsync();
        if (scanPath is not null)
        {
            _vm.SelectedTab = MainViewModel.SpaceTab;
            _vm.Space.TargetPath = scanPath;
            await _vm.Space.ScanAsync();
        }
        await refresh;
    }

    public void SelectTab(int index) => _vm.SelectedTab = index;

    /// <summary>Guarda una imagen PNG de la ventana (para documentación y pruebas visuales).</summary>
    /// <summary>
    /// Para capturas: abre una subpestaña de Espacio y ejecuta su acción
    /// (archivos = filtro de un año, duplicados = buscar, basura = medir).
    /// </summary>
    public async Task SpaceToolAsync(string name)
    {
        switch (name.ToLowerInvariant())
        {
            case "archivos":
                SpaceTools.SelectedIndex = 1;
                _vm.Space.SelectedAgeFilter = _vm.Space.AgeFilters[2];
                break;
            case "duplicados":
                SpaceTools.SelectedIndex = 2;
                await _vm.Space.FindDuplicatesCommand.ExecuteAsync(null);
                break;
            case "basura":
                SpaceTools.SelectedIndex = 3;
                await _vm.Space.MeasureJunkCommand.ExecuteAsync(null);
                break;
        }
    }

    public async Task CaptureAsync(string file)
    {
        // Esperamos a que termine el redibujado pendiente (el treemap se pinta en segundo plano).
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(300);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        var content = (FrameworkElement)Content;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new RenderTargetBitmap(
            (int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(content);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        await using var fs = File.Create(file);
        encoder.Save(fs);
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        => _vm.Space.OnTreeSelection(e.NewValue as FolderItemViewModel);

    private void Treemap_NodeClicked(object? sender, FsNode node) => _vm.Space.RevealInTree(node);

    /// <summary>Cuando se selecciona un elemento (también desde el mapa), lo hacemos visible.</summary>
    private void TreeItem_Selected(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.OriginalSource)) return; // el evento sube por los padres
        var item = (TreeViewItem)sender;
        // Esperamos a que se generen los contenedores recién desplegados antes de desplazar.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => item.BringIntoView());
        e.Handled = true;
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is FileRow row) _vm.Space.SelectFileCommand.Execute(row);
    }

        private void Treemap_ZoomInRequested(object? sender, FsNode node) => _vm.Space.ZoomInto(node);

    private void Treemap_ZoomOutRequested(object? sender, EventArgs e) => _vm.Space.ZoomOut();
}
