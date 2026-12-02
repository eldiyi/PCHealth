namespace PCHealth.Core.Apps;

/// <summary>Tipo de motor basado en Chromium que lleva una aplicación.</summary>
public enum ChromiumEngine
{
    /// <summary>Electron: Chromium + Node.js (Discord, VS Code, Slack…).</summary>
    Electron,
    /// <summary>Chromium Embedded Framework (Spotify, EA app, lanzadores de juegos…).</summary>
    Cef,
    /// <summary>Qt WebEngine (Chromium dentro de Qt).</summary>
    QtWebEngine,
    /// <summary>NW.js (Chromium + Node.js, antecesor de Electron).</summary>
    NwJs,
    /// <summary>Un navegador de verdad (Edge, Chrome, Brave…): no es una copia escondida.</summary>
    Browser,
    /// <summary>El runtime WebView2 de Windows: una sola copia compartida por muchas apps.</summary>
    WebView2Runtime,
}

/// <summary>Una carpeta del disco que contiene una copia del motor.</summary>
/// <param name="Directory">Carpeta donde están los archivos del motor.</param>
/// <param name="InstallRoot">Carpeta raíz de la aplicación (sin subcarpetas de versión); sirve para atribuir procesos y entradas de arranque.</param>
/// <param name="EngineVersion">Versión del envoltorio, p. ej. "Electron 44.11.4" o "CEF 156.0.15".</param>
/// <param name="ChromiumVersion">Versión completa de Chromium si se conoce (p. ej. "152.0.7977.169").</param>
public sealed record ChromiumInstall(
    string AppName,
    string Directory,
    string InstallRoot,
    ChromiumEngine Engine,
    string? EngineVersion,
    string? ChromiumVersion,
    int? ChromiumMajor,
    ulong SizeBytes,
    string? MainExe);

/// <summary>Una entrada de arranque automático (Run del registro o carpeta Inicio).</summary>
/// <param name="Approval">Dónde guarda Windows si está activada (para poder desactivarla como el Administrador de tareas).</param>
public sealed record AutostartEntry(string Name, string Command, string? ExecutablePath, string Source, bool Enabled,
    StartupApproval? Approval = null);

/// <summary>
/// Valor de <c>Explorer\StartupApproved\{Subkey}</c> que activa o desactiva una entrada de arranque.
/// </summary>
/// <param name="MachineWide">En HKLM (para todos los usuarios: cambiarlo necesita administrador) o en HKCU.</param>
public sealed record StartupApproval(bool MachineWide, string Subkey, string ValueName);

/// <summary>Una alternativa web para una aplicación de escritorio.</summary>
public sealed record WebAlternative(string Name, string Url, string? Note);

/// <summary>Una aplicación (una o varias copias del motor) con lo que consume ahora mismo.</summary>
public sealed record ChromiumApp(
    string Name,
    ChromiumEngine Engine,
    IReadOnlyList<ChromiumInstall> Installs,
    int ProcessCount,
    ulong PrivateBytes,
    AutostartEntry? Autostart,
    WebAlternative? Alternative,
    DateOnly? EngineReleaseDate,
    int? VersionsBehind)
{
    /// <summary>La copia más moderna, que es la que con más probabilidad se usa.</summary>
    public ChromiumInstall Primary => Installs.OrderByDescending(i => i.ChromiumMajor ?? -1).First();

    public int? ChromiumMajor => Primary.ChromiumMajor;
    public ulong SizeBytes => (ulong)Installs.Sum(i => (decimal)i.SizeBytes);
    public bool IsRunning => ProcessCount > 0;

    /// <summary>True si es una copia propia del motor (no un navegador ni el WebView2 compartido).</summary>
    public bool IsHiddenCopy => Engine is not (ChromiumEngine.Browser or ChromiumEngine.WebView2Runtime);

    /// <summary>Días desde que salió la versión de Chromium que lleva (aproximado).</summary>
    public int? AgeDays(DateOnly today) => EngineReleaseDate is { } d ? today.DayNumber - d.DayNumber : null;
}

/// <summary>Una aplicación que usa el WebView2 compartido de Windows.</summary>
public sealed record WebView2Host(string Name, string? ExecutablePath, int ProcessCount, ulong PrivateBytes);

/// <summary>Resultado completo del detector.</summary>
public sealed record ChromiumScan(
    IReadOnlyList<ChromiumApp> Apps,
    IReadOnlyList<WebView2Host> WebView2Hosts,
    int? CurrentChromiumMajor,
    DateTime ScannedAt,
    TimeSpan Elapsed,
    bool Partial,
    IReadOnlyList<string> Errors)
{
    public static ChromiumScan Empty { get; } = new([], [], null, DateTime.MinValue, TimeSpan.Zero, false, []);

    /// <summary>Aplicaciones que llevan su propia copia de Chromium, de mayor a menor consumo.</summary>
    public IEnumerable<ChromiumApp> HiddenCopies => Apps.Where(a => a.IsHiddenCopy);
}
