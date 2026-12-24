using PCHealth.Core.Actions;
using Xunit;

namespace PCHealth.Tests;

public class UninstallLeftoversTests
{
    private const string Roaming = @"C:\Users\Ana\AppData\Roaming";
    private const string Local = @"C:\Users\Ana\AppData\Local";
    private const string ProgramFiles = @"C:\Program Files";
    private static readonly string[] Roots = [Roaming, Local, ProgramFiles];

    private static InstalledProgram Program(string name, string? publisher = null, string? location = null, string? uninstall = null) =>
        new(name, publisher, location, uninstall ?? $@"""C:\Program Files\{name}\uninstall.exe""", true);

    private static Func<string, IEnumerable<string>> Disk(params string[] dirs) => parent =>
        dirs.Where(d => string.Equals(Path.GetDirectoryName(d), parent, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("VLC media player 3.0.21 (64-bit)", "vlcmediaplayer")]
    [InlineData("Mozilla Firefox (x64 es-ES)", "mozillafirefox")]
    [InlineData("7-Zip 24.08 (x64)", "zip")]
    [InlineData("Notepad++ v8.6.9", "notepad")]
    public void Key_drops_versions_and_architecture(string name, string key) =>
        Assert.Equal(key, UninstallLeftovers.Key(name));

    [Fact]
    public void Finds_folders_named_like_the_program_and_its_install_folder()
    {
        var vlc = Program("VLC media player 3.0.21", "VideoLAN", @"C:\Program Files\VideoLAN\VLC");
        var disk = Disk($@"{Roaming}\vlc", $@"{Local}\Spotify", $@"{ProgramFiles}\VideoLAN", $@"{ProgramFiles}\VideoLAN\VLC");

        var found = UninstallLeftovers.FindCandidates(vlc, [], Roots, disk);

        Assert.Equal([$@"{Roaming}\vlc", $@"{ProgramFiles}\VideoLAN\VLC"], found);
    }

    [Fact]
    public void Never_offers_the_whole_publisher_folder_or_a_general_one()
    {
        var firefox = Program("Mozilla Firefox", "Mozilla", @"C:\Program Files\Mozilla Firefox");
        var disk = Disk($@"{Roaming}\Mozilla", $@"{Roaming}\Mozilla\Firefox", $@"{Roaming}\Mozilla\Extensions", $@"{Local}\Temp");

        var found = UninstallLeftovers.FindCandidates(firefox, [], Roots, disk);

        Assert.DoesNotContain($@"{Roaming}\Mozilla", found);
        Assert.DoesNotContain($@"{Roaming}\Mozilla\Extensions", found);
        Assert.DoesNotContain($@"{Local}\Temp", found);
    }

    [Fact]
    public void Finds_the_program_inside_its_publisher_folder()
    {
        var app = Program("Contoso Writer", "Contoso Ltd.");
        var disk = Disk($@"{Roaming}\Contoso", $@"{Roaming}\Contoso\Writer", $@"{Roaming}\Contoso\Painter");

        var found = UninstallLeftovers.FindCandidates(app, [], Roots, disk);

        Assert.Equal([$@"{Roaming}\Contoso\Writer"], found);
    }

    [Fact]
    public void Folders_shared_with_another_installed_program_are_left_alone()
    {
        var old = Program("Python 3.11.9", "Python Software Foundation", @"C:\Users\Ana\AppData\Local\Programs\Python\Python311");
        var still = Program("Python 3.12.4", "Python Software Foundation", @"C:\Users\Ana\AppData\Local\Programs\Python\Python312");
        var disk = Disk($@"{Local}\Python", $@"{Roaming}\Python");

        Assert.Empty(UninstallLeftovers.FindCandidates(old, [old, still], Roots, disk));
    }

    [Fact]
    public void A_folder_holding_another_program_is_left_alone()
    {
        var gone = Program("Toolbox", "Contoso", @"C:\Program Files\Toolbox");
        var other = Program("Contoso Sync", "Contoso", @"C:\Program Files\Toolbox\Sync");
        var disk = Disk($@"{ProgramFiles}\Toolbox", $@"{Roaming}\Toolbox");

        var found = UninstallLeftovers.FindCandidates(gone, [gone, other], Roots, disk);

        Assert.Equal([$@"{Roaming}\Toolbox"], found);
    }

    [Fact]
    public void Microsoft_programs_are_never_touched()
    {
        var office = Program("Microsoft 365 - es-es", "Microsoft Corporation", @"C:\Program Files\Microsoft Office");
        var disk = Disk($@"{ProgramFiles}\Microsoft Office", $@"{Local}\Microsoft 365");

        Assert.Empty(UninstallLeftovers.FindCandidates(office, [], Roots, disk));
    }

    [Fact]
    public void Short_or_generic_names_find_nothing()
    {
        var app = Program("Data 2.0", uninstall: @"C:\Windows\System32\msiexec.exe /x {1234}");
        var disk = Disk($@"{Roaming}\Data", $@"{Local}\Data");

        Assert.Empty(UninstallLeftovers.FindCandidates(app, [], Roots, disk));
    }
}
