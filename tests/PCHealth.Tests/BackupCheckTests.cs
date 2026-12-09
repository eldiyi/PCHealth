using PCHealth.Core.Diagnostics;
using PCHealth.Core.Diagnostics.Checks;
using PCHealth.Core.SystemHealth;

namespace PCHealth.Tests;

public class BackupCheckTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 18, 0, 0);

    private static BackupState State(bool docs = false, bool desk = false, bool pics = false, bool oneDrive = false,
        bool fh = false, DateTime? fhLast = null, bool policy = false, DateTime? restore = null, int logDays = 90) => new(
        [
            new PersonalFolder("Documentos", @"C:\Users\a\Documents", docs),
            new PersonalFolder("Escritorio", @"C:\Users\a\Desktop", desk),
            new PersonalFolder("Imágenes", @"C:\Users\a\Pictures", pics),
        ],
        oneDrive, fh, fhLast, policy, restore ?? Now.AddDays(-3), TimeSpan.FromDays(logDays));

    private static List<Finding> Run(BackupState s) => BackupCheck.Evaluate(s, Now).ToList();

    [Fact]
    public void NothingBackedUp_IsAWarningWithWaysToFixIt()
    {
        var f = Assert.Single(Run(State(oneDrive: true)));
        Assert.Equal("security.backup.files", f.CheckId);
        Assert.Equal(Severity.Warning, f.Severity);
        Assert.Contains("Ya tienes OneDrive", f.HowToFix);
        Assert.Contains(f.Remedies!, r => r.Kind == RemedyKind.Dismiss);
        Assert.Contains(f.Remedies!, r => r.Target == "ms-settings:backup");
    }

    [Fact]
    public void AllInOneDrive_OrRecentFileHistory_IsFine()
    {
        Assert.Empty(Run(State(docs: true, desk: true, pics: true)));
        Assert.Empty(Run(State(fh: true, fhLast: Now.AddDays(-2))));
    }

    [Fact]
    public void SomeFoldersMissing_IsASuggestionNamingThem()
    {
        var f = Assert.Single(Run(State(docs: true, desk: true)));
        Assert.Equal("security.backup.partial", f.CheckId);
        Assert.Equal(Severity.Suggestion, f.Severity);
        Assert.Contains("Imágenes", f.Title);
    }

    [Fact]
    public void StaleFileHistory_IsReported()
    {
        var findings = Run(State(docs: true, desk: true, pics: true, fh: true, fhLast: Now.AddDays(-50)));
        Assert.Equal("security.backup.filehistory-stale", Assert.Single(findings).CheckId);
    }

    [Fact]
    public void NoRecentRestorePoints_OnlyCountsWhenTheLogGoesBackFarEnough()
    {
        var off = Run(State(docs: true, desk: true, pics: true, restore: Now.AddDays(-200)));
        Assert.Equal("security.backup.restore-off", Assert.Single(off).CheckId);

        // El registro solo llega 10 días atrás: no haber visto ninguno no demuestra nada.
        Assert.Empty(Run(State(docs: true, desk: true, pics: true, restore: Now.AddDays(-200), logDays: 10)));
    }

    [Fact]
    public void DismissKey_ChangesWhenDifferentFoldersAreLeftUnprotected()
    {
        static string Key(BackupState s) => DiagnosticReport.DismissKeys(Run(s)[0]).Single();
        Assert.NotEqual(Key(State(docs: true, desk: true)), Key(State(docs: true, pics: true)));
    }

    [Fact]
    public void IsInside_MatchesWholeFolderNamesOnly()
    {
        Assert.True(BackupReader.IsInside(@"C:\Users\a\OneDrive\Documentos", [@"C:\Users\a\OneDrive"]));
        Assert.True(BackupReader.IsInside(@"c:\users\a\onedrive", [@"C:\Users\a\OneDrive\"]));
        Assert.False(BackupReader.IsInside(@"C:\Users\a\OneDrive2\Docs", [@"C:\Users\a\OneDrive"]));
    }

    [Fact]
    public void NoBackup_StaysAWarningButCostsAtMostTen()
    {
        var findings = Run(State(restore: Now.AddDays(-200)));
        Assert.Equal(2, findings.Count); // sin copia (aviso) + sin puntos de restauración (sugerencia) = 20 sin tope
        var outcome = new CheckOutcome("security.backup", "Copias de seguridad", DiagnosticCategory.Seguridad,
            CheckStatus.HasFindings, findings, null, TimeSpan.Zero);
        Assert.Equal(90, HealthScore.Compute([outcome]).Value);
    }
}
