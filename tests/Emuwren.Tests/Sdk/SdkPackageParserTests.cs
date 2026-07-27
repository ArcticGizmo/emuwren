using Emuwren.Core.Sdk;

namespace Emuwren.Tests.Sdk;

/// <summary>
/// Parser tests split in two: hand-written rows for the awkward shapes, and the committed fixture
/// (<c>Fixtures/sdk-list-all.txt</c> — 608 lines of real <c>android sdk list --all</c> output) so the
/// parser stays pinned to what the tool actually prints rather than what it's documented to print.
/// </summary>
public class SdkPackageParserTests
{
    static IReadOnlyList<string> Fixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sdk-list-all.txt");
        return File.ReadAllLines(path);
    }

    // --- Column splitting ---

    [Fact]
    public void Parses_a_plain_row_into_three_columns()
    {
        var package = SdkPackageParser.ParseRow(
            "  build-tools/35.0.0                       35.0.0      Android SDK Build-Tools 35");

        Assert.NotNull(package);
        Assert.Equal("build-tools/35.0.0", package.Path);
        Assert.Equal("35.0.0", package.Version);
        Assert.Equal("Android SDK Build-Tools 35", package.Description);
    }

    [Fact]
    public void The_more_versions_marker_stays_with_the_version()
    {
        // ndk-bundle's real version is "22.1.7171670 (+13)" — a SINGLE space before the marker. Splitting
        // on any whitespace would read "(+13)" as the description and shift every column along by one.
        var package = SdkPackageParser.ParseRow(
            "  ndk-bundle                     22.1.7171670 (+13)     NDK");

        Assert.NotNull(package);
        Assert.Equal("ndk-bundle", package.Path);
        Assert.Equal("22.1.7171670", package.Version);
        Assert.Equal(13, package.MoreVersions);
        Assert.Equal("NDK", package.Description);
        Assert.Contains("+13 more", package.VersionDisplay);
    }

    [Fact]
    public void A_description_with_internal_spaces_survives_intact()
    {
        var package = SdkPackageParser.ParseRow(
            "  system-images/android-36/google_apis/x86_64   7.0.0   Google APIs Intel x86_64 Atom System Image");

        Assert.Equal("Google APIs Intel x86_64 Atom System Image", package!.Description);
    }

    [Fact]
    public void A_row_with_no_description_still_parses()
    {
        var package = SdkPackageParser.ParseRow("  emulator      36.6.11");

        Assert.Equal("emulator", package!.Path);
        Assert.Equal("", package.Description);
    }

    [Fact]
    public void A_line_that_isnt_a_row_yields_nothing()
    {
        Assert.Null(SdkPackageParser.ParseRow("   "));
        Assert.Null(SdkPackageParser.ParseRow("  onlyonecolumn"));
    }

    // --- Facet extraction from the path ---

    [Fact]
    public void A_system_image_yields_api_variant_and_abi()
    {
        var p = SdkPackageParser.Describe(new SdkPackage(
            "system-images/android-36/google_apis_playstore/x86_64", "7.0.0", ""));

        Assert.Equal("system-images", p.Category);
        Assert.Equal("36", p.ApiLabel);
        Assert.Equal(36, p.ApiLevel);
        Assert.Equal("google_apis_playstore", p.Variant);
        Assert.Equal("x86_64", p.Abi);
    }

    [Fact]
    public void A_platform_yields_an_api_level()
    {
        var p = SdkPackageParser.Describe(new SdkPackage("platforms/android-36", "2.0.0", ""));

        Assert.Equal("platforms", p.Category);
        Assert.Equal(36, p.ApiLevel);
        Assert.Null(p.Variant);
    }

    [Theory]
    [InlineData("platforms/android-CANARY", "CANARY")]
    [InlineData("platforms/android-UpsideDownCake", "UpsideDownCake")]
    [InlineData("system-images/android-CANARY/google_apis_ps16k/arm64-v8a", "CANARY")]
    public void A_codename_api_level_keeps_its_label_but_has_no_number(string path, string label)
    {
        // Real catalogues contain these. Forcing them into an int would either throw or silently drop them.
        var p = SdkPackageParser.Describe(new SdkPackage(path, "14.0.0", ""));

        Assert.Equal(label, p.ApiLabel);
        Assert.Null(p.ApiLevel);
    }

    [Fact]
    public void A_minor_versioned_sources_api_keeps_its_label_but_has_no_number()
    {
        var p = SdkPackageParser.Describe(new SdkPackage("sources/android-36.1", "1.0.0", ""));

        Assert.Equal("sources", p.Category);
        Assert.Equal("36.1", p.ApiLabel);
        Assert.Null(p.ApiLevel);
    }

    [Fact]
    public void An_add_on_yields_its_trailing_api_number()
    {
        var p = SdkPackageParser.Describe(new SdkPackage("add-ons/addon-google_apis-google-10", "2.0.0", ""));

        Assert.Equal("add-ons", p.Category);
        Assert.Equal(10, p.ApiLevel);
    }

    [Theory]
    [InlineData("build-tools/35.0.0", "build-tools")]
    [InlineData("ndk/29.0.14206865", "ndk")]
    [InlineData("cmake/4.1.2", "cmake")]
    [InlineData("extras/google/usb_driver", "extras")]
    [InlineData("build/lightbuild/0.0.10-alpha01", "build")]
    public void Categories_without_an_api_level_get_none_invented(string path, string category)
    {
        var p = SdkPackageParser.Describe(new SdkPackage(path, "1.0.0", ""));

        Assert.Equal(category, p.Category);
        Assert.Null(p.ApiLabel);
        Assert.Null(p.ApiLevel);
    }

    [Theory]
    [InlineData("emulator")]
    [InlineData("platform-tools")]
    [InlineData("tools")]
    [InlineData("ndk-bundle")]
    public void A_bare_package_is_its_own_category(string path)
    {
        var p = SdkPackageParser.Describe(new SdkPackage(path, "1.0.0", ""));

        Assert.Equal(path, p.Category);
        Assert.Equal(path, p.LeafName);
    }

    // --- Sections and merging ---

    [Fact]
    public void Installed_and_available_sections_are_told_apart()
    {
        var packages = SdkPackageParser.Parse(
        [
            "Installed packages:",
            "  emulator          36.6.11   Android Emulator",
            "Available packages:",
            "  platforms/android-36   2.0.0   Android SDK Platform 36",
        ]);

        Assert.True(packages.Single(p => p.Path == "emulator").Installed);
        Assert.False(packages.Single(p => p.Path == "platforms/android-36").Installed);
    }

    [Fact]
    public void A_package_in_both_sections_becomes_one_row()
    {
        var packages = SdkPackageParser.Parse(
        [
            "Installed packages:",
            "  emulator     36.6.11   Android Emulator",
            "Available packages:",
            "  emulator     36.6.11   Android Emulator",
        ]);

        var package = Assert.Single(packages);
        Assert.True(package.Installed);
        Assert.False(package.HasUpdate);
    }

    [Fact]
    public void A_different_available_version_is_reported_as_an_update()
    {
        var packages = SdkPackageParser.Parse(
        [
            "Installed packages:",
            "  build-tools/35.0.0    35.0.0   Android SDK Build-Tools 35",
            "Available packages:",
            "  build-tools/35.0.0    35.0.2   Android SDK Build-Tools 35",
        ]);

        var package = Assert.Single(packages);
        Assert.True(package.HasUpdate);
        Assert.Equal("35.0.2", package.AvailableVersion);
        Assert.Equal("35.0.0 → 35.0.2", package.VersionDisplay);
    }

    [Fact]
    public void Output_with_no_section_header_throws_rather_than_reading_as_an_empty_sdk()
    {
        // The important failure mode. Returning [] here would render as "you have no packages installed",
        // which a user might act on by reinstalling everything.
        var ex = Assert.Throws<SdkListUnreadableException>(() =>
            SdkPackageParser.Parse(["Some unexpected output", "from a future CLI"]));

        Assert.Contains("output format may have changed", ex.Message);
    }

    [Fact]
    public void A_listing_with_headers_but_no_packages_is_simply_empty()
    {
        Assert.Empty(SdkPackageParser.Parse(["Installed packages:", "Available packages:"]));
    }

    // --- Against the real 608-line capture ---

    [Fact]
    public void The_real_catalogue_parses()
    {
        var packages = SdkPackageParser.Parse(Fixture());

        // 608 lines minus two section headers, with the installed rows merged into their available twins.
        Assert.InRange(packages.Count, 550, 606);
        Assert.All(packages, p => Assert.NotEmpty(p.Path));
        Assert.All(packages, p => Assert.NotEmpty(p.Version));
    }

    [Fact]
    public void The_real_catalogue_yields_the_expected_categories()
    {
        var categories = SdkPackageParser.Parse(Fixture())
            .Select(p => p.Category).Distinct().ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var expected in new[]
                 {
                     "system-images", "build-tools", "platforms", "ndk", "sources", "add-ons",
                     "cmdline-tools", "cmake", "extras", "skiaparser", "emulator", "platform-tools",
                     "build", "tools", "ndk-bundle",
                 })
            Assert.Contains(expected, categories);
    }

    [Fact]
    public void The_real_catalogue_reports_the_installed_packages()
    {
        var installed = SdkPackageParser.Parse(Fixture()).Where(p => p.Installed).Select(p => p.Path).ToArray();

        Assert.Contains("platform-tools", installed);
        Assert.Contains("emulator", installed);
        Assert.Contains("platforms/android-36", installed);
        Assert.Contains("system-images/android-36/google_apis/x86_64", installed);
    }

    [Fact]
    public void The_real_catalogue_contains_the_awkward_shapes_this_parser_exists_for()
    {
        var packages = SdkPackageParser.Parse(Fixture());

        // A codename API level.
        Assert.Contains(packages, p => p.ApiLabel == "CANARY");
        // A minor-versioned sources API.
        Assert.Contains(packages, p => p.Category == "sources" && p.ApiLabel is not null && p.ApiLabel.Contains('.'));
        // The "+N more versions" marker.
        Assert.Contains(packages, p => p.MoreVersions > 0);
        // A pre-release version string that is not valid semver as System.Version understands it.
        Assert.Contains(packages, p => p.Version.Contains("-rc."));
    }

    [Fact]
    public void Every_system_image_in_the_real_catalogue_has_a_variant_and_an_abi()
    {
        var images = SdkPackageParser.Parse(Fixture()).Where(p => p.Category == "system-images").ToArray();

        Assert.True(images.Length > 250, $"expected the bulk of the catalogue to be images, got {images.Length}");
        Assert.All(images, image =>
        {
            Assert.NotNull(image.ApiLabel);
            Assert.NotNull(image.Variant);
            Assert.NotNull(image.Abi);
        });
    }

    [Fact]
    public void No_version_in_the_real_catalogue_leaked_into_the_description_column()
    {
        // A column-splitting regression shows up as a description that starts with something
        // version-shaped: a dotted number, or the "(+13)" marker. Merely starting with a digit is fine —
        // plenty of real descriptions do ("16 KB Page Size Google APIs Intel x86_64 Atom System Image").
        var versionShaped = new System.Text.RegularExpressions.Regex(@"^(\d+(\.\d+)+|\(\+\d+\))");
        var packages = SdkPackageParser.Parse(Fixture());

        Assert.All(packages.Where(p => p.Description.Length > 0), p =>
            Assert.False(versionShaped.IsMatch(p.Description),
                $"{p.Path} description looks like a version: “{p.Description}”"));
    }

    [Fact]
    public void A_minor_versioned_system_image_api_is_handled()
    {
        // The real catalogue contains system-images/android-36.1/... — a dotted API level inside an image
        // path, which a digits-only pattern would have missed entirely.
        var images = SdkPackageParser.Parse(Fixture())
            .Where(p => p.Category == "system-images" && p.ApiLabel is not null && p.ApiLabel.Contains('.'))
            .ToArray();

        Assert.NotEmpty(images);
        Assert.All(images, image =>
        {
            Assert.Null(image.ApiLevel);         // not an integer, so no numeric level
            Assert.NotNull(image.Variant);
            Assert.NotNull(image.Abi);
        });
    }
}
