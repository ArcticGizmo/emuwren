using Emuwren.Core.Java;

namespace Emuwren.Tests.Java;

public class JavaVersionTests
{
    [Theory]
    [InlineData("17.0.9", 17, "17.0.9")]
    [InlineData("21", 21, "21")]
    [InlineData("21.0.1", 21, "21.0.1")]
    [InlineData("11.0.20.1", 11, "11.0.20.1")]
    [InlineData("9.0.4", 9, "9.0.4")]
    [InlineData("17.0.9+9", 17, "17.0.9+9")]
    // The legacy 1.x scheme: 1.8 is Java 8, not Java 1.
    [InlineData("1.8.0_202", 8, "1.8.0_202")]
    [InlineData("1.7.0_80", 7, "1.7.0_80")]
    public void Reads_the_feature_release_and_keeps_the_display(string raw, int feature, string display)
    {
        var version = JavaVersion.Parse(raw);

        Assert.NotNull(version);
        Assert.Equal(feature, version!.Feature);
        Assert.Equal(display, version.Display);
    }

    [Fact]
    public void Strips_surrounding_quotes_and_whitespace()
        => Assert.Equal("17.0.9", JavaVersion.Parse("  \"17.0.9\"  ")!.Display);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_in_means_null(string? raw) => Assert.Null(JavaVersion.Parse(raw));

    [Fact]
    public void A_non_numeric_version_keeps_its_text_but_has_no_feature()
    {
        var version = JavaVersion.Parse("GA");

        Assert.NotNull(version);
        Assert.Null(version!.Feature);
        Assert.Equal("GA", version.Display);
    }

    [Fact]
    public void AtLeast_compares_on_the_feature_release()
    {
        Assert.True(JavaVersion.Parse("17.0.9")!.AtLeast(17));
        Assert.True(JavaVersion.Parse("21")!.AtLeast(17));
        Assert.False(JavaVersion.Parse("11.0.20")!.AtLeast(17));
        Assert.False(JavaVersion.Parse("1.8.0_202")!.AtLeast(17));
    }

    [Fact]
    public void A_version_we_couldnt_read_counts_as_new_enough()
        // The too-old warning must never fire on a version string we failed to parse.
        => Assert.True(JavaVersion.Parse("some-weird-build")!.AtLeast(17));
}
