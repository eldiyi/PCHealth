using System.Diagnostics;
using PCHealth.Core.History;
using PCHealth.Core.Service;
using PCHealth.Core.Smart;
using static PCHealth.Cli.ConsoleUi;

namespace PCHealth.Cli;

/// <summary>
/// pchealth servicio estado | instalar [--ruta CARPETA] | desinstalar
/// Instalar copia el servicio a Archivos de programa (donde solo los administradores pueden cambiarlo,
/// porque corre como sistema) y lo registra para que arranque con Windows.
/// </summary>
internal static class ServiceCommand
{
    public static int Run(string[] args)
    {
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "estado";
        return action switch
        {
            "estado" => Status(),
            "instalar" => Install(Option(args, "--ruta")),
            "desinstalar" => Uninstall(),
            _ => Usage(),
        };
    }

    private static int Usage()
    {
        Console.WriteLine("Uso: pchealth servicio estado | instalar [--ruta CARPETA_DEL_SERVICIO] | desinstalar");
        return 2;
    }

    private static int Status()
    {
        Header("Servicio en segundo plano");
        var state = ServiceInstallation.Query();
        Console.WriteLine($"  Servicio de Windows «{ServiceProtocol.ServiceName}»: {ServiceInstallation.Describe(state)}");

        var client = ServiceClient.Default;
        if (client.TryGetStatus() is not { } status)
        {
            WriteColored($"  No responde en la tubería {client.PipeName}: {client.LastError}\n", ConsoleColor.DarkYellow);
            if (state == ServiceState.NotInstalled)
                Console.WriteLine("  Para instalarlo, abre una consola como administrador y ejecuta «pchealth servicio instalar».");
            return state == ServiceState.NotInstalled ? 0 : 1;
        }

        Console.WriteLine($"  Responde en la tubería {client.PipeName} · versión {status.AppVersion} · en marcha desde el {status.StartedAt:g}");
        Console.WriteLine($"  Permisos de administrador: {(status.Elevated ? "sí" : "no (está en modo de prueba)")}");
        Console.WriteLine($"  Última medición diaria: {(status.LastMeasurement is { } d ? d.ToString("d") : "todavía ninguna")}");
        Console.WriteLine($"  Historial compartido: {status.HistoryPath}");
        if (client.TryGetSmart() is { } smart)
            Console.WriteLine($"  SMART: {smart.Count(r => r.IsAvailable)} de {smart.Count} discos leídos");
        else
            WriteColored($"  SMART: no se ha podido leer ({client.LastError})\n", ConsoleColor.DarkYellow);
        if (client.TryGetBoot() is { } boot)
            Console.WriteLine($"  Arranques: {boot.Boots.Count} en los últimos 30 días" +
                              (boot.Latest is { } b ? $", el último de {b.MainPathMs / 1000.0:0} s" : ""));
        else
            WriteColored($"  Arranques: no se han podido leer ({client.LastError})\n", ConsoleColor.DarkYellow);
        return 0;
    }

