using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.History;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Service;

/// <summary>
/// Guarda una medición al día (volúmenes, SMART y último arranque) en el historial compartido,
/// aunque nadie abra PCHealth. Empieza un poco después de arrancar y lo comprueba cada hora.
/// </summary>
public sealed class DailyMeasurementWorker(ServiceState state, ILogger<DailyMeasurementWorker> log) : BackgroundService
{
    /// <summary>Espera inicial: deja que el equipo termine de arrancar (y que Windows anote el arranque).</summary>
    private static TimeSpan InitialDelay =>
        TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("PCHEALTH_SERVICE_DELAY_SECONDS"), out var s) ? s : 120);

    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken);
            using var timer = new PeriodicTimer(CheckEvery);
            do
            {
                try
                {
                    await Task.Run(MeasureIfNeeded, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError(ex, "No se pudo guardar la medición diaria");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void MeasureIfNeeded()
    {
        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        var path = HistoryStore.SharedPath;
        SharedFolder.Prepare(Path.GetDirectoryName(Path.GetFullPath(path))!, log);
        using var store = new HistoryStore(path, HistoryAccess.Shared);
        if (store.Has(today))
        {
            state.LastMeasurement = today;
            return;
        }

        var ctx = DiagnosticContext.Collect(useService: false);
        var snapshot = HistoryRecorder.Hardware(ctx, now, LastBootSeconds());
        store.Save(snapshot);
        state.LastMeasurement = today;
        log.LogInformation("Medición del {Day} guardada: {Volumes} volúmenes, {Smart} valores SMART", today, snapshot.Volumes.Count, snapshot.Smart.Count);
    }

    private double? LastBootSeconds()
    {
        try
        {
            return BootAnalysis.Read(TimeSpan.FromDays(3)).Latest is { } b ? b.MainPathMs / 1000.0 : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Diagnostics.Eventing.Reader.EventLogException or InvalidOperationException)
        {
            log.LogWarning("No se pudo leer el registro de arranques: {Error}", ex.Message);
            return null;
        }
    }
}
