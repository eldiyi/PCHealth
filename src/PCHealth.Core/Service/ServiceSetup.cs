using System.Diagnostics;
using PCHealth.Core.Smart;

namespace PCHealth.Core.Service;

/// <summary>Qué se puede ofrecer en Ajustes según cómo esté el servicio.</summary>
public enum ServiceOffer
{
    /// <summary>Está en marcha: no hay nada que hacer.</summary>
    Running,
    /// <summary>Instalado pero detenido: se puede poner en marcha.</summary>
    Start,
    /// <summary>No está, y su programa está junto a PCHealth: se puede instalar.</summary>
    Install,
    /// <summary>No está, y esta copia de PCHealth no lo trae (la versión portable): hace falta el instalador.</summary>
    NeedsInstaller,
    Unknown,
}

/// <summary>Resultado del proceso elevado (es su código de salida).</summary>
public enum ServiceSetupOutcome { Done = 0, Failed = 1, Cancelled = 2, NotFound = 3 }

/// <summary>
/// Instalar, poner en marcha o quitar el servicio en segundo plano. Necesita administrador: la CLI lo hace en una
/// consola de administrador y la app se relanza elevada (con el aviso de Windows) con <see cref="InstallArgument"/>
/// o <see cref="StartArgument"/>. Instalar copia el servicio a Archivos de programa (donde solo los administradores
/// pueden cambiarlo, porque corre como sistema) y lo registra para que arranque con Windows.
/// </summary>
public static class ServiceSetup
{
    public const string InstallArgument = "--instalar-servicio";
    public const string StartArgument = "--arrancar-servicio";

    /// <summary>Línea de progreso; <c>error</c> = algo ha fallado.</summary>
    public delegate void Log(string text, bool error = false);

    public static ServiceOffer Offer(ServiceState state, bool serviceAvailable) => state switch
    {
        ServiceState.Running or ServiceState.Starting => ServiceOffer.Running,
        ServiceState.Stopped or ServiceState.Stopping => ServiceOffer.Start,
        ServiceState.NotInstalled => serviceAvailable ? ServiceOffer.Install : ServiceOffer.NeedsInstaller,
        _ => ServiceOffer.Unknown,
    };

    /// <summary>Explicación para Ajustes: qué pasa y qué se puede hacer.</summary>
    public static string Describe(ServiceOffer offer) => offer switch
    {
        ServiceOffer.Running =>
            "Está en marcha: mide la salud de los discos y el arranque una vez al día aunque PCHealth esté cerrado, " +
            "y le da a la app los datos que necesitan permisos de administrador.",
        ServiceOffer.Start =>
            "Está instalado pero detenido. Ponlo en marcha para que vuelva a medir cada día; Windows pedirá permiso.",
        ServiceOffer.Install =>
            "No está instalado. Con él, PCHealth mide la salud de los discos una vez al día aunque esté cerrado y no tienes " +
            "que abrirlo como administrador para ver todos los datos. Windows pedirá permiso una sola vez.",
        ServiceOffer.NeedsInstaller =>
            "No está instalado, y esta copia de PCHealth (la portable) no lo trae. Para tenerlo, instala PCHealth con el " +
            "instalador (.msi): lo deja instalado y en marcha.",
        _ => "No se ha podido saber si está instalado.",
    };

    /// <summary>Carpeta con <see cref="ServiceInstallation.ExeName"/>: junto al programa o, en el repositorio, la salida de compilar el servicio.</summary>
    public static string? FindServiceFolder(string baseDirectory)
    {
        if (File.Exists(Path.Combine(baseDirectory, ServiceInstallation.ExeName))) return baseDirectory;
        var sep = Path.DirectorySeparatorChar;
        foreach (var project in new[] { "PCHealth.App", "PCHealth.Cli" })
        {
            var sibling = baseDirectory.Replace($"{sep}{project}{sep}", $"{sep}PCHealth.Service{sep}", StringComparison.OrdinalIgnoreCase);
            if (sibling != baseDirectory && File.Exists(Path.Combine(sibling, ServiceInstallation.ExeName))) return sibling;
        }
        return null;
    }

