using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

namespace PCHealth.Core.SystemHealth;

/// <summary>Un evento del registro de Windows con sus datos con nombre (EventData).</summary>
/// <param name="Level">1 crítico, 2 error, 3 advertencia, 4 información.</param>
public sealed record EventEntry(int Id, string Provider, DateTime Time, int Level, IReadOnlyDictionary<string, string> Data)
{
    public string? Get(string name) => Data.TryGetValue(name, out var v) ? v : null;

    public long? GetLong(string name)
    {
        var v = Get(name);
        if (v is null) return null;
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null;
        return long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}

/// <summary>Lectura del registro de eventos de Windows.</summary>
public static class EventLogSource
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    /// <summary>
    /// Convierte el XML de un evento. Los datos sin nombre (como en algunos eventos de WHEA)
    /// se guardan como "Data0", "Data1"…
    /// </summary>
    public static EventEntry Parse(string xml)
    {
        var root = XElement.Parse(xml);
        var system = root.Element(Ns + "System")!;
        var provider = (string?)system.Element(Ns + "Provider")?.Attribute("Name") ?? "";
        var id = (int?)system.Element(Ns + "EventID") ?? 0;
        var level = (int?)system.Element(Ns + "Level") ?? 0;
        var time = DateTime.TryParse((string?)system.Element(Ns + "TimeCreated")?.Attribute("SystemTime"),
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToLocalTime()
            : DateTime.MinValue;

        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var container = root.Element(Ns + "EventData") ?? root.Element(Ns + "UserData")?.Elements().FirstOrDefault();
        if (container is not null)
        {
            var i = 0;
            foreach (var d in container.Elements())
            {
                var name = (string?)d.Attribute("Name") ?? (d.Name.LocalName == "Data" ? $"Data{i}" : d.Name.LocalName);
                data[name] = d.Value.Trim();
                i++;
            }
        }
        return new EventEntry(id, provider, time, level, data);
    }

    /// <summary>
    /// Lee los eventos de un registro que cumplen una consulta XPath, del más reciente al más antiguo.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Si el registro necesita permisos de administrador.</exception>
    public static List<EventEntry> Read(string logName, string xpath, int max = 500, CancellationToken ct = default)
    {
        var query = new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true };
        var result = new List<EventEntry>();
        using var reader = new EventLogReader(query);
        while (result.Count < max && reader.ReadEvent() is { } record)
        {
            ct.ThrowIfCancellationRequested();
            using (record)
            {
                try { result.Add(Parse(record.ToXml())); }
                catch (System.Xml.XmlException) { /* evento corrupto: lo saltamos */ }
            }
        }
        return result;
    }

    /// <summary>Filtro XPath "en los últimos N días" (timediff en milisegundos).</summary>
    public static string Since(TimeSpan span) => $"TimeCreated[timediff(@SystemTime) <= {(long)span.TotalMilliseconds}]";
}
