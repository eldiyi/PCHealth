using System.Runtime.InteropServices;

namespace PCHealth.Core.Scanning;

/// <summary>Qué se puede hacer con lo que ocupa una ubicación conocida.</summary>
public enum CleanupSafety
{
    /// <summary>Caché o temporal: se puede borrar y se regenera sola si hace falta.</summary>
    Safe,

    /// <summary>Se puede borrar, pero conviene mirar antes (p. ej. Windows.old o una papelera).</summary>
    Review,

    /// <summary>No se borra a mano: se reduce con una opción de Windows o del programa.</summary>
    Manage,
}

/// <summary>Una carpeta o archivo que suele ocupar espacio sin que el usuario lo sepa.</summary>
/// <param name="Paths">Rutas con variables de entorno (%LOCALAPPDATA%…). Un segmento "*" vale por cualquier carpeta.</param>
/// <param name="HowTo">Cómo liberarlo de forma segura.</param>
public sealed record KnownLocation(
    string Id,
    string Name,
    string Category,
    CleanupSafety Safety,
    string Description,
    string HowTo,
    params string[] Paths)
{
    /// <summary>Hace falta ser administrador para borrar lo que hay dentro.</summary>
    public bool NeedsAdmin { get; init; }

    /// <summary>El Liberador de espacio de Windows lo limpia (y pide permisos él mismo si hacen falta).</summary>
    public bool WindowsCleanup { get; init; }
}

/// <summary>Una ubicación conocida que existe en este equipo, con lo que ocupa.</summary>
public sealed record JunkItem(KnownLocation Location, IReadOnlyList<string> Paths, long Bytes, long Files, DateTime? NewestWriteUtc)
{
    public string PathText => string.Join("; ", Paths);
}

/// <summary>Catálogo de basura conocida: temporales, cachés, volcados, discos virtuales…</summary>
public static class KnownLocations
{
    public const string Windows = "Windows", Graphics = "Gráficos", Browsers = "Navegadores",
        Development = "Desarrollo", Virtualization = "Discos virtuales", Games = "Juegos";

    private const string Regenerates = "Es una caché: lo que borres se vuelve a crear cuando haga falta.";

