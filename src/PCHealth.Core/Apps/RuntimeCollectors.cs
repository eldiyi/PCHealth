using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCHealth.Core.Inventory;

namespace PCHealth.Core.Apps;

/// <summary>Un proceso en ejecución con su memoria privada.</summary>
public sealed record ProcessSample(int Pid, int ParentPid, string Name, string? ExecutablePath, ulong PrivateBytes);

/// <summary>Lista los procesos con WMI (incluye el proceso padre, que Process no da).</summary>
public static class ProcessSampler
{
    public static List<ProcessSample> Sample(ICollection<string>? errors = null)
        => WmiHelper.Query(WmiHelper.CimV2,
                "SELECT ProcessId, ParentProcessId, Name, ExecutablePath, PrivatePageCount FROM Win32_Process", errors)
            .Select(p => new ProcessSample(
                (int)p.U64("ProcessId"), (int)p.U64("ParentProcessId"), p.Str("Name"),
                p.Str("ExecutablePath") is { Length: > 0 } path ? path : null,
                p.U64("PrivatePageCount")))
            .ToList();
}

/// <summary>Programas que se abren al iniciar sesión: claves Run del registro y carpetas Inicio.</summary>
public static class AutostartReader
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    internal const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<AutostartEntry> Read()
    {
        var entries = new List<AutostartEntry>();
        ReadRun(entries, Registry.CurrentUser, RunKey, "Run", "Registro (usuario)");
        ReadRun(entries, Registry.LocalMachine, RunKey, "Run", "Registro (equipo)");
        ReadRun(entries, Registry.LocalMachine, RunKey32, "Run32", "Registro (equipo, 32 bits)");
        ReadStartupFolder(entries, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, "Carpeta Inicio");
        ReadStartupFolder(entries, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, "Carpeta Inicio (todos)");
        return entries;
    }

    private static void ReadRun(List<AutostartEntry> entries, RegistryKey hive, string path, string approvedName, string source)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command)) continue;
                entries.Add(new AutostartEntry(name, command, ExecutableFromCommand(command), source,
                    IsApproved(hive, approvedName, name), new StartupApproval(hive == Registry.LocalMachine, approvedName, name)));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    private static void ReadStartupFolder(List<AutostartEntry> entries, string folder, RegistryKey hive, string source)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var target = fileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) : file;
            entries.Add(new AutostartEntry(Path.GetFileNameWithoutExtension(file), target ?? file, target, source,
                IsApproved(hive, "StartupFolder", fileName), new StartupApproval(hive == Registry.LocalMachine, "StartupFolder", fileName)));
        }
    }

    /// <summary>
    /// El Administrador de tareas guarda aquí lo que el usuario ha desactivado. El primer byte es
    /// par (02, 06) si está activo e impar (03, 07) si está desactivado. Sin valor = activo.
    /// </summary>
    private static bool IsApproved(RegistryKey hive, string approvedName, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(ApprovedKey + approvedName);
            return key?.GetValue(valueName) is not byte[] { Length: > 0 } data || (data[0] & 1) == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    /// <summary>"\"C:\x\Update.exe\" --processStart Discord.exe" → C:\x\Update.exe</summary>
    internal static string? ExecutableFromCommand(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }

    /// <summary>Destino de un acceso directo (.lnk) usando WScript.Shell.</summary>
    private static string? ShortcutTarget(string lnk)
    {
        object? shell = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return null;
            shell = Activator.CreateInstance(type);
            dynamic sh = shell!;
            dynamic shortcut = sh.CreateShortcut(lnk);
            string target = shortcut.TargetPath;
            Marshal.FinalReleaseComObject(shortcut);
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                       or NotSupportedException or PlatformNotSupportedException)
        {
            return null;
        }
        finally
        {
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }
}

/// <summary>Reparte procesos y entradas de arranque entre las aplicaciones detectadas.</summary>
public static class RuntimeAttribution
{
    public const string WebView2ProcessName = "msedgewebview2.exe";

    /// <summary>
    /// Devuelve, para cada copia del motor (por su carpeta), los procesos que corren desde ella.
    /// Cada proceso cuenta una sola vez: gana la carpeta más específica.
    /// </summary>
    public static Dictionary<ChromiumInstall, List<ProcessSample>> AttributeProcesses(
        IReadOnlyList<ChromiumInstall> installs, IReadOnlyList<ProcessSample> processes)
    {
        var result = installs.ToDictionary(i => i, _ => new List<ProcessSample>());
        // Primero las rutas más largas (más específicas).
        var byPath = installs
            .SelectMany(i => new[] { (Install: i, Path: i.Directory), (Install: i, Path: i.InstallRoot) })
            .DistinctBy(x => x.Path.ToUpperInvariant() + "|" + x.Install.Directory)
            .OrderByDescending(x => x.Path.Length)
            .ToList();

        foreach (var p in processes)
        {
            if (p.ExecutablePath is null) continue;
            var match = byPath.FirstOrDefault(x => IsInside(p.ExecutablePath, x.Path));
            if (match.Install is not null) result[match.Install].Add(p);
        }
        return result;
    }

    /// <summary>Agrupa los procesos de WebView2 por la aplicación que los abrió.</summary>
    public static List<WebView2Host> WebView2Hosts(IReadOnlyList<ProcessSample> processes)
    {
        var byPid = processes.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        var groups = new Dictionary<string, (ProcessSample Host, int Count, ulong Bytes)>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in processes.Where(IsWebView2))
        {
            // Sube por los padres hasta el primero que no sea WebView2 (con límite por si hay ciclos).
            var current = p;
            for (var i = 0; i < 16 && IsWebView2(current) && byPid.TryGetValue(current.ParentPid, out var parent) && parent.Pid != current.Pid; i++)
                current = parent;
            if (IsWebView2(current)) continue; // el padre ya no existe

            var key = current.ExecutablePath ?? current.Name;
            groups[key] = groups.TryGetValue(key, out var g)
                ? (g.Host, g.Count + 1, g.Bytes + p.PrivateBytes)
                : (current, 1, p.PrivateBytes);
        }

        return groups.Values
            .Select(g => new WebView2Host(HostName(g.Host), g.Host.ExecutablePath, g.Count, g.Bytes))
            .OrderByDescending(h => h.PrivateBytes)
            .ToList();
    }

    private static bool IsWebView2(ProcessSample p) => p.Name.Equals(WebView2ProcessName, StringComparison.OrdinalIgnoreCase);

    private static string HostName(ProcessSample host)
    {
        if (host.ExecutablePath is { } path)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                var name = !string.IsNullOrWhiteSpace(v.FileDescription) ? v.FileDescription : v.ProductName;
                // "Microsoft® Windows® Operating System" no dice qué proceso es.
                if (!string.IsNullOrWhiteSpace(name) && !name.Contains("Operating System", StringComparison.OrdinalIgnoreCase))
                    return name.Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException) { }
        }
        return Path.GetFileNameWithoutExtension(host.Name);
    }

    /// <summary>La entrada de arranque activa que lanza algo de la carpeta de la aplicación.</summary>
    public static AutostartEntry? AutostartFor(IEnumerable<ChromiumInstall> installs, IReadOnlyList<AutostartEntry> entries)
    {
        var paths = installs.SelectMany(i => new[] { i.Directory, i.InstallRoot }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return entries
            .Where(e => e.ExecutablePath is not null && paths.Any(p => IsInside(e.ExecutablePath, p)))
            .OrderByDescending(e => e.Enabled)
            .FirstOrDefault();
    }

    internal static bool IsInside(string path, string folder)
    {
        var f = folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return path.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }
}
