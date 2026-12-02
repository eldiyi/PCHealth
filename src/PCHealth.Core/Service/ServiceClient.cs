using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PCHealth.Core.SystemHealth;
using PCHealth.Core.Models;

namespace PCHealth.Core.Service;

/// <summary>
/// Cliente del servicio en segundo plano. Si el servicio no está instalado o no responde,
/// todas las llamadas devuelven null enseguida y la app sigue con lo que pueda leer ella.
/// </summary>
/// <param name="requireServiceSession">
/// Exige que el servidor esté en la sesión 0 (la de los servicios). Un programa normal no puede
/// crear procesos ahí, así que nadie puede hacerse pasar por el servicio para dar datos falsos.
/// </param>
public sealed class ServiceClient(string pipeName, bool requireServiceSession, TimeSpan? connectTimeout = null)
{
    public static ServiceClient Default { get; } = new(ServiceProtocol.PipeName,
        requireServiceSession: ServiceProtocol.PipeName == ServiceProtocol.DefaultPipeName);

    private readonly int _connectMs = (int)(connectTimeout ?? TimeSpan.FromMilliseconds(250)).TotalMilliseconds;

    /// <summary>Lo que tarda como mucho una respuesta (leer SMART de varios discos lleva un momento).</summary>
    public static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(15);

    public string PipeName => pipeName;

    /// <summary>El último error, para mostrar por qué no se ha podido hablar con el servicio.</summary>
    public string? LastError { get; private set; }

    public ServiceStatus? TryGetStatus() => TryRequest<ServiceStatus>(ServiceProtocol.Status);

    public IReadOnlyList<SmartReport>? TryGetSmart() => TryRequest<ServiceSmart>(ServiceProtocol.Smart)?.Reports;

    public BootPerformance? TryGetBoot() => TryRequest<ServiceBoot>(ServiceProtocol.Boot)?.Performance;

    public T? TryRequest<T>(string command) where T : class
    {
        try
        {
            var data = Request(command);
            LastError = null;
            return data?.Deserialize<T>(ServiceProtocol.Json);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or JsonException
                                       or UnauthorizedAccessException or ServiceException)
        {
            LastError = ex is TimeoutException ? "El servicio no está en marcha" : ex.Message;
            return null;
        }
    }

    private JsonElement? Request(string command)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(_connectMs);
        if (requireServiceSession && ServerSession(pipe.SafePipeHandle) != 0)
            throw new ServiceException("La tubería no la ha creado el servicio de PCHealth");

        using var cts = new CancellationTokenSource(ResponseTimeout);
        var request = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new ServiceRequest(command), ServiceProtocol.Json) + "\n");
        pipe.WriteAsync(request, cts.Token).AsTask().GetAwaiter().GetResult();
        pipe.Flush();

        using var reader = new StreamReader(pipe, Encoding.UTF8);
        var line = reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult()
                   ?? throw new ServiceException("El servicio ha cerrado la conexión sin responder");
        var response = JsonSerializer.Deserialize<ServiceResponse>(line, ServiceProtocol.Json)
                       ?? throw new ServiceException("Respuesta vacía del servicio");
        if (!response.Ok) throw new ServiceException(response.Error ?? "Error del servicio");
        return response.Data;
    }

    private static uint ServerSession(SafePipeHandle handle) =>
        GetNamedPipeServerSessionId(handle, out var session) ? session : uint.MaxValue;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint serverSessionId);
}

public sealed class ServiceException(string message) : Exception(message);
