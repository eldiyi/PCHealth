using System.Diagnostics;
using System.Globalization;
using System.Text;
using PCHealth.Core.Actions;

namespace PCHealth.Core.Apps;

/// <summary>Un programa con una versión más nueva en winget.</summary>
public sealed record WingetUpgrade(string Name, string Id, string Version, string Available);

/// <summary>
/// Busca actualizaciones con winget (el gestor de paquetes de Windows) y las relaciona con las aplicaciones
/// que llevan Chromium. Solo consulta el origen «winget»: no acepta condiciones de la Microsoft Store en nombre del usuario.
/// </summary>
public static class WingetUpdates
{
    /// <summary>Lista lo que winget puede actualizar; null si winget no está instalado o no responde.</summary>
    public static async Task<IReadOnlyList<WingetUpgrade>?> ReadAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("winget", "upgrade --source winget --include-unknown --disable-interactivity")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var output = p.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = p.StandardError.ReadToEndAsync(timeout.Token);
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { p.Kill(); } catch (InvalidOperationException) { } throw; }
            return Parse(await output);
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // winget no está instalado
    }

    /// <summary>
    /// Lee la tabla de <c>winget upgrade</c>. Las cabeceras cambian con el idioma de Windows, así que las columnas
    /// se sacan de dónde empieza cada palabra de la cabecera: nombre, id, versión, disponible y origen.
    /// </summary>
    public static IReadOnlyList<WingetUpgrade> Parse(string output)
    {
        // winget dibuja una ruedecita con \r antes de la tabla: de cada línea vale lo último que se escribió.
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        var sep = lines.FindIndex(l => l.Length >= 20 && l.Trim().All(c => c == '-'));
        if (sep < 1) return [];

        var header = lines[sep - 1];
        var starts = Enumerable.Range(0, header.Length).Where(i => header[i] != ' ' && (i == 0 || header[i - 1] == ' ')).ToList();
        if (starts.Count < 4) return [];

        var result = new List<WingetUpgrade>();
        foreach (var line in lines.Skip(sep + 1))
        {
            if (string.IsNullOrWhiteSpace(line) || line.Length <= starts[3]) break; // fin de la tabla: vienen los totales
            string Col(int i) => (i + 1 < starts.Count ? line[starts[i]..Math.Min(line.Length, starts[i + 1])] : line[starts[i]..]).Trim();
            var id = Col(1);
            if (!IsSafeId(id)) continue;
            result.Add(new WingetUpgrade(Col(0), id, Col(2), Col(3)));
        }
        return result;
    }

    /// <summary>La actualización de winget que corresponde a una aplicación, comparando las palabras del nombre.</summary>
    public static WingetUpgrade? Match(string appName, IEnumerable<WingetUpgrade> upgrades)
    {
        var want = Words(appName);
        if (want.Count == 0 || want.All(w => w.Length < 3)) return null;
        return upgrades
            .Where(u => want.All(Words(u.Name).Contains) || want.All(Words(u.Id.Replace('.', ' ')).Contains))
            .OrderBy(u => u.Name.Length) // la coincidencia más justa: «Discord» antes que «Discord PTB»
            .FirstOrDefault();
    }

    private static HashSet<string> Words(string text)
    {
        var plain = new string(text.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ')
            .ToArray());
        return plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    /// <summary>Los id de winget son del estilo «Discord.Discord»: nada de espacios ni comillas que puedan colar otra orden.</summary>
    public static bool IsSafeId(string id)
        => id.Length is > 2 and < 128 && id.Contains('.') && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

    public static ActionPlan Plan(string appName, WingetUpgrade u) => new(
        $"Actualizar «{appName}»",
        $"Se abrirá una ventana en la que winget descarga e instala la versión {u.Available} (ahora tienes la {u.Version}). " +
        "Si el instalador pide condiciones o permisos, te los preguntará en esa ventana. Conviene cerrar la aplicación antes.",
        "Para volver a la versión anterior habría que reinstalarla a mano.",
        "Actualizar",
        [new PlannedItem($"winget upgrade --id {u.Id} --exact", 0, u.Name)]) { ChangesSystem = true };

    /// <summary>Lanza winget en una consola visible, que espera una tecla al terminar para que se vea el resultado.</summary>
    public static ActionResult Launch(string appName, WingetUpgrade u, ActionLog log)
    {
        string? error = null;
        if (!IsSafeId(u.Id)) error = "identificador de winget no válido";
        else
        {
            try
            {
                var psi = new ProcessStartInfo("winget") { UseShellExecute = false, CreateNoWindow = false };
                foreach (var a in new[] { "upgrade", "--id", u.Id, "--exact", "--source", "winget", "--wait" }) psi.ArgumentList.Add(a);
                Process.Start(psi)?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception ex) { error = ex.Message; }
        }
        log.Write(new ActionLogEntry(DateTime.Now, "Actualizar con winget", appName, error is null, error ?? $"{u.Id} {u.Version} → {u.Available}"));
        return new ActionResult(error is null ? 1 : 0, error is null ? 0 : 1, 0, error is null ? [] : [error]);
    }

    /// <summary>Varias a la vez, con una sola confirmación.</summary>
    public static ActionPlan PlanMany(IReadOnlyList<WingetUpgrade> upgrades) => upgrades.Count == 1
        ? Plan(upgrades[0].Name, upgrades[0])
        : new ActionPlan($"Actualizar {upgrades.Count} programas",
            "Se abrirá una ventana en la que winget descarga e instala las versiones nuevas, una detrás de otra. " +
            "Si algún instalador pide condiciones o permisos, te los preguntará en esa ventana. Conviene cerrar estos programas antes.",
            "Para volver a una versión anterior habría que reinstalarla a mano.",
            "Actualizar",
            upgrades.Select(u => new PlannedItem(u.Name, 0, $"{u.Version} → {u.Available}")).ToList()) { ChangesSystem = true };

    /// <summary>
    /// Orden de consola que actualiza todas en fila (si una falla, sigue con la siguiente) y espera una tecla al final.
    /// Solo admite id seguros (<see cref="IsSafeId"/>), así que nada se puede colar en la orden.
    /// </summary>
    public static string BatchCommand(IReadOnlyList<WingetUpgrade> upgrades)
    {
        if (upgrades.Any(u => !IsSafeId(u.Id))) throw new InvalidOperationException("identificador de winget no válido");
        return string.Join(" & ", upgrades.Select(u => $"winget upgrade --id {u.Id} --exact --source winget")) + " & pause";
    }

    public static ActionResult LaunchMany(IReadOnlyList<WingetUpgrade> upgrades, ActionLog log)
    {
        if (upgrades.Count == 1) return Launch(upgrades[0].Name, upgrades[0], log);
        string? error = null;
        try
        {
            var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = false };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(BatchCommand(upgrades));
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { error = ex.Message; }
        foreach (var u in upgrades)
            log.Write(new ActionLogEntry(DateTime.Now, "Actualizar con winget", u.Name, error is null, error ?? $"{u.Id} {u.Version} → {u.Available}"));
        return error is null
            ? new ActionResult(upgrades.Count, 0, 0, [])
            : new ActionResult(0, upgrades.Count, 0, [error]);
    }
}