    /// <summary>Copia el servicio de <paramref name="source"/> a Archivos de programa y lo registra. Necesita administrador.</summary>
    public static bool Install(string source, Log log)
    {
        if (!File.Exists(Path.Combine(source, ServiceInstallation.ExeName)))
        {
            log($"No encuentro {ServiceInstallation.ExeName} en {source}.", true);
            return false;
        }

        var target = ServiceInstallation.InstallDirectory;
        if (ServiceInstallation.Query() != ServiceState.NotInstalled)
        {
            log("Ya estaba instalado: se detiene para actualizarlo.");
            Sc(log, "stop", ServiceProtocol.ServiceName);
            WaitFor(s => s is ServiceState.Stopped or ServiceState.NotInstalled);
        }

        log($"Copiando {source} → {target}");
        CopyFolder(source, target);
        var exe = Path.Combine(target, ServiceInstallation.ExeName);

        var exists = ServiceInstallation.Query() != ServiceState.NotInstalled;
        var ok = exists
            ? Sc(log, "config", ServiceProtocol.ServiceName, "binPath=", $"\"{exe}\"", "start=", "delayed-auto", "obj=", "LocalSystem")
            : Sc(log, "create", ServiceProtocol.ServiceName, "binPath=", $"\"{exe}\"", "start=", "delayed-auto", "obj=", "LocalSystem",
                "DisplayName=", "PCHealth");
        if (!ok) return false;
        Sc(log, "description", ServiceProtocol.ServiceName,
            "Mide a diario la salud del equipo (discos, SMART, arranque) y se la da a PCHealth sin pedir permisos de administrador.");
        // Si se cae, que vuelva a arrancar al minuto (y deje de intentarlo tras tres fallos en un día).
        Sc(log, "failure", ServiceProtocol.ServiceName, "reset=", "86400", "actions=", "restart/60000/restart/60000/none/0");
        return Start(log);
    }

    /// <summary>Pone en marcha el servicio instalado. Necesita administrador.</summary>
    public static bool Start(Log log)
    {
        if (!Sc(log, "start", ServiceProtocol.ServiceName)) return false;
        WaitFor(s => s == ServiceState.Running);
        return ServiceInstallation.Query() is ServiceState.Running or ServiceState.Starting;
    }

    /// <summary>Detiene y quita el servicio, y borra su carpeta de Archivos de programa. Necesita administrador.</summary>
    public static bool Uninstall(Log log)
    {
        if (ServiceInstallation.Query() == ServiceState.NotInstalled)
        {
            log("No estaba instalado.");
            return true;
        }
        Sc(log, "stop", ServiceProtocol.ServiceName);
        WaitFor(s => s is ServiceState.Stopped or ServiceState.NotInstalled);
        if (!Sc(log, "delete", ServiceProtocol.ServiceName)) return false;
        try
        {
            if (Directory.Exists(ServiceInstallation.InstallDirectory)) Directory.Delete(ServiceInstallation.InstallDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"No se pudo borrar {ServiceInstallation.InstallDirectory}: {ex.Message}", true);
        }
        return true;
    }

    /// <summary>
    /// En el proceso relanzado como administrador (sin ventana): hace lo pedido y devuelve el código de salida.
    /// </summary>
    public static int RunAsAdmin(string argument, string? source)
    {
        if (!SmartReader.IsAdministrator()) return (int)ServiceSetupOutcome.Failed;
        static void Quiet(string text, bool error = false) { }
        if (argument == InstallArgument)
            return source is null || !File.Exists(Path.Combine(source, ServiceInstallation.ExeName))
                ? (int)ServiceSetupOutcome.NotFound
                : (int)(Install(source, Quiet) ? ServiceSetupOutcome.Done : ServiceSetupOutcome.Failed);
        return (int)(Start(Quiet) ? ServiceSetupOutcome.Done : ServiceSetupOutcome.Failed);
    }

    /// <summary>Desde la app: se relanza <paramref name="exePath"/> como administrador (aparece el aviso de Windows) y se espera.</summary>
    public static async Task<ServiceSetupOutcome> RunElevatedAsync(string exePath, string argument, string? source)
    {
        try
        {
            var psi = new ProcessStartInfo(exePath) { UseShellExecute = true, Verb = "runas" };
            psi.ArgumentList.Add(argument);
            if (source is not null) psi.ArgumentList.Add(source);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("no se pudo iniciar");
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));
            return Enum.IsDefined(typeof(ServiceSetupOutcome), p.ExitCode) ? (ServiceSetupOutcome)p.ExitCode : ServiceSetupOutcome.Failed;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return ServiceSetupOutcome.Cancelled; // se ha dicho que no al aviso de Windows
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
        {
            return ServiceSetupOutcome.Failed;
        }
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    private static bool Sc(Log log, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        // 1056 = ya estaba en marcha (al arrancar) y 1062 = no estaba en marcha (al detener): no son errores.
        if (p.ExitCode is 0 or 1056 or 1062) return true;
        log($"sc {args[0]} ha fallado ({p.ExitCode}): {output.Trim()}", true);
        return false;
    }

    private static void WaitFor(Func<ServiceState, bool> done)
    {
        for (var i = 0; i < 30 && !done(ServiceInstallation.Query()); i++) Thread.Sleep(500);
    }
}
