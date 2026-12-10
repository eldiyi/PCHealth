using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PCHealth.Core.SystemHealth;

/// <summary>Una tarea programada que no es de Windows.</summary>
/// <param name="RepeatEvery">Intervalo de repetición más corto, si se repite.</param>
public sealed record ScheduledTaskInfo(string Path, string Name, string? Author, string? Command,
    bool AtLogon, bool AtBoot, TimeSpan? RepeatEvery)
{
    /// <summary>"OneDrive Startup Task (Microsoft Corporation)".</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Author) ? Name : $"{Name} ({Author})";
}

/// <summary>Lee el Programador de tareas (COM Schedule.Service).</summary>
public static partial class ScheduledTaskReader
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>Tareas activas fuera de la carpeta \Microsoft\ que ejecutan un programa.</summary>
    public static List<ScheduledTaskInfo> ReadThirdParty(ICollection<string>? errors = null)
    {
        var result = new List<ScheduledTaskInfo>();
        object? service = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return result;
            service = Activator.CreateInstance(type);
            dynamic s = service!;
            s.Connect();
            Walk(s.GetFolder("\\"), result);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException)
        {
            errors?.Add($"Programador de tareas: {ex.Message}");
        }
        finally
        {
            if (service is not null) Marshal.FinalReleaseComObject(service);
        }
        return result;
    }

    private static void Walk(dynamic folder, List<ScheduledTaskInfo> result)
    {
        string folderPath = folder.Path;
        if (folderPath.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) return;

        foreach (dynamic task in folder.GetTasks(0))
        {
            try
            {
                if (!(bool)task.Enabled) continue;
                if (Parse((string)task.Path, (string)task.Xml) is { Command: not null } info) result.Add(info);
            }
            catch (Exception ex) when (ex is COMException or XmlException or UnauthorizedAccessException) { }
        }
        foreach (dynamic sub in folder.GetFolders(0))
            Walk(sub, result);
    }

    /// <summary>Interpreta la definición XML de una tarea.</summary>
    public static ScheduledTaskInfo Parse(string path, string xml)
    {
        var root = XElement.Parse(xml);
        var author = root.Element(Ns + "RegistrationInfo")?.Element(Ns + "Author")?.Value.Trim();
        if (author?.StartsWith("$(") == true) author = null; // recurso sin resolver
        var command = root.Element(Ns + "Actions")?.Elements(Ns + "Exec").Select(e => e.Element(Ns + "Command")?.Value.Trim()).FirstOrDefault(c => !string.IsNullOrEmpty(c));

        var triggers = root.Element(Ns + "Triggers")?.Elements().Where(t => (string?)t.Element(Ns + "Enabled") != "false").ToList() ?? [];
        TimeSpan? repeat = null;
        foreach (var interval in triggers.Select(t => t.Element(Ns + "Repetition")?.Element(Ns + "Interval")?.Value))
        {
            if (string.IsNullOrEmpty(interval)) continue;
            try
            {
                var ts = XmlConvert.ToTimeSpan(interval);
                if (repeat is null || ts < repeat) repeat = ts;
            }
            catch (FormatException) { }
        }

        return new ScheduledTaskInfo(path, CleanName(path), author, command,
            triggers.Any(t => t.Name.LocalName == "LogonTrigger"),
            triggers.Any(t => t.Name.LocalName == "BootTrigger"),
            repeat);
    }

    /// <summary>Quita del nombre los SID y GUID que añaden algunas tareas por usuario.</summary>
    internal static string CleanName(string path)
    {
        var name = path.TrimEnd('\\').Split('\\')[^1];
        name = SidOrGuid().Replace(name, "").Trim(' ', '-', '_');
        return name.Length > 0 ? name : path;
    }

    // HP y otros añaden «-sid-S-1-5-…» a la copia por usuario de la tarea: se quita también el «-sid».
    [GeneratedRegex(@"(?:-sid-)?S-1-5-[\d-]+|\{?[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}\}?|\b[0-9A-F]{16}\b")]
    private static partial Regex SidOrGuid();
}
