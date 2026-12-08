using PCHealth.Core.SystemHealth;

namespace PCHealth.Core.Diagnostics.Checks;

// ============================================================================ reinicios y Windows Update

public sealed class UpdatesCheck(Func<CancellationToken, MaintenanceState>? source = null) : DataHealthCheck<MaintenanceState>(source)
{
    /// <summary>Windows publica parches cada mes: pasado este margen ya falta al menos uno.</summary>
    public const int StaleDays = 40, VeryStaleDays = 75;

    /// <summary>Días encendido (sin reinicio completo) a partir de los que se sugiere reiniciar.</summary>
    public const int UptimeDays = 14;

    public override string Id => "security.updates";
    public override string Name => "Windows Update y reinicios";
    public override DiagnosticCategory Category => DiagnosticCategory.Seguridad;

    protected override MaintenanceState Read(CancellationToken ct) => MaintenanceReader.Read();

    protected override IEnumerable<Finding> Evaluate(MaintenanceState data, DiagnosticContext ctx) => Evaluate(data, DateTime.Now);

    private static readonly Remedy CheckForUpdates = Remedy.Settings("Buscar actualizaciones", "ms-settings:windowsupdate-action");
    private static readonly Remedy OpenWindowsUpdate = Remedy.Settings("Abrir Windows Update", "ms-settings:windowsupdate");

    public static IEnumerable<Finding> Evaluate(MaintenanceState s, DateTime now)
    {
        var uptime = s.LastBoot is { } boot && boot <= now ? now - boot : (TimeSpan?)null;
        var paused = s.UpdatesPausedUntil is { } until && until > now ? until : (DateTime?)null;

        if (s.RebootPending)
            yield return new Finding("security.updates.reboot", uptime?.TotalDays >= 7 ? Severity.Warning : Severity.Suggestion,
                "Hay actualizaciones esperando a que reinicies",
                "Windows ya ha descargado e instalado parte de las actualizaciones, pero no se aplican hasta reiniciar. Mientras tanto el " +
                "equipo sigue con los fallos y agujeros de seguridad que corrigen." +
                (uptime is { } u ? $" Lleva {DaysText(u)} encendido sin reiniciar." : ""),
                "Guarda lo que tengas abierto y elige Inicio → Iniciar/apagar → «Actualizar y reiniciar». Ojo: «Apagar» no basta.",
                Remedies: [OpenWindowsUpdate]);
        else if (uptime is { } u && u.TotalDays >= UptimeDays)
            yield return new Finding("security.updates.uptime", Severity.Suggestion,
                $"El equipo lleva {DaysText(u)} sin reiniciarse",
                "Con el inicio rápido de Windows, «Apagar» guarda el estado del sistema y lo recupera al encender, así que no limpia la " +
                "memoria ni los controladores. Con el tiempo se acumulan fugas de memoria y procesos colgados que hacen que todo vaya más lento.",
                "Usa «Reiniciar» de vez en cuando (una vez a la semana va bien): ese sí arranca Windows desde cero.");

        if (s.LastOsUpdate is { } last && last <= now)
        {
            var days = (int)(now.Date - last.Date).TotalDays;
            if (days >= StaleDays)
                yield return new Finding("security.updates.stale", days >= VeryStaleDays ? Severity.Warning : Severity.Suggestion,
                    $"Windows lleva {days} días sin actualizarse",
                    $"La última actualización de Windows se instaló el {Date(last)}. Microsoft publica parches de seguridad cada mes, " +
                    "así que el equipo tiene fallos conocidos sin corregir." +
                    (paused is { } p1 ? $" Las actualizaciones están en pausa hasta el {Date(p1)}." : ""),
                    paused is null
                        ? "Abre Windows Update y pulsa «Buscar actualizaciones». Si da error, anota el código: suele bastar con reiniciar y volver a intentarlo."
                        : "Abre Windows Update y pulsa «Reanudar actualizaciones».",
                    Remedies: [CheckForUpdates]);
        }

        if (paused is { } p && (s.LastOsUpdate is not { } l || (now.Date - l.Date).TotalDays < StaleDays))
            yield return new Finding("security.updates.paused", Severity.Info,
                $"Las actualizaciones de Windows están en pausa hasta el {Date(p)}",
                "Mientras dure la pausa, Windows no instala parches de seguridad. Al terminar las instalará todas de golpe.",
                "Si la pausaste para evitar un problema concreto, perfecto. Si no, se reanudan en Windows Update.",
                Remedies: [OpenWindowsUpdate]);
    }

