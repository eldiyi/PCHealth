using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PCHealth.Core.Models;

namespace PCHealth.Core.Performance;

/// <summary>Lo que ha medido la prueba de velocidad, en MB/s.</summary>
/// <param name="ReadMBs">Lectura de archivos grandes (secuencial, bloques de 1 MB).</param>
/// <param name="WriteMBs">Escritura de archivos grandes.</param>
/// <param name="SmallReadMBs">Lectura de archivos pequeños (bloques de 4 KB al azar, de uno en uno).</param>
public sealed record BenchmarkResult(double ReadMBs, double WriteMBs, double SmallReadMBs, long TestBytes);

/// <summary>Qué significa el resultado para este tipo de disco.</summary>
public sealed record BenchmarkVerdict(bool Slow, string Summary, string Detail);

/// <summary>
/// Prueba de velocidad del disco, como CrystalDiskMark pero corta: escribe un archivo temporal sin pasar por la
/// caché de Windows, lo lee entero, lee trozos pequeños al azar unos segundos y lo borra al terminar.
/// </summary>
public static class DiskBenchmark
{
    public const int BlockSize = 1024 * 1024;
    public const int SmallBlock = 4096;
    public const long NormalSize = 1024L * 1024 * 1024;
    public const long LightSize = 256L * 1024 * 1024;
    public const long MinSize = 64L * 1024 * 1024;
    private const FileOptions NoBuffering = (FileOptions)0x2000_0000;

    /// <summary>Tamaño del archivo de prueba: 1 GB (256 MB en modo ligero), sin pasar del 10 % del espacio libre.</summary>
    public static long SizeFor(ulong freeBytes, bool light)
    {
        var size = Math.Min(light ? LightSize : NormalSize, (long)Math.Min(freeBytes / 10, long.MaxValue));
        size -= size % BlockSize;
        return size < MinSize ? 0 : size;
    }

