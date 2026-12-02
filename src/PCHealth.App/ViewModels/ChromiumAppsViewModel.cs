using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Theme;
using PCHealth.Core.Actions;
using PCHealth.Core.Apps;
using PCHealth.Core.Formatting;

namespace PCHealth.App.ViewModels;

/// <summary>Una aplicación con su propio Chromium, lista para mostrarse.</summary>
public sealed record ChromiumAppRow(
    string Name,
    string EngineText,
    string AgeText,
    Brush AgeBrush,
    string SizeText,
    string CopiesText,
    string RamText,
    string ProcessesText,
    bool Autostart,
    WebAlternative? Alternative,
    string Folder,
    string FoldersTooltip,
    ChromiumApp App)
{
    public bool CanToggleAutostart => App.Autostart?.Approval is not null;
    public string AutostartActionText => App.Autostart is { Enabled: true } ? "Quitar del inicio" : "Abrir al iniciar";

    public bool HasAlternative => Alternative is not null;
    public bool HasCopies => CopiesText.Length > 0;
}

/// <summary>Una aplicación que usa el WebView2 compartido.</summary>
public sealed record WebView2Row(string Name, string ProcessesText, string RamText);

/// <summary>Pestaña "Navegadores escondidos": apps que llevan su propia copia de Chromium.</summary>
public sealed partial class ChromiumAppsViewModel : ObservableObject
{
    public ObservableCollection<ChromiumAppRow> Apps { get; } = [];
    public ObservableCollection<WebView2Row> WebView2 { get; } = [];

    public ActionsService Actions => ActionsService.Instance;

    [ObservableProperty] private bool _hasScan;
    [ObservableProperty] private bool _hasApps;
    [ObservableProperty] private bool _hasWebView2;
    [ObservableProperty] private string _statusText = "Buscando aplicaciones con Chromium…";
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _diskText = "—";
    [ObservableProperty] private string _diskDetail = "";
    [ObservableProperty] private string _ramText = "—";
    [ObservableProperty] private string _ramDetail = "";
    [ObservableProperty] private string _outdatedText = "—";
    [ObservableProperty] private string _outdatedDetail = "";
    [ObservableProperty] private Brush _outdatedBrush = Palette.Brush(Palette.Unknown);
    [ObservableProperty] private string _autostartText = "—";
    [ObservableProperty] private string _autostartDetail = "";
    [ObservableProperty] private string _footerText = "";
    [ObservableProperty] private string _browsersText = "";

    public void BeginLoading()
    {
        HasScan = false;
        StatusText = "Buscando aplicaciones con Chromium… (la primera vez puede tardar unos 20 s)";
    }

    public void ShowError(string message)
    {
        HasScan = false;
        StatusText = $"No se pudo analizar: {message}";
    }

    public void Load(ChromiumScan scan)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var hidden = scan.HiddenCopies.ToList();

        Title = hidden.Count switch
        {
            0 => "Ninguna aplicación lleva su propio Chromium",
            1 => "1 aplicación lleva su propio navegador Chromium",
            var n => $"{n} aplicaciones llevan su propio navegador Chromium",
        };

        var disk = (ulong)hidden.Sum(a => (decimal)a.SizeBytes);
        var running = hidden.Where(a => a.IsRunning).ToList();
        var ram = (ulong)running.Sum(a => (decimal)a.PrivateBytes);
        var outdated = hidden.Count(a => a.AgeDays(today) >= ChromiumAge.VeryOldDays);
        var autostart = hidden.Count(a => a.Autostart is { Enabled: true });

        DiskText = ByteSize.Format(disk);
        DiskDetail = $"en {hidden.Count} copias del motor";
        RamText = running.Count > 0 ? ByteSize.Format(ram) : "0";
        RamDetail = running.Count switch { 0 => "ninguna está abierta", 1 => "en 1 app abierta", var n => $"en {n} apps abiertas" };
        OutdatedText = outdated.ToString();
        OutdatedDetail = "con un motor de hace más de un año";
        OutdatedBrush = Palette.Brush(outdated > 0 ? Palette.Caution : Palette.Good);
        AutostartText = autostart.ToString();
        AutostartDetail = "se abren al iniciar Windows";

        Apps.Clear();
        foreach (var a in hidden) Apps.Add(ToRow(a, today));
        HasApps = Apps.Count > 0;

        WebView2.Clear();
        foreach (var h in scan.WebView2Hosts)
            WebView2.Add(new WebView2Row(h.Name, Processes(h.ProcessCount), ByteSize.Format(h.PrivateBytes)));
        HasWebView2 = WebView2.Count > 0;

