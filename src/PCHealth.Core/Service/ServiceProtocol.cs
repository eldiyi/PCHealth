using System.Text.Json;
using PCHealth.Core.Models;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Core.Service;

/// <summary>
/// Protocolo entre la app y el servicio en segundo plano: una línea JSON de petición
/// (<c>{"command":"smart"}</c>) y una línea JSON de respuesta. Solo hay órdenes de lectura.
/// </summary>
public static class ServiceProtocol
{
    public const int Version = 1;
    public const string ServiceName = "PCHealth";
    public const string DefaultPipeName = "PCHealth.Service";

    /// <summary>Para pruebas: otra tubería, y entonces no se exige que el servidor sea un servicio.</summary>
    public const string PipeOverrideVariable = "PCHEALTH_PIPE";

    public const string Status = "status", Smart = "smart", Boot = "boot";

    /// <summary>Longitud máxima de una petición (todas son diminutas).</summary>
    public const int MaxRequestLength = 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string PipeName =>
        Environment.GetEnvironmentVariable(PipeOverrideVariable) is { Length: > 0 } custom ? custom : DefaultPipeName;
}

public sealed record ServiceRequest(string Command);

public sealed record ServiceResponse(bool Ok, JsonElement? Data, string? Error)
{
    public static ServiceResponse Success(object? data) =>
        new(true, JsonSerializer.SerializeToElement(data, ServiceProtocol.Json), null);

    public static ServiceResponse Failure(string error) => new(false, null, error);
}

/// <summary>Estado del servicio (orden <c>status</c>).</summary>
/// <param name="Elevated">Si corre con permisos de administrador (como servicio, LocalSystem).</param>
/// <param name="LastMeasurement">Último día que guardó su medición diaria.</param>
public sealed record ServiceStatus(int ProtocolVersion, string AppVersion, DateTime StartedAt, bool Elevated,
    DateOnly? LastMeasurement, string HistoryPath);

/// <summary>SMART de todos los discos leído por el servicio (orden <c>smart</c>).</summary>
public sealed record ServiceSmart(IReadOnlyList<SmartReport> Reports);

/// <summary>Arranques de los últimos 30 días leídos por el servicio (orden <c>boot</c>).</summary>
public sealed record ServiceBoot(BootPerformance Performance);
