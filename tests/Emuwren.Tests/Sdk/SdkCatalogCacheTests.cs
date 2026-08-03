using Emuwren.Core.Sdk;
using Emuwren.Core.Settings;

namespace Emuwren.Tests.Sdk;

/// <summary>
/// The on-disk package listing the SDK page opens with. Every test runs against a <see cref="TempStore"/>,
/// so none of them can read or write the real <c>%LOCALAPPDATA%\emuwren</c>.
/// </summary>
public class SdkCatalogCacheTests
{
    static SdkPackage P(string path, string version = "1.0.0", string description = "",
        bool installed = false, string? available = null)
        => SdkPackageParser.Describe(new SdkPackage(path, version, description, installed, available));

    static SdkCatalog Catalog(params SdkPackage[] packages) => new(packages);

    static SdkCatalog Sample() => Catalog(
        P("platform-tools", "37.0.0", "Android SDK Platform-Tools", installed: true, available: "37.1.0"),
        P("system-images/android-36/google_apis/x86_64", description: "Google APIs Intel x86_64 Atom System Image"),
        P("build-tools/35.0.0", "35.0.0", "Android SDK Build-Tools 35"));

    static readonly DateTimeOffset When = new(2026, 7, 28, 9, 0, 0, TimeSpan.Zero);

    // --- Round-tripping ---

    [Fact]
    public void Nothing_cached_reads_as_null()
    {
        using var store = new TempStore();

        Assert.Null(new SdkCatalogCache(store.Paths).Read(SdkChannel.Stable, null));
    }

    [Fact]
    public void A_written_catalogue_reads_back_whole()
    {
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, null, When);
        var read = cache.Read(SdkChannel.Stable, null);

        Assert.NotNull(read);
        Assert.Equal(When, read.FetchedAt);
        Assert.Equal(
            Sample().Packages.Select(p => p.Path),
            read.Catalog.Packages.Select(p => p.Path));
    }

    [Fact]
    public void The_clis_own_columns_survive_the_round_trip()
    {
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, null, When);
        var tools = cache.Read(SdkChannel.Stable, null)!.Catalog.Packages
            .Single(p => p.Path == "platform-tools");

        Assert.Equal("37.0.0", tools.Version);
        Assert.Equal("Android SDK Platform-Tools", tools.Description);
        Assert.True(tools.Installed);
        Assert.Equal("37.1.0", tools.AvailableVersion);
        Assert.True(tools.HasUpdate);
    }

    [Fact]
    public void Derived_facets_are_rebuilt_rather_than_trusted_from_the_file()
    {
        // Category, API level and the rest come from the path via the parser. Reading them back off disk
        // would let a file written by an older build contradict the current parser.
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, null, When);
        var image = cache.Read(SdkChannel.Stable, null)!.Catalog.Packages
            .Single(p => p.Path.StartsWith("system-images"));

        Assert.Equal("system-images", image.Category);
        Assert.Equal("36", image.ApiLabel);
        Assert.Equal(36, image.ApiLevel);
        Assert.Equal("google_apis", image.Variant);
        Assert.Equal("x86_64", image.Abi);
    }

    [Fact]
    public void A_cached_catalogue_still_groups_and_sorts()
    {
        // The whole point is that the page can render it, which means Grouped() has to work off it.
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, null, When);
        var groups = cache.Read(SdkChannel.Stable, null)!.Catalog.Grouped();

        Assert.Equal("platform-tools", groups[0].Category);
    }

    // --- When a cache doesn't count ---

    [Fact]
    public void A_cache_from_another_channel_is_not_used()
    {
        // A canary listing contains versions stable doesn't. Showing it as stable would be a lie.
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Canary, null, When);

        Assert.Null(cache.Read(SdkChannel.Stable, null));
        Assert.NotNull(cache.Read(SdkChannel.Canary, null));
    }

    [Fact]
    public void A_cache_from_another_sdk_is_not_used()
    {
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, @"D:\sdk-a", When);

        Assert.Null(cache.Read(SdkChannel.Stable, @"D:\sdk-b"));
        Assert.Null(cache.Read(SdkChannel.Stable, null));
        Assert.NotNull(cache.Read(SdkChannel.Stable, @"D:\sdk-a"));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", null)]
    [InlineData("  ", null)]
    public void No_override_spelled_two_ways_is_still_no_override(string? written, string? read)
    {
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, written, When);

        Assert.NotNull(cache.Read(SdkChannel.Stable, read));
    }

    [Fact]
    public void A_cache_from_an_older_schema_is_ignored()
    {
        using var store = new TempStore();
        File.WriteAllText(store.Paths.SdkCacheFile, $$"""
            {
              "Version": {{SdkCatalogCache.CurrentVersion - 1}},
              "Channel": 0,
              "SdkPath": null,
              "FetchedAt": "2026-07-28T09:00:00+00:00",
              "Packages": [ { "Path": "emulator", "Version": "1.0", "Description": "", "Installed": true, "AvailableVersion": null, "MoreVersions": 0 } ]
            }
            """);

        Assert.Null(new SdkCatalogCache(store.Paths).Read(SdkChannel.Stable, null));
    }

    [Fact]
    public void A_mangled_cache_reads_as_no_cache_rather_than_throwing()
    {
        // It exists to save a few seconds; it must never be able to stop the page loading.
        using var store = new TempStore();
        File.WriteAllText(store.Paths.SdkCacheFile, "{ this is not json");

        Assert.Null(new SdkCatalogCache(store.Paths).Read(SdkChannel.Stable, null));
    }

    [Fact]
    public void An_empty_catalogue_is_not_cached_back()
    {
        // "You own no packages" is exactly the wrong thing to render from a cache.
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Catalog(), SdkChannel.Stable, null, When);

        Assert.Null(cache.Read(SdkChannel.Stable, null));
    }

    [Fact]
    public void Clearing_removes_it()
    {
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, null, When);
        cache.Clear();

        Assert.Null(cache.Read(SdkChannel.Stable, null));
        cache.Clear();  // and clearing twice is not an error
    }

    [Fact]
    public void Writing_twice_keeps_the_second_one()
    {
        using var store = new TempStore();
        var cache = new SdkCatalogCache(store.Paths);

        cache.Write(Sample(), SdkChannel.Stable, null, When);
        cache.Write(Catalog(P("emulator")), SdkChannel.Stable, null, When.AddHours(1));

        var read = cache.Read(SdkChannel.Stable, null)!;
        Assert.Equal(["emulator"], read.Catalog.Packages.Select(p => p.Path));
        Assert.Equal(When.AddHours(1), read.FetchedAt);
    }

    // --- How old it reads ---

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(30, "just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(60 * 20, "20 minutes ago")]
    [InlineData(60 * 60, "1 hour ago")]
    [InlineData(60 * 60 * 5, "5 hours ago")]
    [InlineData(60 * 60 * 24, "1 day ago")]
    [InlineData(60 * 60 * 24 * 9, "9 days ago")]
    public void The_age_reads_as_a_person_would_say_it(int elapsedSeconds, string expected)
    {
        var cached = new CachedSdkCatalog(Sample(), When);

        Assert.Equal(expected, cached.Age(When.AddSeconds(elapsedSeconds)));
    }

    [Fact]
    public void A_clock_that_went_backwards_does_not_report_a_negative_age()
    {
        var cached = new CachedSdkCatalog(Sample(), When);

        Assert.Equal("just now", cached.Age(When.AddHours(-3)));
    }
}
