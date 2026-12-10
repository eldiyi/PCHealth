using System.Diagnostics;
using PCHealth.Core.Actions;
using PCHealth.Core.Scanning;
using Xunit;

namespace PCHealth.Tests;

public sealed class ActionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"pchealth-actions-{Guid.NewGuid():N}");

    public ActionsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void Settings_RoundTripAndDefaults()
    {
        var path = Path.Combine(_dir, "ajustes.json");
        Assert.False(AppSettings.Load(path).ActionsEnabled); // no existe: valores por defecto
        Assert.True(AppSettings.Load(path).CheckForUpdates);

        new AppSettings { ActionsEnabled = true, CheckForUpdates = false }.Save(path);
        var loaded = AppSettings.Load(path);
        Assert.True(loaded.ActionsEnabled);
        Assert.False(loaded.CheckForUpdates);

        File.WriteAllText(path, "{ esto no es json");
        Assert.False(AppSettings.Load(path).ActionsEnabled);
    }

    [Fact]
    public void Log_WritesAndReadsNewestFirst()
    {
        var log = new ActionLog(Path.Combine(_dir, "sub", "acciones.log"));
        Assert.Empty(log.ReadRecent());
        log.Write(new ActionLogEntry(new DateTime(2026, 12, 1, 10, 0, 0), "Papelera", @"C:\a\b.txt", true, "1 KB"));
        log.Write(new ActionLogEntry(new DateTime(2026, 12, 2, 11, 30, 5), "Borrar", @"C:\x\y", false, "en uso\tcon\ttabs"));

        var recent = log.ReadRecent();
        Assert.Equal(2, recent.Count);
        Assert.Equal("Borrar", recent[0].Action);
        Assert.False(recent[0].Ok);
        Assert.Equal(new DateTime(2026, 12, 2, 11, 30, 5), recent[0].Time);
        Assert.Equal(@"C:\a\b.txt", recent[1].Target);
        Assert.Single(log.ReadRecent(1));
    }

    [Fact]
    public void Startup_ValueEncodesStateAndDate()
    {
        var on = StartupManager.Value(true, DateTime.UtcNow);
        Assert.Equal(12, on.Length);
        Assert.Equal(0x02, on[0]);
        Assert.All(on[1..], b => Assert.Equal(0, b));

        var when = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        var off = StartupManager.Value(false, when);
        Assert.Equal(0x03, off[0]);
        Assert.Equal(when.ToFileTimeUtc(), BitConverter.ToInt64(off, 4));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\uninst.exe\" /S", @"C:\Program Files\App\uninst.exe", "/S")]
    [InlineData("MsiExec.exe /X{1234}", "MsiExec.exe", "/X{1234}")]
    [InlineData(@"C:\Program Files\App\Update.exe --uninstall -s", @"C:\Program Files\App\Update.exe", "--uninstall -s")]
    [InlineData("uninstall", "uninstall", "")]
    public void Uninstall_SplitsCommand(string command, string exe, string args)
    {
        Assert.Equal((exe, args), Uninstallers.Split(command));
    }

    [Fact]
    public void Uninstall_FindsByFolderThenCommandThenName()
    {
        var programs = new[]
        {
            new InstalledProgram("Otra", null, @"C:\Otra", "x.exe", true),
            new InstalledProgram("Discord", "Discord Inc.", null, @"C:\Users\u\AppData\Local\Discord\Update.exe --uninstall", false),
            new InstalledProgram("Slack", null, @"C:\Users\u\AppData\Local\slack\", "\"C:\\Users\\u\\AppData\\Local\\slack\\Update.exe\" --uninstall", false),
            new InstalledProgram("Notion 3.1", null, null, "n.exe", false),
        };
        Assert.Equal("Slack", Uninstallers.Find(programs, "Algo", @"C:\Users\u\AppData\Local\slack\app-4.1")!.Name);
        Assert.Equal("Discord", Uninstallers.Find(programs, "X", @"C:\Users\u\AppData\Local\Discord")!.Name);
        Assert.Equal("Notion 3.1", Uninstallers.Find(programs, "Notion", null)!.Name);
        Assert.Null(Uninstallers.Find(programs, "Teams", @"D:\Teams"));
    }

    [Fact]
    public void Uninstall_FindsWingetNames_EvenWhenTruncated()
    {
        var programs = new[]
        {
            new InstalledProgram("7-Zip 25.01 (x64)", "Igor Pavlov", null, "u.exe", true),
            new InstalledProgram("Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.44.35211", "Microsoft", null, "vc64.exe", true),
            new InstalledProgram("Microsoft Visual C++ 2015-2022 Redistributable (x86) - 14.44.35211", "Microsoft", null, "vc86.exe", true),
        };
        // Los nombres de la pestaña Actualizaciones vienen de winget, que usa los de «Aplicaciones instaladas».
        Assert.Equal("u.exe", Uninstallers.Find(programs, "7-Zip 25.01 (x64)", null)!.UninstallCommand);
        // winget recorta los largos con «…».
        Assert.Equal("vc86.exe", Uninstallers.Find(programs, "Microsoft Visual C++ 2015-2022 Redistributable (x86) - 14…", null)!.UninstallCommand);
        Assert.Null(Uninstallers.Find(programs, "Mi…", null)); // demasiado corto para fiarse
    }

    [Fact]
    public async Task Uninstall_WaitsUntilTheProgramLeavesInstalledApps()
    {
        var app = new InstalledProgram("Spotify", null, null, @"C:\Users\u\AppData\Roaming\Spotify\Spotify.exe /uninstall", false);
        var other = new InstalledProgram("Spotify", null, null, @"C:\Otro\unins000.exe", true); // otra instalación con el mismo nombre
        var reads = 0;
        IReadOnlyList<InstalledProgram> Read() => ++reads < 3 ? [app, other] : [other];

        Assert.True(await Uninstallers.WaitUntilGoneAsync(app, TimeSpan.FromSeconds(10), read: Read, every: TimeSpan.FromMilliseconds(1)));
        Assert.Equal(3, reads);

        // Si se cancela el asistente, sigue instalado y se deja de mirar al agotarse el tiempo.
        Assert.False(await Uninstallers.WaitUntilGoneAsync(app, TimeSpan.FromMilliseconds(50), read: () => [app], every: TimeSpan.FromMilliseconds(5)));
    }

    [Fact]
    public void Cleaner_RefusesGeneralPaths()
    {
        Assert.Throws<InvalidOperationException>(() => CacheCleaner.Guard(@"C:\"));
        Assert.Throws<InvalidOperationException>(() => CacheCleaner.Guard(@"C:\Windows"));
        Assert.Throws<InvalidOperationException>(() => CacheCleaner.Guard(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        CacheCleaner.Guard(_dir); // carpeta temporal: profunda de sobra
    }

    [Fact]
    public void Cleaner_EmptiesFolderWithoutFollowingJunctions()
    {
        var cache = Directory.CreateDirectory(Path.Combine(_dir, "cache")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(_dir, "fuera")).FullName;
        File.WriteAllBytes(Path.Combine(outside, "valioso.bin"), new byte[5000]);
        File.WriteAllBytes(Path.Combine(cache, "a.tmp"), new byte[1000]);
        var nested = Directory.CreateDirectory(Path.Combine(cache, "sub")).FullName;
        File.WriteAllBytes(Path.Combine(nested, "b.tmp"), new byte[2000]);
        var readOnly = Path.Combine(nested, "c.tmp");
        File.WriteAllBytes(readOnly, new byte[3]);
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        MakeJunction(Path.Combine(cache, "enlace"), outside);

        var plan = CacheCleaner.PlanEmpty("Caché", [cache]);
        Assert.Equal(3, plan.Items.Count);
        Assert.Equal(3003, plan.TotalBytes); // lo enlazado no cuenta
        Assert.Equal(Path.Combine(cache, "sub"), plan.Items[0].Path);

        var log = new ActionLog(Path.Combine(_dir, "acciones.log"));
        var result = CacheCleaner.Execute(plan, log);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.Equal(3003, result.FreedBytes);
        Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
        Assert.True(Directory.Exists(cache));
        Assert.True(File.Exists(Path.Combine(outside, "valioso.bin"))); // el otro lado del enlace sigue ahí
        Assert.Equal(3, log.ReadRecent().Count);
    }

    [Fact]
    public void Cleaner_DeletesWholeFolders()
    {
        var nm = Directory.CreateDirectory(Path.Combine(_dir, "proyecto", "node_modules", "pkg")).FullName;
        File.WriteAllBytes(Path.Combine(nm, "index.js"), new byte[10]);
        var folder = Path.Combine(_dir, "proyecto", "node_modules");
        var plan = CacheCleaner.PlanDeleteFolders("node_modules", [folder]);
        var result = CacheCleaner.Execute(plan, new ActionLog(Path.Combine(_dir, "a.log")));
        Assert.True(result.Ok);
        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(Path.Combine(_dir, "proyecto")));
    }

    [Fact]
    public void RecycleBin_SendsFileAndReportsMissing()
    {
        var file = Path.Combine(_dir, "pchealth-prueba-papelera.txt");
        File.WriteAllText(file, "prueba de PCHealth: se puede borrar");
        Assert.Null(RecycleBin.Send(file));
        Assert.False(File.Exists(file));
        Assert.NotNull(RecycleBin.Send(Path.Combine(_dir, "no-existe.txt")));
    }

    [Fact]
    public void FsNode_DetachUpdatesAncestors()
    {
        var root = new FsNode(@"Z:\", null, true, 0, DateTime.MinValue);
        var dir = new FsNode("d", root, true, 0, DateTime.MinValue);
        var a = new FsNode("a.bin", dir, false, 100, DateTime.MinValue) { FileCount = 1 };
        var b = new FsNode("b.bin", dir, false, 50, DateTime.MinValue) { FileCount = 1 };
        dir.ChildList = [a, b];
        dir.Size = 150; dir.FileCount = 2;
        root.ChildList = [dir];
        root.Size = 150; root.FileCount = 2;

        a.Detach();
        Assert.False(a.IsAttached);
        Assert.True(b.IsAttached);
        Assert.Equal(50, dir.Size);
        Assert.Equal(50, root.Size);
        Assert.Equal(1, root.FileCount);
        Assert.Equal([b], dir.Children);
        a.Detach(); // otra vez: no cambia nada
        Assert.Equal(50, root.Size);
    }

    private static void MakeJunction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link));
    }
}
