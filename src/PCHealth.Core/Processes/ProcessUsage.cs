using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCHealth.Core.Processes;

/// <summary>Un proceso en un instante.</summary>
/// <param name="PrivateBytes">Memoria privada en uso (lo que el Administrador de tareas llama «Memoria»).</param>
/// <param name="CpuTime">Tiempo de procesador acumulado desde que arrancó.</param>
public sealed record ProcessSample(int Pid, string ImageName, ulong PrivateBytes, TimeSpan CpuTime);

/// <summary>Todos los procesos leídos a la vez.</summary>
public sealed record ProcessSnapshot(DateTime Time, IReadOnlyList<ProcessSample> Processes);

/// <summary>Lo que gasta una aplicación sumando todos sus procesos (Chrome, Edge o Discord abren decenas).</summary>
/// <param name="Note">Explicación para los procesos de Windows que confunden (memoria comprimida, máquinas virtuales…).</param>
public sealed record AppUsage(string Key, string Name, string? Path, int Count, ulong MemoryBytes, double CpuPercent, string? Note);

/// <summary>Memoria física del equipo ahora mismo.</summary>
public sealed record MemoryStatus(ulong TotalBytes, ulong AvailableBytes)
{
    public ulong UsedBytes => TotalBytes - AvailableBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
}

/// <summary>
/// Qué consume memoria y procesador ahora mismo, agrupado por aplicación. Lee todos los procesos de una vez con
/// <c>NtQuerySystemInformation</c>, igual que el Administrador de tareas: no necesita administrador ni abrir cada proceso.
/// </summary>
public sealed class ProcessUsageReader
{
    private readonly Dictionary<(int Pid, string Name), string?> _paths = [];
    private readonly Dictionary<string, string?> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private ProcessSnapshot? _previous;

    /// <summary>Lee los procesos y los agrupa; la CPU se calcula respecto a la lectura anterior (la primera sale a 0).</summary>
    public IReadOnlyList<AppUsage> Read()
    {
        var now = ReadSnapshot();
        var result = Group(now, _previous, Environment.ProcessorCount, PathOf, DescriptionOf);
        _previous = now;
        // Olvida las rutas de los procesos que ya no existen.
        var alive = now.Processes.Select(p => (p.Pid, p.ImageName)).ToHashSet();
        foreach (var key in _paths.Keys.Where(k => !alive.Contains(k)).ToList()) _paths.Remove(key);
        return result;
    }

