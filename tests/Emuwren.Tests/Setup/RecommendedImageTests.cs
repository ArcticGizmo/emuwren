using Emuwren.Core.Sdk;
using Emuwren.Core.Setup;

namespace Emuwren.Tests.Setup;

/// <summary>
/// The starter-package recommendation, pinned to the committed 608-line catalogue fixture so it tracks what
/// the CLI actually offers rather than what we imagine it offers.
/// </summary>
public class RecommendedImageTests
{
    static SdkCatalog Catalog()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sdk-list-all.txt");
        return new SdkCatalog(SdkPackageParser.Parse(File.ReadAllLines(path)));
    }

    [Fact]
    public void Offers_only_api_levels_that_have_a_google_apis_x86_64_image()
    {
        var levels = RecommendedImage.AvailableApiLevels(Catalog());

        Assert.NotEmpty(levels);
        // Every offered level must resolve to a real starter image.
        foreach (var level in levels)
            Assert.NotNull(RecommendedImage.PackagesFor(Catalog(), level).SystemImage);
    }

    [Fact]
    public void The_newest_level_leads()
    {
        // 37.0 is the highest numeric level with a google_apis/x86_64 image in the fixture.
        Assert.Equal("37.0", RecommendedImage.AvailableApiLevels(Catalog())[0]);
    }

    [Fact]
    public void Packages_for_a_level_are_the_image_platform_and_newest_build_tools()
    {
        var packages = RecommendedImage.PackagesFor(Catalog(), "36");

        Assert.Equal("system-images/android-36/google_apis/x86_64", packages.SystemImage);
        Assert.Equal("platforms/android-36", packages.Platform);
        // Newest build-tools, and the plain release rather than the -rc that sorts textually above it.
        Assert.Equal("build-tools/37.0.0", packages.BuildTools);
        Assert.True(packages.Any);
    }

    [Fact]
    public void An_unknown_level_yields_no_image_or_platform_but_still_finds_build_tools()
    {
        var packages = RecommendedImage.PackagesFor(Catalog(), "999");

        Assert.Null(packages.SystemImage);
        Assert.Null(packages.Platform);
        Assert.Equal("build-tools/37.0.0", packages.BuildTools);
    }
}