    public static IReadOnlyList<KnownLocation> All { get; } =
    [
        // ---------------------------------------------------------------- Windows
        new("temp.user", "Archivos temporales de tu usuario", Windows, CleanupSafety.Safe,
            "Programas e instaladores dejan aquí archivos que casi nunca borran.",
            "Configuración → Sistema → Almacenamiento → Archivos temporales, o borra el contenido de la carpeta (lo que esté en uso no se dejará borrar).",
            "%TEMP%"),
        new("temp.windows", "Archivos temporales de Windows", Windows, CleanupSafety.Safe,
            "Temporales de servicios e instalaciones del sistema.",
            "Configuración → Sistema → Almacenamiento → Archivos temporales.",
            @"%SystemRoot%\Temp") { NeedsAdmin = true, WindowsCleanup = true },
        new("windows-update", "Descargas de Windows Update", Windows, CleanupSafety.Safe,
            "Actualizaciones ya descargadas. Una vez instaladas no hacen falta.",
            "Configuración → Sistema → Almacenamiento → Archivos temporales → «Limpieza de Windows Update».",
            @"%SystemRoot%\SoftwareDistribution\Download") { NeedsAdmin = true, WindowsCleanup = true },
        new("delivery-optimization", "Optimización de distribución", Windows, CleanupSafety.Safe,
            "Copias de actualizaciones que Windows comparte con otros equipos.",
            "Configuración → Sistema → Almacenamiento → Archivos temporales → «Archivos de optimización de distribución».",
            @"%SystemRoot%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache") { NeedsAdmin = true, WindowsCleanup = true },
        new("windows-old", "Instalación anterior de Windows (Windows.old)", Windows, CleanupSafety.Review,
            "La versión de Windows que tenías antes de la última actualización grande. Solo sirve para volver atrás.",
            "Si todo funciona bien: Configuración → Sistema → Almacenamiento → Archivos temporales → «Instalaciones anteriores de Windows». Windows la borra sola a los 10 días.",
            @"%SystemDrive%\Windows.old") { NeedsAdmin = true, WindowsCleanup = true },
        new("memory-dump", "Volcado de memoria completo (MEMORY.DMP)", Windows, CleanupSafety.Review,
            "Copia de la memoria del último pantallazo azul. Solo sirve para analizar ese fallo.",
            "Si no vas a analizarlo: Configuración → Sistema → Almacenamiento → Archivos temporales → «Archivos de volcado de memoria de errores del sistema».",
            @"%SystemRoot%\MEMORY.DMP") { NeedsAdmin = true, WindowsCleanup = true },
        new("minidumps", "Minivolcados de pantallazos azules", Windows, CleanupSafety.Review,
            "Un archivo pequeño por cada pantallazo azul. Ocupan poco, pero sirven para saber qué falló.",
            "Puedes borrarlos cuando el problema esté resuelto.",
            @"%SystemRoot%\Minidump") { NeedsAdmin = true, WindowsCleanup = true },
        new("error-reports", "Informes de errores", Windows, CleanupSafety.Safe,
            "Informes y volcados que Windows guarda cuando un programa se cierra de golpe.",
            "Configuración → Sistema → Almacenamiento → Archivos temporales → «Archivos de informe de errores de Windows».",
            @"%ProgramData%\Microsoft\Windows\WER", @"%LOCALAPPDATA%\CrashDumps") { WindowsCleanup = true },
        new("hiberfil", "Archivo de hibernación (hiberfil.sys)", Windows, CleanupSafety.Manage,
            "Guarda la memoria al hibernar y para el inicio rápido. Ocupa una parte importante de tu RAM.",
            "Si no usas la hibernación, «powercfg /h off» en una consola de administrador lo elimina (también desactiva el inicio rápido). «powercfg /h /type reduced» lo reduce a la mitad.",
            @"%SystemDrive%\hiberfil.sys"),

        // ---------------------------------------------------------------- gráficos
        new("shaders.directx", "Caché de sombreadores de DirectX", Graphics, CleanupSafety.Safe,
            "Sombreadores ya compilados para que los juegos carguen antes. " + Regenerates,
            "Configuración → Sistema → Almacenamiento → Archivos temporales → «Caché de sombreador de DirectX».",
            @"%LOCALAPPDATA%\D3DSCache"),
        new("shaders.nvidia", "Caché de sombreadores de NVIDIA", Graphics, CleanupSafety.Safe,
            "Sombreadores compilados por el controlador de NVIDIA. " + Regenerates,
            "Borra el contenido de estas carpetas con los juegos cerrados. El tamaño máximo se ajusta en el Panel de control de NVIDIA → «Tamaño de caché del sombreador».",
            @"%LOCALAPPDATA%\NVIDIA\DXCache", @"%LOCALAPPDATA%\NVIDIA\GLCache", @"%ProgramData%\NVIDIA Corporation\NV_Cache"),
        new("shaders.amd", "Caché de sombreadores de AMD", Graphics, CleanupSafety.Safe,
            "Sombreadores compilados por el controlador de AMD. " + Regenerates,
            "AMD Software → Gráficos → Avanzado → «Restablecer caché de sombreador».",
            @"%LOCALAPPDATA%\AMD\DxCache", @"%LOCALAPPDATA%\AMD\DxcCache", @"%LOCALAPPDATA%\AMD\GLCache", @"%LOCALAPPDATA%\AMD\VkCache"),
        new("shaders.intel", "Caché de sombreadores de Intel", Graphics, CleanupSafety.Safe,
            "Sombreadores compilados por el controlador de Intel. " + Regenerates,
            "Borra el contenido de la carpeta con los juegos cerrados.",
            @"%LOCALAPPDATA%\Intel\ShaderCache"),
        new("shaders.steam", "Caché de sombreadores de Steam", Games, CleanupSafety.Safe,
            "Sombreadores que Steam descarga ya compilados para cada juego. " + Regenerates,
            "Steam → Configuración → Descargas → desactiva «Precarga de sombreadores» si no la quieres, o borra la carpeta con Steam cerrado.",
            @"%ProgramFiles(x86)%\Steam\steamapps\shadercache"),

        // ---------------------------------------------------------------- navegadores
        new("browser.chrome", "Caché de Google Chrome", Browsers, CleanupSafety.Safe,
            "Páginas e imágenes guardadas para cargar más rápido. " + Regenerates,
            "Chrome → Configuración → Privacidad → Borrar datos de navegación → «Archivos e imágenes almacenados en caché».",
            @"%LOCALAPPDATA%\Google\Chrome\User Data\*\Cache", @"%LOCALAPPDATA%\Google\Chrome\User Data\*\Code Cache"),
        new("browser.edge", "Caché de Microsoft Edge", Browsers, CleanupSafety.Safe,
            "Páginas e imágenes guardadas para cargar más rápido. " + Regenerates,
            "Edge → Configuración → Privacidad → Borrar datos de exploración → «Imágenes y archivos almacenados en caché».",
            @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Cache", @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Code Cache"),
        new("browser.brave", "Caché de Brave", Browsers, CleanupSafety.Safe,
            "Páginas e imágenes guardadas para cargar más rápido. " + Regenerates,
            "Brave → Configuración → Privacidad → Borrar datos de navegación.",
            @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\*\Cache", @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\*\Code Cache"),
        new("browser.firefox", "Caché de Firefox", Browsers, CleanupSafety.Safe,
            "Páginas e imágenes guardadas para cargar más rápido. " + Regenerates,
            "Firefox → Ajustes → Privacidad → Cookies y datos del sitio → Limpiar datos → «Contenido web en caché».",
            @"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2"),

        // ---------------------------------------------------------------- desarrollo
        new("dev.npm", "Caché de npm", Development, CleanupSafety.Safe,
            "Paquetes de Node.js descargados. " + Regenerates, "«npm cache clean --force».",
            @"%LOCALAPPDATA%\npm-cache", @"%APPDATA%\npm-cache"),
        new("dev.yarn", "Caché de Yarn", Development, CleanupSafety.Safe,
            "Paquetes de Node.js descargados. " + Regenerates, "«yarn cache clean».",
            @"%LOCALAPPDATA%\Yarn\Cache"),
        new("dev.pnpm", "Almacén de pnpm", Development, CleanupSafety.Safe,
            "Paquetes de Node.js compartidos entre proyectos.", "«pnpm store prune» quita los que ningún proyecto usa.",
            @"%LOCALAPPDATA%\pnpm\store"),
        new("dev.pip", "Caché de pip", Development, CleanupSafety.Safe,
            "Paquetes de Python descargados. " + Regenerates, "«pip cache purge».",
            @"%LOCALAPPDATA%\pip\Cache"),
        new("dev.nuget", "Paquetes de NuGet", Development, CleanupSafety.Safe,
            "Paquetes de .NET descargados para todos tus proyectos. " + Regenerates, "«dotnet nuget locals all --clear».",
            @"%USERPROFILE%\.nuget\packages"),
        new("dev.gradle", "Caché de Gradle", Development, CleanupSafety.Safe,
            "Dependencias y compilaciones de proyectos Java/Android. " + Regenerates, "Borra la carpeta con Android Studio cerrado.",
            @"%USERPROFILE%\.gradle\caches"),
        new("dev.maven", "Repositorio local de Maven", Development, CleanupSafety.Safe,
            "Dependencias de proyectos Java. " + Regenerates, "Borra la carpeta; se descargará lo que haga falta.",
            @"%USERPROFILE%\.m2\repository"),
        new("dev.cargo", "Registro de Cargo (Rust)", Development, CleanupSafety.Safe,
            "Crates de Rust descargados. " + Regenerates, "Borra «registry\\cache» y «registry\\src», o usa «cargo cache --autoclean».",
            @"%USERPROFILE%\.cargo\registry"),

        // ---------------------------------------------------------------- discos virtuales
        new("vm.wsl", "Discos de WSL (Linux)", Virtualization, CleanupSafety.Manage,
            "Cada distribución de Linux guarda todo en un disco virtual que crece al usarlo pero no encoge solo al borrar archivos dentro.",
            "Para recuperar el espacio libre de dentro: «wsl --manage <distro> --set-sparse true», o «wsl --shutdown» y después «Optimize-VHD» (Hyper-V) o «compact vdisk» en diskpart.",
            @"%LOCALAPPDATA%\Packages\*\LocalState\ext4.vhdx", @"%LOCALAPPDATA%\wsl\*\ext4.vhdx"),
        new("vm.docker", "Disco de Docker Desktop", Virtualization, CleanupSafety.Manage,
            "Imágenes, contenedores y volúmenes de Docker. Crece al usarlo y no encoge solo.",
            "«docker system prune -a» quita lo que no se usa; después, Docker Desktop → Troubleshoot → «Clean / Purge data» o compacta el disco.",
            @"%LOCALAPPDATA%\Docker\wsl\disk\docker_data.vhdx", @"%LOCALAPPDATA%\Docker\wsl\data\ext4.vhdx", @"%LOCALAPPDATA%\Docker\wsl\main\ext4.vhdx"),
    ];

