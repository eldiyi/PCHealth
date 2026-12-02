using System.Text.Json;

namespace PCHealth.Core.Apps;

/// <summary>Aplicaciones de escritorio que tienen una versión web equivalente (lista incluida en el programa).</summary>
public static class WebAlternatives
{
    private sealed record Entry(string[] Match, string Name, string Url, string? Note);

    private static readonly Lazy<IReadOnlyList<Entry>> Entries = new(Load);

    private static IReadOnlyList<Entry> Load()
    {
        using var stream = typeof(WebAlternatives).Assembly.GetManifestResourceStream("PCHealth.Core.Apps.web-alternatives.json");
        if (stream is null) return [];
        return JsonSerializer.Deserialize<List<Entry>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
    }

    /// <summary>
    /// La alternativa web para una aplicación, buscando las palabras clave en su nombre. Las
    /// entradas sin URL marcan apps que no tienen versión web (para no adivinar).
    /// </summary>
    public static WebAlternative? For(string appName)
    {
        var entry = Entries.Value.FirstOrDefault(e => e.Match.Any(m => appName.Contains(m, StringComparison.OrdinalIgnoreCase)));
        return entry is { Url.Length: > 0 } ? new WebAlternative(entry.Name, entry.Url, entry.Note) : null;
    }
}
