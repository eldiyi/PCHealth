namespace PCHealth.Core.History;

/// <summary>
/// Junta el historial del usuario (lo que guarda la app al abrirla) con el del servicio
/// (una medición al día aunque nadie abra PCHealth). Un día que está en los dos se queda con
/// la puntuación y los hallazgos de la app, y con los datos SMART del servicio, que los lee
/// con más permisos.
/// </summary>
public static class HistoryMerge
{
    public static IReadOnlyList<HistorySnapshot> Merge(IReadOnlyList<HistorySnapshot> user, IReadOnlyList<HistorySnapshot> service)
    {
        if (service.Count == 0) return user;
        var byDay = service.ToDictionary(s => s.Day);
        foreach (var u in user)
            byDay[u.Day] = byDay.TryGetValue(u.Day, out var s) ? Combine(u, s) : u;
        return byDay.Values.OrderBy(s => s.Day).ToList();
    }

    internal static HistorySnapshot Combine(HistorySnapshot user, HistorySnapshot service)
    {
        var smart = service.Smart
            .Concat(user.Smart.Where(u => !service.Smart.Any(s => s.Serial == u.Serial && s.Metric == u.Metric)))
            .ToList();
        var volumes = user.Volumes
            .Concat(service.Volumes.Where(s => !user.Volumes.Any(u => u.Drive.Equals(s.Drive, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        return user with
        {
            Score = user.Score ?? service.Score,
            BootSeconds = user.BootSeconds ?? service.BootSeconds,
            Volumes = volumes,
            Smart = smart,
        };
    }
}
