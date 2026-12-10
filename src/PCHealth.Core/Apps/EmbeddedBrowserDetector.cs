using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PCHealth.Core.Apps;

/// <summary>
/// Busca en el disco las carpetas que contienen una copia de Chromium. No hace una búsqueda
/// recursiva de archivos (muy lenta): recorre carpetas con profundidad limitada, mira los
/// nombres de los archivos de cada una una sola vez y deja de bajar cuando encuentra un motor.
/// </summary>
public sealed partial class EmbeddedBrowserDetector(BinaryVersionScanner versions)
{
    public List<string> Errors { get; } = [];

    /// <summary>True si se agotó el tiempo y la búsqueda quedó incompleta.</summary>
    public bool Partial { get; private set; }

    /// <summary>Tiempo máximo para recorrer carpetas (las versiones de los .exe van aparte y se cachean).</summary>
    public TimeSpan WalkBudget { get; init; } = TimeSpan.FromSeconds(25);

    /// <summary>Una carpeta donde buscar y hasta qué profundidad.</summary>
    public sealed record SearchRoot(string Path, int MaxDepth);

    /// <summary>Carpetas que nunca contienen un motor y pueden tener miles de subcarpetas.</summary>
    private static readonly HashSet<string> PrunedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "User Data", "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache",
        "Service Worker", "IndexedDB", "Local Storage", "Session Storage", "blob_storage", "Crashpad", "CrashDumps",
        "Temp", "tmp", "logs", "locales", "Packages", "WindowsApps", "Windows Defender", "Windows Kits",
        "Microsoft SDKs", "dotnet", "Reference Assemblies", "Common Files", "D3DSCache", "INetCache",
        "steamapps", "shadercache", "Content", "Paks", "Movies", "Saved", "extensions", "site-packages",
    };

    // ------------------------------------------------------------------ carpetas de búsqueda

    /// <summary>Carpetas donde se instalan las aplicaciones en este equipo.</summary>
    public static IReadOnlyList<SearchRoot> DefaultRoots()
    {
        var roots = new List<SearchRoot>();
        void Add(string? path, int depth)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path) &&
                roots.All(r => !string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)))
                roots.Add(new SearchRoot(path, depth));
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            Add(Path.Combine(drive.RootDirectory.FullName, "Program Files"), 8);
            Add(Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)"), 8);
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(local, 5);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), 4);

        // Juegos de la Microsoft Store: copian sus archivos a LocalCache.
        try
        {
            foreach (var pkg in Directory.EnumerateDirectories(Path.Combine(local, "Packages")))
                Add(Path.Combine(pkg, "LocalCache", "Local"), 3);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        foreach (var lib in SteamLibraries())
        {
            Add(lib, 4);                                  // el propio Steam (steamwebhelper)
            Add(Path.Combine(lib, "steamapps", "common"), 7);
        }
        foreach (var game in EpicInstallLocations())
            Add(game, 7);

        return roots;
    }

    private static IEnumerable<string> SteamLibraries()
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrEmpty(steam)) yield break;
        steam = Path.GetFullPath(steam);
        yield return steam;

        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        string text;
        try { text = File.Exists(vdf) ? File.ReadAllText(vdf) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (Match m in VdfPath().Matches(text))
        {
            var lib = m.Groups[1].Value.Replace(@"\\", @"\");
            if (!string.Equals(Path.GetFullPath(lib), steam, StringComparison.OrdinalIgnoreCase))
                yield return lib;
        }
    }

    private static IEnumerable<string> EpicInstallLocations()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        string[] files;
        try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.item") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var f in files)
        {
            string? location = null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
                if (doc.RootElement.TryGetProperty("InstallLocation", out var p)) location = p.GetString();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            if (!string.IsNullOrEmpty(location)) yield return location;
        }
    }

    // ------------------------------------------------------------------ recorrido

    public List<ChromiumInstall> Detect(IEnumerable<SearchRoot> roots, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var found = new List<ChromiumInstall>();
        // Profundidad que quedaba al visitar cada carpeta: una carpeta ya vista desde otra raíz
        // se vuelve a recorrer solo si ahora se puede bajar más.
        var visited = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var foundDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((root.Path, 0));
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (sw.Elapsed > WalkBudget)
                {
                    Partial = true;
                    Errors.Add($"Búsqueda incompleta: se agotó el tiempo ({WalkBudget.TotalSeconds:F0} s).");
                    return found;
                }

                var (dir, depth) = queue.Dequeue();
                var remaining = root.MaxDepth - depth;
                if (visited.TryGetValue(dir, out var before) && before >= remaining) continue;
                visited[dir] = remaining;

                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var subdirs = new List<string>();
                try
                {
                    foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", EnumerationOptions))
                    {
                        if (entry is DirectoryInfo)
                        {
                            if ((entry.Attributes & FileAttributes.ReparsePoint) == 0 && !PrunedNames.Contains(entry.Name))
                                subdirs.Add(entry.FullName);
                        }
                        else
                        {
                            files.Add(entry.Name);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    continue;
                }

                if (Classify(files, dir) is { } engine)
                {
                    if (!foundDirs.Add(dir)) continue;
                    try
                    {
                        found.Add(Describe(dir, files, engine, ct));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Errors.Add($"{dir}: {ex.Message}");
                    }
                    continue; // dentro del motor no hay más motores
                }

                if (depth < root.MaxDepth)
                    foreach (var s in subdirs) queue.Enqueue((s, depth + 1));
            }
        }
        return found;
    }

    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.System,
    };

    // ------------------------------------------------------------------ clasificación

    /// <summary>Decide, por los nombres de archivo de una carpeta, si contiene un motor Chromium y de qué tipo.</summary>
    internal static ChromiumEngine? Classify(IReadOnlySet<string> files, string directory)
    {
        if (files.Contains("libcef.dll")) return ChromiumEngine.Cef;
        if (files.Contains("Qt6WebEngineCore.dll") || files.Contains("Qt5WebEngineCore.dll")) return ChromiumEngine.QtWebEngine;
        if (files.Contains("nw.dll")) return ChromiumEngine.NwJs;

        var chromiumLayout = files.Contains("resources.pak") &&
                             (files.Contains("v8_context_snapshot.bin") || files.Contains("snapshot_blob.bin"));
        if (!chromiumLayout) return null;

        if (files.Contains("msedge.dll"))
            return directory.Contains("EdgeWebView", StringComparison.OrdinalIgnoreCase)
                ? ChromiumEngine.WebView2Runtime
                : ChromiumEngine.Browser;
        if (files.Contains("chrome.dll") || files.Contains("opera_browser.dll") || files.Contains("vivaldi.dll") ||
            files.Contains("browser.dll"))
            return ChromiumEngine.Browser;
        return ChromiumEngine.Electron;
    }

    private ChromiumInstall Describe(string dir, IReadOnlySet<string> files, ChromiumEngine engine, CancellationToken ct)
    {
        var root = engine is ChromiumEngine.Electron or ChromiumEngine.NwJs ? InstallRootOf(dir) : dir;
        var mainExe = PickMainExe(dir, files) ?? (root != dir ? PickMainExe(root, null) : null);

        string? engineVersion = null, chromium = null;
        int? major = null;
        string? markerDll = null;

        switch (engine)
        {
            case ChromiumEngine.Cef:
            {
                var v = FileVersionInfo.GetVersionInfo(Path.Combine(dir, "libcef.dll"));
                var product = v.ProductVersion ?? v.FileVersion;
                chromium = ChromiumReleases.ChromiumFromCefVersion(product) ?? ChromiumReleases.ChromiumFromCefVersion(dir);
                major = ChromiumReleases.MajorOf(chromium) ?? (v.FileMajorPart > 0 ? v.FileMajorPart : null);
                var cef = product?.Split('+')[0];
                engineVersion = string.IsNullOrEmpty(cef) ? "CEF" : $"CEF {cef}";
                break;
            }
            case ChromiumEngine.QtWebEngine:
            {
                var dll = files.Contains("Qt6WebEngineCore.dll") ? "Qt6WebEngineCore.dll" : "Qt5WebEngineCore.dll";
                var v = FileVersionInfo.GetVersionInfo(Path.Combine(dir, dll));
                engineVersion = $"Qt WebEngine {v.FileMajorPart}.{v.FileMinorPart}";
                major = ChromiumReleases.ChromiumForQt(v.FileMajorPart, v.FileMinorPart);
                break;
            }
            case ChromiumEngine.NwJs:
            {
                var b = versions.Scan(Path.Combine(dir, "nw.dll"), ct);
                chromium = b.Chromium;
                major = ChromiumReleases.MajorOf(chromium);
                engineVersion = "NW.js";
                break;
            }
            case ChromiumEngine.Electron:
            {
                if (mainExe is not null)
                {
                    var b = versions.Scan(mainExe, ct);
                    chromium = b.Chromium;
                    engineVersion = b.Electron is { } e ? $"Electron {e}" : "Electron";
                    major = ChromiumReleases.MajorOf(chromium) ??
                            (ChromiumReleases.MajorOf(b.Electron) is { } em ? ChromiumReleases.ChromiumForElectron(em) : null);
                }
                else
                {
                    engineVersion = "Electron";
                }
                break;
            }
            case ChromiumEngine.Browser or ChromiumEngine.WebView2Runtime:
            {
                markerDll = new[] { "msedge.dll", "chrome.dll", "opera_browser.dll", "vivaldi.dll", "browser.dll" }
                    .First(files.Contains);
                var v = FileVersionInfo.GetVersionInfo(Path.Combine(dir, markerDll));
                // En Edge y Chrome la carpeta se llama como la versión; si no, la del propio DLL.
                var name = Path.GetFileName(dir);
                chromium = ChromiumVersionLike().IsMatch(name) ? name : v.ProductVersion;
                major = markerDll is "msedge.dll" or "chrome.dll" ? ChromiumReleases.MajorOf(chromium) : null;
                break;
            }
        }

        var appName = engine switch
        {
            ChromiumEngine.WebView2Runtime => "Microsoft Edge WebView2",
            ChromiumEngine.Browser => ProductNameOf(Path.Combine(dir, markerDll!)) ?? NameFromPath(dir),
            _ => (mainExe is not null ? ProductNameOf(mainExe) : null) ?? StorePackageName(dir) ?? NameFromPath(dir),
        };

        return new ChromiumInstall(appName, dir, root, engine, engineVersion, chromium, major, DirectorySize(dir, ct), mainExe);
    }

    // ------------------------------------------------------------------ nombres y rutas

    /// <summary>Ejecutables auxiliares que no representan a la aplicación.</summary>
    [GeneratedRegex(@"helper|subprocess|crashpad|crash_?handler|update|squirrel|uninst|setup|installer|elevat|notification|renderer|overlay|wer|launcher_?stub|chrome_proxy|pwahelper|cleanup",
        RegexOptions.IgnoreCase)]
    private static partial Regex AuxiliaryExe();

    /// <summary>Nombres de producto genéricos que no dicen qué aplicación es.</summary>
    [GeneratedRegex(@"^(chromium|cef|electron|nw\.js|node\.js)\b|embedded framework|webhelper|^$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericProduct();

    /// <summary>Carpetas de versión ("app-1.0.9270", "13.730.0.6243-…", "147.0.14+g76d…"), de hash o de arquitectura.</summary>
    [GeneratedRegex(@"^(app-\d.*|v?\d+([.\-_+]\d.*)?|[0-9a-f]{8,}|win(32|64)|x64|x86|amd64|bin|bin64|cef[\w.]*|thirdparty|binaries|engine|application|current|resources|app|lib|game|local|localcache|managedartifacts|programs|runtime|dist)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex NoiseSegment();

    [GeneratedRegex(@"^\d+\.\d+\.\d+\.\d+$")]
    private static partial Regex ChromiumVersionLike();

    /// <summary>Nombres de carpeta que necesitan el de la carpeta de arriba para saber qué aplicación son.</summary>
    [GeneratedRegex(@"^(launcher|client|desktop|shell|ui|webui|browser|host|portal)$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericFolder();

    /// <summary>Carpetas de programas generales, que no son el fabricante.</summary>
    [GeneratedRegex(@"^(program files( \(x86\))?|programdata|appdata|users|[a-z]:)$", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramsFolder();

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();

    /// <summary>Sube desde la carpeta del motor mientras las carpetas sean de versión o arquitectura.</summary>
    internal static string InstallRootOf(string dir)
    {
        var current = dir.TrimEnd('\\', '/');
        while (Path.GetDirectoryName(current) is { } parent && NoiseSegment().IsMatch(Path.GetFileName(current)) &&
               Path.GetFileName(parent).Length > 0)
            current = parent;
        return current;
    }

    /// <summary>Nombre legible a partir de la ruta: la primera carpeta que no sea de versión ni genérica.</summary>
    internal static string NameFromPath(string dir)
    {
        var current = dir.TrimEnd('\\', '/');
        while (true)
        {
            var name = Path.GetFileName(current);
            if (name.Length == 0) return dir;
            if (!NoiseSegment().IsMatch(name) && !name.Equals("Packages", StringComparison.OrdinalIgnoreCase))
            {
                // «Launcher» o «Client» solos no dicen de quién son: «Epic Games\Launcher» → «Epic Games Launcher».
                if (GenericFolder().IsMatch(name) && Path.GetFileName(Path.GetDirectoryName(current) ?? "") is { Length: > 0 } owner &&
                    !NoiseSegment().IsMatch(owner) && !ProgramsFolder().IsMatch(owner))
                    return $"{owner} {name}";
                return char.ToUpper(name[0]) + name[1..];
            }
            var parent = Path.GetDirectoryName(current);
            if (parent is null) return name;
            current = parent;
        }
    }

    [GeneratedRegex(@"\\Packages\\(?<name>[^\\_]+)_(?<publisher>[a-z0-9]+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex StorePackagePath();

    /// <summary>
    /// Nombre visible de una app de la Microsoft Store a partir de su carpeta en
    /// %LOCALAPPDATA%\Packages\Nombre_Editor (lo guarda el registro de paquetes del usuario).
    /// </summary>
    private static string? StorePackageName(string dir)
    {
        var m = StorePackagePath().Match(dir);
        if (!m.Success) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (key is null) return null;
            var name = m.Groups["name"].Value;
            var publisher = m.Groups["publisher"].Value;
            foreach (var full in key.GetSubKeyNames())
            {
                if (!full.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase) ||
                    !full.EndsWith("_" + publisher, StringComparison.OrdinalIgnoreCase)) continue;
                using var pkg = key.OpenSubKey(full);
                if (pkg?.GetValue("DisplayName") is string display && display.Length > 0 &&
                    !display.StartsWith("@{") && !display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                    return display;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return null;
    }

    /// <summary>El ejecutable principal: el .exe más grande que no sea un auxiliar.</summary>
    private static string? PickMainExe(string dir, IReadOnlySet<string>? files)
    {
        try
        {
            var candidates = (files ?? Directory.EnumerateFiles(dir, "*.exe").Select(Path.GetFileName).OfType<string>().ToHashSet())
                .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !AuxiliaryExe().IsMatch(f))
                .Select(f => new FileInfo(Path.Combine(dir, f)))
                .Where(f => f.Exists)
                .OrderByDescending(f => f.Length)
                .ToList();
            return candidates.FirstOrDefault()?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ProductNameOf(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            foreach (var candidate in new[] { v.ProductName, v.FileDescription })
            {
                var name = candidate?.Trim();
                if (!string.IsNullOrEmpty(name) && !GenericProduct().IsMatch(name))
                    return name;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException) { }
        return null;
    }

    private static ulong DirectorySize(string dir, CancellationToken ct)
    {
        ulong total = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", options))
        {
            ct.ThrowIfCancellationRequested();
            total += (ulong)f.Length;
        }
        return total;
    }

    private static bool IsInside(string path, string parent)
    {
        var p = parent.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return path.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }
}
