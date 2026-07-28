using Emuwren.Core.Sdk;

namespace Emuwren.Tests.Sdk;

public class SdkCatalogTests
{
    static SdkPackage P(string path, string version = "1.0.0", string description = "",
        bool installed = false, string? available = null)
        => SdkPackageParser.Describe(new SdkPackage(path, version, description, installed, available));

    static SdkCatalog Catalog(params SdkPackage[] packages) => new(packages);

    static SdkCatalog RealCatalog()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sdk-list-all.txt");
        return new SdkCatalog(SdkPackageParser.Parse(File.ReadAllLines(path)));
    }

    // --- Sorting ---

    [Fact]
    public void Api_levels_sort_numerically_not_lexically()
    {
        // The reason a numeric sort key exists alongside the label: as strings, "9" sorts above "36".
        var catalog = Catalog(
            P("platforms/android-9"), P("platforms/android-36"), P("platforms/android-30"));

        Assert.Equal(["36", "30", "9"], catalog.Find().Select(p => p.ApiLabel!).ToArray());
    }

    [Fact]
    public void Dotted_api_levels_sort_with_their_own_major_not_as_words()
    {
        // A real catalogue has platforms/android-36.1, 37.0, 37.1 and 37.2-beta1 alongside android-CANARY.
        // Treating any non-integer label as unsortable put "36.1" above "CANARY" and scattered the 37s.
        var catalog = Catalog(
            P("platforms/android-36"), P("platforms/android-36.1"), P("platforms/android-37.0"),
            P("platforms/android-CANARY"));

        Assert.Equal(["CANARY", "37.0", "36.1", "36"], catalog.Find().Select(p => p.ApiLabel!).ToArray());
    }

    [Fact]
    public void A_pre_release_api_level_sorts_just_below_its_own_number()
    {
        var catalog = Catalog(
            P("platforms/android-37.2"), P("platforms/android-37.2-beta1"), P("platforms/android-37.1"));

        Assert.Equal(["37.2", "37.2-beta1", "37.1"], catalog.Find().Select(p => p.ApiLabel!).ToArray());
    }

    [Fact]
    public void Codename_api_levels_sort_above_every_number()
    {
        // A codename is pre-release, so it's newer than any numbered level — and it has no number to
        // compare against.
        var catalog = Catalog(
            P("platforms/android-36"), P("platforms/android-CANARY"), P("platforms/android-35"));

        Assert.Equal("CANARY", catalog.Find()[0].ApiLabel);
        Assert.Equal(["CANARY", "36", "35"], catalog.ApiLabels.ToArray());
    }

    [Fact]
    public void Categories_lead_with_the_ones_people_actually_want()
    {
        // Alphabetical order would open the list on add-ons — 24 packages for Android 3 to 24 — and bury
        // platforms in the middle.
        var catalog = Catalog(
            P("add-ons/addon-google_apis-google-10"), P("platforms/android-36"),
            P("system-images/android-36/google_apis/x86_64"), P("build-tools/35.0.0"));

        Assert.Equal(["platforms", "system-images", "build-tools", "add-ons"], catalog.Categories);
        Assert.Equal("platforms", catalog.Find()[0].Category);
    }

    [Fact]
    public void The_two_essential_packages_lead_the_whole_list()
    {
        // platform-tools provides adb and emulator runs the AVDs, so someone who has just installed the
        // CLI needs both before anything else. Ranked below platforms they sat under 311 system images.
        var catalog = Catalog(
            P("system-images/android-36/google_apis/x86_64"), P("platforms/android-36"),
            P("build-tools/35.0.0"), P("emulator"), P("platform-tools"));

        Assert.Equal(["platform-tools", "emulator"], catalog.Find().Take(2).Select(p => p.Path).ToArray());
        Assert.Equal(
            ["platform-tools", "emulator", "platforms", "system-images", "build-tools"],
            catalog.Categories);
    }

    [Fact]
    public void They_still_lead_in_a_real_catalogue()
    {
        // The synthetic case above has five packages; the real one has ~600 and every category present.
        var found = RealCatalog().Find();

        Assert.Equal(["platform-tools", "emulator"], found.Take(2).Select(p => p.Path).ToArray());
    }

    [Fact]
    public void Only_platform_tools_and_the_emulator_are_essential()
    {
        // The tag has to stay scarce to mean anything — a platform and a system image are needed for a
        // particular device, but which ones depends on what's being built.
        var essential = RealCatalog().Find().Where(p => p.IsEssential).Select(p => p.Path).ToArray();

        Assert.Equal(["platform-tools", "emulator"], essential);
    }

    // --- Filtering ---

    [Fact]
    public void Filters_select_the_right_packages()
    {
        var catalog = Catalog(
            P("emulator", installed: true),
            P("platform-tools", "37.0.0", installed: true, available: "37.1.0"),
            P("platforms/android-36"));

        Assert.Equal(3, catalog.Find().Count);
        Assert.Equal(2, catalog.Find(filter: SdkFilter.Installed).Count);
        Assert.Single(catalog.Find(filter: SdkFilter.NotInstalled));

        var updatable = Assert.Single(catalog.Find(filter: SdkFilter.Updatable));
        Assert.Equal("platform-tools", updatable.Path);
    }

    [Fact]
    public void Filters_by_category_and_api_level()
    {
        var catalog = Catalog(
            P("platforms/android-36"), P("platforms/android-35"),
            P("system-images/android-36/google_apis/x86_64"));

        Assert.Equal(2, catalog.Find(category: "platforms").Count);
        Assert.Equal(2, catalog.Find(apiLabel: "36").Count);
        Assert.Single(catalog.Find(category: "platforms", apiLabel: "36"));
    }

    [Fact]
    public void Category_and_api_matching_is_case_insensitive()
    {
        var catalog = Catalog(P("platforms/android-CANARY"));

        Assert.Single(catalog.Find(category: "PLATFORMS", apiLabel: "canary"));
    }

    // --- Search ---

    [Fact]
    public void Search_matches_the_path_and_the_description()
    {
        var catalog = Catalog(
            P("system-images/android-36/google_apis_playstore/x86_64", description: "Google Play Intel x86_64 Atom System Image"),
            P("platforms/android-36", description: "Android SDK Platform 36"));

        Assert.Single(catalog.Find("playstore"));       // path only
        Assert.Single(catalog.Find("Atom"));            // description only
        Assert.Equal(2, catalog.Find("android-36").Count);
    }

    [Fact]
    public void Every_search_term_must_match_so_more_words_narrow_the_results()
    {
        var catalog = Catalog(
            P("system-images/android-36/google_apis_playstore/x86_64", description: "Google Play Intel x86_64"),
            P("system-images/android-35/google_apis_playstore/x86_64", description: "Google Play Intel x86_64"),
            P("system-images/android-36/google_apis/arm64-v8a", description: "Google APIs ARM 64 v8a"));

        Assert.Equal(3, catalog.Find("android").Count);
        Assert.Equal(2, catalog.Find("android playstore").Count);
        Assert.Single(catalog.Find("android-36 playstore"));
    }

    [Fact]
    public void An_id_written_with_the_old_semicolons_finds_the_package()
    {
        // sdkmanager wrote "system-images;android-36;google_apis;x86_64". Anyone migrating has those ids
        // in scripts and CI configs — and the CLI's own download output still prints them that way.
        var catalog = Catalog(
            P("system-images/android-36/google_apis/x86_64"),
            P("platforms/android-36"));

        Assert.Single(catalog.Find("system-images;android-36;google_apis;x86_64"));
        Assert.Single(catalog.Find("android-36;google_apis"));      // a fragment works too
        Assert.Equal(2, catalog.Find("android-36").Count);          // and the new spelling is untouched
    }

    [Fact]
    public void The_old_and_new_separators_find_exactly_the_same_thing()
    {
        var catalog = RealCatalog();

        Assert.Equal(
            catalog.Find("system-images/android-36/google_apis").Select(p => p.Path),
            catalog.Find("system-images;android-36;google_apis").Select(p => p.Path));
    }

    [Fact]
    public void A_semicolon_that_isnt_a_separator_still_matches_itself()
    {
        // Both spellings are tried rather than the term being rewritten, so a literal ";" isn't lost.
        var catalog = Catalog(P("build-tools/35.0.0", description: "Build-Tools; the compiler suite"));

        Assert.Single(catalog.Find("Tools;"));
    }

    [Fact]
    public void Search_is_case_insensitive_and_ignores_stray_spacing()
    {
        var catalog = Catalog(P("platforms/android-36", description: "Android SDK Platform 36"));

        Assert.Single(catalog.Find("  ANDROID   platform  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_search_matches_everything(string? search)
    {
        var catalog = Catalog(P("emulator"), P("platform-tools"));

        Assert.Equal(2, catalog.Find(search).Count);
    }

    [Fact]
    public void A_search_matching_nothing_returns_nothing()
        => Assert.Empty(Catalog(P("emulator")).Find("nonexistent-package-xyz"));

    // --- Grouping ---

    [Fact]
    public void Grouping_splits_by_category_then_api_level()
    {
        var catalog = Catalog(
            P("system-images/android-36/google_apis/x86_64"),
            P("system-images/android-36/google_apis/arm64-v8a"),
            P("system-images/android-35/google_apis/x86_64"),
            P("build-tools/35.0.0"));

        var groups = catalog.Grouped();

        Assert.Equal(3, groups.Count);
        Assert.Equal("system-images · API 36", groups[0].Title);
        Assert.Equal(2, groups[0].Packages.Count);
        Assert.Equal("system-images · API 35", groups[1].Title);
        // No API level, so no "· API" suffix to invent.
        Assert.Equal("build-tools", groups[2].Title);
    }

    [Fact]
    public void A_group_summarises_what_is_installed_and_updatable()
    {
        var catalog = Catalog(
            P("system-images/android-36/google_apis/x86_64", installed: true, available: "8.0.0"),
            P("system-images/android-36/google_apis/arm64-v8a", installed: true),
            P("system-images/android-36/default/x86_64"));

        var group = Assert.Single(catalog.Grouped());

        Assert.Equal(2, group.InstalledCount);
        Assert.Equal(1, group.UpdatableCount);
        Assert.Equal("2 of 3 installed, 1 updatable", group.Summary);
    }

    [Fact]
    public void A_group_with_nothing_updatable_says_so_briefly()
    {
        var group = Assert.Single(Catalog(P("emulator", installed: true)).Grouped());

        Assert.Equal("1 of 1 installed", group.Summary);
    }

    [Fact]
    public void Grouping_respects_the_filters()
    {
        var catalog = Catalog(
            P("system-images/android-36/google_apis/x86_64", installed: true),
            P("system-images/android-36/google_apis/arm64-v8a"),
            P("system-images/android-35/google_apis/x86_64"));

        var group = Assert.Single(catalog.Grouped(filter: SdkFilter.Installed));
        Assert.Equal("system-images · API 36", group.Title);
        Assert.Single(group.Packages);
    }

    // --- Whether a category is split by API level at all ---

    [Fact]
    public void A_category_with_one_package_per_api_is_not_split_by_api()
    {
        // platforms and sources are one-package-per-API by nature. Splitting them yields 52 headers above
        // 52 single rows, which is noise and pushes everything else off the screen.
        var catalog = Catalog(
            P("platforms/android-36"), P("platforms/android-35"), P("platforms/android-34"));

        var group = Assert.Single(catalog.Grouped());

        Assert.Equal("platforms", group.Title);
        Assert.Null(group.ApiLabel);
        Assert.Equal(3, group.Packages.Count);
    }

    [Fact]
    public void The_rows_inside_an_unsplit_category_still_run_newest_first()
    {
        var catalog = Catalog(
            P("platforms/android-35"), P("platforms/android-CANARY"), P("platforms/android-36"));

        var group = Assert.Single(catalog.Grouped());

        Assert.Equal(["CANARY", "36", "35"], group.Packages.Select(p => p.ApiLabel!).ToArray());
    }

    [Fact]
    public void A_category_with_several_packages_per_api_is_split()
    {
        // system-images is the opposite case: variant × ABI means many packages per level, and it's
        // unusable without the split.
        var catalog = Catalog(
            P("system-images/android-36/google_apis/x86_64"),
            P("system-images/android-36/google_apis/arm64-v8a"),
            P("system-images/android-35/google_apis/x86_64"));

        var groups = catalog.Grouped();

        Assert.Equal(2, groups.Count);
        Assert.Equal("system-images · API 36", groups[0].Title);
        Assert.Equal("system-images · API 35", groups[1].Title);
    }

    [Fact]
    public void The_grouping_shape_doesnt_change_as_the_user_searches()
    {
        // Decided from the whole catalogue, not the filtered results — otherwise the list would
        // reorganise itself mid-search, which is disorienting.
        var catalog = Catalog(
            P("system-images/android-36/google_apis/x86_64", description: "Google APIs"),
            P("system-images/android-36/google_apis/arm64-v8a", description: "Google APIs"),
            P("system-images/android-35/google_apis/x86_64", description: "Google APIs"));

        // This search leaves one package per API level, which on its own would look "unsplittable".
        var groups = catalog.Grouped("x86_64");

        Assert.Equal(2, groups.Count);
        Assert.Equal("system-images · API 36", groups[0].Title);
    }

    // --- Against the real catalogue ---

    [Fact]
    public void Every_package_in_the_real_catalogue_lands_in_exactly_one_group()
    {
        var catalog = RealCatalog();

        var groups = catalog.Grouped();

        Assert.Equal(catalog.Packages.Count, groups.Sum(g => g.Packages.Count));
        Assert.Equal(catalog.Packages.Count, groups.SelectMany(g => g.Packages).Select(p => p.Path).Distinct().Count());
    }

    [Fact]
    public void The_real_catalogue_groups_into_small_sections_rather_than_one_huge_list()
    {
        // ~600 packages flat is unusable. Grouping by category and API level cuts it to ~150 sections,
        // and the search and filters narrow from there.
        var catalog = RealCatalog();

        var groups = catalog.Grouped();

        // Splitting only the categories that benefit keeps this well under one-header-per-package.
        Assert.InRange(groups.Count, 15, 80);

        // Sections are dominated by the API-less categories that are legitimately one section each —
        // build-tools has ~83 versions, ndk ~44 — and even those are a fraction of the whole catalogue.
        Assert.All(groups, g => Assert.True(g.Packages.Count < catalog.Packages.Count / 4,
            $"group “{g.Title}” holds {g.Packages.Count} of {catalog.Packages.Count} packages"));
    }

    [Fact]
    public void The_real_catalogue_opens_on_the_two_essentials_then_platforms()
    {
        var groups = RealCatalog().Grouped();

        // One row each, so they cost nothing at the top and are the first thing a fresh setup needs.
        Assert.Equal(["platform-tools", "emulator"], groups.Take(2).Select(g => g.Category).ToArray());
        Assert.All(groups.Take(2), g => Assert.Single(g.Packages));

        Assert.Equal("platforms", groups[2].Category);
    }

    [Fact]
    public void The_real_catalogues_platforms_are_a_single_unsplit_section()
    {
        var platforms = Assert.Single(RealCatalog().Grouped(), g => g.Category == "platforms");

        // One package per API level, so no per-API split — the row's own name carries the level.
        Assert.Null(platforms.ApiLabel);
        Assert.Equal("platforms", platforms.Title);
    }

    [Fact]
    public void The_real_catalogues_platforms_run_newest_to_oldest_with_codenames_first()
    {
        var platforms = Assert.Single(RealCatalog().Grouped(category: "platforms"));

        var numbered = platforms.Packages.Where(p => p.ApiOrder is not null).Select(p => p.ApiOrder!.Value).ToArray();

        Assert.NotEmpty(numbered);
        Assert.Equal(numbered.OrderByDescending(x => x).ToArray(), numbered);

        // Every codename sits above every numbered level.
        var firstNumbered = platforms.Packages.ToList().FindIndex(p => p.ApiOrder is not null);
        Assert.All(platforms.Packages.Take(firstNumbered), p => Assert.Null(p.ApiOrder));
    }

    [Fact]
    public void The_real_catalogues_system_images_are_split_per_api_level()
    {
        var groups = RealCatalog().Grouped(category: "system-images");

        Assert.True(groups.Count > 20, $"expected one group per API level, got {groups.Count}");
        Assert.All(groups, g => Assert.NotNull(g.ApiLabel));
    }

    [Fact]
    public void Searching_the_real_catalogue_for_a_playstore_image_finds_it()
    {
        var results = RealCatalog().Find("36 playstore x86_64", category: "system-images");

        Assert.NotEmpty(results);
        Assert.All(results, p =>
        {
            Assert.Equal("x86_64", p.Abi);
            Assert.Contains("playstore", p.Variant!);
        });
    }

    [Fact]
    public void The_real_catalogue_reports_a_sensible_installed_count()
    {
        var catalog = RealCatalog();

        Assert.InRange(catalog.InstalledCount, 1, 50);
        Assert.Equal(catalog.InstalledCount, catalog.Find(filter: SdkFilter.Installed).Count);
    }
}
