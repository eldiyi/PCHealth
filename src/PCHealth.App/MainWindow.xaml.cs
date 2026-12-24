using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCHealth.App.ViewModels;
using PCHealth.Core.Actions;
using PCHealth.Core.Scanning;
using PCHealth.Core.Startup;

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
        Closing += (_, e) =>
        {
            // «Seguir en la bandeja al cerrar»: la cruz solo esconde la ventana; se sale con «Salir» en el icono.
            if (_exiting || _tray is null || !AppSettings.Load().KeepInTray) return;
            e.Cancel = true;
            Hide();
            ExplainTrayOnce();
        };
        Closed += (_, _) =>
        {
            _checkTimer?.Stop();
            _vm.Sensors.Dispose();
            _tray?.Dispose();
        };
    }

    private TrayNotifier? _tray;
    private DispatcherTimer? _checkTimer;
    private bool _exiting;

    /// <summary>Cerrar de verdad (al apagar el equipo o cerrar sesión), aunque esté puesto seguir en la bandeja.</summary>
    public void AllowExit() => _exiting = true;

    private void ExitFromTray()
    {
        _exiting = true;
        Application.Current.Shutdown();
    }

    /// <summary>La primera vez que la ventana se esconde en la bandeja, se explica dónde ha ido y cómo salir.</summary>
    private void ExplainTrayOnce()
    {
        var settings = AppSettings.Load();
        if (settings.TrayHintSeen || _tray is null) return;
        _tray.ShowInfo("PCHealth sigue aquí",
            "Sigue en la bandeja vigilando el equipo, casi sin gastar. Para cerrarlo del todo: clic derecho en este icono y «Salir».");
        try { (settings with { TrayHintSeen = true }).Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void UpdateWindowVisible() => _vm.WindowVisible = IsVisible && WindowState != WindowState.Minimized;

    /// <summary>Icono en la bandeja y notificaciones de las tendencias nuevas (no en las capturas).</summary>
    public void EnableTray()
    {
        _tray = new TrayNotifier(ShowFromTray, CheckFromTray, SettingsFromTray, ExitFromTray, TraySummary);
        _vm.NotificationsEnabled = true;
        _vm.HistoryUpdated += (_, history) =>
        {
            _tray.SetStatus($"PCHealth · puntuación {_vm.Diagnostics.Score} de 100" +
                            (history.Alerts.Count > 0 ? $" · {history.Alerts.Count} tendencia(s)" : ""));
            if (AppSettings.Load().TrayNotifications) _tray.Notify(history.NewAlerts);
        };

        // Escondida en la bandeja vuelve a revisar el equipo cada cierto tiempo, para avisar si algo empeora.
        // Mirar la hora cada 10 minutos no gasta nada; la revisión en sí, solo cada BackgroundChecks.Interval.
        _checkTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(10) };
        _checkTimer.Tick += (_, _) => CheckInBackground();
        _checkTimer.Start();
    }

    private void CheckInBackground()
    {
        if (BackgroundChecks.ShouldCheck(_vm.LastRefresh, DateTime.Now, _vm.WindowVisible, !_vm.RefreshCommand.CanExecute(null)))
            _vm.RefreshCommand.Execute(null);
    }

    /// <summary>
    /// Arranque con Windows: sin ventana, y la primera revisión un poco después para no frenar el inicio de la sesión.
    /// </summary>
    public void StartInTray()
    {
        UpdateWindowVisible();
        var first = new DispatcherTimer(DispatcherPriority.Background) { Interval = BackgroundChecks.StartupDelay };
        first.Tick += (_, _) =>
        {
            first.Stop();
            CheckInBackground();
        };
        first.Start();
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

    /// <summary>Enseña la ventana (desde la bandeja, o al abrir PCHealth otra vez). Si aún no ha revisado el equipo, lo hace.</summary>
    public void ShowFromTray()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        _vm.SelectedTab = MainViewModel.OverviewTab;
        if (_vm.LastRefresh is null && _vm.RefreshCommand.CanExecute(null)) _vm.RefreshCommand.Execute(null);
    }

    private void SettingsFromTray()
    {
        ShowFromTray();
        _vm.OpenSettingsCommand.Execute(null);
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
        // Con el texto agrandado el contenido lleva una LayoutTransform: se pinta a su tamaño en pantalla.
        var scale = Theme.TextScaleManager.Scale;
        var size = new Size(content.ActualWidth * scale, content.ActualHeight * scale);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.Fill }, null, new Rect(size));
        var bmp = new RenderTargetBitmap(
            (int)(size.Width * dpi.DpiScaleX), (int)(size.Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(visual);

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
