using System.Diagnostics;
using Microsoft.Win32;

namespace PCHealth.Core.Actions;

/// <summary>Un programa instalado, según «Aplicaciones instaladas» de Windows.</summary>
public sealed record InstalledProgram(string Name, string? Publisher, string? InstallLocation, string UninstallCommand, bool MachineWide);

/// <summary>Busca el desinstalador de un programa y lo abre (el programa hace el resto con su propio asistente).</summary>
public static class Uninstallers
{
    private static readonly string[] Keys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    public static IReadOnlyList<InstalledProgram> ReadAll()
    {
        var result = new List<InstalledProgram>();
        foreach (var (hive, machine) in new[] { (Registry.LocalMachine, true), (Registry.CurrentUser, false) })
        foreach (var path in Keys)
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key is null) continue;
                foreach (var sub in key.GetSubKeyNames())
                {
                    using var app = key.OpenSubKey(sub);
                    if (app?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                    if (app.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    // Siempre el desinstalador normal (no el silencioso): que el usuario vea el asistente.
                    var command = app.GetValue("UninstallString") as string;
                    if (string.IsNullOrWhiteSpace(command)) continue;
                    result.Add(new InstalledProgram(name.Trim(), app.GetValue("Publisher") as string,
                        app.GetValue("InstallLocation") as string, command.Trim(), machine));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return result;
    }

    /// <summary>
    /// El programa que corresponde a una app: primero por carpeta de instalación, luego por nombre.
    /// </summary>
    public static InstalledProgram? Find(IReadOnlyList<InstalledProgram> programs, string appName, string? installRoot)
    {
        if (installRoot is { Length: > 0 })
        {
            var root = Normalize(installRoot);
            var byFolder = programs.FirstOrDefault(p => p.InstallLocation is { Length: > 0 } loc &&
                (root.StartsWith(Normalize(loc), StringComparison.OrdinalIgnoreCase) || Normalize(loc).StartsWith(root, StringComparison.OrdinalIgnoreCase)));
            if (byFolder is not null) return byFolder;
            // Muchas apps no rellenan InstallLocation, pero su desinstalador está dentro de la carpeta.
            var byCommand = programs.FirstOrDefault(p => Executable(p.UninstallCommand) is { } exe &&
                Normalize(exe).StartsWith(root, StringComparison.OrdinalIgnoreCase));
            if (byCommand is not null) return byCommand;
        }
        // La tabla de winget recorta los nombres largos con «…»: «Microsoft Visual C++ 2015-2022 Redistribu…».
        if (appName.EndsWith('…') && appName.TrimEnd('…').Trim() is { Length: >= 3 } prefix)
            return programs.Where(p => p.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).MinBy(p => p.Name.Length);
        return programs.FirstOrDefault(p => p.Name.Equals(appName, StringComparison.OrdinalIgnoreCase))
               ?? programs.FirstOrDefault(p => p.Name.StartsWith(appName + " ", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Si el programa sigue en «Aplicaciones instaladas» (misma entrada: nombre y desinstalador).</summary>
    public static bool IsStillInstalled(IReadOnlyList<InstalledProgram> programs, InstalledProgram program) =>
        programs.Any(p => p.Name.Equals(program.Name, StringComparison.OrdinalIgnoreCase) &&
                          p.UninstallCommand.Equals(program.UninstallCommand, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Espera a que el desinstalador termine de quitar el programa. No se espera al proceso del desinstalador porque
    /// muchos se copian a una carpeta temporal y siguen desde ahí; se mira «Aplicaciones instaladas» cada pocos segundos.
    /// Devuelve true si se ha quitado; false si se agota el tiempo (cancelado o aún en marcha).
    /// </summary>
    public static async Task<bool> WaitUntilGoneAsync(InstalledProgram program, TimeSpan timeout, CancellationToken cancel = default,
        Func<IReadOnlyList<InstalledProgram>>? read = null, TimeSpan? every = null)
    {
        read ??= ReadAll;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(every ?? TimeSpan.FromSeconds(3), cancel);
            if (!IsStillInstalled(await Task.Run(read, cancel), program)) return true;
        }
        return false;
    }

    public static ActionPlan Plan(InstalledProgram program) => new(
        $"Desinstalar «{program.Name}»",
        "Se abrirá el desinstalador del propio programa; tú decides en él si sigues adelante.",
        "Para recuperarlo habrá que volver a instalarlo.",
        "Abrir el desinstalador",
        [new PlannedItem(program.UninstallCommand, 0, program.Publisher)]) { ChangesSystem = true };

    public static ActionResult Launch(InstalledProgram program, ActionLog log)
    {
        string? error = null;
        try
        {
            var (exe, args) = Split(program.UninstallCommand);
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            error = ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } ? "cancelado" : ex.Message;
        }
        log.Write(new ActionLogEntry(DateTime.Now, "Abrir desinstalador", program.Name, error is null, error ?? program.UninstallCommand));
        return new ActionResult(error is null ? 1 : 0, error is null ? 0 : 1, 0, error is null ? [] : [error]);
    }

    /// <summary>
    /// Separa ejecutable y argumentos. Se ejecuta el programa directamente (no a través de cmd),
    /// así que nada del texto puede colar otro comando.
    /// </summary>
    internal static (string Exe, string Args) Split(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            if (end > 1) return (c[1..end], c[(end + 1)..].Trim());
        }
        // MsiExec.exe /X{GUID} y rutas sin comillas con espacios: hasta el .exe.
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (c[..(exe + 4)], c[(exe + 4)..].Trim());
        var space = c.IndexOf(' ');
        return space > 0 ? (c[..space], c[(space + 1)..]) : (c, "");
    }

    internal static string? Executable(string command)
    {
        var exe = Split(command).Exe;
        return Path.IsPathFullyQualified(exe) ? exe : null;
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
}