    private static int Install(string? folder)
    {
        Header("Instalar el servicio");
        if (!RequireAdmin()) return 1;

        var source = folder ?? FindServiceFolder();
        if (source is null || !File.Exists(Path.Combine(source, ServiceInstallation.ExeName)))
        {
            WriteColored($"  No encuentro {ServiceInstallation.ExeName}" + (folder is null ? " junto a pchealth.exe" : $" en {folder}") + ".\n", ConsoleColor.Red);
            Console.WriteLine("  Indica su carpeta con --ruta (la salida de compilar o publicar src/PCHealth.Service).");
            return 1;
        }

        var target = ServiceInstallation.InstallDirectory;
        if (ServiceInstallation.Query() != ServiceState.NotInstalled)
        {
            Console.WriteLine("  Ya estaba instalado: se detiene para actualizarlo.");
            Sc("stop", ServiceProtocol.ServiceName);
            WaitFor(s => s is ServiceState.Stopped or ServiceState.NotInstalled);
        }

        Console.WriteLine($"  Copiando {source} → {target}");
        CopyFolder(source, target);
        var exe = Path.Combine(target, ServiceInstallation.ExeName);

        var exists = ServiceInstallation.Query() != ServiceState.NotInstalled;
        var ok = exists
            ? Sc("config", ServiceProtocol.ServiceName, "binPath=", $"\"{exe}\"", "start=", "delayed-auto", "obj=", "LocalSystem")
            : Sc("create", ServiceProtocol.ServiceName, "binPath=", $"\"{exe}\"", "start=", "delayed-auto", "obj=", "LocalSystem",
                "DisplayName=", "PCHealth");
        if (!ok) return 1;
        Sc("description", ServiceProtocol.ServiceName,
            "Mide a diario la salud del equipo (discos, SMART, arranque) y se la da a PCHealth sin pedir permisos de administrador.");
        // Si se cae, que vuelva a arrancar al minuto (y deje de intentarlo tras tres fallos en un día).
        Sc("failure", ServiceProtocol.ServiceName, "reset=", "86400", "actions=", "restart/60000/restart/60000/none/0");
        if (!Sc("start", ServiceProtocol.ServiceName)) return 1;

        WaitFor(s => s == ServiceState.Running);
        WriteColored($"  Servicio {ServiceInstallation.Describe(ServiceInstallation.Query())}.\n", ConsoleColor.Green);
        Console.WriteLine($"  Guardará una medición al día en {HistoryStore.SharedPath}.");
        return 0;
    }

    private static int Uninstall()
    {
        Header("Desinstalar el servicio");
        if (!RequireAdmin()) return 1;
        if (ServiceInstallation.Query() == ServiceState.NotInstalled)
        {
            Console.WriteLine("  No estaba instalado.");
            return 0;
        }
        Sc("stop", ServiceProtocol.ServiceName);
        WaitFor(s => s is ServiceState.Stopped or ServiceState.NotInstalled);
        if (!Sc("delete", ServiceProtocol.ServiceName)) return 1;
        try
        {
            if (Directory.Exists(ServiceInstallation.InstallDirectory)) Directory.Delete(ServiceInstallation.InstallDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteColored($"  No se pudo borrar {ServiceInstallation.InstallDirectory}: {ex.Message}\n", ConsoleColor.DarkYellow);
        }
        WriteColored("  Servicio desinstalado.\n", ConsoleColor.Green);
        Console.WriteLine($"  Su historial se conserva en {HistoryStore.SharedPath} (bórralo a mano si no lo quieres).");
        return 0;
    }

    private static bool RequireAdmin()
    {
        if (SmartReader.IsAdministrator()) return true;
        WriteColored("  Hace falta una consola de administrador (clic derecho en Terminal → Ejecutar como administrador).\n", ConsoleColor.Red);
        return false;
    }

    /// <summary>Junto a pchealth.exe, o en la salida de compilación del proyecto del servicio (en el repositorio).</summary>
    private static string? FindServiceFolder()
    {
        var here = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(here, ServiceInstallation.ExeName))) return here;
        var sibling = here.Replace($"{Path.DirectorySeparatorChar}PCHealth.Cli{Path.DirectorySeparatorChar}",
            $"{Path.DirectorySeparatorChar}PCHealth.Service{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
        return sibling != here && File.Exists(Path.Combine(sibling, ServiceInstallation.ExeName)) ? sibling : null;
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    private static bool Sc(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        // 1062 = no estaba en marcha (al detener), que no es un error.
        if (p.ExitCode is 0 or 1062) return true;
        WriteColored($"  sc {args[0]} ha fallado ({p.ExitCode}): {output.Trim()}\n", ConsoleColor.Red);
        return false;
    }

    private static void WaitFor(Func<ServiceState, bool> done)
    {
        for (var i = 0; i < 30 && !done(ServiceInstallation.Query()); i++) Thread.Sleep(500);
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
