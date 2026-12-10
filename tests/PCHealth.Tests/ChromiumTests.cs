using System.Text;
using PCHealth.Core.Apps;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;

namespace PCHealth.Tests;

public class ChromiumTests
{
    private const ulong MB = 1UL << 20;
    private static readonly DateOnly Today = new(2026, 12, 2);

    // ------------------------------------------------------------ versiones y fechas

    [Fact]
    public void Release_dates_use_anchors_and_interpolate_between_them()
    {
        Assert.Equal(new DateOnly(2023, 12, 5), ChromiumReleases.EstimateRelease(120));
        var m125 = ChromiumReleases.EstimateRelease(125);
        Assert.True(m125 > new DateOnly(2024, 4, 1) && m125 < new DateOnly(2024, 6, 15), m125.ToString());
        // Antes de la tabla, 6 semanas por versión.
        Assert.Equal(new DateOnly(2017, 7, 25).AddDays(-42 * 10), ChromiumReleases.EstimateRelease(50));
    }

    [Fact]
    public void The_newest_chromium_on_the_pc_becomes_the_last_anchor()
    {
        // Sin referencia se extrapola a 4 semanas por versión desde M144.
        Assert.Equal(new DateOnly(2026, 1, 13).AddDays(28 * 14), ChromiumReleases.EstimateRelease(158));
        // Con Edge 158 instalado hoy, la 158 es de hoy y la 151 queda a medio camino.
        Assert.Equal(Today, ChromiumReleases.EstimateRelease(158, (158, Today)));
        var m151 = ChromiumReleases.EstimateRelease(151, (158, Today));
        Assert.InRange(m151.DayNumber, new DateOnly(2026, 6, 1).DayNumber, new DateOnly(2026, 7, 31).DayNumber);
    }

    [Fact]
    public void Wrapper_versions_map_to_chromium()
    {
        Assert.Equal(152, ChromiumReleases.ChromiumForElectron(44));
        Assert.Equal(150, ChromiumReleases.ChromiumForElectron(43));
        Assert.Null(ChromiumReleases.ChromiumForElectron(12));
        Assert.Equal(130, ChromiumReleases.ChromiumForQt(6, 9));
        Assert.Equal(87, ChromiumReleases.ChromiumForQt(5, 15));
        Assert.Null(ChromiumReleases.ChromiumForQt(4, 8));

        Assert.Equal("156.0.8078.80", ChromiumReleases.ChromiumFromCefVersion("156.0.15+gcf671c0+chromium-156.0.8078.80"));
        Assert.Equal("147.0.7727.138", ChromiumReleases.ChromiumFromCefVersion(
            @"C:\Fortnite\CEF3\Win64\147.0.14+g76d2442+chromium-147.0.7727.138"));
        Assert.Null(ChromiumReleases.ChromiumFromCefVersion("126.0.0-HEAD.3183"));
        Assert.Equal(152, ChromiumReleases.MajorOf("152.0.7977.169"));
        Assert.Null(ChromiumReleases.MajorOf(null));
    }

