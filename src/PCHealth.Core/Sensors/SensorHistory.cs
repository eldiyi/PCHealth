namespace PCHealth.Core.Sensors;

/// <summary>Últimos minutos de cada sensor, para las gráficas en vivo y para detectar tendencias.</summary>
public sealed class SensorHistory(TimeSpan window)
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, Queue<(DateTime Time, float Value)>> _series = [];
    private readonly object _lock = new();

    public SensorHistory() : this(DefaultWindow) { }

    public TimeSpan Window { get; } = window;

    public SensorSnapshot Latest { get; private set; } = SensorSnapshot.Empty;

    public void Add(SensorSnapshot snapshot)
    {
        lock (_lock)
        {
            Latest = snapshot;
            var limit = snapshot.Time - Window;
            foreach (var r in snapshot.Readings)
            {
                if (!_series.TryGetValue(r.Id, out var q)) _series[r.Id] = q = new Queue<(DateTime, float)>();
                q.Enqueue((snapshot.Time, r.Value));
            }
            foreach (var q in _series.Values)
                while (q.Count > 0 && q.Peek().Time < limit) q.Dequeue();
        }
    }

    /// <summary>Valores del sensor dentro de la ventana, del más antiguo al más reciente.</summary>
    public IReadOnlyList<(DateTime Time, float Value)> Series(string id)
    {
        lock (_lock) return _series.TryGetValue(id, out var q) ? q.ToArray() : [];
    }

    /// <summary>Valores de los últimos <paramref name="span"/>.</summary>
    public IReadOnlyList<float> Recent(string id, TimeSpan span)
    {
        var from = Latest.Time - span;
        return Series(id).Where(p => p.Time >= from).Select(p => p.Value).ToList();
    }

    public (float Min, float Max)? Range(string id)
    {
        var s = Series(id);
        return s.Count == 0 ? null : (s.Min(p => p.Value), s.Max(p => p.Value));
    }
}
