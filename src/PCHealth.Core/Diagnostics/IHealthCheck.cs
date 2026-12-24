namespace PCHealth.Core.Diagnostics;

/// <summary>Agrupación de las comprobaciones en la interfaz.</summary>
public enum DiagnosticCategory { Discos, Almacenamiento, Memoria, Espacio, Arranque, Aplicaciones, Sistema, Seguridad }

/// <summary>Una comprobación del diagnóstico. Debe ser de solo lectura y respetar la cancelación.</summary>
public interface IHealthCheck
{
    /// <summary>Identificador estable (p. ej. "storage.config").</summary>
    string Id { get; }

    /// <summary>Nombre para mostrar ("Configuración del almacenamiento").</summary>
    string Name { get; }

    DiagnosticCategory Category { get; }

    /// <summary>Si es true y no somos administrador, el runner la omite en vez de ejecutarla.</summary>
    bool RequiresAdmin { get; }

    /// <summary>Tiempo límite propio; null = el del runner.</summary>
    TimeSpan? Timeout => null;

    /// <summary>
    /// Recorre muchas carpetas: se ejecuta con prioridad baja de CPU y de disco
    /// (<see cref="Performance.LowPriority"/>) para no ralentizar el equipo mientras se usa.
    /// </summary>
    bool RunsInBackground => false;

    Task<IReadOnlyList<Finding>> RunAsync(DiagnosticContext ctx, CancellationToken ct);
}

/// <summary>Base para comprobaciones rápidas que solo miran los datos ya recogidos.</summary>
public abstract class SyncHealthCheck : IHealthCheck
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract DiagnosticCategory Category { get; }
    public virtual bool RequiresAdmin => false;

    protected abstract IEnumerable<Finding> Evaluate(DiagnosticContext ctx);

    public Task<IReadOnlyList<Finding>> RunAsync(DiagnosticContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<Finding>>(Evaluate(ctx).ToList());
    }
}
