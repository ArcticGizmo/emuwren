using Emuwren.Core.Cli;
using Emuwren.Core.Processes;
using Emuwren.Core.Settings;
using Emuwren.Core.Store;

namespace Emuwren.Tests.Cli;

/// <summary>
/// The caching behaviour of <see cref="AndroidCliService.ReadInfo"/>: <c>android info</c> launches the CLI's
/// bundled JRE (~1s), so it's read once per executable and remembered. A real temp file stands in for
/// <c>android.exe</c>, because the cache keys on the executable's on-disk signature.
/// </summary>
public class AndroidCliServiceTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "emuwren-clisvc-" + Guid.NewGuid().ToString("N"));
    readonly string _exe;

    /// <summary>What the fake <c>android info</c> reports — mutable, so a test can move the version.</summary>
    string _version = "1.0.100";

    /// <summary>The effective <c>ANDROID_HOME</c> the runner hands the CLI — mutable, so a test can move it
    /// the way Home's fix or a hand edit does mid-session. The fake <c>android info</c> reports it back.</summary>
    string? _androidHome = @"C:\sdk";

    public AndroidCliServiceTests()
    {
        Directory.CreateDirectory(_root);
        _exe = Path.Combine(_root, "android.exe");
        File.WriteAllText(_exe, "launcher");
    }

    (AndroidCliService Service, RecordingProcessRunner Process) Build()
    {
        var probe = new FakeFileProbe().WithFile(_exe);
        var process = new RecordingProcessRunner();
        process.Responds((exe, args) => exe == _exe && args.Contains("info")
            ? new ProcessResult("", [], 0, $"sdk: {_androidHome ?? @"C:\default-sdk"}\nversion: {_version}\nlauncher_version: {_version}\n", "")
            : null);

        CliSearchContext Context() => new(null, [_root], @"C:\nope", @"C:\nope");
        var locator = new AndroidCliLocator(probe);
        var runner = new AndroidCliRunner(process, locator, new StubSettings(), Context, () => _androidHome);
        var cache = new CliInfoCache(new EmuwrenPaths(_root));

        return (new AndroidCliService(runner, new AndroidCliInstaller(process, probe, locator, Context), cache), process);
    }

    static int InfoCalls(RecordingProcessRunner process)
        => process.Calls.Count(c => c.ArgLine.Contains("info"));

    [Fact]
    public void The_first_read_runs_the_cli_and_the_second_is_served_from_cache()
    {
        var (service, process) = Build();

        var first = service.ReadInfo();
        var second = service.ReadInfo();

        Assert.Equal("1.0.100", first.Version);
        Assert.Equal(first, second);
        // The point of the cache: `android info` ran once, not twice.
        Assert.Equal(1, InfoCalls(process));
    }

    [Fact]
    public void Moving_android_home_invalidates_the_cached_sdk_path()
    {
        // Home's install step probes the reported SDK path. If ANDROID_HOME moves under the same launcher and
        // the old path is still served from cache, Home looks in the wrong folder and the step never ticks.
        var (service, process) = Build();
        Assert.Equal(@"C:\sdk", service.ReadInfo().SdkPath);

        _androidHome = @"D:\Android\Sdk";

        Assert.Equal(@"D:\Android\Sdk", service.ReadInfo().SdkPath);
        Assert.Equal(2, InfoCalls(process));
    }

    [Fact]
    public void Clearing_android_home_invalidates_the_cached_sdk_path_too()
    {
        var (service, _) = Build();
        Assert.Equal(@"C:\sdk", service.ReadInfo().SdkPath);

        _androidHome = null;

        Assert.Equal(@"C:\default-sdk", service.ReadInfo().SdkPath);
    }

    [Fact]
    public void A_missing_cli_reads_as_unknown_without_running_anything()
    {
        var probe = new FakeFileProbe(); // no android.exe anywhere
        var process = new RecordingProcessRunner();
        CliSearchContext Context() => new(null, [_root], @"C:\nope", @"C:\nope");
        var locator = new AndroidCliLocator(probe);
        var runner = new AndroidCliRunner(process, locator, new StubSettings(), Context);
        var service = new AndroidCliService(runner,
            new AndroidCliInstaller(process, probe, locator, Context), new CliInfoCache(new EmuwrenPaths(_root)));

        Assert.Equal(AndroidCliInfo.Unknown, service.ReadInfo());
        Assert.Empty(process.Calls);
    }

    [Fact]
    public void Update_reads_fresh_either_side_rather_than_trusting_the_cache()
    {
        var (service, process) = Build();

        // Prime the cache with the old version.
        Assert.Equal("1.0.100", service.ReadInfo().Version);

        // `android update` moves the payload to a new version under the same launcher — exactly the case
        // the cache's signature can't see.
        process.Responds((exe, args) =>
        {
            if (!args.Contains("update")) return null;
            _version = "1.0.200";
            return new ProcessResult("", [], 0, "updated", "");
        });

        var message = service.Update();

        // Update read both sides fresh: it saw the move despite the primed cache, and left the cache correct.
        Assert.Contains("1.0.100", message);
        Assert.Contains("1.0.200", message);
        Assert.Equal("1.0.200", service.ReadInfo().Version);
    }

    [Fact]
    public void Warm_launches_the_cli_so_a_later_command_is_hot()
    {
        var (service, process) = Build();

        Assert.False(service.HasLaunched);
        service.Warm();

        Assert.True(service.HasLaunched);
        // The warm-up is a plain `android info` — the cheapest thing that boots the JRE, and it refreshes
        // the info cache as a free bonus.
        Assert.Equal(1, InfoCalls(process));
    }

    [Fact]
    public void Warm_is_a_silent_no_op_when_the_cli_is_not_installed()
    {
        var probe = new FakeFileProbe(); // no android.exe anywhere
        var process = new RecordingProcessRunner();
        CliSearchContext Context() => new(null, [_root], @"C:\nope", @"C:\nope");
        var locator = new AndroidCliLocator(probe);
        var runner = new AndroidCliRunner(process, locator, new StubSettings(), Context);
        var service = new AndroidCliService(runner,
            new AndroidCliInstaller(process, probe, locator, Context), new CliInfoCache(new EmuwrenPaths(_root)));

        service.Warm(); // must not throw

        Assert.False(service.HasLaunched);
        Assert.Empty(process.Calls);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    /// <summary>Settings that never touch disk.</summary>
    sealed class StubSettings : ISettingsStore
    {
        readonly EmuwrenSettings _settings = new();
        public EmuwrenSettings Get() => _settings;
        public void Save(EmuwrenSettings settings) { }
    }
}