    [Theory]
    [InlineData(10, "al día")]
    [InlineData(50, "de hace 2 meses")]
    [InlineData(150, "de hace 5 meses")]
    [InlineData(370, "de hace 1 año")]
    [InlineData(800, "de hace 2,2 años")]
    public void Age_is_described_in_spanish(int days, string expected)
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("es-ES");
        try { Assert.Equal(expected, ChromiumAge.Describe(days)); }
        finally { Thread.CurrentThread.CurrentCulture = culture; }
    }

    // ------------------------------------------------------------ lectura del .exe

    [Fact]
    public void Versions_are_found_inside_a_binary_even_across_read_blocks()
    {
        var data = new byte[(4 << 20) + 4096];
        Random.Shared.NextBytes(data);
        void Put(int offset, string s) => Encoding.ASCII.GetBytes(s).CopyTo(data, offset);

        Put(1000, "Mozilla/5.0 Chrome/%s Safari");          // plantilla sin versión: se ignora
        Put(5000, "Electron/44.11.4\0");
        Put((4 << 20) - 10, "Chrome/152.0.7977.169 ");      // partida entre dos bloques de 4 MB

        var v = BinaryVersionScanner.ScanStream(new MemoryStream(data));
        Assert.Equal("152.0.7977.169", v.Chromium);
        Assert.Equal("44.11.4", v.Electron);

        Assert.Equal(new BinaryVersions(null, null), BinaryVersionScanner.ScanStream(new MemoryStream(new byte[1000])));
    }

    [Fact]
    public void Scanner_cache_is_reused_while_the_file_does_not_change()
    {
        var dir = Directory.CreateTempSubdirectory("pchealth-");
        try
        {
            var exe = Path.Combine(dir.FullName, "app.exe");
            var cache = Path.Combine(dir.FullName, "cache.json");
            File.WriteAllText(exe, "xx Chrome/120.0.6099.71 yy");

            var scanner = new BinaryVersionScanner(cache);
            Assert.Equal("120.0.6099.71", scanner.Scan(exe).Chromium);
            scanner.Save();
            Assert.True(File.Exists(cache));

            // Otro escáner lee la caché; si el archivo cambia, se vuelve a leer.
            Assert.Equal("120.0.6099.71", new BinaryVersionScanner(cache).Scan(exe).Chromium);
            File.WriteAllText(exe, "xx Chrome/130.0.6723.59 yy and more bytes");
            Assert.Equal("130.0.6723.59", new BinaryVersionScanner(cache).Scan(exe).Chromium);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------ detección en carpetas

    private static HashSet<string> Files(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Folders_are_classified_by_their_files()
    {
        Assert.Equal(ChromiumEngine.Cef, EmbeddedBrowserDetector.Classify(Files("libcef.dll", "resources.pak", "v8_context_snapshot.bin"), @"C:\x"));
        Assert.Equal(ChromiumEngine.QtWebEngine, EmbeddedBrowserDetector.Classify(Files("Qt6WebEngineCore.dll"), @"C:\x"));
        Assert.Equal(ChromiumEngine.NwJs, EmbeddedBrowserDetector.Classify(Files("nw.dll"), @"C:\x"));
        Assert.Equal(ChromiumEngine.Electron, EmbeddedBrowserDetector.Classify(Files("Discord.exe", "resources.pak", "v8_context_snapshot.bin"), @"C:\x"));
        Assert.Equal(ChromiumEngine.Browser, EmbeddedBrowserDetector.Classify(Files("msedge.dll", "resources.pak", "v8_context_snapshot.bin"),
            @"C:\Program Files (x86)\Microsoft\Edge\Application\158.0.4370.45"));
        Assert.Equal(ChromiumEngine.WebView2Runtime, EmbeddedBrowserDetector.Classify(Files("msedge.dll", "resources.pak", "snapshot_blob.bin"),
            @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\158.0.4370.45"));
        Assert.Equal(ChromiumEngine.Browser, EmbeddedBrowserDetector.Classify(Files("chrome.dll", "resources.pak", "v8_context_snapshot.bin"), @"C:\x"));
        Assert.Null(EmbeddedBrowserDetector.Classify(Files("resources.pak"), @"C:\x"));          // solo un .pak no basta
        Assert.Null(EmbeddedBrowserDetector.Classify(Files("v8_context_snapshot.bin"), @"C:\x")); // ni solo el snapshot
    }

    [Theory]
    [InlineData(@"C:\Users\u\AppData\Local\Discord\app-1.0.9270", @"C:\Users\u\AppData\Local\Discord")]
    [InlineData(@"C:\Users\u\AppData\Local\Programs\Microsoft VS Code\dcd3ad6e36", @"C:\Users\u\AppData\Local\Programs\Microsoft VS Code")]
    [InlineData(@"C:\Program Files\LGHUB", @"C:\Program Files\LGHUB")]
    [InlineData(@"C:\Program Files\7-Zip", @"C:\Program Files\7-Zip")]
    public void Install_root_skips_version_and_hash_folders(string dir, string expected)
        => Assert.Equal(expected, EmbeddedBrowserDetector.InstallRootOf(dir));

    [Theory]
    [InlineData(@"C:\Program Files\Epic Games\Fortnite\Engine\Binaries\ThirdParty\CEF3\Win64\147.0.14+g76d2442+chromium-147.0.7727.138", "Fortnite")]
    [InlineData(@"D:\programas\steam\bin\cef\cef.win64", "Steam")]
    [InlineData(@"C:\Program Files (x86)\Epic Games\Epic Online Services\managedArtifacts\98bc04bc842e4906993fd6d6644ffb8d\Win64", "Epic Online Services")]
    [InlineData(@"C:\Program Files\Electronic Arts\EA Desktop\13.730.0.6243-1781816439\EA Desktop", "EA Desktop")]
    [InlineData(@"C:\Program Files\Epic Games\Launcher\Engine\Binaries\ThirdParty\CEF3\Win64", "Epic Games Launcher")]
    [InlineData(@"C:\Program Files\Launcher\bin", "Launcher")]
    public void Names_come_from_the_first_meaningful_folder(string dir, string expected)
        => Assert.Equal(expected, EmbeddedBrowserDetector.NameFromPath(dir));

    [Theory]
    [InlineData("\"C:\\Users\\u\\AppData\\Local\\Discord\\Update.exe\" --processStart Discord.exe", @"C:\Users\u\AppData\Local\Discord\Update.exe")]
    [InlineData(@"C:\Program Files\LGHUB\lghub.exe --background", @"C:\Program Files\LGHUB\lghub.exe")]
    [InlineData("\"C:\\Program Files\\App\\app.exe\"", @"C:\Program Files\App\app.exe")]
    public void Autostart_commands_yield_their_executable(string command, string expected)
        => Assert.Equal(expected, AutostartReader.ExecutableFromCommand(command));

    // ------------------------------------------------------------ procesos y agrupación

    private static ChromiumInstall Install(string name, string dir, ChromiumEngine engine = ChromiumEngine.Electron,
        int? major = 150, string? root = null, ulong size = 300 * MB)
        => new(name, dir, root ?? dir, engine, null, null, major, size, null);

    [Fact]
    public void Processes_go_to_the_most_specific_folder_and_webview2_to_its_host()
    {
        var discord = Install("Discord", @"C:\L\Discord\app-1.0", root: @"C:\L\Discord");
        var steam = Install("Steam", @"D:\steam\bin\cef\cef.win64", ChromiumEngine.Cef);
        ProcessSample P(int pid, int parent, string name, string? path, ulong mb) => new(pid, parent, name, path, mb * MB);
        var processes = new[]
        {
            P(1, 0, "Discord.exe", @"C:\L\Discord\app-1.0\Discord.exe", 300),
            P(2, 1, "Discord.exe", @"C:\L\Discord\app-1.0\Discord.exe", 200),
            P(3, 0, "Update.exe", @"C:\L\Discord\Update.exe", 10),
            P(4, 0, "steamwebhelper.exe", @"D:\steam\bin\cef\cef.win64\steamwebhelper.exe", 100),
            P(5, 0, "steam.exe", @"D:\steam\steam.exe", 80),                  // fuera de la carpeta del motor
            P(10, 0, "WhatsApp.exe", @"C:\W\WhatsApp.exe", 50),
            P(11, 10, "msedgewebview2.exe", @"C:\E\msedgewebview2.exe", 100),
            P(12, 11, "msedgewebview2.exe", @"C:\E\msedgewebview2.exe", 60),  // nieto: también de WhatsApp
            P(20, 999, "msedgewebview2.exe", @"C:\E\msedgewebview2.exe", 30), // padre ya cerrado: se ignora
        };

        var byInstall = RuntimeAttribution.AttributeProcesses([discord, steam], processes);
        Assert.Equal([1, 2, 3], byInstall[discord].Select(p => p.Pid).Order());
        Assert.Equal([4], byInstall[steam].Select(p => p.Pid));

        var host = Assert.Single(RuntimeAttribution.WebView2Hosts(processes));
        Assert.Equal(2, host.ProcessCount);
        Assert.Equal(160 * MB, host.PrivateBytes);
    }

    [Fact]
    public void Scan_groups_copies_and_compares_with_the_newest_chromium()
    {
        var installs = new[]
        {
            Install("Edge", @"C:\Edge\158.0.1.2", ChromiumEngine.Browser, 158),
            Install("Epic Online Services", @"C:\EOS\Win32", ChromiumEngine.Cef, 128),
            Install("Epic Online Services", @"C:\EOS\Win64", ChromiumEngine.Cef, 128),
            Install("Discord", @"C:\L\Discord\app-1.0", major: 152, root: @"C:\L\Discord"),
        };
        var processes = new[] { new ProcessSample(1, 0, "Discord.exe", @"C:\L\Discord\app-1.0\Discord.exe", 500 * MB) };
        var autostart = new[] { new AutostartEntry("Discord", "x", @"C:\L\Discord\Update.exe", "Registro", Enabled: true) };

        var scan = ChromiumScanner.Build(installs, processes, autostart, Today);

        Assert.Equal(158, scan.CurrentChromiumMajor);
        var hidden = scan.HiddenCopies.ToList();
        Assert.Equal(["Discord", "Epic Online Services"], hidden.Select(a => a.Name));   // primero lo que usa RAM

        var discord = hidden[0];
        Assert.True(discord.IsRunning);
        Assert.NotNull(discord.Autostart);
        Assert.NotNull(discord.Alternative);
        Assert.Equal(6, discord.VersionsBehind);

        var eos = hidden[1];
        Assert.Equal(2, eos.Installs.Count);
        Assert.Equal(600 * MB, eos.SizeBytes);
        Assert.True(eos.AgeDays(Today) > 365);
    }

    // ------------------------------------------------------------ comprobación

    private static ChromiumApp App(string name, int ageDays, bool running = false, bool autostart = false,
        ChromiumEngine engine = ChromiumEngine.Electron)
        => new(name, engine, [Install(name, $@"C:\{name}", engine)],
            running ? 3 : 0, running ? 400 * MB : 0,
            autostart ? new AutostartEntry(name, "x", null, "Registro", true) : null,
            WebAlternatives.For(name), Today.AddDays(-ageDays), null);

    private static ChromiumScan Scan(params ChromiumApp[] apps) => new(apps, [], 158, DateTime.Now, TimeSpan.Zero, false, []);

    [Fact]
    public void Check_reports_summary_outdated_and_autostart_separately()
    {
        var findings = EmbeddedChromiumCheck.Evaluate(Scan(
            App("Discord", 120, running: true, autostart: true),
            App("SteelSeries GG", 900, running: true),
            App("Old Game", 1500),
            App("Edge", 0, running: true, engine: ChromiumEngine.Browser)), Today);

        var byId = findings.ToDictionary(f => f.CheckId);
        Assert.Equal(Severity.Info, byId["apps.chromium.summary"].Severity);
        Assert.StartsWith("3 aplicaciones", byId["apps.chromium.summary"].Title);      // Edge no cuenta
        Assert.Contains("discord.com", byId["apps.chromium.summary"].HowToFix);

        Assert.Equal(Severity.Warning, byId["apps.chromium.outdated"].Severity);       // en uso
        Assert.StartsWith("SteelSeries GG usa un Chromium de hace", byId["apps.chromium.outdated"].Title);
        Assert.Equal(Severity.Suggestion, byId["apps.chromium.outdated-idle"].Severity); // instalada pero cerrada
        Assert.Contains("Old Game", byId["apps.chromium.outdated-idle"].Subject);
        Assert.Equal(Severity.Suggestion, byId["apps.chromium.autostart"].Severity);
        Assert.Equal("Discord se abre al iniciar Windows", byId["apps.chromium.autostart"].Title);
    }

    [Fact]
    public void Check_is_silent_without_hidden_copies()
    {
        Assert.Empty(EmbeddedChromiumCheck.Evaluate(Scan(App("Edge", 0, engine: ChromiumEngine.Browser)), Today));
        Assert.Empty(EmbeddedChromiumCheck.Evaluate(ChromiumScan.Empty, Today));
    }

    [Fact]
    public void Web_alternatives_come_from_the_embedded_list()
    {
        Assert.Equal("https://discord.com/app", WebAlternatives.For("Discord")?.Url);
        Assert.Equal("https://open.spotify.com", WebAlternatives.For("Spotify")?.Url);
        Assert.Null(WebAlternatives.For("Signal"));          // marcada sin versión web
        Assert.Null(WebAlternatives.For("App desconocida"));
    }

    [Fact]
    public async Task Context_runs_the_chromium_scan_once_and_shares_it()
    {
        var calls = 0;
        var ctx = new DiagnosticContext(
            new PCHealth.Core.Models.SystemInventory("PC", "Windows", null, null, [], [], [], DateTime.Now),
            new Dictionary<int, PCHealth.Core.Models.SmartReport>(), PCHealth.Core.Models.StorageEnvironment.Empty, true, [])
        {
            ChromiumScanner = () => { Interlocked.Increment(ref calls); return Scan(App("Discord", 10)); },
        };

        var findings = await new EmbeddedChromiumCheck().RunAsync(ctx, CancellationToken.None);
        var again = await ctx.GetChromiumScanAsync();

        Assert.Equal(1, calls);
        Assert.Single(again.Apps);
        Assert.Equal(Severity.Info, Assert.Single(findings).Severity);
    }
}
