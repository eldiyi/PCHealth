using PCHealth.Core.Actions;
using PCHealth.Core.Apps;

namespace PCHealth.Tests;

public class RestorePointTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 18, 0, 0);

    [Fact]
    public void Decide_ReusesAPointFromLessThanADayAgo()
    {
        var r = RestorePoints.Decide(Now.AddHours(-3), Now);
        Assert.NotNull(r);
        Assert.Equal(RestorePointOutcome.RecentExists, r.Outcome);
        Assert.True(r.Ok);
        Assert.Contains("3 h", r.Message);
    }

    [Fact]
    public void Decide_OldOrMissingPoint_MeansCreateANewOne()
    {
        Assert.Null(RestorePoints.Decide(null, Now));
        Assert.Null(RestorePoints.Decide(Now.AddDays(-2), Now));
        Assert.Null(RestorePoints.Decide(Now.AddHours(1), Now)); // reloj cambiado: no se fía
    }

    [Theory]
    [InlineData(0, RestorePointOutcome.Created, true)]
    [InlineData(2, RestorePointOutcome.RecentExists, true)]
    [InlineData(3, RestorePointOutcome.Disabled, false)]
    [InlineData(1, RestorePointOutcome.Failed, false)]
    [InlineData(-1, RestorePointOutcome.Failed, false)]
    public void ElevatedExitCode_IsTranslated(int code, RestorePointOutcome outcome, bool ok)
    {
        var r = RestorePoints.FromExitCode(code);
        Assert.Equal(outcome, r.Outcome);
        Assert.Equal(ok, r.Ok);
    }

    [Fact]
    public void Description_IsShortAndBranded()
    {
        Assert.Equal("PCHealth: Desinstalar «Discord»", RestorePoints.Describe("Desinstalar «Discord»"));
        Assert.True(RestorePoints.Describe(new string('x', 500)).Length <= 120);
        Assert.DoesNotContain('\n', RestorePoints.Describe("a\nb"));
    }

    [Fact]
    public void OnlyInstallingOrUninstalling_OffersARestorePoint()
    {
        var update = WingetUpdates.Plan("Discord", new WingetUpgrade("Discord", "Discord.Discord", "1.0", "1.1"));
        Assert.True(update.ChangesSystem);
        Assert.False(RecycleBin.PlanEmpty().ChangesSystem);
        Assert.False(SystemTweaks.PlanGameMode().ChangesSystem);

        var combined = PreparedAction.Combine("Todo", [
            new PreparedAction(SystemTweaks.PlanGameMode(), () => new ActionResult(1, 0, 0, [])),
            new PreparedAction(update, () => new ActionResult(1, 0, 0, [])),
        ]);
        Assert.True(combined.Plan.ChangesSystem);
    }
}
