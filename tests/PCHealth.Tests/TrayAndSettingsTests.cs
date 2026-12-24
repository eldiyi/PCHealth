using PCHealth.Core.Actions;
using PCHealth.Core.Service;
using PCHealth.Core.Startup;

namespace PCHealth.Tests;

public class TrayAndSettingsTests
{
    private sealed class FakeStore : IStartupStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public string? Get(string name) => Values.GetValueOrDefault(name);
        public void Set(string name, string value) => Values[name] = value;
        public void Delete(string name) => Values.Remove(name);
    }

    private const string Exe = @"C:\Programas\PCHealth\PCHealth.App.exe";

    [Fact]
    public void Startup_SetAndClear()
    {
        var store = new FakeStore();
        Assert.False(WindowsStartup.IsEnabled(store));

        WindowsStartup.Set(store, Exe, true);
        Assert.True(WindowsStartup.IsEnabled(store));
        Assert.Equal($"\"{Exe}\" --bandeja", store.Values[WindowsStartup.ValueName]);

        WindowsStartup.Set(store, Exe, false);
        Assert.False(WindowsStartup.IsEnabled(store));
    }

    [Theory]
    [InlineData("\"C:\\Mis cosas\\PCHealth.exe\" --bandeja", "C:\\Mis cosas\\PCHealth.exe")]
    [InlineData("C:\\PCHealth\\PCHealth.exe --bandeja", "C:\\PCHealth\\PCHealth.exe")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Startup_ReadsTheProgramOfTheCommand(string? command, string? expected)
        => Assert.Equal(expected, WindowsStartup.ExePath(command));

    [Fact]
    public void Startup_RepairPointsToThisCopyWhenTheOldOneIsGone()
    {
        var store = new FakeStore();
        WindowsStartup.Set(store, @"C:\Descargas\PCHealth-0.16.0-portable.exe", true);

        Assert.False(WindowsStartup.Repair(store, Exe, _ => true)); // la otra copia sigue ahí: no se toca
        Assert.True(WindowsStartup.Repair(store, Exe, _ => false));
        Assert.Equal(Exe, WindowsStartup.ExePath(store.Get(WindowsStartup.ValueName)));
        Assert.False(WindowsStartup.Repair(store, Exe, _ => false)); // ya apunta a esta
    }

    [Fact]
    public void Startup_RepairDoesNothingWhenDisabled()
    {
        var store = new FakeStore();
        Assert.False(WindowsStartup.Repair(store, Exe, _ => false));
        Assert.False(WindowsStartup.IsEnabled(store));
    }

    [Fact]
    public void BackgroundChecks_OnlyWhenHiddenAndDue()
    {
        var now = new DateTime(2026, 12, 24, 20, 0, 0);
        Assert.True(BackgroundChecks.ShouldCheck(null, now, windowVisible: false, busy: false));
        Assert.True(BackgroundChecks.ShouldCheck(now.AddHours(-13), now, false, false));
        Assert.False(BackgroundChecks.ShouldCheck(now.AddHours(-2), now, false, false));
        Assert.False(BackgroundChecks.ShouldCheck(now.AddHours(-13), now, windowVisible: true, busy: false));
        Assert.False(BackgroundChecks.ShouldCheck(now.AddHours(-13), now, false, busy: true));
        Assert.True(BackgroundChecks.ShouldCheck(now.AddHours(1), now, false, false)); // el reloj ha ido hacia atrás
    }

    [Theory]
    [InlineData(ServiceState.Running, false, ServiceOffer.Running)]
    [InlineData(ServiceState.Starting, true, ServiceOffer.Running)]
    [InlineData(ServiceState.Stopped, false, ServiceOffer.Start)]
    [InlineData(ServiceState.NotInstalled, true, ServiceOffer.Install)]
    [InlineData(ServiceState.NotInstalled, false, ServiceOffer.NeedsInstaller)]
    [InlineData(ServiceState.Unknown, true, ServiceOffer.Unknown)]
    public void Service_OfferDependsOnStateAndCopy(ServiceState state, bool available, ServiceOffer expected)
    {
        Assert.Equal(expected, ServiceSetup.Offer(state, available));
        Assert.False(string.IsNullOrWhiteSpace(ServiceSetup.Describe(expected)));
    }

    [Fact]
    public void Service_FindsTheServiceNextToTheAppOrInTheRepository()
    {
        var root = Path.Combine(Path.GetTempPath(), "pchealth-servicio-" + Guid.NewGuid().ToString("N"));
        try
        {
            var app = Path.Combine(root, "src", "PCHealth.App", "bin", "Debug") + Path.DirectorySeparatorChar;
            var service = Path.Combine(root, "src", "PCHealth.Service", "bin", "Debug") + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(app);
            Assert.Null(ServiceSetup.FindServiceFolder(app));

            Directory.CreateDirectory(service);
            File.WriteAllText(Path.Combine(service, ServiceInstallation.ExeName), "");
            Assert.Equal(service, ServiceSetup.FindServiceFolder(app));

            File.WriteAllText(Path.Combine(app, ServiceInstallation.ExeName), "");
            Assert.Equal(app, ServiceSetup.FindServiceFolder(app)); // junto al programa (el instalador) gana
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Settings_NewOptionsHaveSafeDefaultsAndRoundTrip()
    {
        var file = Path.Combine(Path.GetTempPath(), "pchealth-ajustes-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, "{\"actionsEnabled\": true}"); // ajustes de una versión anterior
            var old = AppSettings.Load(file);
            Assert.False(old.KeepInTray);
            Assert.True(old.TrayNotifications);
            Assert.True(old.CheckForUpdates);
            Assert.Null(old.Theme);

            (old with { KeepInTray = true, TrayNotifications = false, Theme = "oscuro", LightMode = "si" }).Save(file);
            var back = AppSettings.Load(file);
            Assert.True(back.KeepInTray);
            Assert.False(back.TrayNotifications);
            Assert.Equal("oscuro", back.Theme);
            Assert.Equal("si", back.LightMode);
            Assert.True(back.ActionsEnabled);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
