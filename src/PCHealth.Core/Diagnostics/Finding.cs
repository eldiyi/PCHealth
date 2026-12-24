namespace PCHealth.Core.Diagnostics;

/// <summary>Gravedad de un hallazgo, de menor a mayor.</summary>
public enum Severity { Info, Suggestion, Warning, Critical }

/// <summary>Lo que se ganaría resolviendo un hallazgo (cuando se puede estimar).</summary>
public sealed record Impact(ulong? DiskBytes = null, ulong? RamBytes = null, TimeSpan? BootTime = null);

/// <summary>
/// Algo que el diagnóstico ha encontrado y que merece contarse al usuario.
/// Es la unidad común de todas las comprobaciones.
/// </summary>
/// <param name="CheckId">Identificador estable del hallazgo (p. ej. "memory.speed").</param>
/// <param name="Subject">A qué afecta (un disco, un módulo…), o null si es al equipo entero.</param>
/// <param name="WhyItMatters">Explicación sencilla del problema.</param>
/// <param name="HowToFix">Qué puede hacer el usuario, si hay algo que hacer.</param>
/// <param name="Remedies">Atajos para resolverlo desde la aplicación (abrir la carpeta, vaciarla…).</param>
public sealed record Finding(
    string CheckId,
    Severity Severity,
    string Title,
    string WhyItMatters,
    string? HowToFix = null,
    string? Subject = null,
    Impact? Impact = null,
    IReadOnlyList<Remedy>? Remedies = null);

/// <summary>Qué hace un atajo de un hallazgo.</summary>
public enum RemedyKind
{
    /// <summary>Abrir una carpeta (o señalar un archivo) en el Explorador.</summary>
    OpenFolder,
    /// <summary>Abrir la Papelera de reciclaje.</summary>
    OpenRecycleBin,
    /// <summary>Abrir una página de Configuración de Windows, una web o un programa (Target, con Arguments).</summary>
    OpenSettings,
    /// <summary>Ir a una pestaña de PCHealth (Target: resumen, diagnostico, salud, sensores, navegadores o espacio).</summary>
    ShowTab,
    /// <summary>Elegir qué programas dejan de abrirse al iniciar sesión (modo de acciones).</summary>
    ManageStartup,
    /// <summary>Activar el plan de energía Equilibrado (modo de acciones; se puede deshacer).</summary>
    SetBalancedPower,
    /// <summary>Activar el Modo juego (modo de acciones; se puede deshacer).</summary>
    EnableGameMode,
    /// <summary>Vaciar la Papelera (modo de acciones, con confirmación).</summary>
    EmptyRecycleBin,
    /// <summary>Vaciar el contenido de unas carpetas de cachés (modo de acciones, con vista previa).</summary>
    EmptyFolders,
    /// <summary>
    /// «Ya lo he solucionado»: oculta el hallazgo hasta que vuelva a pasar (Target: clave con la fecha del último suceso,
    /// así un suceso nuevo cambia la clave y el aviso vuelve a salir).
    /// </summary>
    Dismiss,
}

/// <summary>Un atajo para resolver un hallazgo desde la aplicación.</summary>
/// <param name="Label">Texto del botón.</param>
/// <param name="Target">Carpeta, archivo o URI, según el tipo.</param>
/// <param name="Paths">Carpetas a vaciar (EmptyFolders).</param>
/// <param name="Arguments">Argumentos del programa (OpenSettings con un ejecutable).</param>
public sealed record Remedy(RemedyKind Kind, string Label, string? Target = null, IReadOnlyList<string>? Paths = null,
    string? Arguments = null)
{
    /// <summary>Cambia algo en el equipo: necesita el modo de acciones y confirmación.</summary>
    public bool IsDestructive => Kind is RemedyKind.EmptyRecycleBin or RemedyKind.EmptyFolders or RemedyKind.ManageStartup
        or RemedyKind.SetBalancedPower or RemedyKind.EnableGameMode;

    /// <summary>
    /// Se puede hacer sin elegir nada y sin perder nada tuyo: entra en «Arreglar todo lo seguro».
    /// (La Papelera no: puede haber algo que quieras recuperar.)
    /// </summary>
    public bool IsSafeFix => Kind is RemedyKind.EmptyFolders or RemedyKind.SetBalancedPower or RemedyKind.EnableGameMode;

    // ---- atajos comunes

    public static Remedy Settings(string label, string uri) => new(RemedyKind.OpenSettings, label, uri);
    public static Remedy Program(string label, string exe, string? args = null) => new(RemedyKind.OpenSettings, label, exe, Arguments: args);
    public static Remedy Tab(string label, string tab) => new(RemedyKind.ShowTab, label, tab);
    public static Remedy Folder(string path, string label = "Abrir la carpeta") => new(RemedyKind.OpenFolder, label, path);

    /// <summary>Ocultar un aviso basado en sucesos pasados hasta que haya uno nuevo (después de <paramref name="last"/>).</summary>
    public static Remedy Dismiss(string checkId, DateTime last) =>
        new(RemedyKind.Dismiss, "Ya lo he solucionado", $"{checkId}@{last:yyyy-MM-ddTHH:mm}");

    public static readonly Remedy ReliabilityMonitor = Program("Abrir el Monitor de confiabilidad", "perfmon.exe", "/rel");
    /// <summary>Diagnóstico de memoria de Windows: pide administrador y prueba la RAM al reiniciar.</summary>
    public static readonly Remedy MemoryTest = Program("Probar la memoria…", SystemHealth.MemoryDiagnostics.Program);
    public static readonly Remedy StartupApps = Settings("Abrir Aplicaciones de arranque", "ms-settings:startupapps");
    public static readonly Remedy ChooseStartup = new(RemedyKind.ManageStartup, "Elegir cuáles quitar…");

    /// <summary>Página de descarga de controladores según el fabricante de la gráfica (null si no se reconoce).</summary>
    public static Remedy? GpuDriverPage(string gpuName, bool withVendor = false)
    {
        var n = gpuName.ToUpperInvariant();
        var (vendor, url) = n.Contains("NVIDIA") || n.Contains("GEFORCE") || n.Contains("RTX") ? ("NVIDIA", "https://www.nvidia.com/es-es/drivers/")
            : n.Contains("AMD") || n.Contains("RADEON") ? ("AMD", "https://www.amd.com/es/support/download/drivers.html")
            : n.Contains("INTEL") || n.Contains("ARC") ? ("Intel", "https://www.intel.es/content/www/es/es/support/detect.html")
            : ((string?)null, (string?)null);
        return url is null ? null : Settings(withVendor ? $"Descargar el controlador de {vendor}" : "Descargar el controlador", url);
    }

    /// <summary>Una página de descarga por fabricante; con varios, el botón dice de cuál es.</summary>
    public static IReadOnlyList<Remedy> GpuDriverPages(IEnumerable<string> gpuNames)
    {
        var plain = gpuNames.Select(n => GpuDriverPage(n)).OfType<Remedy>().DistinctBy(r => r.Target).ToList();
        return plain.Count <= 1
            ? plain
            : gpuNames.Select(n => GpuDriverPage(n, withVendor: true)).OfType<Remedy>().DistinctBy(r => r.Target).ToList();
    }
}
