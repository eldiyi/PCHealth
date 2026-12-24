using System.Text.RegularExpressions;

namespace PCHealth.Core.Actions;

/// <summary>Una carpeta que ha dejado un programa al desinstalarse.</summary>
public sealed record Leftover(string Path, long Bytes);

/// <summary>
/// Lo que se queda en el disco tras desinstalar un programa: carpetas con su nombre en AppData, ProgramData y
/// Archivos de programa. Se es prudente: solo se proponen carpetas cuyo nombre es el del programa (o su carpeta de
/// instalación), nunca la del fabricante entera, ni carpetas generales, ni nada que use otro programa instalado.
/// Se envían a la Papelera, así que se pueden recuperar.
/// </summary>
public static partial class UninstallLeftovers
{
    /// <summary>Nombres de carpeta que nunca son «restos» de un programa aunque coincidan.</summary>
    private static readonly HashSet<string> Protected =
    [
        "microsoft", "windows", "commonfiles", "packages", "packagecache", "temp", "tmp", "programs", "windowsapps",
        "appdata", "local", "roaming", "locallow", "desktop", "documents", "downloads", "system32", "syswow64",
        "installer", "drivers", "crashdumps", "cache", "caches", "logs", "data", "config", "settings", "update",
        "updater", "google", "intel", "amd", "nvidia", "nvidiacorporation", "realtek", "dotnet", "nuget", "npm",
        "java", "oracle", "mozilla", "adobe", "apple", "pchealth", "windowspowershell", "internetexplorer",
    ];

    /// <summary>Las carpetas donde los programas guardan sus cosas (las que existen en este equipo).</summary>
    public static IReadOnlyList<string> Roots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] all =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            local,
            local.Length > 0 ? Path.Combine(local, "Programs") : "",
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ];
        return all.Where(r => r.Length > 0 && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Busca en el disco los restos de un programa que ya no está instalado y mide lo que ocupan.</summary>
    public static IReadOnlyList<Leftover> Find(InstalledProgram gone, CancellationToken ct = default)
    {
        var installed = Uninstallers.ReadAll();
        var paths = FindCandidates(gone, installed, Roots(), ListDirectories);
        var result = new List<Leftover>();
        foreach (var p in paths)
        {
            ct.ThrowIfCancellationRequested();
            result.Add(new Leftover(p, CacheCleaner.SizeOf(p)));
        }
        return result;
    }

    public static ActionPlan Plan(string programName, IReadOnlyList<Leftover> leftovers) => new(
        $"Enviar a la Papelera los restos de «{programName}»",
        "Son carpetas que el desinstalador ha dejado en el disco: ajustes, cachés y archivos del programa. " +
        "Si vuelves a instalarlo, empezará como nuevo.",
        "Se pueden recuperar desde la Papelera (clic derecho → Restaurar).",
        "Enviar a la Papelera",
        leftovers.Select(l => new PlannedItem(l.Path, l.Bytes)).ToList());

    /// <summary>
    /// Las carpetas candidatas, sin tocar el disco (las carpetas se piden a <paramref name="listDirs"/>):
    /// en cada raíz, las que se llaman como el programa, y dentro de la del fabricante, las que se llaman como el programa.
    /// </summary>
    internal static IReadOnlyList<string> FindCandidates(InstalledProgram gone, IReadOnlyList<InstalledProgram> installed,
        IReadOnlyList<string> roots, Func<string, IEnumerable<string>> listDirs)
    {
        // Lo de Microsoft (Office, OneDrive…) comparte carpetas entre productos y con Windows: no se toca.
        if (gone.Publisher?.TrimStart().StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) == true) return [];
        var others = installed.Where(p => !SameProgram(p, gone)).ToList();
        var keys = KeysOf(gone, roots);
        foreach (var other in others) keys.ExceptWith(KeysOf(other, roots));
        if (keys.Count == 0) return [];

        var publisher = PublisherKey(gone.Publisher);
        var found = new List<string>();
        foreach (var root in roots)
        foreach (var dir in listDirs(root))
        {
            var key = Key(Path.GetFileName(dir));
            if (keys.Contains(key)) found.Add(dir);
            else if (publisher is not null && key == publisher)
                found.AddRange(listDirs(dir).Where(sub => keys.Contains(Key(Path.GetFileName(sub)))));
        }

        // Nada que contenga la carpeta de otro programa instalado (o su desinstalador).
        var otherPaths = others.SelectMany(o => new[] { o.InstallLocation, Uninstallers.Executable(o.UninstallCommand) })
            .Where(p => p is { Length: > 0 }).Select(p => Full(p!)).ToList();
        return found
            .Where(d => !roots.Any(r => Same(Full(r), Full(d))))
            .Where(d => !otherPaths.Any(o => IsInside(o, Full(d))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Los nombres de carpeta que identifican a un programa.</summary>
    internal static HashSet<string> KeysOf(InstalledProgram p, IReadOnlyList<string> roots)
    {
        var keys = new HashSet<string>();
        var name = Key(p.Name);
        if (name.Length >= 4) keys.Add(name);
        // «Mozilla Firefox» de Mozilla: «Firefox».
        if (PublisherKey(p.Publisher) is { } pub && name.StartsWith(pub, StringComparison.Ordinal) && name.Length - pub.Length >= 4)
            keys.Add(name[pub.Length..]);
        // La carpeta donde estaba instalado (de InstallLocation o del desinstalador), si está en una de las raíces.
        foreach (var dir in new[] { p.InstallLocation, Path.GetDirectoryName(Uninstallers.Executable(p.UninstallCommand) ?? "") })
        {
            if (dir is not { Length: > 0 }) continue;
            var full = Full(dir);
            if (!roots.Any(r => IsInside(full, Full(r)) && !Same(full, Full(r)))) continue;
            var folder = Key(Path.GetFileName(full));
            if (folder.Length >= 3) keys.Add(folder);
        }
        keys.ExceptWith(Protected);
        return keys;
    }

    private static string? PublisherKey(string? publisher)
    {
        if (publisher is null) return null;
        var first = publisher.Trim().Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var key = first is null ? "" : Key(first);
        return key.Length >= 3 && !Protected.Contains(key) ? key : null;
    }

    /// <summary>El nombre sin versiones, arquitectura ni signos: «VLC media player 3.0.21 (64-bit)» → «vlcmediaplayer».</summary>
    internal static string Key(string text)
    {
        var s = text.ToLowerInvariant();
        s = Parenthesis().Replace(s, " ");
        s = Architecture().Replace(s, " ");
        s = Version().Replace(s, " ");
        return new string(s.Where(char.IsLetterOrDigit).ToArray());
    }

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex Parenthesis();
    [GeneratedRegex(@"\b(x64|x86|amd64|arm64|64-bit|32-bit|64 bits|32 bits)\b")]
    private static partial Regex Architecture();
    [GeneratedRegex(@"\b(v|version|versión)?\s*\d+([.\-_]\d+)*\b")]
    private static partial Regex Version();

    private static bool SameProgram(InstalledProgram a, InstalledProgram b) =>
        a.Name == b.Name && a.UninstallCommand == b.UninstallCommand;

    private static IEnumerable<string> ListDirectories(string dir)
    {
        try
        {
            // Sin seguir enlaces: una carpeta enlazada no es del programa.
            return new DirectoryInfo(dir).EnumerateDirectories()
                .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Select(d => d.FullName).ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return []; }
    }

    private static string Full(string path)
    {
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'))).TrimEnd('\\'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string path, string folder) =>
        Same(path, folder) || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
}
