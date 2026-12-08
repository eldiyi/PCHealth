using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Tests;

public class SecurityTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0);

    private static MaintenanceState State(double uptimeDays = 1, bool pending = false, int? updateDaysAgo = 5, int? pausedDays = null)
        => new(Now.AddDays(-uptimeDays), pending,
            updateDaysAgo is { } u ? Now.Date.AddDays(-u) : null,
            pausedDays is { } p ? Now.AddDays(p) : null);

    [Fact]
    public void Up_to_date_machine_has_no_findings()
        => Assert.Empty(UpdatesCheck.Evaluate(State(), Now));

    [Fact]
    public void Pending_reboot_is_a_warning_after_a_week_and_hides_the_uptime_finding()
    {
        var recent = Assert.Single(UpdatesCheck.Evaluate(State(uptimeDays: 2, pending: true), Now));
        Assert.Equal("security.updates.reboot", recent.CheckId);
        Assert.Equal(Severity.Suggestion, recent.Severity);

        var old = Assert.Single(UpdatesCheck.Evaluate(State(uptimeDays: 20, pending: true), Now));
        Assert.Equal(Severity.Warning, old.Severity);
        Assert.Contains("20 días", old.WhyItMatters);
        Assert.Contains(old.Remedies!, r => r.Target == "ms-settings:windowsupdate");
    }

    [Fact]
    public void Long_uptime_suggests_restarting()
    {
        Assert.Empty(UpdatesCheck.Evaluate(State(uptimeDays: 13), Now));
        var f = Assert.Single(UpdatesCheck.Evaluate(State(uptimeDays: 15.5), Now));
        Assert.Equal("security.updates.uptime", f.CheckId);
        Assert.Contains("15 días", f.Title);
    }

    [Theory]
    [InlineData(39, null)]
    [InlineData(40, Severity.Suggestion)]
    [InlineData(80, Severity.Warning)]
    public void Stale_updates_by_age(int days, Severity? expected)
    {
        var f = UpdatesCheck.Evaluate(State(updateDaysAgo: days), Now).SingleOrDefault(x => x.CheckId == "security.updates.stale");
        Assert.Equal(expected, f?.Severity);
        if (f is not null) Assert.Contains(f.Remedies!, r => r.Target == "ms-settings:windowsupdate-action");
    }

    [Fact]
    public void Unknown_update_date_says_nothing()
        => Assert.Empty(UpdatesCheck.Evaluate(State(updateDaysAgo: null), Now));

    [Fact]
    public void Paused_updates_are_mentioned_once()
    {
        var recent = Assert.Single(UpdatesCheck.Evaluate(State(pausedDays: 10), Now));
        Assert.Equal("security.updates.paused", recent.CheckId);

        // Si además ya llevan mucho sin instalarse, la pausa va dentro del aviso principal.
        var stale = Assert.Single(UpdatesCheck.Evaluate(State(updateDaysAgo: 50, pausedDays: 10), Now));
        Assert.Equal("security.updates.stale", stale.CheckId);
        Assert.Contains("en pausa", stale.WhyItMatters);

        Assert.Empty(UpdatesCheck.Evaluate(State(pausedDays: -1), Now)); // pausa ya terminada
    }

    [Theory]
    [InlineData("12/7/2026", 2026, 12, 7)]
    [InlineData("1/15/2025", 2025, 1, 15)]
    public void Parses_hotfix_dates(string text, int y, int m, int d)
        => Assert.Equal(new DateTime(y, m, d), MaintenanceReader.ParseInstalledOn(text));

    [Fact]
    public void Parses_hex_filetime_and_rejects_garbage()
    {
        var ft = new DateTime(2026, 11, 11, 10, 0, 0).ToFileTime().ToString("x");
        Assert.Equal(new DateTime(2026, 11, 11), MaintenanceReader.ParseInstalledOn(ft));
        Assert.Null(MaintenanceReader.ParseInstalledOn(""));
        Assert.Null(MaintenanceReader.ParseInstalledOn("ayer"));
    }

    [Theory]
    [InlineData(0x061100u, true, true)]   // Defender activado y al día
    [InlineData(0x061110u, true, false)]  // activado, firmas caducadas
    [InlineData(0x060100u, false, true)]  // desactivado
    [InlineData(0x041000u, true, true)]
    public void Decodes_security_center_state(uint state, bool enabled, bool upToDate)
        => Assert.Equal((enabled, upToDate), SecurityReader.DecodeProductState(state));

    private static SecurityProduct Defender(bool enabled = true, bool upToDate = true) => new("Windows Defender", enabled, upToDate);

    [Fact]
    public void Protected_machine_has_no_findings()
        => Assert.Empty(SecurityCheck.Evaluate(new SecurityState([Defender()], [], [])));

    [Fact]
    public void Antivirus_off_is_critical()
    {
        var f = Assert.Single(SecurityCheck.Evaluate(new SecurityState([Defender(enabled: false)], [], [])));
        Assert.Equal(Severity.Critical, f.Severity);
        Assert.Contains("Windows Defender", f.WhyItMatters);
        Assert.Contains(f.Remedies!, r => r.Target == "windowsdefender://threat");

        Assert.Equal("No hay ningún antivirus instalado", Assert.Single(SecurityCheck.Evaluate(new SecurityState([], [], []))).Title);
    }

    [Fact]
    public void Another_enabled_antivirus_covers_a_disabled_defender()
        => Assert.Empty(SecurityCheck.Evaluate(new SecurityState([Defender(enabled: false), new("Otro AV", true, true)], [], [])));

    [Fact]
    public void Outdated_signatures_warn()
        => Assert.Equal("security.protection.antivirus-outdated",
            Assert.Single(SecurityCheck.Evaluate(new SecurityState([Defender(upToDate: false)], [], []))).CheckId);

    [Fact]
    public void Firewall_off_unless_another_firewall_is_on()
    {
        var pub = Assert.Single(SecurityCheck.Evaluate(new SecurityState([Defender()], [], ["Público"])));
        Assert.Equal(Severity.Warning, pub.Severity);
        Assert.Contains("Público", pub.Title);

        var priv = Assert.Single(SecurityCheck.Evaluate(new SecurityState([Defender()], [], ["Privado"])));
        Assert.Equal(Severity.Suggestion, priv.Severity);

        Assert.Empty(SecurityCheck.Evaluate(new SecurityState([Defender()], [new("Otro firewall", true, true)], ["Público", "Privado"])));
    }

    [Fact]
    public void Unreadable_security_center_says_nothing()
        => Assert.Empty(SecurityCheck.Evaluate(new SecurityState(null, null, null)));

    [Fact]
    public void Checks_run_through_the_runner_in_their_own_category()
    {
        Assert.Contains(DiagnosticRunner.DefaultChecks, c => c is UpdatesCheck { Category: DiagnosticCategory.Seguridad });
        Assert.Contains(DiagnosticRunner.DefaultChecks, c => c is SecurityCheck { Category: DiagnosticCategory.Seguridad });
    }
}
