using System.IO.Hashing;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCHealth.Core.Scanning;

/// <summary>Archivos con exactamente el mismo contenido.</summary>
public sealed record DuplicateGroup(long Size, IReadOnlyList<FsNode> Files)
{
    /// <summary>Lo que se liberaría dejando una sola copia.</summary>
    public long WastedBytes => Size * (Files.Count - 1);
}

public sealed record DuplicateResult(IReadOnlyList<DuplicateGroup> Groups, long FilesCompared, int HardLinksSkipped,
    int Unreadable, bool Cancelled, TimeSpan Elapsed)
{
    public long WastedBytes => Groups.Sum(g => g.WastedBytes);
}

/// <summary>
/// Busca archivos duplicados en un árbol ya escaneado, leyendo lo mínimo posible:
/// 1) agrupa por tamaño; 2) compara un hash del principio y el final (64 KB cada uno);
/// 3) solo a los que siguen empatados les calcula el hash completo (xxHash128).
/// Los enlaces duros (el mismo archivo con dos nombres) no se cuentan como duplicados.
/// </summary>
public sealed class DuplicateFinder
{
    private const int EdgeBytes = 64 * 1024;

    /// <summary>Por debajo de esto no compensa: ahorran poco y hay muchísimos.</summary>
    public long MinSize { get; init; } = 1024 * 1024;

    /// <summary>Lecturas en paralelo (en un SSD ayuda; en un disco duro, mejor 1-2).</summary>
    public int Parallelism { get; init; } = 4;

    /// <summary>Cómo se leen los archivos (sustituible en pruebas).</summary>
    public Func<string, IFileContent?> Open { get; init; } = FileContent.TryOpen;

    private long _done, _total, _bytesRead;
    private volatile string _stage = "";

    public long FilesDone => Interlocked.Read(ref _done);
    public long FilesTotal => Interlocked.Read(ref _total);
    public long BytesRead => Interlocked.Read(ref _bytesRead);
    public string Stage => _stage;

    public Task<DuplicateResult> FindAsync(FsNode root, CancellationToken ct = default) => Task.Run(() => Find(root, ct), ct);

    public DuplicateResult Find(FsNode root, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _done = _total = _bytesRead = 0;
        var unreadable = 0;
        var hardLinks = 0;
        var groups = new List<DuplicateGroup>();

        try
        {
            // 1) Mismo tamaño.
            _stage = "Agrupando por tamaño";
            var bySize = SpaceAnalysis.EnumerateFiles(root)
                .Where(f => f.Size >= MinSize && !f.IsVirtual)
                .GroupBy(f => f.Size)
                .Where(g => g.Skip(1).Any())
                .ToList();
            var candidates = bySize.SelectMany(g => g).ToList();
            _total = candidates.Count;

            // 2) Principio y final: también identifica cada archivo para descartar enlaces duros.
            _stage = "Comparando principio y final";
            var edge = new System.Collections.Concurrent.ConcurrentDictionary<FsNode, (ulong Edge, (uint, ulong) Id)>();
            Parallel.ForEach(candidates, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Parallelism }, f =>
            {
                using var file = Open(f.FullPath);
                if (file is null) { Interlocked.Increment(ref unreadable); }
                else
                {
                    try
                    {
                        edge[f] = (EdgeHash(file, f.Size), file.Id);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref unreadable); }
                }
                Interlocked.Increment(ref _done);
            });

            var stillTied = new List<List<FsNode>>();
            foreach (var g in bySize.SelectMany(s => s.Where(edge.ContainsKey).GroupBy(f => edge[f].Edge)))
            {
                // El mismo archivo físico con varios nombres: nos quedamos con uno.
                var distinct = g.GroupBy(f => edge[f].Id).ToList();
                hardLinks += distinct.Sum(d => d.Count() - 1);
                var files = distinct.Select(d => d.First()).ToList();
                if (files.Count > 1) stillTied.Add(files);
            }

