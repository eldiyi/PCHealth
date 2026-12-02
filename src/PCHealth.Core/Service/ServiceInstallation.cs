using System.ComponentModel;
using System.ServiceProcess;

namespace PCHealth.Core.Service;

public enum ServiceState { NotInstalled, Stopped, Starting, Running, Stopping, Unknown }

/// <summary>Si el servicio de Windows está instalado y en marcha (consultarlo no necesita permisos).</summary>
public static class ServiceInstallation
{
    /// <summary>Donde se copia el servicio al instalarlo: solo los administradores pueden cambiar lo que hay ahí.</summary>
    public static string InstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PCHealth", "Servicio");

    public const string ExeName = "PCHealth.Service.exe";

    public static ServiceState Query()
    {
        try
        {
            using var sc = new ServiceController(ServiceProtocol.ServiceName);
            return sc.Status switch
            {
                ServiceControllerStatus.Running => ServiceState.Running,
                ServiceControllerStatus.Stopped => ServiceState.Stopped,
                ServiceControllerStatus.StartPending or ServiceControllerStatus.ContinuePending => ServiceState.Starting,
                ServiceControllerStatus.StopPending or ServiceControllerStatus.PausePending or ServiceControllerStatus.Paused => ServiceState.Stopping,
                _ => ServiceState.Unknown,
            };
        }
        catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: 1060 })
        {
            return ServiceState.NotInstalled; // ERROR_SERVICE_DOES_NOT_EXIST
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return ServiceState.Unknown;
        }
    }

    public static string Describe(ServiceState state) => state switch
    {
        ServiceState.NotInstalled => "no instalado",
        ServiceState.Stopped => "instalado pero detenido",
        ServiceState.Starting => "arrancando",
        ServiceState.Running => "en marcha",
        ServiceState.Stopping => "deteniéndose",
        _ => "estado desconocido",
    };
}
