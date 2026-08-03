using Emuwren.Core.Cli;
using Emuwren.Core.Store;

namespace Emuwren.Tests.Cli;

public class CliInfoCacheTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "emuwren-cliinfo-" + Guid.NewGuid().ToString("N"));
    readonly string _exe;
    readonly CliInfoCache _cache;

    public CliInfoCacheTests()
    {
        Directory.CreateDirectory(_root);
        _exe = Path.Combine(_root, "android.exe");
        File.WriteAllText(_exe, "launcher");
        _cache = new CliInfoCache(new EmuwrenPaths(_root));
    }

    AndroidCliLocation Location => new(_exe, CliDiscovery.Path);

    static AndroidCliInfo Info => new(@"C:\sdk", "1.0.100", "1.0.100");

    [Fact]
    public void A_cold_cache_is_a_miss()
        => Assert.Null(_cache.Read(Location));

    [Fact]
    public void Round_trips_what_was_written()
    {
        _cache.Write(Location, Info);

        Assert.Equal(Info, _cache.Read(Location));
    }

    [Fact]
    public void A_changed_executable_misses()
    {
        _cache.Write(Location, Info);

        // A winget update rewrites the launcher: different length (and time), so the key no longer matches.
        File.WriteAllText(_exe, "a newer, longer launcher payload");

        Assert.Null(_cache.Read(Location));
    }

    [Fact]
    public void A_different_path_misses()
    {
        _cache.Write(Location, Info);

        Assert.Null(_cache.Read(new AndroidCliLocation(Path.Combine(_root, "other.exe"), CliDiscovery.Path)));
    }

    [Fact]
    public void A_missing_executable_is_never_cached()
    {
        var ghost = new AndroidCliLocation(Path.Combine(_root, "nope.exe"), CliDiscovery.Path);

        _cache.Write(ghost, Info);
        Assert.Null(_cache.Read(ghost));
    }

    [Fact]
    public void Clear_drops_the_entry()
    {
        _cache.Write(Location, Info);
        _cache.Clear();

        Assert.Null(_cache.Read(Location));
    }

    [Fact]
    public void A_not_found_location_reads_as_a_miss()
        => Assert.Null(_cache.Read(AndroidCliLocation.Missing));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }
}