            // 3) Contenido completo.
            _stage = "Comparando el contenido completo";
            var needFull = stillTied.Where(t => t[0].Size > 2 * EdgeBytes).SelectMany(t => t).ToList();
            _done = 0;
            _total = needFull.Count;
            var full = new System.Collections.Concurrent.ConcurrentDictionary<FsNode, UInt128>();
            Parallel.ForEach(needFull, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Parallelism }, f =>
            {
                using var file = Open(f.FullPath);
                if (file is null) Interlocked.Increment(ref unreadable);
                else
                {
                    try { full[f] = FullHash(file, ct); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref unreadable); }
                }
                Interlocked.Increment(ref _done);
            });

            foreach (var tied in stillTied)
            {
                // Los archivos pequeños ya se han leído enteros en el paso 2.
                IEnumerable<List<FsNode>> final = tied[0].Size <= 2 * EdgeBytes
                    ? [tied]
                    : tied.Where(full.ContainsKey).GroupBy(f => full[f]).Select(g => g.ToList());
                foreach (var g in final.Where(g => g.Count > 1))
                    groups.Add(new DuplicateGroup(g[0].Size, g.OrderBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList()));
            }
        }
        catch (OperationCanceledException)
        {
            return new DuplicateResult(Sort(groups), FilesDone, hardLinks, unreadable, true, sw.Elapsed);
        }

        _stage = "Terminado";
        return new DuplicateResult(Sort(groups), FilesDone, hardLinks, unreadable, false, sw.Elapsed);
    }

    private static List<DuplicateGroup> Sort(List<DuplicateGroup> g) => g.OrderByDescending(x => x.WastedBytes).ToList();

    private ulong EdgeHash(IFileContent file, long size)
    {
        var buffer = new byte[EdgeBytes];
        var hash = new XxHash3();
        var n = file.Read(buffer, 0);
        hash.Append(buffer.AsSpan(0, n));
        long read = n;
        if (size > EdgeBytes)
        {
            var tailStart = Math.Max(EdgeBytes, size - EdgeBytes);
            n = file.Read(buffer, tailStart);
            hash.Append(buffer.AsSpan(0, n));
            read += n;
        }
        Interlocked.Add(ref _bytesRead, read);
        return hash.GetCurrentHashAsUInt64();
    }

    private UInt128 FullHash(IFileContent file, CancellationToken ct)
    {
        var buffer = new byte[1024 * 1024];
        var hash = new XxHash128();
        long offset = 0;
        int n;
        while ((n = file.Read(buffer, offset)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.Append(buffer.AsSpan(0, n));
            offset += n;
            Interlocked.Add(ref _bytesRead, n);
        }
        return hash.GetCurrentHashAsUInt128();
    }
}

/// <summary>Un archivo abierto para leer su contenido.</summary>
public interface IFileContent : IDisposable
{
    /// <summary>Identifica el archivo físico (volumen + número de archivo): igual en dos enlaces duros.</summary>
    (uint Volume, ulong Index) Id { get; }

    int Read(Span<byte> buffer, long offset);
}

/// <summary>Lectura real de disco.</summary>
public sealed class FileContent : IFileContent
{
    // Archivos de OneDrive y similares que solo están en la nube: leerlos los descargaría.
    private const FileAttributes CloudOnly = (FileAttributes)0x00400000 /* RECALL_ON_DATA_ACCESS */
                                           | (FileAttributes)0x00040000 /* RECALL_ON_OPEN */
                                           | FileAttributes.Offline;

    private readonly SafeFileHandle _handle;

    private FileContent(SafeFileHandle handle, (uint, ulong) id)
    {
        _handle = handle;
        Id = id;
    }

    public (uint Volume, ulong Index) Id { get; }

    /// <summary>null si no se puede leer o si solo está en la nube.</summary>
    public static IFileContent? TryOpen(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & CloudOnly) != 0) return null;
            var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            if (!GetFileInformationByHandle(handle, out var info))
            {
                handle.Dispose();
                return null;
            }
            return new FileContent(handle, (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public int Read(Span<byte> buffer, long offset) => RandomAccess.Read(_handle, buffer, offset);

    public void Dispose() => _handle.Dispose();

    [StructLayout(LayoutKind.Sequential, Pack = 4)] // los FILETIME van alineados a 4 bytes
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION info);
}
