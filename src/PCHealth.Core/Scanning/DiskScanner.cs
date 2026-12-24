using System.Diagnostics;
using System.IO.Enumeration;
using PCHealth.Core.Performance;

namespace PCHealth.Core.Scanning;

public sealed record ScanResult(
    FsNode Root,
    TimeSpan Elapsed,
    long Files,
    long Directories,
    long InaccessibleDirectories,
    bool Cancelled)
{
    /// <summary>Archivos que solo están en la nube (OneDrive…): no ocupan espacio y no se suman.</summary>
    public long CloudOnlyFiles { get; init; }

    /// <summary>Lo que ocuparían esos archivos si se descargaran.</summary>
    public long CloudOnlyBytes { get; init; }
}

/// <summary>
/// Recorre una carpeta (o una unidad entera) y construye el árbol de tamaños, como WinDirStat.
/// Solo lee metadatos de directorio: nunca abre ni modifica archivos.
/// </summary>
/// <remarks>
/// Usa FileSystemEnumerable, que obtiene nombre, tamaño y atributos de la misma llamada
/// FindNextFile sin consultas extra por archivo. En SSD/NVMe los primeros niveles se recorren en paralelo
/// (con la mitad de los núcleos, para que el equipo siga respondiendo); en discos mecánicos, de uno en uno,
/// porque leer a la vez hace saltar el cabezal y va más lento. Si se llama dentro de
/// <see cref="LowPriority.Run{T}"/>, todos los hilos del escaneo trabajan en modo de fondo.
/// </remarks>
public sealed class DiskScanner
{
    /// <summary>Hasta qué profundidad se reparten las subcarpetas entre varios hilos.</summary>
    private const int ParallelDepth = 3;

    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,          // queremos enterarnos para contarlo
        AttributesToSkip = FileAttributes.None, // incluir ocultos y de sistema (pagefile, hiberfil…)
        ReturnSpecialDirectories = false,
    };

    private long _files, _dirs, _bytes, _inaccessible, _cloudFiles, _cloudBytes;
    private volatile string _currentPath = string.Empty;

    // Contadores en vivo para mostrar progreso mientras escanea.
    public long FilesScanned => Interlocked.Read(ref _files);
    public long DirectoriesScanned => Interlocked.Read(ref _dirs);
    public long BytesScanned => Interlocked.Read(ref _bytes);
    public string CurrentPath => _currentPath;

    /// <summary>
    /// Si se analiza la raíz de una unidad NTFS, intentar leer la MFT directamente (mucho más rápido;
    /// necesita administrador). Si no se puede, se recorre la unidad carpeta a carpeta como siempre.
    /// </summary>
    public bool PreferMft { get; init; }

    /// <summary>Alguna unidad se ha leído desde la MFT.</summary>
    public bool UsedMft { get; private set; }

    /// <summary>Por qué no se pudo usar la MFT (si se intentó).</summary>
    public string? MftFallbackReason { get; private set; }

    /// <summary>
    /// Hilos para recorrer cada unidad. Null = según el disco (<see cref="DriveSpeed.ScanThreads"/>).
    /// </summary>
    public int? Threads { get; init; }

    /// <summary>Hilos usados en el último escaneo (en varias unidades, los de la última que se decidió).</summary>
    public int ThreadsUsed { get; private set; }

    private int ThreadsFor(string path)
        => ThreadsUsed = Math.Max(1, Threads ?? DriveSpeed.ScanThreads(DriveSpeed.IsRotational(path), Environment.ProcessorCount));

    /// <summary>Nombre del nodo raíz cuando se analizan varias unidades a la vez.</summary>
    public const string MultiRootName = "Todos los discos";

    public Task<ScanResult> ScanAsync(string rootPath, CancellationToken ct = default)
        => Task.Run(() => Scan(rootPath, ct), ct);

    public Task<ScanResult> ScanAsync(IReadOnlyList<string> rootPaths, CancellationToken ct = default)
        => Task.Run(() => Scan(rootPaths, ct), ct);

    public ScanResult Scan(string rootPath, CancellationToken ct = default) => Scan([rootPath], ct);

    /// <summary>
    /// Analiza una o varias carpetas. Con varias, cuelgan todas de un nodo virtual
    /// "Todos los discos" y se recorren en paralelo (cada disco físico trabaja a la vez).
    /// </summary>
    public ScanResult Scan(IReadOnlyList<string> rootPaths, CancellationToken ct = default)
    {
        var paths = rootPaths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0) throw new ArgumentException("No hay ninguna ruta que analizar", nameof(rootPaths));
        foreach (var p in paths)
            if (!Directory.Exists(p)) throw new DirectoryNotFoundException(p);

        _files = _dirs = _bytes = _inaccessible = _cloudFiles = _cloudBytes = 0;
        var sw = Stopwatch.StartNew();
        var background = LowPriority.IsActive;

        FsNode root;
        var cancelled = false;
        if (paths.Count == 1)
        {
            root = new FsNode(paths[0], null, isDirectory: true, 0, Directory.GetLastWriteTimeUtc(paths[0]));
            var threads = ThreadsFor(paths[0]);
            cancelled = RunCancellable(() => ScanDirectory(root, paths[0], depth: 0, threads, background, ct));
        }
        else
        {
            root = new FsNode(MultiRootName, null, isDirectory: true, 0, DateTime.UtcNow) { IsVirtual = true };
            var drives = paths.Select(p => new FsNode(p, root, true, 0, Directory.GetLastWriteTimeUtc(p))).ToList();
            var threads = paths.Select(ThreadsFor).ToList();
            try
            {
                cancelled = RunCancellable(() => Parallel.For(0, drives.Count, new ParallelOptions { CancellationToken = ct },
                    i => InBackground(background, () => ScanDirectory(drives[i], paths[i], depth: 0, threads[i], background, ct))));
            }
            finally
            {
                root.Size = drives.Sum(d => d.Size);
                root.FileCount = drives.Sum(d => d.FileCount);
                drives.Sort(static (a, b) => b.Size.CompareTo(a.Size));
                root.ChildList = drives;
            }
        }

        return new ScanResult(root, sw.Elapsed, FilesScanned, DirectoriesScanned,
            Interlocked.Read(ref _inaccessible), cancelled)
        {
            CloudOnlyFiles = Interlocked.Read(ref _cloudFiles),
            CloudOnlyBytes = Interlocked.Read(ref _cloudBytes),
        };
    }

    /// <summary>Ejecuta el escaneo y devuelve true si se canceló (en vez de propagar la excepción).</summary>
    private static bool RunCancellable(Action scan)
    {
        try
        {
            scan();
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (AggregateException ae) when (ae.Flatten().InnerExceptions.All(e => e is OperationCanceledException))
        {
            // Parallel.ForEach envuelve la cancelación de los hilos hijos.
            return true;
        }
    }

    /// <summary>
    /// Atributos de un archivo que solo está en la nube: OneDrive (y otros) dejan en el disco un marcador
    /// que se descarga al abrirlo. Su tamaño es el del archivo, pero no ocupa espacio.
    /// </summary>
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    public static bool IsCloudOnly(FileAttributes attributes)
        => (attributes & (RecallOnDataAccess | FileAttributes.Offline)) != 0 && (attributes & FileAttributes.Directory) == 0;

    private readonly record struct Entry(string Name, bool IsDirectory, long Length, DateTime LastWriteUtc, FileAttributes Attributes);

    private static void InBackground(bool background, Action work)
    {
        if (background) LowPriority.Run(work);
        else work();
    }

    private void ScanDirectory(FsNode node, string path, int depth, int threads, bool background, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _currentPath = path;
        if (depth == 0 && PreferMft && TryMft(node, path, ct)) return;
        Interlocked.Increment(ref _dirs);

        var children = new List<FsNode>();
        var subdirs = new List<(FsNode Node, string Path)>();
        long filesHere = 0, bytesHere = 0, cloudFiles = 0, cloudBytes = 0;

        try
        {
            var entries = new FileSystemEnumerable<Entry>(path,
                (ref FileSystemEntry e) => new Entry(
                    e.FileName.ToString(), e.IsDirectory, e.Length, e.LastWriteTimeUtc.UtcDateTime, e.Attributes),
                Options);

            foreach (var e in entries)
            {
                if (e.IsDirectory)
                {
                    var childPath = Path.Combine(path, e.Name);
                    var isLink = (e.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(childPath);
                    var child = new FsNode(e.Name, node, true, 0, e.LastWriteUtc) { IsLink = isLink };
                    children.Add(child);
                    if (!isLink) subdirs.Add((child, childPath));
                }
                else if (IsCloudOnly(e.Attributes) && e.Length > 0)
                {
                    children.Add(new FsNode(e.Name, node, false, 0, e.LastWriteUtc) { FileCount = 1, CloudSize = e.Length });
                    filesHere++;
                    cloudFiles++;
                    cloudBytes += e.Length;
                }
                else
                {
                    children.Add(new FsNode(e.Name, node, false, e.Length, e.LastWriteUtc) { FileCount = 1 });
                    filesHere++;
                    bytesHere += e.Length;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Carpetas protegidas (System Volume Information, perfiles de otros usuarios…).
            // Nos quedamos con lo que se haya podido leer.
            node.IsInaccessible = true;
            Interlocked.Increment(ref _inaccessible);
        }

        Interlocked.Add(ref _files, filesHere);
        Interlocked.Add(ref _bytes, bytesHere);
        if (cloudFiles > 0)
        {
            Interlocked.Add(ref _cloudFiles, cloudFiles);
            Interlocked.Add(ref _cloudBytes, cloudBytes);
        }

        try
        {
            if (threads > 1 && depth < ParallelDepth && subdirs.Count > 1)
            {
                Parallel.ForEach(subdirs, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = threads },
                    s => InBackground(background, () => ScanDirectory(s.Node, s.Path, depth + 1, threads, background, ct)));
            }
            else
            {
                foreach (var s in subdirs) ScanDirectory(s.Node, s.Path, depth + 1, threads, background, ct);
            }
        }
        finally
        {
            // Se ejecuta también al cancelar, para que el árbol parcial tenga tamaños correctos.
            long size = bytesHere, files = filesHere;
            foreach (var (child, _) in subdirs)
            {
                size += child.Size;
                files += child.FileCount;
            }
            node.Size = size;
            node.FileCount = files;

            children.Sort(static (a, b) => b.Size.CompareTo(a.Size));
            children.TrimExcess();
            node.ChildList = children;
        }
    }

    private bool TryMft(FsNode node, string path, CancellationToken ct)
    {
        if (!MftScanner.IsNtfsVolumeRoot(path)) return false;
        try
        {
            var (files, dirs, bytes) = MftScanner.Fill(node, path,
                (done, total) => _currentPath = $"{path} · leyendo la MFT ({100 * done / Math.Max(1, total)} %)", ct);
            Interlocked.Add(ref _files, files);
            Interlocked.Add(ref _dirs, dirs + 1);
            Interlocked.Add(ref _bytes, bytes);
            UsedMft = true;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            MftFallbackReason = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Las junctions y symlinks se saltan (evita bucles y contar dos veces). Otros puntos de
    /// reanálisis, como las carpetas de OneDrive/Google Drive, sí se recorren.
    /// </summary>
    private static bool IsLink(string path)
    {
        try { return new DirectoryInfo(path).LinkTarget is not null; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
