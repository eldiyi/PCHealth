using PCHealth.Core.Apps;

namespace PCHealth.Tests;

public class ReleaseNotesTests
{
    // Recortado de «winget show --id GitHub.cli» real, con la ruedecita de progreso delante.
    private const string GhShow =
        "   - \r   | \rFound GitHub CLI [GitHub.cli]\n" +
        "Version: 2.106.1\n" +
        "Publisher: GitHub, Inc.\n" +
        "Description: GitHub CLI (gh) is a command-line tool.\n" +
        "Release Notes:\n" +
        "  What's Changed\n" +
        "  \n" +
        "  ✨ Features\n" +
        "  - Add WordPress Studio support to gh skill by @BagToad in #15175\n" +
        "  - Show gh event listen hints only when Event Subscriptions are enabled by @babakks in #15223\n" +
        "  \n" +
        "  🐛 Fixes\n" +
        "  - fix(auth): warn when an expiring token cannot be refreshed by @babakks and @BagToad in #15213\n" +
        "  \n" +
        "  📚 Docs & Chores\n" +
        "  - Skip the control-character filename test on Windows by @babakks in #15172\n" +
        "  \n" +
        "  Dependencies\n" +
        "  - chore(deps): bump github.com/sigstore/sigstore-go from 1.4.0 to 1.4.1 by @dependabot in #15173\n" +
        "Release Notes Url: https://github.com/cli/cli/releases/tag/v2.106.1\n" +
        "Documentation:\n" +
        "  Manual: https://cli.github.com/manual/\n" +
        "Installer:\n" +
        "  Installer Type: wix\n" +
        "  Release Date: 2026-12-04\n";

    [Fact]
    public void Parse_KeepsWhatMattersToTheUser()
    {
        var notes = WingetReleaseNotesReader.Parse(GhShow);
        Assert.Equal([
            "Features",
            "• Add WordPress Studio support to gh skill",
            "• Show gh event listen hints only when Event Subscriptions are enabled",
            "Fixes",
            "• fix(auth): warn when an expiring token cannot be refreshed",
        ], notes.Lines);
        Assert.Equal(0, notes.More);
        Assert.Equal("https://github.com/cli/cli/releases/tag/v2.106.1", notes.Url);
        Assert.Equal(new DateTime(2026, 12, 4), notes.ReleaseDate);
    }

    [Fact]
    public void Parse_SingleLineNotesAndSpanishLabels()
    {
        var notes = WingetReleaseNotesReader.Parse(
            "Se encontró CrystalDiskInfo [CrystalDewWorld.CrystalDiskInfo]\n" +
            "Versión: 9.9.5\n" +
            "Notas de la versión: - Fixed: some Samsung OEM SSDs were incorrectly detected as [FAKE].\n" +
            "Dirección URL de las notas de la versión: https://crystalmark.info/en/history/\n" +
            "Instalador:\n" +
            "  Fecha de lanzamiento: 2026-11-15\n");
        Assert.Equal(["• Fixed: some Samsung OEM SSDs were incorrectly detected as [FAKE]."], notes.Lines);
        Assert.Equal("https://crystalmark.info/en/history/", notes.Url);
        Assert.Equal(new DateTime(2026, 11, 15), notes.ReleaseDate);
    }

    [Fact]
    public void Parse_WithoutNotes_IsEmpty()
    {
        var notes = WingetReleaseNotesReader.Parse("Found X [A.B]\nVersion: 1.0\nPublisher: A\n");
        Assert.True(notes.IsEmpty);
        Assert.Null(notes.Url);
    }

    [Fact]
    public void Parse_LongNotesAreCut()
    {
        var body = string.Concat(Enumerable.Range(1, 20).Select(i => $"  - Change number {i}\n"));
        var notes = WingetReleaseNotesReader.Parse("Release Notes:\n" + body + "Release Notes Url: https://example.com/notes\n");
        Assert.Equal(WingetReleaseNotesReader.MaxLines, notes.Lines.Count);
        Assert.Equal(20 - WingetReleaseNotesReader.MaxLines, notes.More);
    }

    [Theory]
    [InlineData("https://example.com/a", "https://example.com/a")]
    [InlineData("file:///C:/Windows/System32/calc.exe", null)]
    [InlineData(@"C:\Windows\calc.exe", null)]
    [InlineData("javascript:alert(1)", null)]
    public void OnlyWebLinksAreOpened(string value, string? expected) => Assert.Equal(expected, WingetReleaseNotesReader.SafeUrl(value));
}
