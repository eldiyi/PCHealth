using LibreHardwareMonitor.Hardware;
using PCHealth.Core.Smart;

namespace PCHealth.Core.Sensors;

/// <summary>
/// Lee los sensores con LibreHardwareMonitor. Abrirlo tarda un par de segundos (detecta el hardware),
/// así que se crea una vez y se llama a <see cref="Read"/> periódicamente. No es seguro entre hilos:
/// las lecturas se serializan con un cerrojo.
/// </summary>
public sealed class HardwareSensors : IDisposable
{
    private readonly Computer _computer;
    private readonly object _lock = new();
    private bool _disposed;

    /// <summary>
    /// Sin PawnIO (o sin administrador) la biblioteca devuelve valores inventados para la CPU
    /// (0 °C, 0 MHz, el mismo voltaje en todos los núcleos): de la CPU solo nos fiamos de la carga.
    /// </summary>
    private readonly bool _cpuDirectAccess;

    private HardwareSensors(Computer computer, SensorAccess access)
    {
        _computer = computer;
        Access = access;
        _cpuDirectAccess = access.FullAccess;
    }

    public SensorAccess Access { get; }

    /// <summary>Qué nivel de acceso hay (administrador y controlador PawnIO).</summary>
    public static SensorAccess CheckAccess()
    {
        bool installed;
        string? version = null;
        try
        {
            installed = LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled;
            if (installed) version = LibreHardwareMonitor.PawnIo.PawnIo.Version?.ToString();
        }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            installed = false;
        }
        return new SensorAccess(SmartReader.IsAdministrator(), installed, version);
    }

    /// <summary>
    /// Abre los sensores de CPU, GPU, placa base y memoria. Los discos no: sus datos ya salen de SMART.
    /// </summary>
    public static HardwareSensors Open()
    {
        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,
            IsMemoryEnabled = true,
            IsControllerEnabled = true,
        };
        computer.Open();
        return new HardwareSensors(computer, CheckAccess());
    }

    public SensorSnapshot Read()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var readings = new List<SensorReading>();
            foreach (var hw in _computer.Hardware) Collect(hw, null, readings, _cpuDirectAccess);
            return new SensorSnapshot(DateTime.Now, readings);
        }
    }

    private static void Collect(IHardware hw, IHardware? parent, List<SensorReading> into, bool cpuDirectAccess)
    {
        try
        {
            hw.Update();
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return; // un componente que falla no debe tirar el resto
        }
        var device = DeviceOf((parent ?? hw).HardwareType);
        var deviceName = (parent ?? hw).Name switch // el chip SuperIO cuelga de la placa base
        {
            "Total Memory" => "Memoria física",
            "Virtual Memory" => "Memoria virtual (con archivo de paginación)",
            var n => n,
        };
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not { } v || float.IsNaN(v) || float.IsInfinity(v)) continue;
            var kind = KindOf(s.SensorType);
            if (kind == SensorKind.Other) continue;
            if (device == DeviceKind.Cpu && kind != SensorKind.Load && !cpuDirectAccess) continue;
            // Un sensor de temperatura a 0 °C o menos no está conectado.
            if (kind == SensorKind.Temperature && v <= 0) continue;
            into.Add(new SensorReading(s.Identifier.ToString(), deviceName, device, s.Name, kind, v));
        }
        foreach (var sub in hw.SubHardware) Collect(sub, parent ?? hw, into, cpuDirectAccess);
    }

    private static DeviceKind DeviceOf(HardwareType t) => t switch
    {
        HardwareType.Cpu => DeviceKind.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => DeviceKind.Gpu,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Cooler => DeviceKind.Motherboard,
        HardwareType.Memory => DeviceKind.Memory,
        _ => DeviceKind.Other,
    };

    private static SensorKind KindOf(SensorType t) => t switch
    {
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Load => SensorKind.Load,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Voltage => SensorKind.Voltage,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Power => SensorKind.Power,
        _ => SensorKind.Other,
    };

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _computer.Close();
        }
    }
}
