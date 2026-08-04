using Emuwren.App;
using Emuwren.App.ViewModels;
using Emuwren.Core.Processes;
using Emuwren.Core.Sdk;
using Emuwren.Core.Settings;

namespace Emuwren.Tests.App;

/// <summary>
/// The SDK page's cache-first load, against a temp store. Nothing shells out — the runner is a recording
/// fake — and the cache lives under the temp root, never the real <c>%LOCALAPPDATA%\emuwren</c>.
/// </summary>
public class SdkViewModelTests
{
    const string ToolsDir = @"C:\tools";
    const string Exe = @"C:\tools\android.exe";

    static string Listing(params string[] installed)
        => "Installed packages:\n"
         + string.Join("", installed.Select(p => $"  {p}     1.0.0   Something\n"))
         + "Available packages:\n"
         + "  platforms/android-36     2.0.0   Android SDK Platform 36\n";

    /// <param name="cliPresent">False models the CLI being missing, so the fetch fails.</param>
    static (SdkViewModel Vm, AppServices Services, TempStore Store) Build(
        TempStore? existing = null, string? listing = null, bool cliPresent = true)
    {
        var store = existing ?? new TempStore();
        var probe = new FakeFileProbe();
        if (cliPresent) probe.WithFile(Exe);

        var services = new AppServices(
            store.Root,
            new RecordingProcessRunner
            {
                Default = new ProcessResult("", [], 0, listing ?? Listing("emulator"), ""),
            },
            new FakeEnvironmentEditor().WithPath(ToolsDir),
            probe,
            avdRoot: Path.Combine(store.Root, "avd"));

        return (new SdkViewModel(services, new Navigator()), services, store);
    }

    /// <summary>Activate the page and wait for its load to settle.</summary>
    static async Task Open(SdkViewModel vm)
    {
        vm.IsActive = true;
        await Settle(vm);
    }

    static async Task Settle(SdkViewModel vm)
    {
        for (var i = 0; i < 400 && vm.IsLoading; i++) await Task.Delay(10);
        Assert.False(vm.IsLoading, "the page never finished loading");
    }

    /// <summary>Backdate the on-disk cache past <see cref="SdkViewModel.FreshFor"/> so the next open treats
    /// it as stale and refreshes behind it, rather than trusting it as-is.</summary>
    static void Stale(AppServices services, SdkChannel channel = SdkChannel.Stable)
    {
        var cached = services.SdkCache.Read(channel, null);
        Assert.NotNull(cached);
        services.SdkCache.Write(cached!.Catalog, channel, null,
            DateTimeOffset.Now - SdkViewModel.FreshFor - TimeSpan.FromMinutes(1));
    }

    // --- Writing the cache ---

    [Fact]
    public async Task A_successful_load_caches_what_it_read()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            await Open(vm);

