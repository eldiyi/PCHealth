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
    ///   --tema claro|oscuro|sistema   fuerza el tema (por defecto, el de Windows); «contraste» enseña el contraste alto
    ///   --texto 100|115|130           fuerza el tamaño del texto (por defecto, el de Ajustes o el de Windows)
    ///   --informe ruta.html|ruta.md   guarda el informe al terminar el análisis
    ///   --ligero si|no          fuerza el modo ligero (por defecto, según la memoria y el disco del equipo)
    ///   --bandeja               arranca escondida en la bandeja (así se abre con Windows)
    /// Sin --tema ni --ligero mandan los de Ajustes. Solo puede haber una abierta: abrir otra enseña la que ya estaba.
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
        // Igual para instalar o poner en marcha el servicio desde Ajustes.
        if (e.Args is [PCHealth.Core.Service.ServiceSetup.InstallArgument or PCHealth.Core.Service.ServiceSetup.StartArgument, ..])
        {
            Shutdown(PCHealth.Core.Service.ServiceSetup.RunAsAdmin(e.Args[0], e.Args.Length > 1 ? e.Args[1] : null));
            return;
        }

        string? Arg(string name)
        {
            var i = Array.FindIndex(e.Args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        }

        var capture = Arg("--captura");
        var trayOnly = capture is null && e.Args.Contains(PCHealth.Core.Startup.WindowsStartup.TrayArgument, StringComparer.OrdinalIgnoreCase);
        if (capture is null && !ClaimSingleInstance(e.Args.Contains(RestartArgument), showExisting: !trayOnly))
        {
            Shutdown();
            return;
        }

        var settings = PCHealth.Core.Actions.AppSettings.Load();
        Theme.ThemeManager.Initialize(Theme.ThemeManager.Parse(Arg("--tema") ?? settings.Theme));
        Theme.TextScaleManager.Initialize(Arg("--texto") ?? settings.TextSize);

        Light = (Arg("--ligero") ?? settings.LightMode)?.ToLowerInvariant() switch
        {
            "si" or "sí" => new PCHealth.Core.Performance.LightMode(true, "se ha pedido al abrir la aplicación"),
            "no" => PCHealth.Core.Performance.LightMode.Off,
            _ => PCHealth.Core.Performance.LightMode.Detect(),
        };

        var window = new MainWindow();
        MainWindow = window;
        SessionEnding += (_, _) => window.AllowExit(); // al apagar o cerrar sesión, sin quedarse en la bandeja
        if (!trayOnly) window.Show();

        var tab = Arg("--pestana");
        var scan = Arg("--escanear");

        if (capture is null)
        {
            window.EnableTray();
            WatchShowRequests(window);
            RepairStartupCommand();
            if (window.DataContext is ViewModels.MainViewModel main) _ = main.CheckForUpdatesAsync();
        }
        if (trayOnly)
        {
            window.StartInTray();
            return;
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

    /// <summary>Al relanzarse como administrador: espera a que se cierre la copia anterior.</summary>
    public const string RestartArgument = "--reinicio";

    private const string InstanceName = @"Local\PCHealth.App", ShowSignalName = @"Local\PCHealth.App.Mostrar";
    private static Mutex? _instance;
    private static EventWaitHandle? _showSignal;

    /// <summary>
    /// Solo una PCHealth abierta a la vez (si no, habría dos iconos en la bandeja). Si ya hay otra, se le pide que
    /// enseñe su ventana (salvo al arrancar con Windows) y esta se cierra.
    /// </summary>
    private static bool ClaimSingleInstance(bool afterRestart, bool showExisting)
    {
        try
        {
            _instance = new Mutex(false, InstanceName);
            bool owned;
            try
            {
                owned = _instance.WaitOne(afterRestart ? TimeSpan.FromSeconds(10) : TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                owned = true; // la anterior se cerró de golpe
            }
            if (owned) return true;
        }
        catch (UnauthorizedAccessException)
        {
            // La otra está abierta como administrador y esta no puede ni mirarla: hay otra.
        }

        if (!showExisting) return false;
        if (EventWaitHandle.TryOpenExisting(ShowSignalName, out var signal))
        {
            using (signal) signal.Set();
            return false;
        }
        return true; // no se le puede avisar (p. ej. es de administrador): mejor abrir esta que no enseñar nada
    }

    /// <summary>Cuando otra copia pide enseñar la ventana (se ha vuelto a abrir PCHealth), se trae al frente.</summary>
    private void WatchShowRequests(MainWindow window)
    {
        try
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
            ThreadPool.RegisterWaitForSingleObject(_showSignal,
                (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            // Sin aviso entre copias: abrir otra solo la cerrará.
        }
    }

    /// <summary>Si «Arrancar con Windows» apunta a una copia que ya no está (versión portable anterior), pasa a esta.</summary>
    private static void RepairStartupCommand()
    {
        try
        {
            if (Environment.ProcessPath is { } exe)
                PCHealth.Core.Startup.WindowsStartup.Repair(PCHealth.Core.Startup.WindowsStartup.CurrentUser, exe, File.Exists);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Sin acceso al registro: se queda como estaba.
        }
    }
}
