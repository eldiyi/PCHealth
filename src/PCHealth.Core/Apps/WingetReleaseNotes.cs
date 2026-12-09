using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PCHealth.Core.Apps;

/// <summary>Lo que trae la versión nueva según su ficha de winget: un resumen corto, el enlace a las notas completas y la fecha.</summary>
/// <param name="Lines">Las novedades más importantes, ya limpias (sin autores, números de petición ni dependencias).</param>
/// <param name="More">Cuántas líneas más hay en las notas completas.</param>
public sealed record WingetReleaseNotes(IReadOnlyList<string> Lines, int More, string? Url, DateTime? ReleaseDate)
{
    public bool IsEmpty => Lines.Count == 0;
}

/// <summary>
/// Lee la ficha de un programa con <c>winget show</c>. Las etiquetas salen en el idioma de winget (inglés o español),
/// así que se reconocen las dos. Las notas las escribe el fabricante y suelen estar en inglés.
/// </summary>
public static partial class WingetReleaseNotesReader
{
    public const int MaxLines = 8;

    public static async Task<WingetReleaseNotes?> ReadAsync(string id, CancellationToken ct = default)
    {
        if (!WingetUpdates.IsSafeId(id)) return null;
        var psi = new ProcessStartInfo("winget")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "show", "--id", id, "--exact", "--source", "winget", "--disable-interactivity" }) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var output = p.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = p.StandardError.ReadToEndAsync(timeout.Token);
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            return Parse(await output);
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Saca de la ficha las notas de la versión, su enlace y la fecha de publicación.</summary>
    public static WingetReleaseNotes Parse(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        var notes = new List<string>();
        string? url = null;
        DateTime? date = null;
        var inNotes = false;
        foreach (var line in lines)
        {
            var top = line.Length > 0 && !char.IsWhiteSpace(line[0]);
            var (key, value) = SplitKey(line);
            if (top)
            {
                inNotes = false;
                if (key is null) continue;
                if (IsNotesUrlKey(key)) url = SafeUrl(value);
                else if (IsNotesKey(key))
                {
                    inNotes = true;
                    if (value.Length > 0) notes.Add(value);
                }
                continue;
            }
            if (inNotes) notes.Add(line.Trim());
            else if (key is not null && IsDateKey(key) &&
                     DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                date = d;
        }
        var clean = Summarize(notes);
        return new WingetReleaseNotes(clean.Take(MaxLines).ToList(), Math.Max(0, clean.Count - MaxLines), url, date);
    }

    /// <summary>
    /// Deja solo lo que le importa a quien usa el programa: fuera líneas vacías, «What's Changed», actualizaciones de
    /// dependencias, autores (by @x) y números de petición (in #123). Las viñetas se unifican.
    /// </summary>
    public static List<string> Summarize(IEnumerable<string> notes)
    {
        var result = new List<string>();
        var skipSection = false;
        foreach (var raw in notes)
        {
            var line = MarkdownLink().Replace(raw.Trim(), "$1").Replace("**", "").Replace("`", "");
            line = Credits().Replace(line, "").Trim();
            if (line.Length == 0 || Noise().IsMatch(line)) continue;

            var bullet = line[0] is '-' or '*' or '•';
            // Fuera viñetas, almohadillas de título y emojis del principio («✨ Features» → «Features»).
            var text = (bullet ? line[1..] : line).TrimStart().TrimStart('#', ' ');
            var start = 0;
            while (start < text.Length && !char.IsLetterOrDigit(text[start]) && text[start] is not ('(' or '[' or '"' or '«')) start++;
            text = text[start..];
            if (text.Length == 0) continue;
            if (!bullet)
            {
                // Un título de sección: las de dependencias o tareas internas se saltan enteras.
                skipSection = Internal().IsMatch(text);
                if (skipSection) continue;
            }
            else if (skipSection || InternalChange().IsMatch(text)) continue;

            if (text.Length > 220) text = text[..217].TrimEnd() + "…";
            result.Add(bullet ? "• " + text : text);
        }
        // Un título sin nada debajo (porque lo de debajo era interno) no dice nada.
        static bool IsTitle(string l) => !l.StartsWith("• ") && l.Length < 40 && !l.EndsWith('.');
        for (var i = result.Count - 1; i >= 0; i--)
            if (IsTitle(result[i]) && (i == result.Count - 1 || IsTitle(result[i + 1])))
                result.RemoveAt(i);
        return result;
    }

    private static (string? Key, string Value) SplitKey(string line)
    {
        var i = line.IndexOf(':');
        if (i <= 0 || line.AsSpan(0, i).Contains("://", StringComparison.Ordinal)) return (null, line.Trim());
        // «Release Notes Url: https://…»: los dos puntos de la clave van seguidos de espacio o fin de línea.
        if (i + 1 < line.Length && line[i + 1] != ' ') return (null, line.Trim());
        return (line[..i].Trim(), line[(i + 1)..].Trim());
    }

    private static bool IsNotesKey(string key) =>
        key.Equals("Release Notes", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("Notas de la versi", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("Notas de versi", StringComparison.OrdinalIgnoreCase);

    private static bool IsNotesUrlKey(string key) =>
        key.Contains("url", StringComparison.OrdinalIgnoreCase) &&
        (key.Contains("Release Notes", StringComparison.OrdinalIgnoreCase) || key.Contains("notas", StringComparison.OrdinalIgnoreCase));

    private static bool IsDateKey(string key) =>
        key.Equals("Release Date", StringComparison.OrdinalIgnoreCase) || key.StartsWith("Fecha de", StringComparison.OrdinalIgnoreCase);

    /// <summary>Solo enlaces web: nada de rutas locales ni otros esquemas que pudieran ejecutar algo al abrirlos.</summary>
    public static string? SafeUrl(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? u.AbsoluteUri : null;

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\s+(by\s+@[\w-]+(\s+and\s+@[\w-]+)*)?(\s+in\s+(#\d+|https?://\S+))?\s*$|\s+by\s+@[\w-]+(\s+and\s+@[\w-]+)*", RegexOptions.IgnoreCase)]
    private static partial Regex Credits();

    [GeneratedRegex(@"^(what'?s changed|full changelog|new contributors|\*\*full changelog|changes since)\b|^-{3,}$|^[^\p{L}\p{N}]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    /// <summary>Títulos de sección que no interesan a quien usa el programa.</summary>
    [GeneratedRegex(@"\b(dependenc(y|ies)|chores?|ci|docs?|documentation|tests?|refactor(ing)?|internal|maintenance)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Internal();

    /// <summary>Cambios internos sueltos: «chore(deps): …», «bump x from 1 to 2».</summary>
    [GeneratedRegex(@"^(chore|build|ci|test|docs|refactor)(\([^)]*\))?!?:|\bbump(s|ed)?\b.*\bfrom\b.*\bto\b", RegexOptions.IgnoreCase)]
    private static partial Regex InternalChange();
}
