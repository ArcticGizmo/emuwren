using Emuwren.Core.Cli;

namespace Emuwren.Tests.Cli;

public class AndroidCliLocatorTests
{
    const string LocalAppData = @"C:\Users\jo\AppData\Local";
    const string UserProfile = @"C:\Users\jo";

    static CliSearchContext Context(string? over = null, params string[] pathDirs)
        => new(over, pathDirs, LocalAppData, UserProfile);

    [Fact]
    public void Finds_nothing_on_a_bare_machine()
    {
        var found = new AndroidCliLocator(new FakeFileProbe()).Locate(Context());

        Assert.False(found.Found);
        Assert.Equal(CliDiscovery.NotFound, found.Discovery);
        Assert.Equal("not installed", found.DiscoveryLabel);
    }

    [Fact]
    public void Finds_it_on_the_path()
    {
        var probe = new FakeFileProbe().WithFile(@"C:\tools\android.exe");

        var found = new AndroidCliLocator(probe).Locate(Context(null, @"C:\nope", @"C:\tools"));

        Assert.Equal(@"C:\tools\android.exe", found.ExecutablePath);
        Assert.Equal(CliDiscovery.Path, found.Discovery);
        Assert.False(found.FoundButNotOnPath);
    }

    [Fact]
    public void Path_order_decides_which_copy_wins()
    {
        // Emuwren must drive the same android.exe a terminal would, so the first PATH hit wins.
        var probe = new FakeFileProbe().WithFile(@"C:\first\android.exe", @"C:\second\android.exe");

        var found = new AndroidCliLocator(probe).Locate(Context(null, @"C:\first", @"C:\second"));

        Assert.Equal(@"C:\first\android.exe", found.ExecutablePath);
    }

    [Fact]
    public void The_override_beats_everything_on_the_path()
    {
        var probe = new FakeFileProbe().WithFile(@"C:\tools\android.exe", @"D:\mine\android.exe");

        var found = new AndroidCliLocator(probe).Locate(Context(@"D:\mine\android.exe", @"C:\tools"));

        Assert.Equal(@"D:\mine\android.exe", found.ExecutablePath);
        Assert.Equal(CliDiscovery.EnvOverride, found.Discovery);
    }

    [Fact]
    public void An_override_pointing_at_nothing_is_ignored_rather_than_fatal()
    {
        var probe = new FakeFileProbe().WithFile(@"C:\tools\android.exe");

        var found = new AndroidCliLocator(probe).Locate(Context(@"D:\gone\android.exe", @"C:\tools"));

        Assert.Equal(@"C:\tools\android.exe", found.ExecutablePath);
        Assert.Equal(CliDiscovery.Path, found.Discovery);
    }

    [Fact]
    public void Finds_the_winget_package_by_globbing_its_hashed_folder()
    {
        // The trailing source+publisher segment is winget's, and changes between machines and sources —
        // so it must never be hardcoded.
        var packageDir = Path.Combine(LocalAppData, "Microsoft", "WinGet", "Packages",
            "Google.AndroidCLI_Microsoft.Winget.Source_8wekyb3d8bbwe");
        var probe = new FakeFileProbe().WithFile(Path.Combine(packageDir, "android.exe"));

        var found = new AndroidCliLocator(probe).Locate(Context());

        Assert.Equal(Path.Combine(packageDir, "android.exe"), found.ExecutablePath);
        Assert.Equal(CliDiscovery.WingetPackage, found.Discovery);
        Assert.True(found.FoundButNotOnPath);
    }

    [Fact]
    public void An_unrelated_winget_package_is_not_mistaken_for_the_cli()
    {
        var packages = Path.Combine(LocalAppData, "Microsoft", "WinGet", "Packages");
        var probe = new FakeFileProbe()
            .WithFile(Path.Combine(packages, "SomeoneElse.Tool_abc", "android.exe"));

        Assert.False(new AndroidCliLocator(probe).Locate(Context()).Found);
    }

    [Fact]
    public void Finds_the_winget_shim()
    {
        var shim = Path.Combine(LocalAppData, "Microsoft", "WinGet", "Links", "android.exe");
        var probe = new FakeFileProbe().WithFile(shim);

        var found = new AndroidCliLocator(probe).Locate(Context());

        Assert.Equal(shim, found.ExecutablePath);
        Assert.Equal(CliDiscovery.WingetPackage, found.Discovery);
    }

    [Fact]
    public void Finds_a_per_user_install()
    {
        var exe = Path.Combine(LocalAppData, "Android", "cli", "android.exe");
        var probe = new FakeFileProbe().WithFile(exe);

        var found = new AndroidCliLocator(probe).Locate(Context());

        Assert.Equal(exe, found.ExecutablePath);
        Assert.Equal(CliDiscovery.LocalInstall, found.Discovery);
        Assert.True(found.FoundButNotOnPath);
    }

    [Fact]
    public void The_path_wins_over_the_winget_package_directory()
    {
        // Both exist on a machine where winget's dir is also on PATH; the PATH result is the one a
        // terminal resolves, so it must be reported as such rather than as "not on your PATH".
        var packageDir = Path.Combine(LocalAppData, "Microsoft", "WinGet", "Packages", "Google.AndroidCLI_x");
        var probe = new FakeFileProbe()
            .WithFile(Path.Combine(packageDir, "android.exe"))
            .WithFile(@"C:\tools\android.exe");

        var found = new AndroidCliLocator(probe).Locate(Context(null, @"C:\tools"));

        Assert.Equal(CliDiscovery.Path, found.Discovery);
        Assert.False(found.FoundButNotOnPath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void SplitPath_of_nothing_is_empty(string? path)
        => Assert.Empty(CliSearchContext.SplitPath(path));

    [Fact]
    public void SplitPath_drops_blanks_trims_and_unquotes()
    {
        var dirs = CliSearchContext.SplitPath(@"C:\a;; ""C:\b with space"" ;C:\c;");

        Assert.Equal([@"C:\a", @"C:\b with space", @"C:\c"], dirs);
    }
}
