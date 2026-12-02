using System.Globalization;
using Microsoft.Data.Sqlite;
using PCHealth.Core.Diagnostics;

namespace PCHealth.Core.History;

public enum HistoryAccess { ReadWrite, Shared, ReadOnly }

/// <summary>
/// Historial en SQLite (<c>%LOCALAPPDATA%\PCHealth\history.db</c>): una medición por día.
/// Si se analiza varias veces el mismo día, la última sustituye a las anteriores.
/// </summary>
public sealed class HistoryStore : IDisposable
{
    private readonly SqliteConnection _db;

    /// <summary>
    /// <c>%LOCALAPPDATA%\PCHealth\history.db</c>, o la ruta de la variable de entorno
    /// <c>PCHEALTH_HISTORY_DB</c> (para pruebas y capturas sin tocar el historial real).
    /// </summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("PCHEALTH_HISTORY_DB") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCHealth", "history.db");

    /// <summary>
    /// Historial del servicio en segundo plano: <c>%ProgramData%\PCHealth\history.db</c> (lo escribe el servicio
    /// y los usuarios solo lo leen), o la ruta de la variable <c>PCHEALTH_SERVICE_DB</c>.
    /// </summary>
    public static string SharedPath =>
        Environment.GetEnvironmentVariable("PCHEALTH_SERVICE_DB") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCHealth", "history.db");

    public string FilePath { get; }

