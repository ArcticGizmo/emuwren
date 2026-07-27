using Emuwren.Core.Cli;

namespace Emuwren.Tests.Cli;

public class AndroidCliInfoTests
{
    /// <summary>Verbatim stdout from <c>android info</c> on version 1.0.15857036.</summary>
    static readonly string[] RealOutput =
    [
        @"sdk: C:\Users\jo\AppData\Local\Android\Sdk",
        "version: 1.0.15857036",
        "launcher_version: 1.0.15857036",
    ];

    [Fact]
    public void Parses_the_real_output()
    {
        var info = AndroidCliInfo.Parse(RealOutput);

        Assert.Equal(@"C:\Users\jo\AppData\Local\Android\Sdk", info.SdkPath);
        Assert.Equal("1.0.15857036", info.Version);
        Assert.Equal("1.0.15857036", info.LauncherVersion);
        Assert.False(info.VersionsDisagree);
    }

    [Fact]
    public void A_windows_path_keeps_its_drive_colon()
    {
        // Only the first colon separates key from value — otherwise every Windows path would be truncated
        // at "C".
        var info = AndroidCliInfo.Parse([@"sdk: D:\android\sdk"]);

        Assert.Equal(@"D:\android\sdk", info.SdkPath);
    }

    [Fact]
    public void Reports_a_launcher_payload_mismatch()
    {
        var info = AndroidCliInfo.Parse(["version: 1.0.2", "launcher_version: 1.0.1"]);

        Assert.True(info.VersionsDisagree);
    }

    [Fact]
    public void Unknown_keys_are_ignored_so_a_new_cli_line_cant_break_parsing()
    {
        var info = AndroidCliInfo.Parse(["something_new: yes", "version: 1.0.2"]);

        Assert.Equal("1.0.2", info.Version);
    }

    [Fact]
    public void Lines_without_a_colon_are_skipped()
    {
        var info = AndroidCliInfo.Parse(["not a key value line", "version: 1.0.2"]);

        Assert.Equal("1.0.2", info.Version);
    }

    [Fact]
    public void An_empty_value_is_treated_as_absent()
        => Assert.Null(AndroidCliInfo.Parse(["sdk:   "]).SdkPath);

    [Fact]
    public void Nothing_in_means_everything_null()
    {
        var info = AndroidCliInfo.Parse([]);

        Assert.Null(info.SdkPath);
        Assert.Null(info.Version);
        Assert.False(info.VersionsDisagree);
    }
}
