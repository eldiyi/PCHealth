using PCHealth.Core.Actions;
using PCHealth.Core.Scanning;

namespace PCHealth.Tests;

public sealed class SpaceClarityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pchealth-espacio-" + Guid.NewGuid().ToString("N"));

    public SpaceClarityTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static FsNode Dir(string name, FsNode? parent = null)
    {
        var n = new FsNode(name, parent, true, 0, DateTime.UtcNow);
        if (parent is not null) (parent.ChildList ??= []).Add(n);
        return n;
    }

    private static FsNode File(string name, FsNode parent, long size)
    {
        var f = new FsNode(name, parent, false, size, DateTime.UtcNow) { FileCount = 1 };
        (parent.ChildList ??= []).Add(f);
        for (var p = parent; p is not null; p = p.Parent) { p.Size += size; p.FileCount++; }
        return f;
    }

    private const long GB = 1L << 30;

    // ================================================================ espacio que no se ve

    [Theory]
    [InlineData(100L, 60L, 40L)]
    [InlineData(100L, 100L, 0L)]
    [InlineData(100L, 130L, 0L)] // enlaces duros: el análisis cuenta más que Windows
    public void El_hueco_es_lo_ocupado_menos_lo_encontrado(long used, long found, long gap)
        => Assert.Equal(gap, UnseenSpace.Gap(used, found));

    [Fact]
    public void Una_unidad_con_hueco_lleva_un_bloque_gris_que_suma_al_total()
    {
        var c = Dir(@"C:\");
        File("grande.bin", Dir("Datos", c), 10 * GB);

        var added = UnseenSpace.AddTo(c, _ => 15 * GB);

        Assert.Equal(5 * GB, added);
        Assert.Equal(15 * GB, c.Size);
        Assert.Equal(1, c.FileCount); // no es un archivo
        var unseen = Assert.Single(c.Children, n => n.IsUnseen);
        Assert.Equal(UnseenSpace.NodeName, unseen.Name);
        Assert.Equal(5 * GB, unseen.Size);
        Assert.Equal("Datos", c.Children[0].Name); // los hijos siguen de mayor a menor
    }

    [Fact]
    public void El_bloque_no_cuenta_como_archivo_ni_tipo_de_archivo()
    {
        var c = Dir(@"C:\");
        File("a.mp4", c, 2 * GB);
        UnseenSpace.AddTo(c, _ => 10 * GB);

        Assert.DoesNotContain(SpaceAnalysis.EnumerateFiles(c), f => f.IsUnseen);
        Assert.DoesNotContain(SpaceAnalysis.LargestFiles(c, 10), f => f.IsUnseen);
        Assert.Equal(2 * GB, SpaceAnalysis.ByExtension(c).Sum(e => e.TotalBytes));
    }

    [Fact]
    public void No_se_anade_a_una_carpeta_suelta_ni_si_el_hueco_es_pequeno_ni_dos_veces()
    {
        var folder = Dir(@"C:\Users\Ana");
        File("x.bin", folder, GB);
        Assert.Equal(0, UnseenSpace.AddTo(folder, _ => 50 * GB));

        var d = Dir(@"D:\");
        File("x.bin", d, GB);
        Assert.Equal(0, UnseenSpace.AddTo(d, _ => GB + UnseenSpace.MinBytes - 1));
        Assert.Equal(0, UnseenSpace.AddTo(d, _ => null));

        Assert.True(UnseenSpace.AddTo(d, _ => 3 * GB) > 0);
        Assert.Equal(0, UnseenSpace.AddTo(d, _ => 3 * GB));
    }

    [Fact]
    public void Con_varias_unidades_cada_una_lleva_su_bloque()
    {
        var all = new FsNode("Todos los discos", null, true, 0, DateTime.UtcNow) { IsVirtual = true };
        var c = Dir(@"C:\", all);
        var d = Dir(@"D:\", all);
        File("a", c, GB);
        File("b", d, 4 * GB);

        UnseenSpace.AddTo(all, p => p.StartsWith('C') ? 3 * GB : 4 * GB);

        Assert.Equal(2 * GB, c.Children.Single(n => n.IsUnseen).Size);
        Assert.DoesNotContain(d.Children, n => n.IsUnseen);
        Assert.Equal(7 * GB, all.Size);
    }

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"D:\", true)]
    [InlineData(@"C:\Users", false)]
    public void Distingue_una_unidad_de_una_carpeta(string path, bool expected)
        => Assert.Equal(expected, UnseenSpace.IsDriveRoot(path));

    // ================================================================ OneDrive solo en la nube

    [Theory]
    [InlineData(FileAttributes.Archive, false)]
    [InlineData(FileAttributes.Archive | FileAttributes.Offline, true)]
    [InlineData((FileAttributes)0x00400000 | FileAttributes.ReparsePoint, true)]
    [InlineData((FileAttributes)0x00400000 | FileAttributes.Directory, false)] // las carpetas se miran por dentro
    public void Reconoce_los_archivos_que_solo_estan_en_la_nube(FileAttributes attributes, bool expected)
        => Assert.Equal(expected, DiskScanner.IsCloudOnly(attributes));

    [Fact]
    public void Un_archivo_en_la_nube_no_ocupa_pero_guarda_su_tamano()
    {
        var root = Dir(@"C:\OneDrive");
        var cloud = new FsNode("foto.jpg", root, false, 0, DateTime.UtcNow) { FileCount = 1, CloudSize = 5000 };
        Assert.True(cloud.IsCloudOnly);
        Assert.Equal(0, cloud.Size);
        Assert.False(new FsNode("b", root, false, 10, DateTime.UtcNow).IsCloudOnly);
    }

    [Fact]
    public void Solo_se_libera_espacio_dentro_de_OneDrive()
    {
        var roots = new[] { @"C:\Users\Ana\OneDrive" };
        Assert.True(CloudFiles.IsInside(@"C:\Users\Ana\OneDrive", roots));
        Assert.True(CloudFiles.IsInside(@"C:\Users\Ana\OneDrive\Fotos\2024", roots));
        Assert.False(CloudFiles.IsInside(@"C:\Users\Ana\OneDriveFalso\x", roots));
        Assert.False(CloudFiles.IsInside(@"C:\Users\Ana\Documentos", roots));
    }

    [Fact]
    public void Liberar_espacio_quita_mantener_siempre_y_marca_solo_en_la_nube()
    {
        var calls = CloudFiles.AttribCalls(@"C:\OneDrive\Fotos", isDirectory: true);
        Assert.All(calls, a => Assert.Equal(["-P", "+U"], a.Take(2)));
        Assert.Contains(calls, a => a.Contains("/S") && a.Contains("/D") && a.Contains(@"C:\OneDrive\Fotos\*"));
        Assert.Single(CloudFiles.AttribCalls(@"C:\OneDrive\a.pdf", isDirectory: false));

        var plan = CloudFiles.PlanFreeUp(@"C:\OneDrive\Fotos", 3 * GB);
        Assert.Equal(@"C:\OneDrive\Fotos", Assert.Single(plan.Items).Path);
        Assert.Contains("«Fotos»", plan.Title);
    }

    [Fact]
    public void Fuera_de_OneDrive_no_se_toca_nada()
    {
        var log = new ActionLog(Path.Combine(_dir, "log.tsv"));
        var plan = CloudFiles.PlanFreeUp(_dir, 100);
        var result = CloudFiles.Execute(plan, log, [@"Z:\NoExiste\OneDrive"]);
        Assert.Equal(0, result.Done);
        Assert.Equal(1, result.Failed);
    }

    // ================================================================ volver a analizar una carpeta

    [Fact]
    public void Volver_a_analizar_una_carpeta_corrige_los_totales_de_arriba()
    {
        var c = Dir(@"C:\");
        var juegos = Dir("Juegos", c);
        var fotos = Dir("Fotos", c);
        File("viejo.pak", juegos, 8 * GB);
        File("a.jpg", fotos, 3 * GB);
        Assert.Equal("Juegos", c.Children[0].Name);

        // Se ha desinstalado el juego y se ha descargado otro más pequeño.
        var fresh = Dir("Juegos");
        File("nuevo.pak", fresh, GB);
        File("parche.pak", fresh, GB);
        juegos.ReplaceContents(fresh);

        Assert.Equal(2 * GB, juegos.Size);
        Assert.Equal(2, juegos.FileCount);
        Assert.All(juegos.Children, ch => Assert.Same(juegos, ch.Parent));
        Assert.Equal(5 * GB, c.Size);
        Assert.Equal(3, c.FileCount);
        Assert.Equal("Fotos", c.Children[0].Name); // reordenado
        Assert.Empty(fresh.Children);
    }

    [Fact]
    public void Volver_a_analizar_con_el_escaner_de_verdad()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        System.IO.File.WriteAllBytes(Path.Combine(_dir, "sub", "a.bin"), new byte[1000]);
        var scanner = new DiskScanner();
        var root = scanner.Scan([_dir]).Root;
        var sub = root.Children.Single(n => n.Name == "sub");

        System.IO.File.WriteAllBytes(Path.Combine(_dir, "sub", "b.bin"), new byte[3000]);
        sub.ReplaceContents(scanner.Scan([sub.FullPath]).Root);

        Assert.Equal(4000, sub.Size);
        Assert.Equal(4000, root.Size);
        Assert.Equal(Path.Combine(_dir, "sub", "b.bin"), sub.Children[0].FullPath);
    }
}
