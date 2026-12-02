using System.IO;
using System.Windows;

namespace PCHealth.App;

public partial class App : Application
{
    /// <summary>
    /// Argumentos opcionales (para desarrollo y documentación):
    ///   --captura archivo.png   guarda una imagen de la ventana y se cierra
    ///   --pestana diagnostico|salud|navegadores|espacio pestaña inicial
    ///   --escanear ruta         lanza el análisis de espacio al arrancar
    ///   --subpestana archivos|duplicados|basura   abre esa subpestaña de Espacio y la ejecuta
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? Arg(string name)
        {
            var i = Array.FindIndex(e.Args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        var tab = Arg("--pestana");
        var scan = Arg("--escanear");
        var capture = Arg("--captura");

        await window.StartupAsync(tab, scan);
        if (Arg("--subpestana") is { } tool) await window.SpaceToolAsync(tool);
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
