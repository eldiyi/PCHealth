using Microsoft.Win32;
using PCHealth.Core.Apps;

namespace PCHealth.Core.Actions;

/// <summary>
/// Activa o desactiva un programa del inicio igual que el Administrador de tareas (clave StartupApproved):
/// no borra la entrada, así que se puede volver a activar desde aquí o desde el Administrador de tareas.
/// </summary>
public static class StartupManager
{
    public static ActionPlan Plan(AutostartEntry entry, bool enable) => new(
        enable ? $"Volver a abrir «{entry.Name}» al iniciar sesión" : $"No abrir «{entry.Name}» al iniciar sesión",
        enable
            ? "Windows volverá a abrir este programa cada vez que inicies sesión."
            : "El programa sigue instalado y puedes abrirlo cuando quieras; solo deja de abrirse solo al iniciar sesión.",
        "Se puede deshacer aquí o en Administrador de tareas → Aplicaciones de arranque.",
        enable ? "Activar" : "Desactivar",
        [new PlannedItem(entry.Command, 0, entry.Source)]);

    public static ActionResult Execute(AutostartEntry entry, bool enable, ActionLog log, DateTime? now = null)
    {
        string? error = null;
        if (entry.Approval is not { } a) error = "no se sabe dónde está esta entrada";
        else
        {
            try
            {
                var hive = a.MachineWide ? Registry.LocalMachine : Registry.CurrentUser;
                using var key = hive.CreateSubKey(AutostartReader.ApprovedKey + a.Subkey, writable: true);
                key.SetValue(a.ValueName, Value(enable, now ?? DateTime.Now), RegistryValueKind.Binary);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                error = a.MachineWide ? "es para todos los usuarios: hace falta abrir PCHealth como administrador" : ex.Message;
            }
        }
        log.Write(new ActionLogEntry(DateTime.Now, enable ? "Activar inicio" : "Desactivar inicio", entry.Name, error is null, error ?? entry.Source));
        return new ActionResult(error is null ? 1 : 0, error is null ? 0 : 1, 0, error is null ? [] : [error]);
    }

    /// <summary>Dejar de abrir varios programas al iniciar sesión, con una sola confirmación.</summary>
    public static ActionPlan PlanDisable(IReadOnlyList<AutostartEntry> entries) => entries.Count == 1
        ? Plan(entries[0], false)
        : new ActionPlan($"No abrir {entries.Count} programas al iniciar sesión",
            "Siguen instalados y puedes abrirlos cuando quieras; solo dejan de abrirse solos al iniciar sesión.",
            "Se puede deshacer en Administrador de tareas → Aplicaciones de arranque.",
            "Desactivar",
            entries.Select(e => new PlannedItem(e.Name, 0, e.Source)).ToList());

    public static ActionResult Disable(IReadOnlyList<AutostartEntry> entries, ActionLog log)
    {
        var results = entries.Select(e => Execute(e, false, log)).ToList();
        return new ActionResult(results.Sum(r => r.Done), results.Sum(r => r.Failed), 0,
            results.Zip(entries).SelectMany(x => x.First.Errors.Select(err => $"{x.Second.Name}: {err}")).ToList());
    }

    /// <summary>12 bytes: 02 activado / 03 desactivado, tres ceros y la fecha del cambio (FILETIME).</summary>
    internal static byte[] Value(bool enable, DateTime when)
    {
        var data = new byte[12];
        data[0] = enable ? (byte)0x02 : (byte)0x03;
        if (!enable) BitConverter.GetBytes(when.ToFileTimeUtc()).CopyTo(data, 4);
        return data;
    }
}
