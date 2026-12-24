using PCHealth.Core.Scanning;

namespace PCHealth.Tests;

public class ScanSnapshotTests
{
    private const long MB = 1024 * 1024;
    private static readonly DateTime Then = new(2026, 12, 1), Now = new(2026, 12, 24);

    private static ScanSnapshot Snap(DateTime time, long total, params (string Path, long MB)[] folders) =>
        new(@"c:\", time, total, folders.Select(f => new FolderSize(f.Path, f.MB * MB)).ToList());

    [Fact]
    public void Compare_KeepsTheMostConcreteFolder()
    {
        var before = Snap(Then, 100_000 * MB, (@"C:\Users", 50_000), (@"C:\Users\ana", 49_000), (@"C:\Users\ana\Downloads", 1_000));
        var after = Snap(Now, 102_000 * MB, (@"C:\Users", 52_000), (@"C:\Users\ana", 51_000), (@"C:\Users\ana\Downloads", 3_000));
        var c = ScanSnapshots.Compare(before, after);
        Assert.Equal(2_000 * MB, c.TotalDelta);
        Assert.Equal(Then, c.PreviousTime);
        var g = Assert.Single(c.Grown);
        Assert.Equal(@"C:\Users\ana\Downloads", g.Path);
        Assert.Equal(2_000 * MB, g.Delta);
    }

    [Fact]
    public void Compare_ParentStaysWhenGrowthIsSpread()
    {
        // Dos subcarpetas crecen 400 MB cada una: la de arriba explica mejor los 800 MB que cualquiera de ellas.
        var before = Snap(Then, 0, (@"C:\Juegos", 1_000), (@"C:\Juegos\A", 500), (@"C:\Juegos\B", 500));
        var after = Snap(Now, 0, (@"C:\Juegos", 1_800), (@"C:\Juegos\A", 900), (@"C:\Juegos\B", 900));
        var c = ScanSnapshots.Compare(before, after);
        Assert.Equal(@"C:\Juegos", c.Grown[0].Path);
        Assert.Equal(3, c.Grown.Count);
    }

    [Fact]
    public void Compare_IgnoresSmallChanges_AndCountsNewFolders()
    {
        var before = Snap(Then, 0, (@"C:\A", 1_000));
        var after = Snap(Now, 0, (@"C:\A", 1_100), (@"C:\Nueva", 700), (@"C:\Anita", 2_000));
        var c = ScanSnapshots.Compare(before, after);
        Assert.Equal([@"C:\Anita", @"C:\Nueva"], c.Grown.Select(g => g.Path));
        Assert.Equal(0, c.Grown[1].Before);
    }

    [Fact]
    public void Take_SkipsSmallFoldersAndUnseenSpace()
    {
        var root = new FsNode(@"Z:\", null, true, 0, DateTime.MinValue);
        var big = new FsNode("Grande", root, true, 500 * MB, DateTime.MinValue);
        var small = new FsNode("Pequena", root, true, 1 * MB, DateTime.MinValue);
        var inner = new FsNode("Dentro", big, true, 400 * MB, DateTime.MinValue);
        var unseen = new FsNode("No se ve", root, false, 300 * MB, DateTime.MinValue) { IsVirtual = true };
        big.ChildList = [inner];
        root.ChildList = [big, unseen, small];
        root.Size = 801 * MB;

        var s = ScanSnapshots.Take(root, @"Z:\", Now);
        Assert.Equal(501 * MB, s.Total);
        Assert.Equal([@"Z:\Grande", @"Z:\Grande\Dentro"], s.Folders.Select(f => f.Path));
        Assert.Equal(@"z:\", s.Target);
    }

    [Fact]
    public void Describe_SaysWhenHowMuchAndWhere()
    {
        var c = new ScanComparison(Then, 2_048 * MB, [new FolderGrowth(@"C:\Juegos", 0, 2_048 * MB)]);
        var text = ScanSnapshots.Describe(c, Now);
        Assert.StartsWith("Desde el último análisis (hace 23 días) hay 2", text);
        Assert.Contains(@"C:\Juegos (nueva, 2", text);

        var inside = new ScanComparison(Then, 0, [new FolderGrowth(@"C:\Users\ana\Downloads", 0, 400 * MB)]);
        Assert.Contains(" Downloads (nueva", ScanSnapshots.Describe(inside, Now, @"C:\Users\ana\"));
        Assert.Contains(@" C:\Users\ana\Downloads (nueva", ScanSnapshots.Describe(inside, Now, @"C:\"));

        var quiet = new ScanComparison(Now, 10 * MB, []);
        Assert.Equal("Desde el último análisis (hoy) lo ocupado apenas ha cambiado.", ScanSnapshots.Describe(quiet, Now.AddHours(3)));
        Assert.Contains("menos ocupados", ScanSnapshots.Describe(new ScanComparison(Now.AddDays(-1), -900 * MB, []), Now));
    }

    [Fact]
    public void Normalize_IgnoresCaseOrderAndTrailingSlash()
    {
        Assert.Equal(ScanSnapshots.Normalize(@"D:\;C:\"), ScanSnapshots.Normalize(@"c:\ ; d:"));
        Assert.Equal(@"c:\users", ScanSnapshots.Normalize(@"C:\Users\"));
    }

    [Fact]
    public void SaveAndLoad_RoundTrip_PerTarget()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pchealth-snap-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = Snap(Then, 5 * MB, (@"C:\A", 100));
            ScanSnapshots.Save(s, dir);
            var loaded = ScanSnapshots.Load(@"C:\", dir);
            Assert.NotNull(loaded);
            Assert.Equal(s.Total, loaded.Total);
            Assert.Equal(s.Folders, loaded.Folders);
            Assert.Null(ScanSnapshots.Load(@"D:\", dir));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
