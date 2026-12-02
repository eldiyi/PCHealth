using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCHealth.Core.Scanning;

/// <summary>
/// Lee la tabla maestra de archivos (MFT) de un volumen NTFS directamente, como WizTree:
/// en una sola pasada secuencial obtiene nombre, carpeta padre, tamaño y fecha de cada archivo,
/// sin recorrer carpetas una a una. Necesita administrador. Solo lee: nunca escribe en el volumen.
/// </summary>
/// <remarks>
/// A diferencia de <see cref="DiskScanner"/>, cuenta cada archivo una sola vez aunque tenga varios
/// enlaces duros (como pasa en WinSxS), así que el total se parece más a lo ocupado de verdad.
/// </remarks>
public static class MftScanner
{
    /// <summary>¿Es la raíz de una unidad NTFS (p. ej. "C:\")?</summary>
    public static bool IsNtfsVolumeRoot(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (full.Length != 3 || !full.EndsWith(@":\", StringComparison.Ordinal)) return false;
            return new DriveInfo(full).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>Lee la MFT del volumen y cuelga el árbol completo de <paramref name="root"/>.</summary>
    /// <param name="progress">Registros leídos y total.</param>
    /// <returns>Archivos, carpetas y bytes encontrados.</returns>
    /// <exception cref="UnauthorizedAccessException">Sin permisos de administrador.</exception>
    /// <exception cref="InvalidDataException">Si la MFT tiene un formato que no sabemos leer.</exception>
    public static (long Files, long Directories, long Bytes) Fill(FsNode root, string volumeRoot,
        Action<long, long>? progress = null, CancellationToken ct = default)
        => MftParser.BuildTree(ReadTable(volumeRoot, progress, ct), root);

    /// <summary>Lee todos los registros de la MFT del volumen en una tabla.</summary>
    internal static MftTable ReadTable(string volumeRoot, Action<long, long>? progress = null, CancellationToken ct = default)
    {
        var device = @"\\.\" + Path.GetFullPath(volumeRoot).TrimEnd('\\');
        using var handle = CreateFile(device, GenericRead, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 5) throw new UnauthorizedAccessException("Leer la MFT necesita permisos de administrador.");
            throw new IOException(new Win32Exception(error).Message);
        }

        // Sector de arranque: geometría del volumen y dónde empieza la MFT.
        var bootBuffer = new byte[4096];
        ReadExact(handle, bootBuffer, 0);
        var boot = NtfsBoot.Parse(bootBuffer);

        // Registro 0 = la propia $MFT: su atributo $DATA dice dónde están todos los trozos.
        var first = new byte[Math.Max(boot.RecordSize, boot.BytesPerSector)];
        ReadExact(handle, first, boot.MftLcn * boot.BytesPerCluster);
        var (runs, mftBytes) = MftParser.MftLayout(first.AsSpan(0, boot.RecordSize), boot.BytesPerCluster);

        var count = mftBytes / boot.RecordSize;
        if (count is <= 16 or > int.MaxValue) throw new InvalidDataException("Tamaño de la MFT no válido.");
        var table = new MftTable((int)count);

        var chunk = new byte[Math.Max(4 * 1024 * 1024 / boot.BytesPerCluster, 1) * boot.BytesPerCluster];
        long index = 0;
        foreach (var run in runs)
        {
            var runBytes = run.Clusters * boot.BytesPerCluster;
            if (run.Lcn < 0) { index += runBytes / boot.RecordSize; continue; } // tramo disperso: sin registros
            long offset = run.Lcn * boot.BytesPerCluster, left = runBytes;
            while (left > 0 && index < count)
            {
                ct.ThrowIfCancellationRequested();
                var size = (int)Math.Min(chunk.Length, left);
                ReadExact(handle, chunk.AsSpan(0, size), offset);
                for (var pos = 0; pos + boot.RecordSize <= size && index < count; pos += boot.RecordSize, index++)
                    MftParser.ParseRecord(chunk.AsSpan(pos, boot.RecordSize), (int)index, table);
                offset += size;
                left -= size;
                progress?.Invoke(index, count);
            }
        }

        return table;
    }

    private static void ReadExact(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        var done = 0;
        while (done < buffer.Length)
        {
            var n = RandomAccess.Read(handle, buffer[done..], offset + done);
            if (n <= 0) throw new EndOfStreamException("Lectura incompleta del volumen.");
            done += n;
        }
    }

    private const uint GenericRead = 0x80000000, FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
}

/// <summary>Geometría de un volumen NTFS, del sector de arranque.</summary>
internal readonly record struct NtfsBoot(int BytesPerSector, int BytesPerCluster, long MftLcn, int RecordSize)
{
    public static NtfsBoot Parse(ReadOnlySpan<byte> s)
    {
        if (!s.Slice(3, 8).SequenceEqual("NTFS    "u8)) throw new InvalidDataException("El volumen no es NTFS.");
        int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(s[0x0B..]);
        int raw = s[0x0D];
        var sectorsPerCluster = raw <= 0x80 ? raw : 1 << (256 - raw); // clústeres de más de 64 KB
        var cluster = bytesPerSector * sectorsPerCluster;
        var mftLcn = BinaryPrimitives.ReadInt64LittleEndian(s[0x30..]);
        var perRecord = (sbyte)s[0x40];
        var recordSize = perRecord < 0 ? 1 << -perRecord : perRecord * cluster;

        if (bytesPerSector is not (512 or 1024 or 2048 or 4096) || cluster <= 0 || mftLcn <= 0 ||
            recordSize is < 1024 or > 65536 || (recordSize & (recordSize - 1)) != 0)
            throw new InvalidDataException("Sector de arranque NTFS no válido.");
        return new NtfsBoot(bytesPerSector, cluster, mftLcn, recordSize);
    }
}

/// <summary>Un tramo de clústeres contiguos (Lcn = -1 si es disperso).</summary>
internal readonly record struct DataRun(long Lcn, long Clusters);

/// <summary>Lo que se guarda de cada registro mientras se lee la MFT.</summary>
internal sealed class MftTable(int count)
{
    public const byte InUse = 1, Directory = 2;
    public const byte DosNamespace = 2;

    public int Count { get; } = count;
    public readonly int[] Parent = new int[count];
    public readonly string?[] Name = new string?[count];
    public readonly byte[] NameSpace = new byte[count];
    public readonly long[] Size = new long[count];
    public readonly long[] Modified = new long[count];
    public readonly byte[] Flags = new byte[count];
}

/// <summary>Interpreta registros de la MFT (separado de la lectura para poder probarlo).</summary>
internal static class MftParser
{
    /// <summary>Los registros 0-15 son metadatos de NTFS ($MFT, $LogFile…) y no se muestran.</summary>
    public const int FirstUserRecord = 16;
    public const int RootRecord = 5;

    private const uint StandardInformation = 0x10, FileName = 0x30, Data = 0x80, End = 0xFFFFFFFF;
    private const long ReferenceMask = 0x0000_FFFF_FFFF_FFFF;

    /// <summary>
    /// Aplica la «corrección de secuencia»: NTFS guarda en los dos últimos bytes de cada bloque de
    /// 512 bytes un contador, y el valor real en una tabla al principio. Si no cuadra, el registro está dañado.
    /// </summary>
    public static bool ApplyFixup(Span<byte> record)
    {
        int usaOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[0x04..]);
        int usaCount = BinaryPrimitives.ReadUInt16LittleEndian(record[0x06..]);
        if (usaCount < 2 || usaOffset + usaCount * 2 > record.Length) return false;
        var stride = record.Length / (usaCount - 1);
        if (stride < 512 || stride * (usaCount - 1) != record.Length) return false;

        var usn = BinaryPrimitives.ReadUInt16LittleEndian(record[usaOffset..]);
        for (var i = 1; i < usaCount; i++)
        {
            var pos = i * stride - 2;
            if (BinaryPrimitives.ReadUInt16LittleEndian(record[pos..]) != usn) return false;
            record[pos] = record[usaOffset + 2 * i];
            record[pos + 1] = record[usaOffset + 2 * i + 1];
        }
        return true;
    }

    /// <summary>Tramos y tamaño de la propia $MFT, a partir de su registro (el 0).</summary>
    public static (List<DataRun> Runs, long Bytes) MftLayout(Span<byte> record0, int bytesPerCluster)
    {
        if (!IsFileRecord(record0) || !ApplyFixup(record0)) throw new InvalidDataException("El registro de la $MFT está dañado.");
        foreach (var a in Attributes(record0))
        {
            var type = a.Type;
            var attr = a.Bytes;
            if (type != Data || attr[0x08] == 0 || attr[0x09] != 0) continue;
            var dataSize = BinaryPrimitives.ReadInt64LittleEndian(attr[0x30..]);
            int runOffset = BinaryPrimitives.ReadUInt16LittleEndian(attr[0x20..]);
            var runs = DecodeRuns(attr[runOffset..]);
            // Si la MFT está tan fragmentada que sus tramos siguen en otro registro, no la leemos.
            if (runs.Sum(r => r.Clusters) * bytesPerCluster < dataSize)
                throw new InvalidDataException("La MFT está demasiado fragmentada para leerla directamente.");
            return (runs, dataSize);
        }
        throw new InvalidDataException("La $MFT no tiene atributo de datos.");
    }

    /// <summary>Decodifica la lista de tramos de un atributo no residente.</summary>
    public static List<DataRun> DecodeRuns(ReadOnlySpan<byte> runs)
    {
        var result = new List<DataRun>();
        long lcn = 0;
        var i = 0;
        while (i < runs.Length && runs[i] != 0)
        {
            var header = runs[i++];
            int lengthSize = header & 0x0F, offsetSize = header >> 4;
            if (lengthSize is 0 or > 8 || offsetSize > 8 || i + lengthSize + offsetSize > runs.Length)
                throw new InvalidDataException("Lista de tramos no válida.");
            var length = ReadSigned(runs.Slice(i, lengthSize), signed: false);
            i += lengthSize;
            if (offsetSize == 0)
            {
                result.Add(new DataRun(-1, length));
                continue;
            }
            lcn += ReadSigned(runs.Slice(i, offsetSize), signed: true);
            i += offsetSize;
            result.Add(new DataRun(lcn, length));
        }
        return result;
    }

    private static long ReadSigned(ReadOnlySpan<byte> bytes, bool signed)
    {
        long value = 0;
        for (var i = bytes.Length - 1; i >= 0; i--) value = (value << 8) | bytes[i];
        if (signed && bytes.Length < 8 && (bytes[^1] & 0x80) != 0)
            value |= -1L << (bytes.Length * 8);
        return value;
    }

    private static bool IsFileRecord(ReadOnlySpan<byte> r) => r.Length >= 0x30 && r[..4].SequenceEqual("FILE"u8);

    /// <summary>Lee un registro y guarda en la tabla lo que nos interesa.</summary>
    public static void ParseRecord(Span<byte> record, int index, MftTable t)
    {
        if (!IsFileRecord(record) || !ApplyFixup(record)) return;
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(record[0x16..]);
        if ((flags & 1) == 0) return; // registro libre (archivo borrado)

        // Los atributos que no caben en un registro van en «registros de extensión» que apuntan al principal.
        var baseRef = BinaryPrimitives.ReadInt64LittleEndian(record[0x20..]) & ReferenceMask;
        var target = baseRef != 0 ? baseRef : index;
        if (target >= t.Count) return;
        var i = (int)target;
        if (baseRef == 0) t.Flags[i] |= (byte)(MftTable.InUse | ((flags & 2) != 0 ? MftTable.Directory : 0));

        foreach (var a in Attributes(record))
        {
            var type = a.Type;
            var attr = a.Bytes;
            var resident = attr[0x08] == 0;
            switch (type)
            {
                case StandardInformation when resident:
                {
                    var value = ResidentValue(attr);
                    if (value.Length >= 16) t.Modified[i] = BinaryPrimitives.ReadInt64LittleEndian(value[0x08..]);
                    break;
                }
                case FileName when resident:
                {
                    var value = ResidentValue(attr);
                    if (value.Length < 0x42) break;
                    var parent = BinaryPrimitives.ReadInt64LittleEndian(value) & ReferenceMask;
                    int length = value[0x40];
                    var ns = value[0x41];
                    if (0x42 + length * 2 > value.Length || parent > int.MaxValue) break;
                    // Preferimos el nombre largo al corto de MS-DOS (PROGRA~1).
                    if (t.Name[i] is null || (t.NameSpace[i] == MftTable.DosNamespace && ns != MftTable.DosNamespace))
                    {
                        t.Name[i] = Encoding.Unicode.GetString(value.Slice(0x42, length * 2));
                        t.NameSpace[i] = ns;
                        t.Parent[i] = (int)parent;
                    }
                    break;
                }
                case Data when attr[0x09] == 0: // solo el flujo principal, no los alternativos
                    if (resident) t.Size[i] = ResidentValue(attr).Length;
                    else if (BinaryPrimitives.ReadInt64LittleEndian(attr[0x10..]) == 0) // primer tramo: lleva el tamaño
                        t.Size[i] = BinaryPrimitives.ReadInt64LittleEndian(attr[0x30..]);
                    break;
            }
        }
    }

    private static ReadOnlySpan<byte> ResidentValue(ReadOnlySpan<byte> attr)
    {
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(attr[0x10..]);
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(attr[0x14..]);
        return offset + length <= attr.Length && length >= 0 ? attr.Slice(offset, length) : [];
    }

    private readonly ref struct RawAttribute(uint type, Span<byte> bytes)
    {
        public uint Type { get; } = type;
        public Span<byte> Bytes { get; } = bytes;
    }

    private ref struct AttributeEnumerator(Span<byte> record)
    {
        private readonly Span<byte> _record = record;
        private int _offset = BinaryPrimitives.ReadUInt16LittleEndian(record[0x14..]);
        private readonly int _limit = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(record[0x18..]), (uint)record.Length);

        public RawAttribute Current { get; private set; }

        public bool MoveNext()
        {
            if (_offset + 16 > _limit) return false;
            var type = BinaryPrimitives.ReadUInt32LittleEndian(_record[_offset..]);
            if (type == End) return false;
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(_record[(_offset + 4)..]);
            if (length < 24 || _offset + length > _limit) return false;
            Current = new RawAttribute(type, _record.Slice(_offset, length));
            _offset += length;
            return true;
        }

        public readonly AttributeEnumerator GetEnumerator() => this;
    }

