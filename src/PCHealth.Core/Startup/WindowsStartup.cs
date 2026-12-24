using Microsoft.Win32;

namespace PCHealth.Core.Startup;

/// <summary>Dónde se guarda la orden de arrancar con Windows (en las pruebas, un diccionario).</summary>
public interface IStartupStore
{
    string? Get(string name);
    void Set(string name, string value);
    void Delete(string name);
}

/// <summary>Valores de <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>: arrancan al entrar en la sesión, sin administrador.</summary>
public sealed class RunKeyStore : IStartupStore
{
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? Get(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(name) as string;
    }

    public void Set(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

/// <summary>
/// «Arrancar PCHealth con Windows»: la app se abre escondida en la bandeja (<see cref="TrayArgument"/>) al entrar en la
/// sesión, para vigilar el equipo y avisar si algo empeora. Lo que manda es el registro, no ajustes.json, para que
/// lo que se ve en la app coincida con lo que Windows hará de verdad.
/// </summary>
public static class WindowsStartup
{
    public const string ValueName = "PCHealth";

    /// <summary>Arranca sin abrir la ventana: solo el icono de la bandeja.</summary>
    public const string TrayArgument = "--bandeja";

    public static IStartupStore CurrentUser { get; } = new RunKeyStore();

    public static string Command(string exePath) => $"\"{exePath}\" {TrayArgument}";

    /// <summary>La ruta del programa de una orden («"C:\…\x.exe" --bandeja», o sin comillas).</summary>
    public static string? ExePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var c = command.Trim();
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }

    public static bool IsEnabled(IStartupStore store) => !string.IsNullOrWhiteSpace(store.Get(ValueName));

    public static void Set(IStartupStore store, string exePath, bool enabled)
    {
        if (enabled) store.Set(ValueName, Command(exePath));
        else store.Delete(ValueName);
    }

    /// <summary>
    /// Al abrir la app: si la orden apunta a un programa que ya no está (se ha movido, o se ha borrado la versión
    /// portable anterior tras bajar la nueva), se cambia por este. Devuelve si la ha cambiado.
    /// </summary>
    public static bool Repair(IStartupStore store, string exePath, Func<string, bool> exists)
    {
        if (ExePath(store.Get(ValueName)) is not { } registered || SamePath(registered, exePath) || exists(registered)) return false;
        store.Set(ValueName, Command(exePath));
        return true;
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

/// <summary>Cuándo vuelve a revisar el equipo la app que se ha quedado en la bandeja.</summary>
public static class BackgroundChecks
{
    /// <summary>Al arrancar con Windows se espera un poco para no frenar el inicio de la sesión.</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(90);

    /// <summary>Con la ventana escondida, un diagnóstico cada este tiempo (el historial guarda uno al día).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(12);

    /// <summary>Solo con la ventana escondida (si se ve, ya se revisa al pulsar) y sin otra revisión en marcha.</summary>
    public static bool ShouldCheck(DateTime? lastCheck, DateTime now, bool windowVisible, bool busy)
        => !windowVisible && !busy && (lastCheck is not { } last || now - last >= Interval || now < last);
}