    private static string DaysText(TimeSpan t) => (int)t.TotalDays == 1 ? "1 día" : $"{(int)t.TotalDays} días";
}

// ============================================================================ antivirus y firewall

public sealed class SecurityCheck(Func<CancellationToken, SecurityState>? source = null) : DataHealthCheck<SecurityState>(source)
{
    public override string Id => "security.protection";
    public override string Name => "Antivirus y firewall";
    public override DiagnosticCategory Category => DiagnosticCategory.Seguridad;

    protected override SecurityState Read(CancellationToken ct) => SecurityReader.Read();

    protected override IEnumerable<Finding> Evaluate(SecurityState data, DiagnosticContext ctx) => Evaluate(data);

    public static IEnumerable<Finding> Evaluate(SecurityState s)
    {
        if (s.Antivirus is { } av)
        {
            var enabled = av.Where(p => p.Enabled).ToList();
            if (enabled.Count == 0)
                yield return new Finding("security.protection.antivirus-off", Severity.Critical,
                    av.Count == 0 ? "No hay ningún antivirus instalado" : "El antivirus está desactivado",
                    "Sin antivirus activo, cualquier archivo descargado o adjunto puede ejecutar malware sin que nada lo detenga." +
                    (av.Count > 0 ? $" Instalado pero apagado: {string.Join(", ", av.Select(p => p.Name))}." : ""),
                    "Activa la protección en tiempo real en Seguridad de Windows → Protección antivirus y contra amenazas. " +
                    "Si desinstalaste otro antivirus, Microsoft Defender debería volver a activarse solo.",
                    Remedies: [OpenAntivirus]);
            else if (enabled.All(p => !p.UpToDate))
                yield return new Finding("security.protection.antivirus-outdated", Severity.Warning,
                    $"Las firmas de {enabled[0].Name} están caducadas",
                    "El antivirus está activado, pero sin firmas recientes no reconoce el malware nuevo.",
                    "En Seguridad de Windows → Protección antivirus y contra amenazas → «Buscar actualizaciones» (o en el propio antivirus).",
                    Remedies: [OpenAntivirus]);
        }

        // Un firewall de otra marca sustituye al de Windows: entonces es normal que este esté apagado.
        var otherFirewall = s.OtherFirewalls?.Any(p => p.Enabled) == true;
        if (s.FirewallProfilesOff is { Count: > 0 } off && !otherFirewall)
            yield return new Finding("security.protection.firewall-off",
                off.Contains("Público") ? Severity.Warning : Severity.Suggestion,
                off.Count == 1 ? $"El Firewall de Windows está desactivado en las redes de tipo {off[0]}"
                               : $"El Firewall de Windows está desactivado ({string.Join(", ", off)})",
                "El firewall bloquea las conexiones que llegan desde la red sin que las pidas. Sin él, en una wifi pública o de " +
                "otra casa cualquier equipo de esa red puede intentar entrar en servicios que tengas abiertos.",
                "Actívalo en Seguridad de Windows → Firewall y protección de red (hace falta ser administrador).",
                Remedies: [Remedy.Settings("Abrir Firewall y protección de red", "windowsdefender://network")]);
    }

    private static readonly Remedy OpenAntivirus = Remedy.Settings("Abrir Protección antivirus", "windowsdefender://threat");
}
