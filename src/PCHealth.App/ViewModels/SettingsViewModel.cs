using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Accessibility;
using PCHealth.Core.Actions;
using PCHealth.Core.Service;
using PCHealth.Core.Startup;
using PCHealth.Core.Updates;

namespace PCHealth.App.ViewModels;

/// <summary>
/// Ajustes: arrancar con Windows, quedarse en la bandeja, avisos, tema, modo ligero, buscar versiones nuevas y el
/// servicio en segundo plano. Cada cambio se guarda al momento en ajustes.json (o en el registro, para el arranque).
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public static IReadOnlyList<string> ThemeOptions { get; } = ["Como Windows", "Claro", "Oscuro"];
    public static IReadOnlyList<string> LightModeOptions { get; } = ["Automático (según el equipo)", "Activado", "Desactivado"];
    public static IReadOnlyList<string> TextSizeOptions { get; } = TextScale.Options.Select(o => o.Label).ToList();

    private bool _loading;

    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _startupAvailable = true;
    [ObservableProperty] private bool _keepInTray;
    [ObservableProperty] private bool _trayNotifications = true;
    [ObservableProperty] private bool _checkForUpdates = true;
    [ObservableProperty] private int _themeIndex;
    [ObservableProperty] private int _lightModeIndex;
    [ObservableProperty] private int _textSizeIndex;
    [ObservableProperty] private string _textSizeNote = "";
    [ObservableProperty] private bool _highContrast;
    [ObservableProperty] private string? _message;

    /// <summary>El modo ligero se decide al abrir: cambiarlo se nota la próxima vez.</summary>
    public string LightModeNote => App.Light.Enabled
        ? $"Ahora está activado ({App.Light.Reason}). Los cambios se aplican la próxima vez que abras PCHealth."
        : "Ahora está desactivado. Los cambios se aplican la próxima vez que abras PCHealth.";

    // ── Servicio en segundo plano ────────────────────────────────────────────────────────────────
    [ObservableProperty] private string _serviceStatus = "Comprobando…";
    [ObservableProperty] private string _serviceExplanation = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasServiceButton))]
    private string? _serviceButtonText;
    public bool HasServiceButton => ServiceButtonText is not null;
    [ObservableProperty] private bool _showReleasesLink;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetUpServiceCommand))]
    private bool _serviceBusy;
    private ServiceOffer _offer = ServiceOffer.Unknown;
    private string? _serviceSource;

    public string DataFolder { get; } = Path.GetDirectoryName(AppSettings.DefaultPath) ?? "";

    /// <summary>Vuelve a leer los ajustes (al abrir la pestaña: el arranque o el servicio pueden haber cambiado fuera).</summary>
    public void Refresh()
    {
        _loading = true;
        try
        {
            var s = AppSettings.Load();
            KeepInTray = s.KeepInTray;
            TrayNotifications = s.TrayNotifications;
            CheckForUpdates = s.CheckForUpdates;
            ThemeIndex = s.Theme switch { "claro" => 1, "oscuro" => 2, _ => 0 };
            LightModeIndex = s.LightMode switch { "si" => 1, "no" => 2, _ => 0 };
            TextSizeIndex = TextScale.IndexOf(s.TextSize);
            UpdateTextSizeNote();
            HighContrast = Theme.ThemeManager.IsHighContrast;
            try
            {
                StartWithWindows = WindowsStartup.IsEnabled(WindowsStartup.CurrentUser);
                StartupAvailable = Environment.ProcessPath is not null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                StartupAvailable = false;
            }
        }
        finally
        {
            _loading = false;
        }
        _ = LoadServiceAsync();
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (_loading) return;
        try
        {
            change(AppSettings.Load()).Save();
            Message = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = "No se ha podido guardar el ajuste: " + ex.Message;
        }
    }

    partial void OnKeepInTrayChanged(bool value) => Save(s => s with { KeepInTray = value });
    partial void OnTrayNotificationsChanged(bool value) => Save(s => s with { TrayNotifications = value });
    partial void OnCheckForUpdatesChanged(bool value) => Save(s => s with { CheckForUpdates = value });

    partial void OnThemeIndexChanged(int value)
    {
        var name = value switch { 1 => "claro", 2 => "oscuro", _ => null };
        Save(s => s with { Theme = name });
        if (!_loading) Theme.ThemeManager.Set(Theme.ThemeManager.Parse(name));
    }

    partial void OnTextSizeIndexChanged(int value)
    {
        var setting = TextScale.Options[Math.Clamp(value, 0, TextScale.Options.Count - 1)].Setting;
        Save(s => s with { TextSize = setting });
        if (!_loading) Theme.TextScaleManager.Set(setting);
        UpdateTextSizeNote();
    }

    private void UpdateTextSizeNote()
    {
        var windows = TextScale.ReadWindowsPercent();
        TextSizeNote = TextSizeIndex == 0
            ? $"Agranda texto, botones e iconos a la vez. Ahora Windows lo tiene al {windows} % (Configuración › Accesibilidad › Tamaño del texto)."
            : "Agranda texto, botones e iconos a la vez. Elige «Como Windows» para usar el tamaño de Configuración › Accesibilidad › Tamaño del texto.";
    }

    partial void OnLightModeIndexChanged(int value) => Save(s => s with { LightMode = value switch { 1 => "si", 2 => "no", _ => null } });

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_loading || Environment.ProcessPath is not { } exe) return;
        try
        {
            WindowsStartup.Set(WindowsStartup.CurrentUser, exe, value);
            Message = value
                ? "Al encender el equipo, PCHealth se abrirá escondido en la bandeja (junto al reloj) y revisará el equipo sin molestar."
                : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Message = "Windows no ha dejado cambiar el arranque: " + ex.Message;
            _loading = true;
            StartWithWindows = !value;
            _loading = false;
        }
    }

    private async Task LoadServiceAsync()
    {
        var (state, source) = await Task.Run(() =>
            (ServiceInstallation.Query(), ServiceSetup.FindServiceFolder(AppContext.BaseDirectory)));
        _serviceSource = source;
        _offer = ServiceSetup.Offer(state, source is not null);
        ServiceStatus = _offer switch
        {
            ServiceOffer.Running => "En marcha",
            ServiceOffer.Start => "Instalado, pero parado",
            ServiceOffer.Unknown => "No se sabe",
            _ => "No instalado",
        };
        ServiceExplanation = ServiceSetup.Describe(_offer);
        ServiceButtonText = _offer switch
        {
            ServiceOffer.Install => "Instalar el servicio",
            ServiceOffer.Start => "Ponerlo en marcha",
            _ => null,
        };
        ShowReleasesLink = _offer == ServiceOffer.NeedsInstaller && UpdateChecker.Repository is not null;
        SetUpServiceCommand.NotifyCanExecuteChanged();
    }

    private bool CanSetUpService() => !ServiceBusy && _offer is ServiceOffer.Install or ServiceOffer.Start;

    /// <summary>
    /// Instala o arranca el servicio. Cambia el sistema: pasa por el modo de acciones (vista previa, confirmación y
    /// registro) y Windows pide permiso de administrador solo para ese paso.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSetUpService))]
    private async Task SetUpServiceAsync()
    {
        if (Environment.ProcessPath is not { } exe) return;
        var actions = ActionsService.Instance;
        if (!actions.Enabled)
        {
            Message = "Para instalar el servicio activa antes el «Modo de acciones» (arriba a la derecha).";
            return;
        }
        var install = _offer == ServiceOffer.Install;
        var plan = new ActionPlan(
            install ? "Instalar el servicio en segundo plano" : "Poner en marcha el servicio",
            install
                ? "Se copia el servicio de PCHealth a Archivos de programa y se registra en Windows para que arranque solo. " +
                  "Windows te pedirá permiso de administrador."
                : "Se arranca el servicio de PCHealth, que ya estaba instalado. Windows te pedirá permiso de administrador.",
            "Se puede quitar cuando quieras con «pchealth servicio desinstalar» en una consola de administrador, o desinstalando PCHealth.",
            install ? "Instalar" : "Ponerlo en marcha",
            [new PlannedItem(install ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PCHealth", "Servicio") : "Servicio PCHealth", 0)])
        {
            ChangesSystem = install,
        };

        ServiceBusy = true;
        Message = null;
        try
        {
            var outcome = ServiceSetupOutcome.Cancelled;
            var result = await actions.RunAsync(plan, () =>
            {
                outcome = ServiceSetup.RunElevatedAsync(exe, install ? ServiceSetup.InstallArgument : ServiceSetup.StartArgument, _serviceSource)
                    .GetAwaiter().GetResult();
                return outcome == ServiceSetupOutcome.Done
                    ? new ActionResult(1, 0, 0, [])
                    : new ActionResult(0, 1, 0, [outcome == ServiceSetupOutcome.Cancelled ? "Se ha cancelado el permiso de administrador." : "No se ha podido completar."]);
            });
            if (result is null) return;
            actions.Log.Write(new ActionLogEntry(DateTime.Now, plan.Title, "Servicio PCHealth", result.Ok, result.Ok ? "Hecho" : result.Errors.FirstOrDefault() ?? ""));
            Message = outcome switch
            {
                ServiceSetupOutcome.Done => "Listo: el servicio está en marcha. Desde ahora PCHealth mide a diario aunque no lo abras.",
                ServiceSetupOutcome.Cancelled => "No se ha cambiado nada: se canceló el permiso de administrador.",
                ServiceSetupOutcome.NotFound => "No se encuentra el servicio junto a PCHealth. Usa el instalador (.msi).",
                _ => "No se ha podido. Prueba con «pchealth servicio instalar» en una consola de administrador.",
            };
        }
        finally
        {
            ServiceBusy = false;
            await LoadServiceAsync();
        }
    }

    [RelayCommand]
    private void OpenReleases()
    {
        if (UpdateChecker.Repository is { } repo)
            Process.Start(new ProcessStartInfo($"https://github.com/{repo}/releases/latest") { UseShellExecute = true })?.Dispose();
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            var psi = new ProcessStartInfo("explorer.exe");
            psi.ArgumentList.Add(DataFolder);
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Message = "No se ha podido abrir la carpeta: " + ex.Message;
        }
    }
}
