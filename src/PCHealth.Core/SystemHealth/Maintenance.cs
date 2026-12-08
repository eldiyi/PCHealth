using System.Globalization;
using Microsoft.Win32;
using PCHealth.Core.Inventory;

namespace PCHealth.Core.SystemHealth;

/// <summary>Reinicios y actualizaciones de Windows. Null = no se ha podido saber.</summary>
/// <param name="LastBoot">Último arranque completo (con el inicio rápido, «Apagar» no lo cuenta).</param>
/// <param name="RebootPending">Windows Update o el sistema de componentes esperan un reinicio.</param>
/// <param name="LastOsUpdate">Última actualización de Windows instalada (sin las firmas de Defender ni los controladores).</param>
/// <param name="UpdatesPausedUntil">Las actualizaciones están en pausa hasta esa fecha.</param>
public sealed record MaintenanceState(DateTime? LastBoot, bool RebootPending, DateTime? LastOsUpdate, DateTime? UpdatesPausedUntil);

/// <summary>Un antivirus o firewall registrado en el Centro de seguridad de Windows.</summary>
public sealed record SecurityProduct(string Name, bool Enabled, bool UpToDate);

/// <summary>Protección del equipo. Una lista null = no se ha podido leer (p. ej. en Windows Server).</summary>
/// <param name="FirewallProfilesOff">Perfiles del Firewall de Windows desactivados (Dominio, Privado, Público).</param>
public sealed record SecurityState(
    IReadOnlyList<SecurityProduct>? Antivirus,
    IReadOnlyList<SecurityProduct>? OtherFirewalls,
    IReadOnlyList<string>? FirewallProfilesOff);

public static class MaintenanceReader
{
    private const string MsKey = @"SOFTWARE\Microsoft\";

    public static MaintenanceState Read(ICollection<string>? errors = null)
    {
        var os = WmiHelper.Query(WmiHelper.CimV2, "SELECT LastBootUpTime FROM Win32_OperatingSystem", errors).FirstOrDefault();
        var lastBoot = os?.Date("LastBootUpTime");

        var pending = KeyExists(MsKey + @"Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")
                      || KeyExists(MsKey + @"Windows\CurrentVersion\Component Based Servicing\RebootPending");

        // Win32_QuickFixEngineering solo lista los paquetes del sistema: ni firmas de Defender ni controladores,
        // que se instalan a diario y harían creer que el equipo está al día.
        var lastUpdate = WmiHelper.Query(WmiHelper.CimV2, "SELECT InstalledOn FROM Win32_QuickFixEngineering", errors)
            .Select(q => ParseInstalledOn(q.Str("InstalledOn")))
            .Where(d => d is not null)
            .Max();

        var paused = Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + MsKey + @"WindowsUpdate\UX\Settings", "PauseUpdatesExpiryTime", null) is string p
                     && DateTime.TryParse(p, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var until)
            ? until.ToLocalTime()
            : (DateTime?)null;

        return new MaintenanceState(lastBoot, pending, lastUpdate, paused);
    }

    /// <summary>
    /// InstalledOn viene como texto: "12/7/2026" (mes/día en inglés) o, en algunos equipos, como número hexadecimal de FILETIME.
    /// </summary>
    public static DateTime? ParseInstalledOn(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d.Date;
        if (long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ft) && ft > 0)
        {
            try { return DateTime.FromFileTime(ft).Date; }
            catch (ArgumentOutOfRangeException) { return null; }
        }
        return null;
    }

    private static bool KeyExists(string subKey)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKey);
            return key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

public static class SecurityReader
{
    private const string SecurityCenter = @"root\SecurityCenter2";

    public static SecurityState Read(ICollection<string>? errors = null)
    {
        var av = Products("AntiVirusProduct", errors);
        var fw = Products("FirewallProduct", errors);

        var profiles = WmiHelper.Query(@"root\StandardCimv2", "SELECT Name, Enabled FROM MSFT_NetFirewallProfile", errors);
        IReadOnlyList<string>? off = profiles.Count == 0
            ? null
            : profiles.Where(p => p.I32("Enabled") == 0).Select(p => ProfileName(p.Str("Name"))).ToList();

        return new SecurityState(av, fw, off);
    }

    private static List<SecurityProduct>? Products(string cls, ICollection<string>? errors)
    {
        var local = new List<string>();
        var rows = WmiHelper.Query(SecurityCenter, $"SELECT displayName, productState FROM {cls}", local);
        if (local.Count > 0)
        {
            foreach (var e in local) errors?.Add(e);
            return null; // sin Centro de seguridad (Windows Server): no sabemos nada
        }
        return rows.Select(r =>
        {
            var (enabled, upToDate) = DecodeProductState(Convert.ToUInt32(r["productState"] ?? 0u));
            return new SecurityProduct(r.Str("displayName"), enabled, upToDate);
        }).ToList();
    }

    /// <summary>
    /// productState del Centro de seguridad: el segundo byte dice si está activado (0x10 o 0x11)
    /// y el último si las firmas están al día (0x00) o caducadas (0x10).
    /// </summary>
    public static (bool Enabled, bool UpToDate) DecodeProductState(uint state)
    {
        var scanner = (state >> 8) & 0xFF;
        var signatures = state & 0xFF;
        return (scanner is 0x10 or 0x11, signatures == 0x00);
    }

    private static string ProfileName(string name) => name switch
    {
        "Domain" => "Dominio",
        "Private" => "Privado",
        "Public" => "Público",
        _ => name,
    };
}