    private static AttributeEnumerator Attributes(Span<byte> record) => new(record);

    /// <summary>Construye el árbol de <see cref="FsNode"/> a partir de la tabla, colgando de <paramref name="root"/>.</summary>
    public static (long Files, long Directories, long Bytes) BuildTree(MftTable t, FsNode root)
    {
        var n = t.Count;
        bool Valid(int i) => i >= FirstUserRecord && (t.Flags[i] & MftTable.InUse) != 0 && t.Name[i] is not null
                             && t.Parent[i] >= 0 && t.Parent[i] < n && t.Parent[i] != i;

        // Hijos de cada registro, en un solo array (como una lista de adyacencia compacta).
        var start = new int[n + 1];
        for (var i = 0; i < n; i++)
            if (Valid(i)) start[t.Parent[i] + 1]++;
        for (var i = 0; i < n; i++) start[i + 1] += start[i];
        var kids = new int[start[n]];
        var fill = (int[])start.Clone();
        for (var i = 0; i < n; i++)
            if (Valid(i)) kids[fill[t.Parent[i]]++] = i;

        // Recorrido en anchura desde la raíz: cada carpeta se crea antes que sus hijos.
        var nodes = new FsNode?[n];
        nodes[RootRecord] = root;
        var order = new List<int> { RootRecord };
        long files = 0;
        for (var k = 0; k < order.Count; k++)
        {
            var p = order[k];
            var parent = nodes[p]!;
            var children = new List<FsNode>(start[p + 1] - start[p]);
            for (var j = start[p]; j < start[p + 1]; j++)
            {
                var c = kids[j];
                if (nodes[c] is not null) continue; // evita ciclos en una MFT dañada
                var isDir = (t.Flags[c] & MftTable.Directory) != 0;
                var node = new FsNode(t.Name[c]!, parent, isDir, isDir ? 0 : t.Size[c], ToUtc(t.Modified[c])) { FileCount = isDir ? 0 : 1 };
                nodes[c] = node;
                children.Add(node);
                if (isDir) order.Add(c);
                else files++;
            }
            parent.ChildList = children;
        }

        // Tamaños de abajo arriba: en orden inverso, los hijos siempre van antes que su carpeta.
        for (var k = order.Count - 1; k >= 0; k--)
        {
            var node = nodes[order[k]]!;
            var list = node.ChildList!;
            long size = 0, count = 0;
            foreach (var c in list)
            {
                size += c.Size;
                count += c.FileCount;
            }
            node.Size = size;
            node.FileCount = count;
            list.Sort(static (a, b) => b.Size.CompareTo(a.Size));
            list.TrimExcess();
        }

        return (files, order.Count - 1, root.Size);
    }

    private static DateTime ToUtc(long fileTime)
        => fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(fileTime) : DateTime.MinValue;
}
