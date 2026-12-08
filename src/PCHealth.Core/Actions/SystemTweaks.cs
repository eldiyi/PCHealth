using System.Diagnostics;
using Microsoft.Win32;

namespace PCHealth.Core.Actions;

/// <summary>Ajustes de Windows sin riesgo que se pueden cambiar desde un hallazgo (y deshacer desde Configuración).</summary>
public static class SystemTweaks
{
    public const string BalancedScheme = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string GameBarKey = @"HKEY_CURRENT_USER\Software\Microsoft\GameBar";

    public static ActionPlan PlanBalancedPower() => new(
        "Cambiar el plan de energía a «Equilibrado»",
        "El procesador vuelve a subir de frecuencia cuando hace falta y baja cuando no se usa. Es el plan que Windows recomienda.",
        "Se puede deshacer en Configuración → Sistema → Inicio/apagado y batería → Modo de energía.",
        "Cambiar",
        [new PlannedItem("Plan de energía: Equilibrado", 0)]);

    public static ActionResult SetBalancedPower(ActionLog log)
    {
        string? error = null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", $"/setactive {BalancedScheme}")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            if (!p.WaitForExit(15_000)) error = "powercfg no ha respondido";
            else if (p.ExitCode != 0) error = p.StandardError.ReadToEnd().Trim() is { Length: > 0 } e ? e : $"powercfg ha devuelto {p.ExitCode}";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = ex.Message;
        }
        return Logged(log, "Plan de energía", "Equilibrado", error);
    }

    public static ActionPlan PlanGameMode() => new(
        "Activar el Modo juego",
        "Mientras juegas, Windows da prioridad al juego y no instala actualizaciones ni muestra notificaciones.",
        "Se puede deshacer en Configuración → Juegos → Modo juego.",
        "Activar",
        [new PlannedItem("Modo juego: activado", 0)]);

    public static ActionResult EnableGameMode(ActionLog log)
    {
        string? error = null;
        try
        {
            Registry.SetValue(GameBarKey, "AutoGameModeEnabled", 1, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            error = ex.Message;
        }
        return Logged(log, "Modo juego", "activado", error);
    }

    private static ActionResult Logged(ActionLog log, string action, string target, string? error)
    {
        log.Write(new ActionLogEntry(DateTime.Now, action, target, error is null, error ?? "hecho"));
        return error is null ? new ActionResult(1, 0, 0, []) : new ActionResult(0, 1, 0, [error]);
    }
}