    /// <summary>
    /// Suma los procesos de cada aplicación (por nombre del ejecutable) y calcula su CPU con la lectura anterior.
    /// Ordenado de más a menos memoria.
    /// </summary>
    public static IReadOnlyList<AppUsage> Group(ProcessSnapshot now, ProcessSnapshot? before, int cores,
        Func<ProcessSample, string?>? pathOf = null, Func<string, string?>? describe = null)
    {
        var elapsed = before is null ? TimeSpan.Zero : now.Time - before.Time;
        var previous = before?.Processes.ToDictionary(p => (p.Pid, p.ImageName), p => p.CpuTime) ?? [];

        return now.Processes
            .Where(p => p.Pid != 0) // «Proceso inactivo del sistema»: es el tiempo libre de la CPU
            .GroupBy(p => p.ImageName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var cpu = 0.0;
                if (elapsed > TimeSpan.Zero && cores > 0)
                {
                    var used = g.Sum(p => previous.TryGetValue((p.Pid, p.ImageName), out var t) && p.CpuTime >= t
                        ? (p.CpuTime - t).TotalMilliseconds
                        : 0);
                    cpu = Math.Clamp(100 * used / elapsed.TotalMilliseconds / cores, 0, 100);
                }
                var path = pathOf is null ? null : g.Select(pathOf).FirstOrDefault(x => x is not null);
                var (name, note) = Known(g.Key) ?? ((path is null ? null : describe?.Invoke(path)) ?? Pretty(g.Key), null);
                return new AppUsage(g.Key.ToLowerInvariant(), name, path, g.Count(), (ulong)g.Sum(p => (decimal)p.PrivateBytes), cpu, note);
            })
            .OrderByDescending(a => a.MemoryBytes)
            .ToList();
    }

    /// <summary>Procesos de Windows con nombres que no dicen nada a quien no sea técnico.</summary>
    public static (string Name, string? Note)? Known(string image) => image.ToLowerInvariant() switch
    {
        "memory compression" => ("Memoria comprimida de Windows",
            "Windows comprime aquí la memoria que hace rato que no se usa, en vez de mandarla al disco. Es normal y se libera sola cuando hace falta."),
        "vmmem" or "vmmemwsl" or "vmmem.exe" => ("Máquinas virtuales (WSL, Docker o Hyper-V)",
            "Memoria reservada por el Subsistema de Windows para Linux, Docker o una máquina virtual. Se libera al cerrarlos (por ejemplo, «wsl --shutdown»)."),
        "system" => ("Sistema (núcleo de Windows)", null),
        "registry" => ("Registro de Windows", null),
        "svchost.exe" => ("Servicios de Windows", "Cada servicio de Windows corre en uno de estos procesos; suman muchos, pero cada uno gasta poco."),
        "msedgewebview2.exe" => ("Microsoft Edge WebView2", "El navegador que usan por dentro otras aplicaciones (Teams, Outlook, widgets…)."),
        "msmpeng.exe" => ("Antivirus de Windows (Microsoft Defender)", null),
        "dwm.exe" =>("Escritorio de Windows (ventanas y efectos)", null),
        "explorer.exe" => ("Explorador de Windows", null),
        _ => null,
    };

    /// <summary>«discord.exe» → «Discord».</summary>
    internal static string Pretty(string image)
    {
        var name = image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image[..^4] : image;
        return name.Length == 0 ? image : char.ToUpperInvariant(name[0]) + name[1..];
    }

    private string? PathOf(ProcessSample p)
    {
        if (_paths.TryGetValue((p.Pid, p.ImageName), out var cached)) return cached;
        var path = Native.ImagePath(p.Pid);
        _paths[(p.Pid, p.ImageName)] = path;
        return path;
    }

    /// <summary>La descripción del ejecutable («Google Chrome», «Discord»), como en el Administrador de tareas.</summary>
    private string? DescriptionOf(string path)
    {
        if (_descriptions.TryGetValue(path, out var cached)) return cached;
        string? description = null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            description = info.FileDescription is { Length: > 1 } d ? d.Trim() : info.ProductName is { Length: > 1 } pn ? pn.Trim() : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or IOException or UnauthorizedAccessException) { }
        _descriptions[path] = description;
        return description;
    }

    // ------------------------------------------------------------------ lectura

    public static ProcessSnapshot ReadSnapshot() => new(DateTime.UtcNow, Native.ReadProcesses());

    public static MemoryStatus ReadMemory()
    {
        var m = new Native.MemoryStatusEx { Length = (uint)Marshal.SizeOf<Native.MemoryStatusEx>() };
        return Native.GlobalMemoryStatusEx(ref m) ? new MemoryStatus(m.TotalPhys, m.AvailPhys) : new MemoryStatus(0, 0);
    }

    private static class Native
    {
        private const int SystemProcessInformation = 5;
        private const uint StatusInfoLengthMismatch = 0xC0000004;
        private const uint ProcessQueryLimitedInformation = 0x1000;

        // Desplazamientos de SYSTEM_PROCESS_INFORMATION en 64 bits (estables desde Windows Vista).
        private const int OffNext = 0, OffPrivateWorkingSet = 8, OffUserTime = 40, OffKernelTime = 48,
            OffNameLength = 56, OffNameBuffer = 64, OffPid = 80;

        [DllImport("ntdll.dll")]
        private static extern uint NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

        public static List<ProcessSample> ReadProcesses()
        {
            if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("PCHealth solo funciona en 64 bits.");
            var size = 1 << 20;
            while (true)
            {
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    var status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out var needed);
                    if (status == StatusInfoLengthMismatch)
                    {
                        size = Math.Max(size * 2, needed + (64 << 10));
                        continue;
                    }
                    if (status != 0) throw new InvalidOperationException($"NtQuerySystemInformation: 0x{status:X8}");
                    return Parse(buffer);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        private static List<ProcessSample> Parse(IntPtr buffer)
        {
            var result = new List<ProcessSample>();
            var offset = 0L;
            while (true)
            {
                var entry = buffer + (nint)offset;
                var pid = (int)Marshal.ReadInt64(entry, OffPid);
                var nameLength = (ushort)Marshal.ReadInt16(entry, OffNameLength);
                var namePtr = Marshal.ReadIntPtr(entry, OffNameBuffer);
                var name = pid == 0 ? "Idle" : namePtr == IntPtr.Zero || nameLength == 0 ? "" : Marshal.PtrToStringUni(namePtr, nameLength / 2);
                var cpu = TimeSpan.FromTicks(Marshal.ReadInt64(entry, OffUserTime) + Marshal.ReadInt64(entry, OffKernelTime));
                var priv = Marshal.ReadInt64(entry, OffPrivateWorkingSet);
                if (name.Length > 0) result.Add(new ProcessSample(pid, name, (ulong)Math.Max(0, priv), cpu));

                var next = (uint)Marshal.ReadInt32(entry, OffNext);
                if (next == 0) break;
                offset += next;
            }
            return result;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

        [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] name, ref int size);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>Ruta del ejecutable; null para los procesos protegidos o del sistema (no se pueden abrir sin más).</summary>
        public static string? ImagePath(int pid)
        {
            if (pid <= 4) return null;
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var buffer = new char[1024];
                var size = buffer.Length;
                return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    }
}
