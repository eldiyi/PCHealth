using PCHealth.Core.Actions;
using PCHealth.Core.Apps;
using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.Models;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Tests;

public class SystemHealthTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);

    private static string Event(string provider, int id, string time, string data, int level = 4) => $"""
        <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
          <System>
            <Provider Name="{provider}" />
            <EventID>{id}</EventID>
            <Level>{level}</Level>
            <TimeCreated SystemTime="{time}" />
          </System>
          {data}
        </Event>
        """;

    private static readonly string BugcheckWer = Event(CrashAnalysis.WerProvider, 1001, "2026-09-21T18:03:10.000Z", """
        <EventData>
          <Data Name="param1">0x00000116 (0xffffb70b4c2d8010, 0xfffff8056e1a2b10, 0xffffffffc000009a, 0x0000000000000004)</Data>
          <Data Name="param2">C:\WINDOWS\Minidump\092126-22625-01.dmp</Data>
          <Data Name="param3">1f2e3d4c-0000-0000-0000-000000000000</Data>
        </EventData>
        """);

    private static string KernelPower(string time, long bugcheck, long powerButton = 0, int sleep = 0) =>
        Event(CrashAnalysis.KernelPowerProvider, 41, time, $"""
        <EventData>
          <Data Name="BugcheckCode">{bugcheck}</Data>
          <Data Name="BugcheckParameter1">0x0</Data>
          <Data Name="SleepInProgress">{sleep}</Data>
          <Data Name="PowerButtonTimestamp">{powerButton}</Data>
        </EventData>
        """, level: 1);

    // ------------------------------------------------------------ eventos

    [Fact]
    public void Parse_ReadsSystemFieldsAndNamedData()
    {
        var e = EventLogSource.Parse(BugcheckWer);
        Assert.Equal(1001, e.Id);
        Assert.Equal(CrashAnalysis.WerProvider, e.Provider);
        Assert.Equal(new DateTime(2026, 9, 21, 18, 3, 10, DateTimeKind.Utc).ToLocalTime(), e.Time);
        Assert.Equal(@"C:\WINDOWS\Minidump\092126-22625-01.dmp", e.Get("param2"));
        Assert.Null(e.Get("nope"));
    }

    [Fact]
    public void Parse_UnnamedDataAndUserData()
    {
        var unnamed = EventLogSource.Parse(Event("X", 1, "2026-01-01T00:00:00Z", "<EventData><Data>a</Data><Data>0x10</Data></EventData>"));
        Assert.Equal("a", unnamed.Get("Data0"));
        Assert.Equal(16, unnamed.GetLong("Data1"));

        var user = EventLogSource.Parse(Event("X", 1, "2026-01-01T00:00:00Z",
            "<UserData><Info xmlns=\"urn:x\"><Count>42</Count></Info></UserData>"));
        Assert.Equal(42, user.GetLong("Count"));
    }

    [Theory]
    [InlineData("0x00000116 (0xffff, 0x0)", 0x116u)]
    [InlineData("0x0000009f", 0x9Fu)]
    [InlineData("124", 0x124u)]
    [InlineData("0x00000000", null)]
    [InlineData("", null)]
    public void ParseBugcheck(string text, uint? expected) => Assert.Equal(expected, CrashAnalysis.ParseBugcheck(text));

    [Fact]
    public void Crashes_DedupeKernelPowerAgainstWer_AndSeparateShutdowns()
    {
        var events = new[]
        {
            BugcheckWer,
            KernelPower("2026-09-21T17:58:00.000Z", 278),        // el mismo 0x116: no se cuenta dos veces
            KernelPower("2026-10-02T10:00:00.000Z", 0x9F),       // pantallazo solo registrado como 41
            KernelPower("2026-11-01T10:00:00.000Z", 0),          // corte de luz
            KernelPower("2026-11-05T10:00:00.000Z", 0, 133000),  // botón de encendido mantenido
        }.Select(EventLogSource.Parse);

        var h = CrashAnalysis.Analyze(events);

        Assert.Equal(2, h.BlueScreens.Count);
        Assert.Equal(0x9Fu, h.BlueScreens[0].Code);            // más reciente primero
        Assert.Equal(0x116u, h.BlueScreens[1].Code);
        Assert.NotNull(h.BlueScreens[1].DumpPath);
        Assert.True(h.BlueScreens[1].Stop.IsGraphics);
        Assert.Equal(2, h.Shutdowns.Count);
        Assert.True(h.Shutdowns[0].PowerButtonPressed);
        Assert.False(h.Shutdowns[1].PowerButtonPressed);
        Assert.All(h.Shutdowns, s => Assert.False(s.DuringSleep));
    }

    [Fact]
    public void Crashes_ShutdownsDuringSleepAreSeparateAndMilder()
    {
        var events = new[]
        {
            KernelPower("2026-11-01T10:00:00.000Z", 0),
            KernelPower("2026-11-02T10:00:00.000Z", 0, sleep: 6),
            KernelPower("2026-11-03T10:00:00.000Z", 0, sleep: 6),
            KernelPower("2026-11-04T10:00:00.000Z", 0, sleep: 4),
        }.Select(EventLogSource.Parse);
        var h = CrashAnalysis.Analyze(events);
        Assert.Equal(3, h.Shutdowns.Count(s => s.DuringSleep));

        var findings = CrashCheck.Evaluate(h, []).ToList();
        var awake = findings.Single(f => f.CheckId == "system.crashes.shutdown");
        Assert.Equal(Severity.Info, awake.Severity);           // solo 1 con el equipo en uso
        Assert.StartsWith("1 apagado brusco", awake.Title);
        var sleep = findings.Single(f => f.CheckId == "system.crashes.sleep");
        Assert.Equal(Severity.Info, sleep.Severity);            // 3, por debajo de 5
        Assert.StartsWith("3 veces", sleep.Title);

        // Muchas veces seguidas ya merece una sugerencia, nunca un aviso.
        var many = new CrashHistory([], Enumerable.Range(0, 10).Select(i => new UnexpectedShutdown(new DateTime(2026, 11, 1).AddDays(i), false, true)).ToList());
        var only = CrashCheck.Evaluate(many, []).Single();
        Assert.Equal(Severity.Suggestion, only.Severity);
    }

    [Fact]
    public void StopCodes_UnknownCodeStillHasAdvice()
    {
        var s = StopCodes.Lookup(0xDEAD);
        Assert.Equal("0xDEAD", s.Hex);
        Assert.False(string.IsNullOrWhiteSpace(s.Advice));
        Assert.Equal("VIDEO_TDR_FAILURE", StopCodes.Lookup(0x116).Name);
    }

    [Fact]
    public void Whea_GroupsByComponentAndSeparatesFatal()
    {
        var events = new[]
        {
            Event(WheaAnalysis.Provider, 17, "2026-11-01T00:00:00Z", "<EventData><Data Name=\"ErrorSource\">4</Data></EventData>", level: 3),
            Event(WheaAnalysis.Provider, 17, "2026-11-02T00:00:00Z", "<EventData/>", level: 3),
            Event(WheaAnalysis.Provider, 18, "2026-11-03T00:00:00Z", "<EventData/>", level: 2),
            Event(WheaAnalysis.Provider, 47, "2026-11-04T00:00:00Z", "<EventData/>", level: 3),
            Event("Otro", 17, "2026-11-04T00:00:00Z", "<EventData/>", level: 3),
        }.Select(EventLogSource.Parse);

        var s = WheaAnalysis.Analyze(events);

        Assert.Equal(["Procesador", "PCI Express", "Memoria"], s.Select(x => x.Component));
        Assert.Equal(1, s[0].Fatal);
        Assert.Equal(2, s[1].Corrected);

        var findings = WheaCheck.Evaluate(s).ToList();
        Assert.Equal(Severity.Critical, findings.Single(f => f.Title.Contains("Procesador")).Severity);
        Assert.Equal(Severity.Suggestion, findings.Single(f => f.Title.Contains("PCI")).Severity);
    }

    [Fact]
    public void Boot_ParsesBootsAndAggregatesCulprits()
    {
        var events = new[]
        {
            Event("Microsoft-Windows-Diagnostics-Performance", 100, "2026-11-20T08:00:00Z",
                "<EventData><Data Name=\"BootTime\">72000</Data><Data Name=\"MainPathBootTime\">45000</Data><Data Name=\"BootPostBootTime\">27000</Data></EventData>"),
            Event("Microsoft-Windows-Diagnostics-Performance", 100, "2026-11-10T08:00:00Z",
                "<EventData><Data Name=\"BootTime\">40000</Data><Data Name=\"MainPathBootTime\">25000</Data><Data Name=\"BootPostBootTime\">15000</Data></EventData>"),
            Event("Microsoft-Windows-Diagnostics-Performance", 101, "2026-11-20T08:00:00Z",
                "<EventData><Data Name=\"Name\">upd.exe</Data><Data Name=\"FriendlyName\">Updater</Data><Data Name=\"DegradationTime\">3000</Data></EventData>"),
            Event("Microsoft-Windows-Diagnostics-Performance", 101, "2026-11-10T08:00:00Z",
                "<EventData><Data Name=\"Name\">upd.exe</Data><Data Name=\"FriendlyName\">Updater</Data><Data Name=\"DegradationTime\">2500</Data></EventData>"),
            Event("Microsoft-Windows-Diagnostics-Performance", 103, "2026-11-10T08:00:00Z",
                "<EventData><Data Name=\"Name\">SlowSvc</Data><Data Name=\"FriendlyName\"></Data><Data Name=\"DegradationTime\">500</Data></EventData>"),
        }.Select(EventLogSource.Parse);

        var boot = BootAnalysis.Analyze(events);

        Assert.Equal(45000, boot.Latest!.MainPathMs);
        var updater = boot.Culprits[0];
        Assert.Equal(("Aplicación", "Updater", 2, 5500L), (updater.Kind, updater.Name, updater.Count, updater.DegradationMs));
        Assert.Equal("SlowSvc", boot.Culprits[1].Name);

        var findings = BootPerformanceCheck.Evaluate(boot).ToList();
        Assert.Equal(Severity.Suggestion, findings.Single(f => f.CheckId == "boot.slow").Severity); // 45 s: entre 30 y 60
        var culprits = findings.Single(f => f.CheckId == "boot.culprits");
        Assert.Contains("Updater", culprits.Title);
        Assert.DoesNotContain("SlowSvc", culprits.Subject);
    }

    // ------------------------------------------------------------ fiabilidad

    [Fact]
    public void Reliability_GroupsCaseInsensitiveAndSkipsSystemHosts()
    {
        var t = new DateTime(2026, 11, 1);
        var apps = ReliabilityAnalysis.Analyze([
            ("Game.exe", 1000, t), ("game.exe", 1000, t.AddDays(1)), ("Game.exe", 1002, t.AddDays(2)),
            ("dllhost.exe", 1002, t), ("dllhost.exe", 1002, t), ("dllhost.exe", 1002, t),
            ("Other.exe", 1000, t), ("", 1000, t),
        ]);

        var game = apps.First(a => a.App.Equals("Game.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal((2, 1, t.AddDays(2)), (game.Crashes, game.Hangs, game.Last));
        Assert.DoesNotContain(apps, a => a.App == "");

        var f = Assert.Single(ReliabilityCheck.Evaluate(apps));
        Assert.Contains("Game.exe", f.Title);
        Assert.DoesNotContain("dllhost", f.Subject);
    }

    // ------------------------------------------------------------ batería

    [Theory]
    [InlineData(50000, 50000, 0)]
    [InlineData(50000, 40000, 20)]
    [InlineData(50000, 27500, 45)]
    [InlineData(50000, 60000, 0)]   // algunas baterías nuevas marcan más que la de diseño
    [InlineData(0, 40000, 0)]
    public void Battery_Wear(long design, long full, double expected)
        => Assert.Equal(expected, new BatteryHealth("B", design, full, null).WearPercent, 3);

    [Fact]
    public void Battery_Severity()
    {
        Assert.Empty(BatteryCheck.Evaluate([new BatteryHealth("B", 50000, 45000, 100)]));
        Assert.Equal(Severity.Suggestion, BatteryCheck.Evaluate([new BatteryHealth("B", 50000, 37000, 300)]).Single().Severity);
        Assert.Equal(Severity.Warning, BatteryCheck.Evaluate([new BatteryHealth("B", 50000, 25000, null)]).Single().Severity);
    }

    // ------------------------------------------------------------ runtimes

    [Theory]
    [InlineData("Python 3.8.10 (64-bit)", "3.8.10", "Python", "2024-10-07")]
    [InlineData("Python 3.12.4 (64-bit)", "3.12.4", "Python", "2028-10-31")]
    [InlineData("Node.js", "18.20.1", "Node.js", "2025-04-30")]
    [InlineData("Node.js", "24.1.0", "Node.js", "2028-04-30")]
    [InlineData("Microsoft Visual C++ 2010  x64 Redistributable - 10.0.40219", "10.0.40219", "Visual C++", null)]
    [InlineData("Eclipse Temurin JDK with Hotspot 17.0.9+9 (x64)", "17.0.9.9", "Java", null)]
    public void Runtimes_Classify(string name, string version, string family, string? eos)
    {
        var r = RuntimeInventory.Classify(name, version, 1000)!;
        Assert.Equal(family, r.Family);
        Assert.Equal(eos is null ? null : DateOnly.Parse(eos), r.EndOfSupport);
    }

    [Fact]
    public void Runtimes_IgnoresOtherApps()
    {
        Assert.Null(RuntimeInventory.Classify("Pythonista Notes", "1.0", null));
        Assert.Null(RuntimeInventory.Classify("Google Chrome", "130.0", null));
    }

    [Fact]
    public void RuntimesCheck_UnsupportedAndDuplicated()
    {
        var runtimes = new[]
        {
            new RuntimeInstall("Python", "Python 3.8.10", "3.8", 100 * 1024 * 1024, new DateOnly(2024, 10, 7)),
            new RuntimeInstall("Python", "Python 3.12.4", "3.12", 100 * 1024 * 1024, new DateOnly(2028, 10, 31)),
            new RuntimeInstall(".NET", ".NET Runtime 6.0.36", "6.0.36", 70 * 1024 * 1024, new DateOnly(2024, 11, 12)),
            new RuntimeInstall(".NET", ".NET Runtime 8.0.11", "8.0.11", 70 * 1024 * 1024, new DateOnly(2026, 11, 10)),
            new RuntimeInstall(".NET", ".NET Desktop Runtime 8.0.11", "8.0.11", 30 * 1024 * 1024, new DateOnly(2026, 11, 10)),
            new RuntimeInstall("Visual C++", "VC++ 2008", "9.0", null, null),
        };

        var f = RuntimesCheck.Evaluate(runtimes, Today).ToList();

        // Python lo instala uno mismo: sugerencia.
        var unsupported = f.Single(x => x.CheckId == "apps.runtimes.unsupported");
        Assert.Equal(Severity.Suggestion, unsupported.Severity);
        Assert.StartsWith("Python 3.8.10", unsupported.Title);
        Assert.DoesNotContain(".NET", unsupported.Subject);
        Assert.Equal(100UL * 1024 * 1024, unsupported.Impact!.DiskBytes);

        // .NET lo instalan los programas: solo información, una línea por versión (base y escritorio juntos).
        var shared = f.Single(x => x.CheckId == "apps.runtimes.unsupported-shared");
        Assert.Equal(Severity.Info, shared.Severity);
        Assert.Equal("2 versiones de .NET ya no reciben parches de seguridad", shared.Title);
        Assert.Contains(".NET 6.0.36", shared.Subject);
        Assert.Contains(".NET 8.0.11", shared.Subject); // fin de soporte el 10 nov 2026
        Assert.Equal(170UL * 1024 * 1024, shared.Impact!.DiskBytes);
        Assert.Contains("Python", f.Single(x => x.CheckId == "apps.runtimes.duplicated").Title); // .NET duplicado es normal
    }

    // ------------------------------------------------------------ tareas y arranque

    private const string TaskXml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Author>Contoso Ltd</Author></RegistrationInfo>
          <Triggers>
            <LogonTrigger><Enabled>true</Enabled></LogonTrigger>
            <TimeTrigger>
              <Repetition><Interval>PT1H</Interval></Repetition>
              <StartBoundary>2026-01-01T00:00:00</StartBoundary>
            </TimeTrigger>
            <BootTrigger><Enabled>false</Enabled></BootTrigger>
            <DailyTrigger><Repetition><Interval>PT30M</Interval></Repetition></DailyTrigger>
          </Triggers>
          <Actions Context="Author">
            <Exec><Command>"C:\Program Files\Contoso\update.exe"</Command><Arguments>/check</Arguments></Exec>
          </Actions>
        </Task>
        """;

    [Fact]
    public void Task_Parse()
    {
        var t = ScheduledTaskReader.Parse(@"\ContosoUpdate S-1-5-21-111-222-333-1001", TaskXml.Replace("UTF-16", "UTF-8"));
        Assert.Equal("ContosoUpdate", t.Name);
        Assert.Equal("ContosoUpdate (Contoso Ltd)", t.DisplayName);
        Assert.Equal("\"C:\\Program Files\\Contoso\\update.exe\"", t.Command);
        Assert.True(t.AtLogon);
        Assert.False(t.AtBoot);                       // el disparador de arranque está desactivado
        Assert.Equal(TimeSpan.FromMinutes(30), t.RepeatEvery);
    }

    [Theory]
    [InlineData(@"\OneDrive Standalone Update Task-S-1-5-21-1-2-3-1001", "OneDrive Standalone Update Task")]
    [InlineData(@"\Vendor\Updater{8A1B2C3D-0000-1111-2222-333344445555}", "Updater")]
    [InlineData(@"\GoogleUpdateTaskMachineUA", "GoogleUpdateTaskMachineUA")]
    [InlineData(@"\OmenOverlay-sid-S-1-5-21-309768434-3986024526-2882471687-1001", "OmenOverlay")]
    public void Task_CleanName(string path, string expected) => Assert.Equal(expected, ScheduledTaskReader.CleanName(path));

    [Theory]
    [InlineData("electron.app.The iTero Coach", "The iTero Coach")]
    [InlineData("com.overwolf.curseforge", "curseforge")]
    [InlineData("Discord", "Discord")]
    [InlineData("Microsoft.Lists", "Microsoft.Lists")]
    public void Startup_FriendlyName(string raw, string expected) => Assert.Equal(expected, StartupCheck.FriendlyName(raw));

    [Fact]
    public void StartupCheck_CountsEnabledAndLogonTasks()
    {
        AutostartEntry Auto(string n, bool on = true) => new(n, n + ".exe", null, "Run", on);
        var tasks = new[]
        {
            new ScheduledTaskInfo(@"\A", "A", "Acme", "a.exe", true, false, null),
            new ScheduledTaskInfo(@"\B", "B", null, "b.exe", false, false, TimeSpan.FromMinutes(15)),
        };

        var few = StartupCheck.Evaluate(new StartupData([Auto("Discord"), Auto("Off", on: false)], tasks)).ToList();
        var programs = few.Single(f => f.CheckId == "boot.startup.programs");
        Assert.Equal(Severity.Info, programs.Severity);
        Assert.Equal("Discord, A (Acme)", programs.Subject);
        Assert.Contains("B (cada 15 min)", few.Single(f => f.CheckId == "boot.startup.frequent-tasks").Subject);

        var many = StartupCheck.Evaluate(new StartupData(Enumerable.Range(0, 13).Select(i => Auto($"App{i}")).ToList(), [])).ToList();
        Assert.Equal(Severity.Suggestion, many.Single().Severity);
    }

    [Fact]
    public void StartupCheck_MergesDuplicatesAndSkipsWindowsComponents()
    {
        AutostartEntry Auto(string n, string exe) => new(n, $"\"{exe}\" /background", exe, "Run", true);
        ScheduledTaskInfo Task(string n, string exe) => new(@"\" + n, n, "HP Inc.", exe, true, false, null);
        var data = new StartupData(
        [
            Auto("OneDrive", @"C:\Program Files\Microsoft OneDrive\OneDrive.exe"),
            Auto("SecurityHealth", @"C:\Windows\system32\SecurityHealthSystray.exe"),
            Auto("RtkAudUService", @"C:\Windows\System32\DriverStore\FileRepository\realtek\RtkAudUService64.exe"),
        ],
        [
            Task("OneDrive Startup Task", @"C:\Program Files\Microsoft OneDrive\26.213.1101.0009\OneDriveLauncher.exe"),
            Task("OmenOverlay", @"C:\Program Files\HP\Overlay\OverlayHelper.exe"),
            Task("OmenOverlayCustomEvent", @"C:\Program Files\HP\Overlay\OverlayHelper.exe"),
            Task("SystemOptimizer", @"C:\Program Files\HP\SystemOptimizer\SystemOptimizer.exe"),
            Task("SystemOptimizerTemp", @"%TEMP%\HP\SystemOptimizerTemp\SystemOptimizer.exe"),
        ]);

        var f = StartupCheck.Evaluate(data).Single();
        Assert.Equal("OneDrive, OmenOverlay (HP Inc.), SystemOptimizer (HP Inc.)", f.Subject);
        Assert.StartsWith("3 programas", f.Title);
        Assert.Contains("SecurityHealth, RtkAudUService", f.WhyItMatters);
    }

    // ------------------------------------------------------------ opciones y controladores

    [Fact]
    public void Settings_PowerSaverOnlyOnDesktops()
    {
        var saver = new WindowsSettings(true, false, PowerPlanKind.PowerSaver, "Ahorro de energía", null, null);
        Assert.Single(WindowsSettingsCheck.Evaluate(new SettingsData(saver, HasBattery: false)), f => f.Severity == Severity.Suggestion);
        Assert.Empty(WindowsSettingsCheck.Evaluate(new SettingsData(saver, HasBattery: true)));

        var hvci = new WindowsSettings(true, true, PowerPlanKind.Balanced, null, false, false);
        var f = WindowsSettingsCheck.Evaluate(new SettingsData(hvci, false)).ToList();
        Assert.All(f, x => Assert.Equal(Severity.Info, x.Severity)); // nunca se recomienda desactivar VBS
        Assert.Equal(["system.settings.hvci", "system.settings.game-mode", "system.settings.hags"], f.Select(x => x.CheckId));

        Assert.Equal(PowerPlanKind.Balanced, WindowsSettingsReader.KindOf(Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e")));
    }

    [Fact]
    public void GpuDriver_OldAndMissing()
    {
        var gpus = new[]
        {
            new GpuInfo("NVIDIA GeForce GTX 1060", "31.0.15.1694", null, new DateTime(2024, 6, 1)),
            new GpuInfo("AMD Radeon RX 9060 XT", "32.0.32029.2010", null, new DateTime(2026, 11, 18)),
            new GpuInfo("Microsoft Basic Display Adapter", "10.0.26100.1", null, new DateTime(2006, 6, 21)),
        };

        var f = GpuDriverCheck.Evaluate(gpus, Today).ToList();

        Assert.Equal(2, f.Count);
        Assert.Equal("El controlador de la gráfica es de hace 2,5 años", f[0].Title);
        Assert.Equal(Severity.Warning, f[1].Severity);
    }

    [Fact]
    public void CrashCheck_MentionsGpuDriverForGraphicsCodes()
    {
        var history = new CrashHistory(
            [new BlueScreen(new DateTime(2026, 9, 21), 0x116, @"C:\WINDOWS\Minidump\a.dmp")],
            [new UnexpectedShutdown(new DateTime(2026, 11, 1), false)]);
        // Controlador anterior al pantallazo: todavía no se ha actualizado.
        var gpus = new[] { new GpuInfo("AMD Radeon RX 9060 XT", "32.0.32029.2010", null, new DateTime(2026, 8, 18)) };

        var f = CrashCheck.Evaluate(history, gpus).ToList();

        Assert.Equal(Severity.Warning, f[0].Severity);
        Assert.Contains("32.0.32029.2010", f[0].HowToFix);
        Assert.Contains(@"a.dmp", f[0].HowToFix);
        Assert.Equal(Severity.Info, f[1].Severity);

        var three = new CrashHistory(Enumerable.Range(0, 3).Select(i => new BlueScreen(new DateTime(2026, 10, 1 + i), 0x9F, null)).ToList(), []);
        Assert.Equal(Severity.Critical, CrashCheck.Evaluate(three, []).Single().Severity);
    }

    [Fact]
    public void GpuDriverCheck_SaysWhichGpuOnHybridLaptops()
    {
        var gpus = new[]
        {
            new GpuInfo("NVIDIA GeForce RTX 4050 Laptop GPU", "32.0.16.1714", null, new DateTime(2026, 9, 17)),
            new GpuInfo("AMD Radeon(TM) Graphics", "32.0.11020.6003", null, new DateTime(2024, 8, 2)),
        };
        var f = GpuDriverCheck.Evaluate(gpus, Today).Single();
        Assert.StartsWith("El controlador de la gráfica integrada es de hace", f.Title);
        Assert.Equal("AMD Radeon(TM) Graphics (integrada)", f.Subject);
        Assert.Contains("fabricante del equipo", f.HowToFix);
    }

    [Fact]
    public void CrashCheck_HybridLaptop_NamesBothDriversAndTheOutdatedOne()
    {
        var history = new CrashHistory(
        [
            new BlueScreen(new DateTime(2026, 11, 25), 0x10E, null),
            new BlueScreen(new DateTime(2026, 9, 30), 0x10E, null),
        ], []);
        var gpus = new[]
        {
            new GpuInfo("AMD Radeon(TM) Graphics", "32.0.11020.6003", null, new DateTime(2024, 8, 2)),
            new GpuInfo("NVIDIA GeForce RTX 4050 Laptop GPU", "32.0.16.1714", null, new DateTime(2026, 9, 17)),
        };

        var f = CrashCheck.Evaluate(history, gpus).Single();

        Assert.Equal(Severity.Warning, f.Severity);
        // La dedicada va primero, y las dos llevan su controlador y fecha.
        Assert.Contains("NVIDIA GeForce RTX 4050 Laptop GPU (dedicada), controlador 32.0.16.1714", f.HowToFix);
        Assert.Contains("AMD Radeon(TM) Graphics (integrada), controlador 32.0.11020.6003", f.HowToFix);
        Assert.Contains("Actualiza las dos", f.HowToFix); // las dos son anteriores al último pantallazo
        Assert.Contains(f.Remedies!, r => r.Label == "Descargar el controlador de NVIDIA");
        Assert.Contains(f.Remedies!, r => r.Label == "Descargar el controlador de AMD");

        // Con la NVIDIA ya actualizada, solo se pide la AMD.
        gpus[1] = gpus[1] with { DriverDate = new DateTime(2026, 12, 1) };
        f = CrashCheck.Evaluate(history, gpus).Single();
        Assert.Equal(Severity.Warning, f.Severity);
        Assert.Contains("Actualiza la que tiene el controlador anterior al pantallazo: AMD Radeon(TM) Graphics", f.HowToFix);
        Assert.Single(f.Remedies!, r => r.Label.StartsWith("Descargar"));

        // Con las dos actualizadas, solo información.
        gpus[0] = gpus[0] with { DriverDate = new DateTime(2026, 12, 2) };
        f = CrashCheck.Evaluate(history, gpus).Single();
        Assert.Equal(Severity.Info, f.Severity);
        Assert.StartsWith("Los controladores de tus gráficas son posteriores", f.HowToFix);
    }

    [Fact]
    public void CrashCheck_GraphicsCrashBeforeCurrentDriver_IsOnlyInformation()
    {
        var history = new CrashHistory([new BlueScreen(new DateTime(2026, 9, 21, 18, 30, 0), 0x116, null)], []);
        var gpus = new[] { new GpuInfo("AMD Radeon RX 9060 XT", "32.0.32029.2010", null, new DateTime(2026, 11, 18)) };

        var f = CrashCheck.Evaluate(history, gpus).Single();

        Assert.Equal(Severity.Info, f.Severity);
        Assert.EndsWith("(controlador ya actualizado)", f.Title);
        Assert.Contains("20 dic 2026", f.HowToFix); // 90 días después del pantallazo
        Assert.DoesNotContain(f.Remedies!, r => r.Label == "Descargar el controlador");
        Assert.Contains(f.Remedies!, r => r.Kind == RemedyKind.Dismiss && r.Target == "system.crashes.bluescreen@2026-09-21T18:30");

        // Si además hay un pantallazo que no es de la gráfica, el controlador no lo explica todo.
        var mixed = new CrashHistory([history.BlueScreens[0], new BlueScreen(new DateTime(2026, 9, 1), 0x9F, null)], []);
        Assert.Equal(Severity.Warning, CrashCheck.Evaluate(mixed, gpus).Single().Severity);
    }

    [Fact]
    public void DismissedFindings_AreRemovedAndTheScoreRecomputed()
    {
        var crash = new Finding("system.crashes.bluescreen", Severity.Warning, "Pantallazo", "x",
            Remedies: [Remedy.Dismiss("system.crashes.bluescreen", new DateTime(2026, 9, 21))]);
        var other = new Finding("system.settings.hags", Severity.Suggestion, "HAGS", "y");
        CheckOutcome Outcome(string id, params Finding[] f) => new(id, id, DiagnosticCategory.Sistema, CheckStatus.HasFindings, f, null, TimeSpan.Zero);
        var outcomes = new[] { Outcome("system.crashes", crash), Outcome("system.settings", other) };
        var report = new DiagnosticReport(outcomes, HealthScore.Compute(outcomes), TimeSpan.Zero, DateTime.Now);

        Assert.Same(report, report.WithoutDismissed(["otra@2026-01-01T00:00"], out var none));
        Assert.Equal(0, none);

        var filtered = report.WithoutDismissed([crash.Remedies![0].Target!], out var hidden);
        Assert.Equal(1, hidden);
        Assert.Equal(CheckStatus.Passed, filtered.Outcomes[0].Status);
        Assert.Equal(100 - HealthScore.SuggestionPenalty, filtered.Score.Value);
        Assert.Equal(report.Score.Value + HealthScore.WarningPenalty, filtered.Score.Value);

        // Un pantallazo nuevo cambia la clave: el aviso vuelve a salir.
        Assert.NotEqual(crash.Remedies[0].Target, Remedy.Dismiss("system.crashes.bluescreen", new DateTime(2026, 12, 1)).Target);
    }

    [Fact]
    public void DismissedFindings_RoundTripInSettings()
    {
        var file = Path.Combine(Path.GetTempPath(), $"pchealth-ajustes-{Guid.NewGuid():N}.json");
        try
        {
            new AppSettings { DismissedFindings = ["a@2026-09-21T18:30"] }.Save(file);
            Assert.Equal(["a@2026-09-21T18:30"], AppSettings.Load(file).DismissedFindings);
            File.WriteAllText(file, "{}");
            Assert.Empty(AppSettings.Load(file).DismissedFindings); // ajustes antiguos sin la lista
        }
        finally
        {
            File.Delete(file);
        }
    }
}
