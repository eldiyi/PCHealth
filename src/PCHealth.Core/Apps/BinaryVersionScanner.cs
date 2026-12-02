using System.Text;
using System.Text.Json;

namespace PCHealth.Core.Apps;

/// <summary>Versiones encontradas dentro de un ejecutable.</summary>
public sealed record BinaryVersions(string? Chromium, string? Electron);

/// <summary>
/// Busca las cadenas "Chrome/152.0.7977.169" y "Electron/44.11.4" dentro de un ejecutable de
/// Electron (forman parte del user agent que lleva compilado). Leer un .exe de 200 MB tarda
/// ~1,5 s, así que el resultado se guarda en caché por ruta, tamaño y fecha.
/// </summary>
public sealed class BinaryVersionScanner
{
    private static readonly byte[] ChromeMarker = "Chrome/"u8.ToArray();
    private static readonly byte[] ElectronMarker = "Electron/"u8.ToArray();
    private const int BufferSize = 4 << 20;
    private const int Overlap = 64;

    private readonly string? _cachePath;
    private readonly Dictionary<string, CacheEntry> _cache;
    private bool _dirty;

    private sealed record CacheEntry(long Length, long LastWriteTicks, string? Chromium, string? Electron);

    /// <param name="cachePath">Archivo JSON de caché, o null para no usar caché.</param>
    public BinaryVersionScanner(string? cachePath)
    {
        _cachePath = cachePath;
        _cache = LoadCache(cachePath);
    }

    public static string DefaultCachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCHealth", "chromium-versions.json");

    public BinaryVersions Scan(string path, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        var key = path.ToUpperInvariant();
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var hit) && hit.Length == info.Length && hit.LastWriteTicks == info.LastWriteTimeUtc.Ticks)
                return new BinaryVersions(hit.Chromium, hit.Electron);
        }

        var result = ScanFile(path, ct);
        lock (_cache)
        {
            _cache[key] = new CacheEntry(info.Length, info.LastWriteTimeUtc.Ticks, result.Chromium, result.Electron);
            _dirty = true;
        }
        return result;
    }

    /// <summary>Lee el archivo por bloques hasta encontrar las dos versiones (o llegar al final).</summary>
    public static BinaryVersions ScanFile(string path, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1 << 16, FileOptions.SequentialScan);
        return ScanStream(fs, ct);
    }

    internal static BinaryVersions ScanStream(Stream stream, CancellationToken ct = default)
    {
        string? chromium = null, electron = null;
        var buffer = new byte[BufferSize + Overlap];
        var carry = 0;
        int read;
        while ((read = stream.Read(buffer, carry, BufferSize)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            var span = buffer.AsSpan(0, carry + read);
            chromium ??= FindVersion(span, ChromeMarker, parts: 4);
            electron ??= FindVersion(span, ElectronMarker, parts: 3);
            if (chromium is not null && electron is not null) break;

            // Los últimos bytes pasan al principio del siguiente bloque: una cadena partida entre
            // dos bloques también se encuentra.
            carry = Math.Min(Overlap, span.Length);
            span[^carry..].CopyTo(buffer);
        }
        return new BinaryVersions(chromium, electron);
    }

    /// <summary>Busca "Marcador/1.2.3[.4]" con exactamente <paramref name="parts"/> números.</summary>
    private static string? FindVersion(ReadOnlySpan<byte> data, ReadOnlySpan<byte> marker, int parts)
    {
        var offset = 0;
        while (true)
        {
            var idx = data[offset..].IndexOf(marker);
            if (idx < 0) return null;
            var start = offset + idx + marker.Length;
            var end = start;
            while (end < data.Length && end - start < 24 && (data[end] is >= (byte)'0' and <= (byte)'9' || data[end] == '.'))
                end++;
            var candidate = Encoding.ASCII.GetString(data[start..end]).TrimEnd('.');
            var numbers = candidate.Split('.');
            if (numbers.Length == parts && numbers.All(n => n.Length is > 0 and <= 5) && numbers[0] != "0")
                return candidate;
            offset = start;
        }
    }

    public void Save()
    {
        if (_cachePath is null || !_dirty) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            lock (_cache)
            {
                File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache));
                _dirty = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // La caché es una optimización: si no se puede guardar, la próxima vez se vuelve a leer.
        }
    }

    private static Dictionary<string, CacheEntry> LoadCache(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return [];
    }
}