        var browsers = scan.Apps.Where(a => !a.IsHiddenCopy)
            .Select(a => a.ChromiumMajor is { } m ? $"{a.Name} (Chromium {m})" : a.Name)
            .Distinct()
            .ToList();
        BrowsersText = browsers.Count > 0
            ? $"No cuentan como copias escondidas los navegadores ni el runtime compartido: {string.Join(", ", browsers)}." +
              (scan.CurrentChromiumMajor is { } cur ? $" La antigüedad se compara con Chromium {cur}, el más reciente de este equipo." : "")
            : "";

        FooterText = $"Analizado en {scan.Elapsed.TotalSeconds:F1} s" + (scan.Partial ? " · búsqueda incompleta (se agotó el tiempo)" : "");
        HasScan = true;
    }

    private static ChromiumAppRow ToRow(ChromiumApp a, DateOnly today)
    {
        var age = a.AgeDays(today);
        var ageColor = age switch
        {
            null => Palette.Unknown,
            >= ChromiumAge.VeryOldDays => Palette.Bad,
            >= ChromiumAge.OldDays => Palette.Caution,
            _ => Palette.Good,
        };
        var engine = a.Primary.EngineVersion is { } e ? e : a.Engine.ToString();
        if (a.ChromiumMajor is { } major) engine += $" · Chromium {major}";

        return new ChromiumAppRow(
            a.Name,
            engine,
            age is { } d ? char.ToUpper(ChromiumAge.Describe(d)[0]) + ChromiumAge.Describe(d)[1..] : "Versión desconocida",
            Palette.Brush(ageColor),
            ByteSize.Format(a.SizeBytes),
            a.Installs.Count > 1 ? $"{a.Installs.Count} copias" : "",
            a.IsRunning ? ByteSize.Format(a.PrivateBytes) : "—",
            a.IsRunning ? Processes(a.ProcessCount) : "cerrada",
            a.Autostart is { Enabled: true },
            a.Alternative,
            a.Primary.Directory,
            string.Join("\n", a.Installs.Select(i => i.Directory)),
            a);
    }

    private static string Processes(int n) => n == 1 ? "1 proceso" : $"{n} procesos";

    [RelayCommand]
    private static void OpenFolder(ChromiumAppRow? row)
    {
        if (row is null || !Directory.Exists(row.Folder)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{row.Folder}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private static void OpenAlternative(ChromiumAppRow? row)
    {
        // Solo direcciones https de la lista incluida en el programa.
        if (row?.Alternative is { Url: var url } && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ================================================================= modo de acciones

    [ObservableProperty] private string _actionStatus = "";

    [RelayCommand]
    private async Task UninstallAsync(ChromiumAppRow? row)
    {
        if (row is null) return;
        var programs = await Task.Run(Uninstallers.ReadAll);
        if (Uninstallers.Find(programs, row.Name, row.App.Primary.InstallRoot) is not { } program)
        {
            ActionStatus = $"No se ha encontrado el desinstalador de {row.Name} en «Aplicaciones instaladas». Prueba desde Configuración → Aplicaciones.";
            return;
        }
        if (await Actions.RunAsync(Uninstallers.Plan(program), () => Uninstallers.Launch(program, Actions.Log)) is { } result)
            ActionStatus = result.Ok
                ? $"Se ha abierto el desinstalador de {program.Name}. Cuando termine, pulsa «Actualizar» en Resumen para volver a analizar."
                : $"No se pudo abrir el desinstalador: {result.Errors.FirstOrDefault()}";
    }

    [RelayCommand]
    private async Task ToggleAutostartAsync(ChromiumAppRow? row)
    {
        if (row?.App.Autostart is not { } entry) return;
        var enable = !entry.Enabled;
        if (await Actions.RunAsync(StartupManager.Plan(entry, enable), () => StartupManager.Execute(entry, enable, Actions.Log)) is not { } result)
            return;
        if (!result.Ok)
        {
            ActionStatus = $"No se pudo cambiar: {result.Errors.FirstOrDefault()}";
            return;
        }
        var updated = row.App with { Autostart = entry with { Enabled = enable } };
        var index = Apps.IndexOf(row);
        if (index >= 0) Apps[index] = ToRow(updated, DateOnly.FromDateTime(DateTime.Today));
        ActionStatus = enable ? $"{row.Name} volverá a abrirse al iniciar sesión." : $"{row.Name} ya no se abrirá al iniciar sesión.";
    }
}
