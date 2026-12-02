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
    }

    /// <summary>Carga inicial: diagnóstico y salud de los discos y, opcionalmente, un análisis de espacio.</summary>
    public async Task StartupAsync(string? tab, string? scanPath)
    {
        _vm.SelectedTab = tab?.ToLowerInvariant() switch
        {
            "salud" => MainViewModel.HealthTab,
            "navegadores" => MainViewModel.ChromiumTab,
            "espacio" => MainViewModel.SpaceTab,
            _ => MainViewModel.DiagnosticsTab,
        };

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

    private void Treemap_ZoomInRequested(object? sender, FsNode node) => _vm.Space.ZoomInto(node);

    private void Treemap_ZoomOutRequested(object? sender, EventArgs e) => _vm.Space.ZoomOut();
}