    /// <param name="mode">
    /// <see cref="HistoryAccess.Shared"/> usa el diario clásico en vez de WAL, para que otros usuarios puedan
    /// leerlo sin permiso de escritura en la carpeta; <see cref="HistoryAccess.ReadOnly"/> no crea nada.
    /// </param>
    public HistoryStore(string? path = null, HistoryAccess mode = HistoryAccess.ReadWrite)
    {
        FilePath = path ?? DefaultPath;
        if (mode != HistoryAccess.ReadOnly) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        // Pooling=False: así el archivo se libera al cerrar (los tests lo borran después).
        _db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Pooling = false,
            Mode = mode == HistoryAccess.ReadOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        }.ToString());
        _db.Open();
        if (mode == HistoryAccess.ReadOnly) return;
        Execute($"""
            PRAGMA journal_mode = {(mode == HistoryAccess.Shared ? "DELETE" : "WAL")};
            CREATE TABLE IF NOT EXISTS snapshots (
                id INTEGER PRIMARY KEY,
                day TEXT NOT NULL UNIQUE,
                taken_at TEXT NOT NULL,
                score INTEGER,
                boot_seconds REAL);
            CREATE TABLE IF NOT EXISTS volumes (
                snapshot_id INTEGER NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE,
                drive TEXT NOT NULL, label TEXT NOT NULL, total INTEGER NOT NULL, free INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS smart (
                snapshot_id INTEGER NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE,
                serial TEXT NOT NULL, model TEXT NOT NULL, metric TEXT NOT NULL, value REAL NOT NULL);
            CREATE TABLE IF NOT EXISTS findings (
                snapshot_id INTEGER NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE,
                check_id TEXT NOT NULL, severity INTEGER NOT NULL, title TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS notified (
                key TEXT PRIMARY KEY, day TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_volumes ON volumes(snapshot_id);
            CREATE INDEX IF NOT EXISTS ix_smart ON smart(snapshot_id);
            CREATE INDEX IF NOT EXISTS ix_findings ON findings(snapshot_id);
            PRAGMA foreign_keys = ON;
            """);
    }

    /// <summary>Guarda la medición de su día (sustituye la que hubiera).</summary>
    public void Save(HistorySnapshot s)
    {
        using var tx = _db.BeginTransaction();
        Execute("DELETE FROM snapshots WHERE day = $day", tx, ("$day", Day(s.Day)));
        var id = Convert.ToInt64(Scalar(
            "INSERT INTO snapshots (day, taken_at, score, boot_seconds) VALUES ($day, $at, $score, $boot) RETURNING id", tx,
            ("$day", Day(s.Day)), ("$at", s.TakenAt.ToString("O", CultureInfo.InvariantCulture)),
            ("$score", s.Score), ("$boot", s.BootSeconds)));

        foreach (var v in s.Volumes)
            Execute("INSERT INTO volumes VALUES ($id, $drive, $label, $total, $free)", tx,
                ("$id", id), ("$drive", v.Drive), ("$label", v.Label), ("$total", (long)v.TotalBytes), ("$free", (long)v.FreeBytes));
        foreach (var m in s.Smart)
            Execute("INSERT INTO smart VALUES ($id, $serial, $model, $metric, $value)", tx,
                ("$id", id), ("$serial", m.Serial), ("$model", m.Model), ("$metric", m.Metric), ("$value", m.Value));
        foreach (var f in s.Findings)
            Execute("INSERT INTO findings VALUES ($id, $check, $sev, $title)", tx,
                ("$id", id), ("$check", f.CheckId), ("$sev", (int)f.Severity), ("$title", f.Title));
        tx.Commit();
    }

    /// <summary>Las mediciones desde <paramref name="from"/> (incluido), de la más antigua a la más reciente.</summary>
    public IReadOnlyList<HistorySnapshot> Load(DateOnly from)
    {
        var heads = new List<(long Id, DateOnly Day, DateTime At, int? Score, double? Boot)>();
        using (var cmd = Command("SELECT id, day, taken_at, score, boot_seconds FROM snapshots WHERE day >= $from ORDER BY day", null,
                   ("$from", Day(from))))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                heads.Add((r.GetInt64(0), DateOnly.ParseExact(r.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    r.IsDBNull(3) ? null : r.GetInt32(3), r.IsDBNull(4) ? null : r.GetDouble(4)));
        if (heads.Count == 0) return [];

        var volumes = Group("SELECT snapshot_id, drive, label, total, free FROM volumes", r =>
            new VolumeSample(r.GetString(1), r.GetString(2), (ulong)r.GetInt64(3), (ulong)r.GetInt64(4)));
        var smart = Group("SELECT snapshot_id, serial, model, metric, value FROM smart", r =>
            new SmartSample(r.GetString(1), r.GetString(2), r.GetString(3), r.GetDouble(4)));
        var findings = Group("SELECT snapshot_id, check_id, severity, title FROM findings", r =>
            new FindingSample(r.GetString(1), (Severity)r.GetInt32(2), r.GetString(3)));

        return heads.Select(h => new HistorySnapshot(h.Day, h.At, h.Score, h.Boot,
            volumes.GetValueOrDefault(h.Id, []), smart.GetValueOrDefault(h.Id, []), findings.GetValueOrDefault(h.Id, []))).ToList();
    }

    /// <summary>Si ya hay medición de ese día.</summary>
    public bool Has(DateOnly day) => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM snapshots WHERE day = $day", null, ("$day", Day(day)))) > 0;

    public int Count => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM snapshots", null));

    /// <summary>Anota que un aviso ya se ha notificado. Devuelve false si ya lo estaba.</summary>
    public bool MarkNotified(string key, DateOnly day) =>
        Execute("INSERT OR IGNORE INTO notified (key, day) VALUES ($key, $day)", null, ("$key", key), ("$day", Day(day))) > 0;

    public void Dispose() => _db.Dispose();

    private Dictionary<long, List<T>> Group<T>(string sql, Func<SqliteDataReader, T> map)
    {
        var result = new Dictionary<long, List<T>>();
        using var cmd = Command(sql, null);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = r.GetInt64(0);
            if (!result.TryGetValue(id, out var list)) result[id] = list = [];
            list.Add(map(r));
        }
        return result;
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private SqliteCommand Command(string sql, SqliteTransaction? tx, params (string Name, object? Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private int Execute(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        using var cmd = Command(sql, tx, args);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        using var cmd = Command(sql, tx, args);
        return cmd.ExecuteScalar();
    }
}
