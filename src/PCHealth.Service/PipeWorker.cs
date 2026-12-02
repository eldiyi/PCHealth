using PCHealth.Core.Service;

namespace PCHealth.Service;

/// <summary>Atiende la tubería con nombre mientras el servicio está en marcha.</summary>
public sealed class PipeWorker(RequestHandler handler, ILogger<PipeWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var name = ServiceProtocol.PipeName;
        log.LogInformation("Escuchando en la tubería {Pipe}", name);
        try
        {
            await new ServicePipeServer(name, handler.Handle).RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // FirstPipeInstance: otro proceso ya tiene la tubería (¿otro servicio de PCHealth?).
            log.LogError(ex, "No se pudo crear la tubería {Pipe}", name);
        }
    }
}
