using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCHealth.Core.Inventory;

namespace PCHealth.Core.SystemHealth;

public enum PowerPlanKind { Unknown, Balanced, HighPerformance, UltimatePerformance, PowerSaver, Custom }

/// <summary>Opciones de Windows que influyen en el rendimiento.</summary>
/// <param name="HvciRunning">Integridad de memoria (aislamiento del núcleo).</param>
/// <param name="GameModeEnabled">null = valor por defecto (activado).</param>
/// <param name="HagsEnabled">Programación de GPU acelerada por hardware; null = valor por defecto del controlador.</param>
public sealed record WindowsSettings(
    bool? VbsRunning,
    bool? HvciRunning,
    PowerPlanKind PowerPlan,
    string? PowerPlanName,
    bool? GameModeEnabled,
    bool? HagsEnabled);

public static class WindowsSettingsReader
{
    public static WindowsSettings Read(ICollection<string>? errors = null)
    {
        bool? vbs = null, hvci = null;
        var dg = WmiHelper.Query(@"root\Microsoft\Windows\DeviceGuard",
            "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard", errors).FirstOrDefault();
        if (dg is not null)
        {
            vbs = dg.I32("VirtualizationBasedSecurityStatus") == 2;
            hvci = dg["SecurityServicesRunning"] is Array running && running.Cast<object>().Any(v => Convert.ToInt32(v) == 2);
        }

        var (plan, planName) = ActivePowerPlan();

        var gameMode = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar", "AutoGameModeEnabled", null) is int gm
            ? gm != 0
            : (bool?)null;
        var hags = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", null) is int hw
            ? hw == 2
            : (bool?)null;

        return new WindowsSettings(vbs, hvci, plan, planName, gameMode, hags);
    }

    // ------------------------------------------------------------------ plan de energía

    public static PowerPlanKind KindOf(Guid scheme) => scheme.ToString().ToLowerInvariant() switch
    {
        "381b4222-f694-41f0-9685-ff5bb260df2e" => PowerPlanKind.Balanced,
        "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => PowerPlanKind.HighPerformance,
        "e9a42b02-d5df-448d-aa00-03f14749eb61" => PowerPlanKind.UltimatePerformance,
        "a1841308-3541-4fab-bc81-f71556f20b4a" => PowerPlanKind.PowerSaver,
        _ => PowerPlanKind.Custom,
    };

    private static (PowerPlanKind, string?) ActivePowerPlan()
    {
        var ptr = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero) return (PowerPlanKind.Unknown, null);
            var guid = Marshal.PtrToStructure<Guid>(ptr);
            return (KindOf(guid), FriendlyName(guid));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return (PowerPlanKind.Unknown, null);
        }
        finally
        {
            if (ptr != IntPtr.Zero) LocalFree(ptr);
        }
    }

    private static string? FriendlyName(Guid scheme)
    {
        uint size = 0;
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size) != 0 || size == 0) return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            return PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0
                ? Marshal.PtrToStringUni(buffer)
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid, IntPtr buffer, ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
