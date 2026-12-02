using System.Text.Json;
using PCHealth.Core.Updates;
using Xunit;

namespace PCHealth.Tests;

public class UpdateTests
{
    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("0.14.0+22089ecb", "0.14.0")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2.0.1-beta", "2.0.1")]
    public void ParseVersion_IgnoresPrefixAndSuffix(string text, string expected)
    {
        Assert.Equal(Version.Parse(expected), UpdateChecker.ParseVersion(text));
    }

    [Fact]
    public void ParseVersion_RejectsGarbage()
    {
        Assert.Null(UpdateChecker.ParseVersion("latest"));
        Assert.Null(UpdateChecker.ParseVersion(null));
    }

    private static JsonElement Release(string tag, bool prerelease = false, string page = "https://github.com/o/r/releases/tag/v") =>
        JsonDocument.Parse($$"""
            { "tag_name": "{{tag}}", "prerelease": {{(prerelease ? "true" : "false")}}, "draft": false,
              "html_url": "{{page}}{{tag}}",
              "assets": [ { "name": "pchealth.exe", "browser_download_url": "https://github.com/o/r/releases/download/{{tag}}/pchealth.exe" },
                          { "name": "PCHealth-x64.msi", "browser_download_url": "https://github.com/o/r/releases/download/{{tag}}/PCHealth-x64.msi" } ] }
            """).RootElement;

    [Fact]
    public void Newer_OnlyWhenHigherStableAndFromGitHub()
    {
        var current = new Version(0, 14, 0);
        var u = UpdateChecker.Newer(Release("v0.15.0"), current);
        Assert.NotNull(u);
        Assert.Equal(new Version(0, 15, 0), u.Version);
        Assert.EndsWith(".msi", u.MsiUrl);

        Assert.Null(UpdateChecker.Newer(Release("v0.14.0"), current));
        Assert.Null(UpdateChecker.Newer(Release("v0.13.9"), current));
        Assert.Null(UpdateChecker.Newer(Release("v1.0.0", prerelease: true), current));
        Assert.Null(UpdateChecker.Newer(Release("v1.0.0", page: "https://ejemplo.com/"), current));
    }
}