    /// <summary>Carpeta donde va el archivo: la temporal del usuario si está en esa unidad; si no, una carpeta propia.</summary>
    public static string FolderFor(string driveRoot, string tempPath)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(driveRoot))!;
        return string.Equals(Path.GetPathRoot(tempPath), root, StringComparison.OrdinalIgnoreCase)
            ? tempPath
            : Path.Combine(root, "PCHealth-prueba");
    }

    /// <summary>Peticiones a la vez: un SSD rinde con varias; un disco mecánico solo salta de un sitio a otro.</summary>
    public static int ThreadsFor(DiskMediaType media) => media == DiskMediaType.HDD ? 1 : 4;

    public static Task<BenchmarkResult> RunAsync(string driveRoot, ulong freeBytes, bool light, DiskMediaType media,
        IProgress<string>? progress = null, CancellationToken ct = default)
        => Task.Run(() => Run(driveRoot, freeBytes, light, ThreadsFor(media), progress, ct), ct);

    private static BenchmarkResult Run(string driveRoot, ulong freeBytes, bool light, int threads, IProgress<string>? progress, CancellationToken ct)
    {
        var size = SizeFor(freeBytes, light);
        if (size == 0) throw new InvalidOperationException("Hay muy poco espacio libre en esta unidad para hacer la prueba.");

        var folder = FolderFor(driveRoot, Path.GetTempPath());
        var created = !Directory.Exists(folder);
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"PCHealth-prueba-velocidad-{Environment.ProcessId}.tmp");
            using var h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                FileOptions.WriteThrough | FileOptions.DeleteOnClose | NoBuffering, size);
            var blocks = (int)(size / BlockSize);
            var mb = size / 1024.0 / 1024.0;

            progress?.Report("Escribiendo el archivo de prueba…");
            var write = Sequential(h, blocks, threads, write: true, ct);
            progress?.Report("Leyéndolo…");
            var read = Sequential(h, blocks, threads, write: false, ct);
            progress?.Report("Leyendo trozos pequeños al azar…");
            var small = RandomSmall(h, size, TimeSpan.FromSeconds(light ? 3 : 5), ct);
            return new BenchmarkResult(mb / read.TotalSeconds, mb / write.TotalSeconds, small, size);
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Windows no deja escribir en esta unidad sin permisos de administrador, así que no se puede medir.");
        }
        finally
        {
            if (created) try { Directory.Delete(folder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static TimeSpan Sequential(SafeFileHandle h, int blocks, int threads, bool write, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct }, t =>
        {
            using var buf = new AlignedBuffer(BlockSize);
            if (write) Random.Shared.NextBytes(buf.Span); // datos al azar: algunos SSD comprimen los ceros
            for (var i = t; i < blocks; i += threads)
            {
                ct.ThrowIfCancellationRequested();
                if (write) RandomAccess.Write(h, buf.Span, (long)i * BlockSize);
                else RandomAccess.Read(h, buf.Span, (long)i * BlockSize);
            }
        });
        return sw.Elapsed;
    }

    private static double RandomSmall(SafeFileHandle h, long size, TimeSpan duration, CancellationToken ct)
    {
        using var buf = new AlignedBuffer(SmallBlock);
        var slots = size / SmallBlock;
        long ops = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration)
        {
            ct.ThrowIfCancellationRequested();
            RandomAccess.Read(h, buf.Span, Random.Shared.NextInt64(slots) * SmallBlock);
            ops++;
        }
        return ops * SmallBlock / 1024.0 / 1024.0 / sw.Elapsed.TotalSeconds;
    }

    /// <summary>Lectura de archivos grandes que se puede esperar como mínimo; null si no se sabe qué esperar.</summary>
    public static double? ExpectedRead(DiskBusType bus, DiskMediaType media, PcieLink? link)
    {
        if (bus == DiskBusType.NVMe)
        {
            if (link is null) return 1000;
            var perGen = link.CurrentGen switch { <= 2 => 600, 3 => 1200, 4 => 2000, _ => 3000 };
            return perGen * Math.Min(link.CurrentWidth, 4) / 4.0;
        }
        if (bus == DiskBusType.USB) return 45;
        return media switch { DiskMediaType.SSD => 250, DiskMediaType.HDD => 60, _ => null };
    }

    public static BenchmarkVerdict Judge(BenchmarkResult r, DiskBusType bus, DiskMediaType media, PcieLink? link)
    {
        var kind = bus switch
        {
            DiskBusType.NVMe => "un SSD NVMe",
            DiskBusType.USB => "un disco por USB",
            _ => media switch { DiskMediaType.SSD => "un SSD SATA", DiskMediaType.HDD => "un disco mecánico", _ => "este disco" },
        };
        var expected = ExpectedRead(bus, media, link);
        var small = media == DiskMediaType.HDD && bus != DiskBusType.USB
            ? " Con los archivos pequeños los discos mecánicos son muy lentos, y eso es lo que hace que Windows y los programas tarden en abrir: mejor tenerlos en un SSD y dejar este disco para fotos, vídeos y copias."
            : "";
        if (expected is null)
            return new(false, "Velocidad medida", "No se sabe qué tipo de disco es, así que no hay con qué compararla." + small);
        if (r.ReadMBs >= expected)
            return new(false, $"Va como cabe esperar de {kind}", "La lectura de archivos grandes está dentro de lo normal." + small);

        var why = bus switch
        {
            DiskBusType.USB => "Va a velocidad de USB 2.0. Si el disco y el equipo admiten USB 3, conéctalo a un puerto USB 3 (suelen ser azules o llevar «SS») y usa el cable original.",
            DiskBusType.NVMe => $"Lo normal sería al menos {expected.Value.ToString("N0", CultureInfo.GetCultureInfo("es-ES"))} MB/s" +
                                (link is null ? "" : $" con su conexión ({PcieLink.Describe(link.CurrentGen, link.CurrentWidth)})") +
                                ". Puede ser porque está casi lleno, porque se calienta demasiado (mira su temperatura) o porque algo lo está usando mucho ahora mismo.",
            _ when media == DiskMediaType.SSD => "Lo normal en un SSD SATA son unos 500 MB/s. Puede ser porque está conectado a un puerto SATA antiguo (SATA II), por el cable, porque está casi lleno o porque algo lo está usando ahora mismo.",
            _ => "Puede ser porque algo lo está usando mucho ahora mismo, porque es un modelo lento de portátil o porque empieza a fallar: mira su estado de salud.",
        };
        return new(true, $"Va más lento de lo normal para {kind}", why + " Repite la prueba con el equipo en reposo antes de sacar conclusiones." + small);
    }

    /// <summary>Memoria alineada a 4 KB, como exige Windows al leer o escribir sin caché.</summary>
    private sealed class AlignedBuffer : IDisposable
    {
        private readonly byte[] _array;
        private readonly GCHandle _pin;
        private readonly int _offset, _length;

        public AlignedBuffer(int length)
        {
            _array = new byte[length + SmallBlock];
            _pin = GCHandle.Alloc(_array, GCHandleType.Pinned);
            var address = (long)_pin.AddrOfPinnedObject();
            _offset = (int)((SmallBlock - address % SmallBlock) % SmallBlock);
            _length = length;
        }

        public Span<byte> Span => _array.AsSpan(_offset, _length);
        public void Dispose() => _pin.Free();
    }
}