            Assert.True(vm.HasCatalog);
            Assert.True(File.Exists(store.Paths.SdkCacheFile));
            Assert.NotNull(services.SdkCache.Read(SdkChannel.Stable, null));
        }
    }

    [Fact]
    public async Task A_failed_load_caches_nothing()
    {
        var (vm, _, store) = Build(cliPresent: false);
        using (store)
        {
            await Open(vm);

            Assert.False(vm.HasCatalog);
            Assert.False(File.Exists(store.Paths.SdkCacheFile));
        }
    }

    // --- Reading it back ---

    [Fact]
    public async Task A_second_visit_shows_the_cached_list_even_though_the_cli_has_gone()
    {
        // The point of the cache: something on screen immediately. Modelled here by removing the CLI, so
        // the only way rows can appear is off disk.
        using var store = new TempStore();

        var (first, _, _) = Build(store, Listing("emulator", "platform-tools"));
        await Open(first);
        Assert.True(first.HasCatalog);

        var (second, _, _) = Build(store, cliPresent: false);
        await Open(second);

        Assert.True(second.HasCatalog);
        Assert.Contains(second.Rows.OfType<SdkPackageRowViewModel>(), r => r.Path == "platform-tools");
    }

    [Fact]
    public async Task A_refresh_that_fails_over_a_cached_list_keeps_the_list_and_says_so()
    {
        using var store = new TempStore();

        var (first, firstServices, _) = Build(store);
        await Open(first);
        Stale(firstServices); // force the second open to actually attempt a refresh

        var (second, _, _) = Build(store, cliPresent: false);
        await Open(second);

        // Still usable, and honest about what it's showing.
        Assert.True(second.HasCatalog);
        Assert.NotEmpty(second.Rows);
        Assert.True(second.MessageIsError);
        Assert.Contains("last one Emuwren read", second.Message);
        Assert.Contains("cached", second.Summary);
        Assert.Contains("couldn't refresh", second.Summary);
    }

    [Fact]
    public async Task A_refresh_that_works_drops_the_cached_label()
    {
        using var store = new TempStore();

        var (first, firstServices, _) = Build(store);
        await Open(first);
        Stale(firstServices); // otherwise the recent cache is trusted and never refreshed

        var (second, _, _) = Build(store);
        await Open(second);

        Assert.DoesNotContain("cached", second.Summary);
        Assert.False(second.MessageIsError);
    }

    // --- Freshness gating ---

    [Fact]
    public async Task A_fresh_cache_is_shown_without_re_reading_the_cli()
    {
        using var store = new TempStore();

        var (first, _, _) = Build(store);
        await Open(first);

        // Opening again moments later must trust the just-written cache and not shell out at all.
        var (second, services, _) = Build(store);
        await Open(second);

        Assert.Empty(((RecordingProcessRunner)services.Runner).Calls);
        Assert.True(second.HasCatalog);
        Assert.Contains("cached", second.Summary);
        Assert.False(second.MessageIsError);
    }

    [Fact]
    public async Task A_stale_cache_is_refreshed_when_the_page_opens()
    {
        using var store = new TempStore();

        var (first, firstServices, _) = Build(store);
        await Open(first);
        Stale(firstServices);

        var (second, services, _) = Build(store);
        await Open(second);

        // Stale enough to be worth re-reading: the CLI was asked, and a good refresh dropped the label.
        Assert.NotEmpty(((RecordingProcessRunner)services.Runner).Calls);
        Assert.DoesNotContain("cached", second.Summary);
    }

    // --- When a cache doesn't apply ---

    [Fact]
    public async Task A_cache_from_another_channel_is_not_shown()
    {
        using var store = new TempStore();

        var (first, services, _) = Build(store);
        await Open(first);

        // Switch channel, then open with no CLI: the stable cache must not be offered as canary.
        var settings = services.Settings.Get();
        settings.Channel = SdkChannel.Canary;
        services.Settings.Save(settings);

        var (second, _, _) = Build(store, cliPresent: false);
        await Open(second);

        Assert.False(second.HasCatalog);
    }

    [Fact]
    public async Task Refresh_ignores_the_cache_and_fails_loudly_when_the_cli_has_gone()
    {
        // Explicit refresh means "ask the CLI"; with no catalogue loaded there's nothing to fall back on.
        using var store = new TempStore();

        var (vm, _, _) = Build(store, cliPresent: false);
        await vm.RefreshCommand.ExecuteAsync(null);
        await Settle(vm);

        Assert.False(vm.HasCatalog);
        Assert.True(vm.MessageIsError);
    }

    // --- Default filter ---

    [Fact]
    public async Task Opens_on_the_installed_filter_when_something_is_installed()
    {
        var (vm, _, store) = Build(); // the default listing has "emulator" installed
        using (store)
        {
            await Open(vm);

            Assert.Equal(SdkFilter.Installed, vm.Filter);
            Assert.True(vm.FilterInstalled);
        }
    }

    [Fact]
    public async Task Opens_on_all_when_nothing_is_installed()
    {
        var (vm, _, store) = Build(listing: Listing()); // no installed packages
        using (store)
        {
            await Open(vm);

            Assert.Equal(SdkFilter.All, vm.Filter);
        }
    }

    [Fact]
    public async Task The_installed_default_is_applied_once_not_on_every_refresh()
    {
        var (vm, _, store) = Build();
        using (store)
        {
            await Open(vm);
            Assert.Equal(SdkFilter.Installed, vm.Filter);

            vm.Filter = SdkFilter.All; // the user's own choice
            await vm.RefreshCommand.ExecuteAsync(null);
            await Settle(vm);

            Assert.Equal(SdkFilter.All, vm.Filter); // a refresh doesn't re-apply the default
        }
    }

    [Fact]
    public async Task Opening_the_page_twice_does_not_reload_it()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            await Open(vm);
            var calls = ((RecordingProcessRunner)services.Runner).Calls.Count;

            vm.IsActive = false;
            await Open(vm);

            Assert.Equal(calls, ((RecordingProcessRunner)services.Runner).Calls.Count);
        }
    }
}
