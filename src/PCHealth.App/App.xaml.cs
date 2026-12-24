using System.IO;
using System.Windows;

namespace PCHealth.App;

public partial class App : Application
{
    /// <summary>Se decide al arrancar, antes de crear la ventana.</summary>
    public static PCHealth.Core.Performance.LightMode Light { get; private set; } = PCHealth.Core.Performance.LightMode.Off;

    /// <summary>
    /// Argumentos opcionales (para desarrollo y documentación):
    ///   --captura archivo.png   guarda una imagen de la ventana y se cierra
    ///   --pestana resumen|diagnostico|salud|sensores|navegadores|espacio pestaña inicial
    ///   --escanear ruta         lanza el análisis de espacio al arrancar
    ///   --subpestana archivos|duplicados|basura   abre esa subpestaña de Espacio y la ejecuta
    ///   --subpestana red [--probar]   con --pestana sensores: abre «Red e Internet» (y lanza la prueba de conexión)
    ///   --tema claro|oscuro|sistema   fuerza el tema (por defecto, el de Windows)
    ///   --informe ruta.html|ruta.md   guarda el informe al terminar el análisis
    ///   --ligero si|no          fuerza el modo ligero (por defecto, según la memoria y el disco del equipo)
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        PCHealth.Core.Formatting.SpanishCulture.Apply();

        // Relanzada como administrador solo para crear un punto de restauración: sin ventana, y el resultado en el código de salida.
        if (e.Args is [PCHealth.Core.Actions.RestorePoints.ElevatedArgument, var description, ..])
        {
            Shutdown((int)PCHealth.Core.Actions.RestorePoints.CreateAsAdmin(description, DateTime.Now).Outcome);
            return;
        }

        string? Arg(string name)
        {
            var i = Array.FindIndex(e.Args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        }

        Theme.ThemeManager.Initialize(Arg("--tema")?.ToLowerInvariant() switch
        {
            "claro" or "light" => Theme.AppTheme.Light,
            "oscuro" or "dark" => Theme.AppTheme.Dark,
            _ => Theme.AppTheme.System,
        });

        Light = Arg("--ligero")?.ToLowerInvariant() switch
        {
            "si" or "sí" => new PCHealth.Core.Performance.LightMode(true, "se ha pedido al abrir la aplicación"),
            "no" => PCHealth.Core.Performance.LightMode.Off,
            _ => PCHealth.Core.Performance.LightMode.Detect(),
        };

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        var tab = Arg("--pestana");
        var scan = Arg("--escanear");
        var capture = Arg("--captura");

        if (capture is null)
        {
            window.EnableTray();
            if (window.DataContext is ViewModels.MainViewModel main) _ = main.CheckForUpdatesAsync();
        }
        await window.StartupAsync(tab, scan);
        if (Arg("--subpestana") is { } tool) await window.SpaceToolAsync(tool);
        if (tab is "sensores" && Arg("--subpestana") is "red" && window.DataContext is ViewModels.MainViewModel nvm)
        {
            nvm.Sensors.SubTab = ViewModels.SensorsViewModel.NetworkSubTab;
            await nvm.Sensors.Network.RefreshAsync();
            if (e.Args.Contains("--probar")) await nvm.Sensors.Network.CheckConnectionCommand.ExecuteAsync(null);
        }
        else if (tab is "sensores" && window.DataContext is ViewModels.MainViewModel svm)
            await svm.Sensors.WarmUpAsync(int.TryParse(Arg("--segundos"), out var secs) ? secs : 15);
        if (tab is "actualizaciones" && window.DataContext is ViewModels.MainViewModel uvm)
            while (!uvm.Updates.HasChecked && uvm.Updates.IsChecking) await Task.Delay(250);
        if (tab is "actualizaciones" && Arg("--desplegar") is { } names && window.DataContext is ViewModels.MainViewModel dvm)
        {
            // Para las capturas: abre las novedades de los programas indicados (por id, separados por comas).
            var rows = dvm.Updates.Items.Where(r => names.Split(',').Contains(r.Id, StringComparer.OrdinalIgnoreCase)).ToList();
            await Task.WhenAll(rows.Select(r => r.ToggleNotesCommand.ExecuteAsync(null)));
        }
        if (Arg("--informe") is { } report && window.DataContext is ViewModels.MainViewModel vm)
            vm.Overview.ExportTo(report);
        if (capture is not null)
        {
            await window.CaptureAsync(capture);
            if (scan is not null && Arg("--subpestana") is null)
            {
                // Tras un análisis guardamos también la pestaña de salud: "captura-salud.png".
                window.SelectTab(ViewModels.MainViewModel.HealthTab);
                var health = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(capture))!,
                    Path.GetFileNameWithoutExtension(capture) + "-salud.png");
                await window.CaptureAsync(health);
            }
            Shutdown();
        }
    }
}
