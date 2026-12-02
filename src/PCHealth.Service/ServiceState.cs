namespace PCHealth.Service;

/// <summary>Lo que comparten los dos trabajos del servicio.</summary>
public sealed class ServiceState
{
    public DateTime StartedAt { get; } = DateTime.Now;
    public DateOnly? LastMeasurement { get; set; }
}