    /// <summary>
    /// Convierte una ruta del catálogo en rutas reales: expande variables de entorno y los segmentos "*".
    /// Si una variable no existe, no devuelve nada.
    /// </summary>
    public static IEnumerable<string> Resolve(string template, Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var expanded = ExpandVariables(template, env);
        if (expanded is null) return [];
        return ExpandWildcards(expanded);
    }

    internal static string? ExpandVariables(string template, Func<string, string?> env)
    {
        var result = new System.Text.StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            var start = template.IndexOf('%', i);
            if (start < 0) { result.Append(template, i, template.Length - i); break; }
            var end = template.IndexOf('%', start + 1);
            if (end < 0) { result.Append(template, i, template.Length - i); break; }
            result.Append(template, i, start - i);
            var value = env(template[(start + 1)..end]);
            if (string.IsNullOrEmpty(value)) return null;
            result.Append(value.TrimEnd('\\'));
            i = end + 1;
        }
        return result.ToString();
    }

    private static IEnumerable<string> ExpandWildcards(string path)
    {
        var star = path.IndexOf(@"\*\", StringComparison.Ordinal);
        if (star < 0) return [path];
        var parent = path[..star];
        var rest = path[(star + 3)..];
        try
        {
            if (!Directory.Exists(parent)) return [];
            return Directory.EnumerateDirectories(parent)
                .SelectMany(d => ExpandWildcards(Path.Combine(d, rest)))
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return []; }
    }

    /// <summary>
    /// Mide lo que ocupa cada ubicación del catálogo que exista en este equipo (con el escáner normal,
    /// solo esas carpetas). Devuelve las que tienen algo, de mayor a menor.
    /// </summary>
    public static List<JunkItem> Measure(IEnumerable<KnownLocation>? catalog = null, CancellationToken ct = default)
    {
        var locations = (catalog ?? All).ToList();
        var resolved = locations.Select(l => (Location: l, Paths: l.Paths.SelectMany(p => Resolve(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())).ToList();

        var folders = resolved.SelectMany(r => r.Paths).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var measured = new Dictionary<string, (long Bytes, long Files, DateTime Newest)>(StringComparer.OrdinalIgnoreCase);
        if (folders.Count > 0)
        {
            var scan = new DiskScanner().Scan(folders, ct);
            var roots = scan.Root.IsVirtual ? scan.Root.Children : [scan.Root];
            foreach (var r in roots)
                measured[r.Name] = (r.Size, r.FileCount, Newest(r));
        }

        var result = new List<JunkItem>();
        foreach (var (location, paths) in resolved)
        {
            long bytes = 0, files = 0;
            DateTime? newest = null;
            var found = new List<string>();
            foreach (var p in paths)
            {
                if (measured.TryGetValue(Path.GetFullPath(p), out var m))
                {
                    (bytes, files) = (bytes + m.Bytes, files + m.Files);
                    newest = Max(newest, m.Newest);
                    found.Add(p);
                }
                else if (FileSize(p) is { } f)
                {
                    bytes += f.Length;
                    files++;
                    newest = Max(newest, f.LastWriteUtc);
                    found.Add(p);
                }
            }
            if (bytes > 0) result.Add(new JunkItem(location, found, bytes, files, newest));
        }

        if (RecycleBinSize() is { Bytes: > 0 } bin)
            result.Add(new JunkItem(RecycleBin, [@"%SystemDrive%\$Recycle.Bin"], bin.Bytes, bin.Files, null));

        return result.OrderByDescending(r => r.Bytes).ToList();
    }

    public static readonly KnownLocation RecycleBin = new("recycle-bin", "Papelera de reciclaje", Windows, CleanupSafety.Review,
        "Lo que has borrado sigue ocupando espacio hasta que vacías la papelera.",
        "Revisa que no haya nada que quieras recuperar y vacíala (clic derecho en la Papelera → Vaciar).");

    private static DateTime? Max(DateTime? a, DateTime b) => a is null || b > a ? b : a;

    private static DateTime Newest(FsNode root)
    {
        var newest = DateTime.MinValue;
        foreach (var f in SpaceAnalysis.EnumerateFiles(root))
            if (f.LastWriteUtc > newest) newest = f.LastWriteUtc;
        return newest;
    }

    /// <summary>Tamaño de un archivo suelto (hiberfil.sys, MEMORY.DMP, .vhdx). Funciona aunque esté en uso.</summary>
    private static (long Length, DateTime LastWriteUtc)? FileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return null; }
    }

    // ------------------------------------------------------------------ node_modules

    /// <summary>
    /// Carpetas node_modules dentro de un árbol ya escaneado (solo las de más arriba: las que hay
    /// dentro de otra node_modules ya cuentan en la de fuera). Se pueden borrar: «npm install» las recrea.
    /// </summary>
    public static List<FsNode> FindNodeModules(FsNode root, long minBytes = 0)
    {
        var result = new List<FsNode>();
        var stack = new Stack<FsNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (!n.IsDirectory) continue;
            if (n.Name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
            {
                if (n.Size >= minBytes) result.Add(n);
                continue;
            }
            foreach (var c in n.Children) stack.Push(c);
        }
        return result.OrderByDescending(n => n.Size).ToList();
    }

    // ------------------------------------------------------------------ papelera

    /// <summary>Lo que ocupa la Papelera de todas las unidades, o null si no se puede saber.</summary>
    public static (long Bytes, long Files)? RecycleBinSize()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        try
        {
            return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)] // en x64, cbSize va seguido de 4 bytes de relleno (24 en total)
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);
}
