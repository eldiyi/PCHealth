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

    private static void Write(string text, bool error = false)
    {
        if (error) WriteColored($"  {text}\n", ConsoleColor.Red);
        else Console.WriteLine($"  {text}");
    }

    private static int Install(string? folder)
    {
        Header("Instalar el servicio");
        if (!RequireAdmin()) return 1;

        var source = folder ?? ServiceSetup.FindServiceFolder(AppContext.BaseDirectory);
        if (source is null || !File.Exists(Path.Combine(source, ServiceInstallation.ExeName)))
        {
            WriteColored($"  No encuentro {ServiceInstallation.ExeName}" + (folder is null ? " junto a pchealth.exe" : $" en {folder}") + ".\n", ConsoleColor.Red);
            Console.WriteLine("  Indica su carpeta con --ruta (la salida de compilar o publicar src/PCHealth.Service).");
            return 1;
        }

        if (!ServiceSetup.Install(source, Write)) return 1;
        WriteColored($"  Servicio {ServiceInstallation.Describe(ServiceInstallation.Query())}.\n", ConsoleColor.Green);
        Console.WriteLine($"  Guardará una medición al día en {HistoryStore.SharedPath}.");
        return 0;
    }

    private static int Uninstall()
    {
        Header("Desinstalar el servicio");
        if (!RequireAdmin()) return 1;
        var wasInstalled = ServiceInstallation.Query() != ServiceState.NotInstalled;
        if (!ServiceSetup.Uninstall(Write)) return 1;
        if (!wasInstalled) return 0;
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

    private static string? Option(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
