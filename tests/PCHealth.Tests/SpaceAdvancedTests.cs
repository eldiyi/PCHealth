using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.Scanning;
using PCHealth.Core.Smart;

namespace PCHealth.Tests;

public sealed class SpaceAdvancedTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pchealth-f9-" + Guid.NewGuid().ToString("N"));

    public SpaceAdvancedTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Write(string relative, byte[] content, DateTime? modifiedUtc = null)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        if (modifiedUtc is { } m) File.SetLastWriteTimeUtc(path, m);
        return path;
    }

    private static byte[] Bytes(int size, int seed)
    {
        var b = new byte[size];
        new Random(seed).NextBytes(b);
        return b;
    }

    // ================================================================ catálogo

    [Fact]
    public void ExpandVariables_ReplacesAndFailsOnMissing()
    {
        var env = new Dictionary<string, string> { ["LOCALAPPDATA"] = @"C:\Users\x\AppData\Local\", ["SystemRoot"] = @"C:\Windows" };
        string? Get(string k) => env.GetValueOrDefault(k);

        Assert.Equal(@"C:\Users\x\AppData\Local\D3DSCache", KnownLocations.ExpandVariables(@"%LOCALAPPDATA%\D3DSCache", Get));
        Assert.Equal(@"C:\Windows\Temp", KnownLocations.ExpandVariables(@"%SystemRoot%\Temp", Get));
        Assert.Null(KnownLocations.ExpandVariables(@"%NOPE%\x", Get));
        Assert.Equal("sin variables", KnownLocations.ExpandVariables("sin variables", Get));
    }

    [Fact]
    public void Resolve_ExpandsWildcardFolders()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "User Data", "Default", "Cache"));
        Directory.CreateDirectory(Path.Combine(_dir, "User Data", "Profile 1", "Cache"));
        Directory.CreateDirectory(Path.Combine(_dir, "User Data", "Profile 2")); // sin caché

        var paths = KnownLocations.Resolve(@"%ROOT%\User Data\*\Cache", k => k == "ROOT" ? _dir : null)
            .Where(Directory.Exists).Select(p => Path.GetFileName(Path.GetDirectoryName(p))).Order().ToList();

        Assert.Equal(["Default", "Profile 1"], paths);
    }

    [Fact]
    public void Catalog_IsWellFormed()
    {
        Assert.Equal(KnownLocations.All.Count, KnownLocations.All.Select(l => l.Id).Distinct().Count());
        Assert.All(KnownLocations.All, l =>
        {
            Assert.NotEmpty(l.Paths);
            Assert.All(l.Paths, p => Assert.StartsWith("%", p)); // nunca rutas fijas de un equipo concreto
            Assert.False(string.IsNullOrWhiteSpace(l.HowTo));
        });
    }

    [Fact]
    public void Measure_SumsFoldersAndFilesOfACatalog()
    {
        Write(@"cache\a.bin", new byte[1000]);
        Write(@"cache\sub\b.bin", new byte[500]);
        Write("big.vhdx", new byte[4000]);
        Environment.SetEnvironmentVariable("PCHEALTH_TEST_ROOT", _dir);
        try
        {
            var catalog = new[]
            {
                new KnownLocation("c", "Caché", "X", CleanupSafety.Safe, "", "", @"%PCHEALTH_TEST_ROOT%\cache"),
                new KnownLocation("v", "Disco", "X", CleanupSafety.Manage, "", "", @"%PCHEALTH_TEST_ROOT%\big.vhdx"),
                new KnownLocation("n", "No existe", "X", CleanupSafety.Safe, "", "", @"%PCHEALTH_TEST_ROOT%\nope"),
            };

            var items = KnownLocations.Measure(catalog).Where(i => i.Location.Id != "recycle-bin").ToList();

            Assert.Equal(["v", "c"], items.Select(i => i.Location.Id));
            Assert.Equal((4000L, 1L), (items[0].Bytes, items[0].Files));
            Assert.Equal((1500L, 2L), (items[1].Bytes, items[1].Files));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PCHEALTH_TEST_ROOT", null);
        }
    }

    [Fact]
    public void FindNodeModules_OnlyOutermost()
    {
        Write(@"web\node_modules\react\index.js", new byte[300]);
        Write(@"web\node_modules\react\node_modules\x\y.js", new byte[200]);
        Write(@"api\node_modules\express\index.js", new byte[100]);
        Write(@"api\src\app.js", new byte[50]);
        var root = new DiskScanner().Scan(_dir).Root;

        var found = KnownLocations.FindNodeModules(root);

        Assert.Equal(2, found.Count);
        Assert.Equal(("web", 500L), (found[0].Parent!.Name, found[0].Size));
        Assert.Empty(KnownLocations.FindNodeModules(root, minBytes: 1000));
    }

    // ================================================================ filtro por antigüedad

    [Fact]
    public void LargestFiles_FiltersBySizeAndAge()
    {
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Write("old-big.bin", new byte[5000], old);
        Write("old-small.bin", new byte[100], old);
        Write("new-big.bin", new byte[9000]);
        var root = new DiskScanner().Scan(_dir).Root;

        var oldBig = SpaceAnalysis.LargestFiles(root, 10, minBytes: 1000, notModifiedSinceUtc: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(["old-big.bin"], oldBig.Select(f => f.Name));

        var any = SpaceAnalysis.LargestFiles(root, 2, 0, null);
        Assert.Equal(["new-big.bin", "old-big.bin"], any.Select(f => f.Name));
    }

    // ================================================================ duplicados

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);

    [Fact]
    public void Duplicates_FindsEqualContent_SkipsHardLinksAndNearMisses()
    {
        const int size = 2 * 1024 * 1024;
        var content = Bytes(size, 1);
        Write(@"a\copy1.bin", content);
        Write(@"b\copy2.bin", content);
        var original = Write(@"c\copy3.bin", content);
        Assert.True(CreateHardLink(Path.Combine(_dir, @"c\link-to-copy3.bin"), original, IntPtr.Zero));

        // Mismo tamaño, mismo principio y final, distinto por el medio: solo lo detecta el hash completo.
        var middle = (byte[])content.Clone();
        middle[size / 2] ^= 0xFF;
        Write(@"d\middle.bin", middle);

        // Mismo tamaño y distinto final.
        var tail = (byte[])content.Clone();
        tail[^1] ^= 0xFF;
        Write(@"d\tail.bin", tail);

        Write("small-dup-1.bin", new byte[1000]); // por debajo del mínimo
        Write("small-dup-2.bin", new byte[1000]);

        var root = new DiskScanner().Scan(_dir).Root;
        var r = new DuplicateFinder().Find(root);

        var group = Assert.Single(r.Groups);
        Assert.Equal(3, group.Files.Count);
        Assert.DoesNotContain(group.Files, f => f.Name is "middle.bin" or "tail.bin");
        Assert.Equal(2L * size, group.WastedBytes);
        Assert.Equal(1, r.HardLinksSkipped);
        Assert.False(r.Cancelled);
    }

    [Fact]
    public void Duplicates_SmallFilesComparedEntirelyByEdges()
    {
        var content = Bytes(100_000, 7); // < 128 KB: principio + final = archivo entero
        Write("x1.bin", content);
        Write("x2.bin", content);
        var different = (byte[])content.Clone();
        different[50_000] ^= 1;
        Write("x3.bin", different);

        var root = new DiskScanner().Scan(_dir).Root;
        var r = new DuplicateFinder { MinSize = 1 }.Find(root);

        Assert.Equal(["x1.bin", "x2.bin"], Assert.Single(r.Groups).Files.Select(f => f.Name));
    }

    [Fact]
    public void Duplicates_Cancellation()
    {
        var content = Bytes(2 * 1024 * 1024, 3);
        Write("1.bin", content);
        Write("2.bin", content);
        var root = new DiskScanner().Scan(_dir).Root;

        var r = new DuplicateFinder().Find(root, new CancellationToken(canceled: true));

        Assert.True(r.Cancelled);
    }

    // ================================================================ JunkCheck

    [Fact]
    public void JunkCheck_Evaluate()
    {
        const long GB = 1L << 30;
        KnownLocation L(string id) => KnownLocations.All.FirstOrDefault(l => l.Id == id) ?? KnownLocations.RecycleBin;
        var items = new[]
        {
            new JunkItem(L("temp.user"), ["t"], 3 * GB, 10, null),
            new JunkItem(L("shaders.amd"), ["s"], GB, 10, null),
            new JunkItem(L("windows-old"), ["w"], 20 * GB, 10, null),
            new JunkItem(L("recycle-bin"), ["r"], 2 * GB, 10, null),
            new JunkItem(L("vm.wsl"), ["v"], 40 * GB, 1, null),
            new JunkItem(L("hiberfil"), ["h"], 16 * GB, 1, null),
        };

        var f = JunkCheck.Evaluate(items).ToList();

        var caches = f.Single(x => x.CheckId == "space.junk.caches");
        Assert.Equal(Severity.Suggestion, caches.Severity);
        Assert.Equal((ulong)(4 * GB), caches.Impact!.DiskBytes);
        Assert.Equal(Severity.Suggestion, f.Single(x => x.CheckId == "space.junk.windows-old").Severity);
        Assert.Equal(Severity.Info, f.Single(x => x.CheckId == "space.junk.review").Severity);
        Assert.Contains("WSL", f.Single(x => x.CheckId == "space.junk.virtual-disks").Title);
        Assert.Equal(4, f.Count); // hiberfil.sys es normal: no genera aviso

        // Atajos: vaciar las cachés seguras (y solo esas), abrir y vaciar la Papelera, ver los discos virtuales.
        var empty = caches.Remedies!.Single(r => r.Kind == RemedyKind.EmptyFolders);
        Assert.Equal(["t", "s"], empty.Paths!);
        Assert.True(empty.IsDestructive);
        var bin = f.Single(x => x.CheckId == "space.junk.review").Remedies!;
        Assert.Contains(bin, r => r.Kind == RemedyKind.OpenRecycleBin);
        Assert.Contains(bin, r => r.Kind == RemedyKind.EmptyRecycleBin);
        Assert.Equal("w", f.Single(x => x.CheckId == "space.junk.windows-old").Remedies!.Single(r => r.Kind == RemedyKind.OpenFolder).Target);
        Assert.Equal("v", f.Single(x => x.CheckId == "space.junk.virtual-disks").Remedies!.Single().Target);

        Assert.Empty(JunkCheck.Evaluate([new JunkItem(L("temp.user"), ["t"], 100L << 20, 1, null)]));
    }

    // ================================================================ MFT

    [Fact]
    public void Boot_Parse()
    {
        var b = Boot(bytesPerSector: 512, sectorsPerCluster: 8, mftLcn: 786432, perRecord: 0xF6);
        Assert.Equal(new NtfsBoot(512, 4096, 786432, 1024), NtfsBoot.Parse(b));

        var big = Boot(4096, 0xF7, 100, 0xF4); // 2^(256-0xF7) = 512 sectores por clúster; registros de 4 KB
        Assert.Equal(new NtfsBoot(4096, 4096 * 512, 100, 4096), NtfsBoot.Parse(big));

        var fat = Boot(512, 8, 1, 0xF6);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(fat, 3);
        Assert.Throws<InvalidDataException>(() => NtfsBoot.Parse(fat));
    }

    private static byte[] Boot(int bytesPerSector, int sectorsPerCluster, long mftLcn, int perRecord)
    {
        var b = new byte[512];
        Encoding.ASCII.GetBytes("NTFS    ").CopyTo(b, 3);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x0B), (ushort)bytesPerSector);
        b[0x0D] = (byte)sectorsPerCluster;
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(0x30), mftLcn);
        b[0x40] = (byte)perRecord;
        return b;
    }

    [Fact]
    public void DecodeRuns_HandlesNegativeOffsetsAndSparse()
    {
        byte[] runs = [0x21, 0x18, 0x34, 0x56, 0x11, 0x10, 0xF0, 0x01, 0x05, 0x00];

        Assert.Equal([new DataRun(0x5634, 0x18), new DataRun(0x5624, 0x10), new DataRun(-1, 5)], MftParser.DecodeRuns(runs));
        Assert.Throws<InvalidDataException>(() => MftParser.DecodeRuns([0x31, 0x01]));
    }

    [Fact]
    public void Fixup_RestoresBytesAndRejectsTornRecords()
    {
        var rec = Record(0, Attr.FileName(5, "x", 1));
        Assert.Equal(0x0101, BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(510)));
        var copy = (byte[])rec.Clone();
        Assert.True(MftParser.ApplyFixup(copy));
        Assert.NotEqual(0x0101, BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(510)));

        var torn = (byte[])rec.Clone();
        torn[1022] ^= 0xFF; // el segundo bloque no se escribió entero
        Assert.False(MftParser.ApplyFixup(torn));
    }

    [Fact]
    public void ParseRecords_BuildsTreeWithSizesNamesAndExtensions()
    {
        var modified = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var t = new MftTable(25);
        void Add(int index, byte[] record) => MftParser.ParseRecord(record, index, t);

        Add(5, Record(3, Attr.FileName(5, ".", 3)));                                          // raíz
        Add(16, Record(3, Attr.StandardInfo(modified), Attr.FileName(5, "Docs", 1)));         // carpeta
        Add(17, Record(1, Attr.FileName(16, "A~1.TXT", 2), Attr.FileName(16, "a.txt", 1),     // nombre corto y largo
                       Attr.ResidentData(10)));
        Add(18, Record(1, Attr.StandardInfo(modified), Attr.FileName(5, "big.bin", 3), Attr.NonResidentData(5000, 0)));
        Add(19, Record(0, Attr.FileName(5, "borrado.bin", 1), Attr.ResidentData(99)));       // registro libre
        Add(20, Record(1, Attr.FileName(5, "ads.txt", 1), Attr.ResidentData(7), Attr.ResidentData(500, streamName: "Zone.Identifier")));
        Add(21, Record(1, Attr.StandardInfo(modified)));                                       // base sin nombre…
        Add(22, Record(1, baseRecord: 21, Attr.FileName(16, "ext.dat", 1), Attr.ResidentData(300))); // …que está en su extensión
        Add(23, Record(1, Attr.FileName(99, "huerfano.bin", 1), Attr.ResidentData(1)));       // padre inexistente
        Add(24, Record(1, Attr.FileName(16, "roto.bin", 1)) is var r ? Tear(r) : r);           // registro dañado

        var root = new FsNode(@"Z:\", null, true, 0, DateTime.MinValue);
        var (files, dirs, bytes) = MftParser.BuildTree(t, root);

        Assert.Equal((4L, 1L, 5317L), (files, dirs, bytes));
        Assert.Equal(["big.bin", "Docs", "ads.txt"], root.Children.Select(c => c.Name));
        var docs = root.Children[1];
        Assert.Equal(["ext.dat", "a.txt"], docs.Children.Select(c => c.Name));
        Assert.Equal((310L, 2L), (docs.Size, docs.FileCount));
        Assert.Equal(modified, root.Children[0].LastWriteUtc);
        Assert.Equal(@"Z:\Docs\a.txt", docs.Children[1].FullPath);
    }

    [Fact]
    public void MftLayout_ReadsRunsOfRecordZero()
    {
        var rec0 = Record(1, Attr.FileName(5, "$MFT", 3), Attr.NonResidentData(256 * 1024, 0, [0x11, 0x20, 0x10, 0x11, 0x20, 0x40, 0x00]));
        var (runs, bytes) = MftParser.MftLayout(rec0, 4096);
        Assert.Equal(256 * 1024, bytes);
        Assert.Equal([new DataRun(0x10, 0x20), new DataRun(0x50, 0x20)], runs);

        var fragmented = Record(1, Attr.NonResidentData(10_000_000, 0, [0x11, 0x20, 0x10, 0x00]));
        Assert.Throws<InvalidDataException>(() => MftParser.MftLayout(fragmented, 4096));
    }

    [Fact]
    [Trait("Requires", "Admin")]
    public void MftScan_MatchesDiskScanner_WhenAdmin()
    {
        if (!SmartReader.IsAdministrator()) return; // sin administrador no se puede abrir el volumen
        var volume = Path.GetPathRoot(Environment.SystemDirectory)!;

        var mft = new DiskScanner { PreferMft = true };
        var fast = mft.Scan(volume);
        Assert.True(mft.UsedMft, mft.MftFallbackReason);

        var slow = new DiskScanner().Scan(volume);
        // La MFT ve carpetas protegidas y cuenta una sola vez los enlaces duros: solo comparamos el orden de magnitud.
        Assert.InRange(fast.Files, slow.Files / 2, slow.Files * 2);
        Assert.InRange(fast.Root.Size, slow.Root.Size / 2, slow.Root.Size * 2);
        var users = fast.Root.Children.FirstOrDefault(c => c.Name.Equals("Users", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(users);
    }

    // ---------------------------------------------------------------- registros sintéticos

    private static byte[] Tear(byte[] record)
    {
        record[1022] ^= 0xFF;
        return record;
    }

    private static byte[] Record(ushort flags, params byte[][] attrs) => Record(flags, 0, attrs);

    /// <summary>Un registro FILE de 1 KB con sus atributos y la corrección de secuencia aplicada.</summary>
    private static byte[] Record(ushort flags, long baseRecord, params byte[][] attrs)
    {
        var r = new byte[1024];
        "FILE"u8.CopyTo(r);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x04), 0x30); // tabla de secuencia
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x06), 3);    // USN + 2 bloques de 512
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x14), 0x38); // primer atributo
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x16), flags);
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(0x20), baseRecord == 0 ? 0 : baseRecord | (1L << 48));
        var pos = 0x38;
        foreach (var a in attrs)
        {
            a.CopyTo(r, pos);
            pos += a.Length;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(pos), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(0x18), (uint)(pos + 8));

        // Proteger: el final de cada bloque se guarda en la tabla y se sustituye por el USN.
        const ushort usn = 0x0101;
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x30), usn);
        for (var i = 1; i <= 2; i++)
        {
            r.AsSpan(i * 512 - 2, 2).CopyTo(r.AsSpan(0x30 + 2 * i));
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(i * 512 - 2), usn);
        }
        return r;
    }

    private static class Attr
    {
        public static byte[] Resident(uint type, byte[] value, string? name = null)
        {
            var nameBytes = name is null ? [] : Encoding.Unicode.GetBytes(name);
            var valueOffset = Align(0x18 + nameBytes.Length);
            var length = Align(valueOffset + value.Length);
            var a = new byte[length];
            BinaryPrimitives.WriteUInt32LittleEndian(a, type);
            BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)length);
            a[9] = (byte)(name?.Length ?? 0);
            BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x0A), 0x18);
            nameBytes.CopyTo(a, 0x18);
            BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0x10), (uint)value.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x14), (ushort)valueOffset);
            value.CopyTo(a, valueOffset);
            return a;
        }

        public static byte[] StandardInfo(DateTime modifiedUtc)
        {
            var v = new byte[48];
            BinaryPrimitives.WriteInt64LittleEndian(v.AsSpan(0x08), modifiedUtc.ToFileTimeUtc());
            return Resident(0x10, v);
        }

        public static byte[] FileName(long parent, string name, byte nameSpace)
        {
            var nameBytes = Encoding.Unicode.GetBytes(name);
            var v = new byte[0x42 + nameBytes.Length];
            BinaryPrimitives.WriteInt64LittleEndian(v, parent | (1L << 48)); // número de secuencia en los bits altos
            v[0x40] = (byte)name.Length;
            v[0x41] = nameSpace;
            nameBytes.CopyTo(v, 0x42);
            return Resident(0x30, v);
        }

        public static byte[] ResidentData(int size, string? streamName = null) => Resident(0x80, new byte[size], streamName);

        public static byte[] NonResidentData(long size, long startVcn, byte[]? runs = null)
        {
            runs ??= [0x11, 0x02, 0x40, 0x00];
            var length = Align(0x40 + runs.Length);
            var a = new byte[length];
            BinaryPrimitives.WriteUInt32LittleEndian(a, 0x80);
            BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)length);
            a[8] = 1;
            BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x10), startVcn);
            BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x20), 0x40);
            BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x28), size);
            BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x30), size);
            BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x38), size);
            runs.CopyTo(a, 0x40);
            return a;
        }

        private static int Align(int n) => (n + 7) & ~7;
    }
}
