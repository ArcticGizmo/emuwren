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

    const string Source = @"ANDROID_HOME=C:\sdk";

    [Fact]
    public void A_cold_cache_is_a_miss()
        => Assert.Null(_cache.Read(Location, Source));

    [Fact]
    public void Round_trips_what_was_written()
    {
        _cache.Write(Location, Info, Source);

        Assert.Equal(Info, _cache.Read(Location, Source));
    }

    [Fact]
    public void A_changed_executable_misses()
    {
        _cache.Write(Location, Info, Source);

        // A winget update rewrites the launcher: different length (and time), so the key no longer matches.
        File.WriteAllText(_exe, "a newer, longer launcher payload");

        Assert.Null(_cache.Read(Location, Source));
    }

    [Fact]
    public void A_different_path_misses()
    {
        _cache.Write(Location, Info, Source);

        Assert.Null(_cache.Read(new AndroidCliLocation(Path.Combine(_root, "other.exe"), CliDiscovery.Path), Source));
    }

    [Fact]
    public void A_different_sdk_source_misses()
    {
        // The reported sdk: path follows ANDROID_HOME, which can move without the launcher changing at all.
        _cache.Write(Location, Info, Source);

        Assert.Null(_cache.Read(Location, @"ANDROID_HOME=D:\Android\Sdk"));
        Assert.Null(_cache.Read(Location, ""));
        Assert.Null(_cache.Read(Location, @"--sdk=E:\sdk"));
    }

    [Fact]
    public void An_entry_from_before_the_sdk_source_was_keyed_reads_as_a_miss()
    {
        // A version-1 file has no SdkSource, so it can't say which ANDROID_HOME its path came from.
        var exe = new FileInfo(_exe);
        File.WriteAllText(new EmuwrenPaths(_root).CliInfoCacheFile,
            $$"""{"Version":1,"ExePath":{{System.Text.Json.JsonSerializer.Serialize(_exe)}},"ExeTicks":{{exe.LastWriteTimeUtc.Ticks}},"ExeLength":{{exe.Length}},"SdkPath":"C:\\sdk"}""");

        Assert.Null(_cache.Read(Location, Source));
    }

    [Fact]
    public void A_missing_executable_is_never_cached()
    {
        var ghost = new AndroidCliLocation(Path.Combine(_root, "nope.exe"), CliDiscovery.Path);

        _cache.Write(ghost, Info, Source);
        Assert.Null(_cache.Read(ghost, Source));
    }

    [Fact]
    public void Clear_drops_the_entry()
    {
        _cache.Write(Location, Info, Source);
        _cache.Clear();

        Assert.Null(_cache.Read(Location, Source));
    }

    [Fact]
    public void A_not_found_location_reads_as_a_miss()
        => Assert.Null(_cache.Read(AndroidCliLocation.Missing, Source));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }
}
