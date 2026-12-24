using System.Diagnostics;

namespace PCHealth.Core.Actions;

/// <summary>
/// OneDrive: dejar archivos solo en la nube («Liberar espacio» del Explorador). Siguen apareciendo en el equipo
/// y se descargan solos al abrirlos; la copia local se borra y el espacio queda libre.
/// </summary>
public static class CloudFiles
{
    /// <summary>Carpetas de OneDrive de este usuario (personal y de trabajo o escuela).</summary>
    public static IReadOnlyList<string> OneDriveRoots() =>
        new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
            .Select(Environment.GetEnvironmentVariable)
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Select(p => Path.GetFullPath(p!).TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>La ruta está dentro de alguna de las carpetas (o es una de ellas).</summary>
    public static bool IsInside(string path, IEnumerable<string> roots)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        return roots.Any(r => full.Equals(r, StringComparison.OrdinalIgnoreCase) ||
                              full.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }

    public static ActionPlan PlanFreeUp(string path, long localBytes) => new(
        $"Dejar «{Path.GetFileName(path.TrimEnd('\\'))}» solo en la nube",
        "OneDrive borra la copia que hay en este equipo y la deja en la nube. Los archivos siguen apareciendo en el " +
        "Explorador y se descargan solos al abrirlos (hace falta conexión a internet). El espacio se libera en unos minutos.",
        "Clic derecho en la carpeta → «Mantener siempre en este dispositivo» los vuelve a descargar.",
        "Liberar espacio",
        [new PlannedItem(path, localBytes, "Lo libera OneDrive")]);

    /// <summary>
    /// Lo que se pasa a attrib: quitar «mantener siempre» (-P) y marcar «solo en la nube» (+U).
    /// En una carpeta, a ella y a todo lo que contiene.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> AttribCalls(string path, bool isDirectory) => isDirectory
        ? [["-P", "+U", path], ["-P", "+U", Path.Combine(path, "*"), "/S", "/D"]]
        : [["-P", "+U", path]];

    public static ActionResult Execute(ActionPlan plan, ActionLog log, IReadOnlyList<string> oneDriveRoots)
    {
        var entries = new List<ActionLogEntry>();
        var errors = new List<string>();
        var done = 0;
        foreach (var item in plan.Items)
        {
            var error = FreeUp(item.Path, oneDriveRoots);
            if (error is null) done++;
            else errors.Add($"{item.Path}: {error}");
            entries.Add(new ActionLogEntry(DateTime.Now, "Solo en la nube", item.Path, error is null,
                error ?? Formatting.ByteSize.Format((ulong)item.Bytes)));
        }
        log.Write(entries);
        return new ActionResult(done, plan.Items.Count - done, 0, errors);
    }

    /// <summary>Null si ha ido bien; si no, el motivo.</summary>
    private static string? FreeUp(string path, IReadOnlyList<string> oneDriveRoots)
    {
        if (!IsInside(path, oneDriveRoots)) return "no está dentro de OneDrive";
        var isDirectory = Directory.Exists(path);
        if (!isDirectory && !File.Exists(path)) return "ya no existe";

        foreach (var args in AttribCalls(path, isDirectory))
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "attrib.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            try
            {
                using var p = Process.Start(psi);
                if (p is null) return "no se ha podido iniciar attrib";
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(300_000)) return "attrib no ha terminado en 5 minutos";
                if (p.ExitCode != 0)
                {
                    var message = (stderr.Result + " " + stdout.Result).Trim();
                    return string.IsNullOrEmpty(message) ? $"attrib ha devuelto {p.ExitCode}" : message;
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                return ex.Message;
            }
        }
        return null;
    }
}
