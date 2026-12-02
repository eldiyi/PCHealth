using PCHealth.Core.Scanning;

namespace PCHealth.Tests;

public sealed class DiskScannerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pchealth-tests-" + Guid.NewGuid().ToString("N"));

    public DiskScannerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string MakeTree(string name, params (string RelativePath, int Bytes)[] files)
    {
        var root = Path.Combine(_dir, name);
        foreach (var (rel, bytes) in files)
        {
            var full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, new byte[bytes]);
        }
        return root;
    }

    [Fact]
    public void Single_root_sums_sizes_and_sorts_children()
    {
        var root = MakeTree("a", ("big.bin", 3000), ("sub/x.txt", 100), ("sub/y.txt", 200));

        var r = new DiskScanner().Scan(root);

        Assert.False(r.Cancelled);
        Assert.Equal(3300, r.Root.Size);
        Assert.Equal(3, r.Root.FileCount);
        Assert.Equal("big.bin", r.Root.Children[0].Name);
        Assert.Equal(Path.Combine(root, "sub", "y.txt"),
            r.Root.Children.Single(c => c.Name == "sub").Children[0].FullPath);
    }

    [Fact]
    public void Several_roots_hang_from_a_virtual_node_with_correct_paths()
    {
        var a = MakeTree("a", ("one.bin", 500));
        var b = MakeTree("b", ("two.bin", 1500), ("deep/three.bin", 10));

        var r = new DiskScanner().Scan([a, b]);

        Assert.True(r.Root.IsVirtual);
        Assert.Equal(DiskScanner.MultiRootName, r.Root.Name);
        Assert.Equal(2010, r.Root.Size);
        Assert.Equal(3, r.Root.FileCount);

        // El más grande primero y sus rutas sin el nombre del nodo virtual delante.
        var first = r.Root.Children[0];
        Assert.Equal(b, first.FullPath);
        Assert.Equal(Path.Combine(b, "deep", "three.bin"),
            first.Children.Single(c => c.Name == "deep").Children[0].FullPath);
    }
}
