using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace PCHealth.Core.Updates;

/// <summary>Una versión publicada más nueva que la instalada.</summary>
public sealed record UpdateInfo(Version Version, string Tag, string PageUrl, string? MsiUrl);

/// <summary>
/// Mira en las versiones publicadas del repositorio de GitHub si hay una más nueva.
/// Solo se manda una petición a api.github.com sin ningún dato del equipo; si el repositorio
/// no está configurado al compilar (<c>PCHealthRepository</c>) no se hace nada.
/// </summary>
public static class UpdateChecker
{
    /// <summary>La versión de esta compilación (sin el sufijo del commit).</summary>
    public static Version Current { get; } = ParseVersion(
        typeof(UpdateChecker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion)
        ?? typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0);

    public static string CurrentText => Current.ToString(3);

    /// <summary>«propietario/nombre» del repositorio, o null si esta compilación no lo tiene.</summary>
    public static string? Repository { get; } = typeof(UpdateChecker).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "PCHealthRepository")?.Value is { Length: > 0 } repo && repo.Contains('/') ? repo : null;

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (Repository is null) return null;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PCHealth", CurrentText));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct);
        if (!response.IsSuccessStatusCode) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return Newer(json.RootElement, Current);
    }

    /// <summary>La versión de la respuesta de /releases/latest si es más nueva que <paramref name="current"/>.</summary>
    internal static UpdateInfo? Newer(JsonElement release, Version current)
    {
        if (release.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (release.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (ParseVersion(tag) is not { } version || version <= current) return null;

        string? msi = null;
        if (release.TryGetProperty("assets", out var assets))
            foreach (var asset in assets.EnumerateArray())
                if (asset.GetProperty("name").GetString() is { } name && name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                    msi = asset.GetProperty("browser_download_url").GetString();

        var page = release.TryGetProperty("html_url", out var h) ? h.GetString() : null;
        // Solo se abren enlaces de github.com: el texto viene de la red.
        if (page is null || !page.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return null;
        if (msi is not null && !msi.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) msi = null;
        return new UpdateInfo(version, tag, page, msi);
    }

    /// <summary>«v1.2.3», «1.2.3+abc», «1.2» → 1.2.3 / 1.2.0. Null si no es una versión.</summary>
    internal static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V');
        var end = t.IndexOfAny(['+', '-', ' ']);
        if (end >= 0) t = t[..end];
        if (!Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }
}
