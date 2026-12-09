using System.Diagnostics;
using System.Management;
using PCHealth.Core.Smart;

namespace PCHealth.Core.Actions;

/// <summary>Cómo ha ido pedir un punto de restauración.</summary>
public enum RestorePointOutcome
{
    /// <summary>Se ha creado uno nuevo.</summary>
    Created = 0,
    /// <summary>No hacía falta: Windows ya tiene uno de hace menos de un día (y no deja crear otro tan seguido).</summary>
    RecentExists = 2,
    /// <summary>La protección del sistema está desactivada en la unidad de Windows.</summary>
    Disabled = 3,
    /// <summary>Se canceló la petición de permisos de administrador.</summary>
    Cancelled = 4,
    Failed = 1,
}

public sealed record RestorePointResult(RestorePointOutcome Outcome, DateTime? When, string Message)
{
    /// <summary>Hay un punto al que volver: el nuevo o uno reciente.</summary>
    public bool Ok => Outcome is RestorePointOutcome.Created or RestorePointOutcome.RecentExists;
}

/// <summary>
/// Puntos de restauración de Windows: antes de quitar programas del inicio, desinstalar, actualizar o cambiar ajustes,
/// se puede guardar el estado del sistema para volver atrás desde «Crear un punto de restauración» → «Restaurar sistema».
/// Crear uno necesita permisos de administrador; sin ellos se pide la elevación para este único paso.
/// </summary>
public static class RestorePoints
{
    /// <summary>Windows no crea otro si ya hay uno de hace menos de esto (valor por defecto del sistema).</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromHours(24);

    /// <summary>Argumento con el que la app se relanza como administrador solo para crear el punto.</summary>
    public const string ElevatedArgument = "--crear-punto-restauracion";

    private const int BeginSystemChange = 100, ModifySettings = 12, ErrorServiceDisabled = 1058;

    /// <summary>Crea el punto (o reutiliza uno reciente). Debe llamarse como administrador.</summary>
    public static RestorePointResult CreateAsAdmin(string description, DateTime now)
    {
        try
        {
            var latest = Latest();
            if (Decide(latest, now) is { } recent) return recent;

            using var cls = new ManagementClass(@"\\.\root\default", "SystemRestore", null);
            using var args = cls.GetMethodParameters("CreateRestorePoint");
            args["Description"] = Describe(description);
            args["RestorePointType"] = ModifySettings;
            args["EventType"] = BeginSystemChange;
            using var output = cls.InvokeMethod("CreateRestorePoint", args, null);
            var code = Convert.ToInt32(output?["ReturnValue"] ?? -1);
            if (code == ErrorServiceDisabled) return Disabled();
            if (code != 0) return new(RestorePointOutcome.Failed, null, $"Windows respondió con el código {code}.");

            // Si había uno reciente Windows contesta «bien» sin crear nada: se comprueba que de verdad hay uno nuevo.
            var after = Latest();
            return after is { } t && t > (latest ?? DateTime.MinValue)
                ? new(RestorePointOutcome.Created, t, "Punto de restauración creado.")
                : Decide(after, now) ?? new(RestorePointOutcome.Failed, null, "Windows no ha creado el punto de restauración.");
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.NotFound or ManagementStatus.InvalidClass)
        {
            return Disabled();
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return new(RestorePointOutcome.Failed, null, ex.Message);
        }
    }

    /// <summary>
    /// Desde la app: si ya somos administrador se crea aquí mismo; si no, se relanza <paramref name="exePath"/> elevado
    /// con <see cref="ElevatedArgument"/> y se lee el resultado de su código de salida.
    /// </summary>
    public static async Task<RestorePointResult> CreateAsync(string description, string exePath, ActionLog log)
    {
        RestorePointResult result;
        if (SmartReader.IsAdministrator()) result = await Task.Run(() => CreateAsAdmin(description, DateTime.Now));
        else
        {
            try
            {
                var psi = new ProcessStartInfo(exePath) { UseShellExecute = true, Verb = "runas" };
                psi.ArgumentList.Add(ElevatedArgument);
                psi.ArgumentList.Add(description);
                using var p = Process.Start(psi) ?? throw new InvalidOperationException("no se pudo iniciar");
                await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(5));
                result = FromExitCode(p.ExitCode);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                result = new(RestorePointOutcome.Cancelled, null, "Se canceló la petición de permisos.");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
            {
                result = new(RestorePointOutcome.Failed, null, ex.Message);
            }
        }
        log.Write(new ActionLogEntry(DateTime.Now, "Punto de restauración", description, result.Ok, result.Message));
        return result;
    }

    /// <summary>Lo que devuelve el proceso elevado (su código de salida es el <see cref="RestorePointOutcome"/>).</summary>
    public static RestorePointResult FromExitCode(int code) => code switch
    {
        (int)RestorePointOutcome.Created => new(RestorePointOutcome.Created, DateTime.Now, "Punto de restauración creado."),
        (int)RestorePointOutcome.RecentExists => new(RestorePointOutcome.RecentExists, null,
            "Windows ya tiene un punto de restauración de hace menos de un día; se puede volver a ese."),
        (int)RestorePointOutcome.Disabled => Disabled(),
        _ => new(RestorePointOutcome.Failed, null, "No se ha podido crear el punto de restauración."),
    };

    /// <summary>Si hay uno de hace menos de <see cref="MinInterval"/>, sirve ese y no se intenta crear otro.</summary>
    public static RestorePointResult? Decide(DateTime? latest, DateTime now)
        => latest is { } t && now - t < MinInterval && now >= t
            ? new(RestorePointOutcome.RecentExists, t, $"Ya hay un punto de restauración de hace {Ago(now - t)}; se puede volver a ese.")
            : null;

    private static string Ago(TimeSpan span) => span.TotalMinutes < 90
        ? $"{Math.Max(1, (int)span.TotalMinutes)} min"
        : $"{(int)span.TotalHours} h";

    /// <summary>El punto de restauración más reciente; null si no hay ninguno.</summary>
    private static DateTime? Latest()
    {
        using var searcher = new ManagementObjectSearcher(@"\\.\root\default", "SELECT CreationTime FROM SystemRestore");
        DateTime? latest = null;
        foreach (var o in searcher.Get().Cast<ManagementObject>())
            using (o)
                if (o["CreationTime"] is string s && ManagementDateTimeConverter.ToDateTime(s) is var t && (latest is null || t > latest))
                    latest = t;
        return latest;
    }

    private static RestorePointResult Disabled() => new(RestorePointOutcome.Disabled, null,
        "La protección del sistema está desactivada en la unidad de Windows. Se activa en «Crear un punto de restauración» → Configurar.");

    /// <summary>Windows corta la descripción a 256 caracteres; se deja corta y legible en «Restaurar sistema».</summary>
    public static string Describe(string description)
    {
        var d = $"PCHealth: {description}".ReplaceLineEndings(" ");
        return d.Length <= 120 ? d : d[..117] + "…";
    }
}
