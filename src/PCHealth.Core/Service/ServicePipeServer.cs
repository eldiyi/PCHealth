using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace PCHealth.Core.Service;

/// <summary>
/// Servidor de la tubería con nombre. Atiende varias conexiones a la vez; cada una es
/// una petición y una respuesta. Los errores de una conexión no afectan a las demás.
/// </summary>
public sealed class ServicePipeServer(string pipeName, Func<string, CancellationToken, object?> handler, PipeSecurity? security = null)
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Quién puede usar la tubería: el sistema, los administradores y quien ha iniciado sesión
    /// en el equipo (no por red). La cuenta que crea la tubería necesita crear más instancias.
    /// </summary>
    public static PipeSecurity DefaultSecurity()
    {
        var s = new PipeSecurity();
        using var me = WindowsIdentity.GetCurrent();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return s;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            // FirstPipeInstance: si otro proceso ya ha creado la tubería, falla en vez de compartirla.
            var server = Create(first);
            first = false;
            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await server.DisposeAsync().ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                throw;
            }
            _ = Task.Run(() => HandleAsync(server, ct), CancellationToken.None);
        }
    }

    private NamedPipeServerStream Create(bool first)
    {
        var options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, options, 0, 0, security ?? DefaultSecurity());
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        ServiceResponse response;
        try
        {
            var line = await ReadLineAsync(pipe, timeout.Token).ConfigureAwait(false);
            var request = JsonSerializer.Deserialize<ServiceRequest>(line, ServiceProtocol.Json);
            response = request?.Command is { Length: > 0 } command
                ? ServiceResponse.Success(handler(command, ct))
                : ServiceResponse.Failure("Petición vacía");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            response = ServiceResponse.Failure(ex.Message);
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, ServiceProtocol.Json) + "\n");
            await pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
            pipe.WaitForPipeDrain();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // El cliente se ha ido: no pasa nada.
        }
    }

    /// <summary>Lee hasta el salto de línea, con un límite de tamaño para no aceptar basura sin fin.</summary>
    internal static async Task<string> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[ServiceProtocol.MaxRequestLength + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length, 1), ct).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer[length] == (byte)'\n') return Encoding.UTF8.GetString(buffer, 0, length);
            length += read;
        }
        if (length >= buffer.Length) throw new InvalidDataException("Petición demasiado larga");
        return Encoding.UTF8.GetString(buffer, 0, length);
    }
}
