using Emuwren.Core.Cli;
using Emuwren.Core.Processes;
using Emuwren.Core.Settings;

namespace Emuwren.Tests.Cli;

public class AndroidCliRunnerTests
{
    const string Exe = @"C:\tools\android.exe";

    /// <summary>
    /// A fixed search context. Tests must never fall through to the real environment — this machine
    /// genuinely has android.exe on its PATH, so a runner that read the process PATH would find it and
    /// the "not installed" case could never be tested.
    /// </summary>
    static CliSearchContext Context(params string[] pathDirs)
        => new(null, pathDirs, @"C:\nope\local", @"C:\nope\profile");

    static (AndroidCliRunner Runner, RecordingProcessRunner Process) Build(
        ProcessResult? result = null, EmuwrenSettings? settings = null)
    {
        var probe = new FakeFileProbe().WithFile(Exe);
        var process = new RecordingProcessRunner
        {
            Default = result ?? new ProcessResult("", [], 0, "", ""),
        };
        var runner = new AndroidCliRunner(process, new AndroidCliLocator(probe),
            new StubSettings(settings), () => Context(@"C:\tools"));
        return (runner, process);
    }

    [Fact]
    public void Runs_the_located_executable_with_the_given_arguments()
    {
        var (runner, process) = Build();

        runner.Run(["sdk", "list", "--all"]);

        var call = Assert.Single(process.Calls);
        Assert.Equal(Exe, call.Executable);
        Assert.Equal("sdk list --all", call.ArgLine);
    }

    [Fact]
    public void A_nonzero_exit_is_not_treated_as_failure()
    {
        // The load-bearing behaviour: a successful `android sdk list` exits 9. Anything that branched on
        // the exit code would report every listing as broken.
        var (runner, _) = Build(new ProcessResult("", [], 9,
            "Installed packages:\nemulator  36.6.11  Android Emulator\n", ""));

        var output = runner.Run(["sdk", "list"]);

        Assert.Equal(9, output.ExitCode);
        Assert.False(output.HasProblems);
        Assert.Equal(2, output.Lines.Count);
    }

    [Fact]
    public void The_analytics_noise_never_reaches_the_caller()
    {
        var (runner, _) = Build(new ProcessResult("", [], 0, "medium_phone\n",
            "Error: Failure publishing analytics, unable to connect to server\n" +
            "Error: (certificate_unknown) PKIX path building failed\n"));

        var output = runner.Run(["emulator", "list"]);

        Assert.False(output.HasProblems);
        Assert.Empty(output.Problems);
        Assert.Equal(["medium_phone"], output.Lines);
    }

    [Fact]
    public void A_real_diagnostic_does_reach_the_caller()
    {
        var (runner, _) = Build(new ProcessResult("", [], 1, "",
            "Error: Failure publishing analytics, unable to connect to server\n" +
            "Error: package platforms/android-99 not found\n"));

        var output = runner.Run(["sdk", "install", "platforms/android-99"]);

        Assert.True(output.HasProblems);
        Assert.Equal(["Error: package platforms/android-99 not found"], output.Problems);
    }

    [Fact]
    public void The_streamed_output_is_filtered_too()
    {
        var (runner, _) = Build(new ProcessResult("", [], 0,
            "Error: Failure publishing analytics, unable to connect to server\nDownloading…\n", ""));

        var streamed = new List<string>();
        runner.Run(["sdk", "install", "emulator"], onOutput: streamed.Add);

        // A progress checklist must never show the user a certificate error mid-download.
        Assert.Equal(["Downloading…"], streamed);
    }

    [Fact]
    public void The_sdk_override_is_passed_as_a_global_option_before_the_subcommand()
    {
        // The CLI's usage is `android [--sdk=PARAM] [COMMAND]`; passing --sdk after the subcommand is
        // rejected as an unknown option.
        var (runner, process) = Build(settings: new EmuwrenSettings { SdkPathOverride = @"D:\sdk" });

        runner.Run(["sdk", "list"]);

        Assert.Equal(@"--sdk=D:\sdk sdk list", process.Calls[0].ArgLine);
    }

    [Fact]
    public void No_override_means_no_sdk_flag_so_the_cli_uses_android_home()
    {
        var (runner, process) = Build();

        runner.Run(["info"]);

        Assert.Equal("info", process.Calls[0].ArgLine);
    }

    [Fact]
    public void Every_call_gets_the_current_android_home_not_the_one_emuwren_launched_with()
    {
        // The child inherits Emuwren's environment block, frozen at launch. Reading ANDROID_HOME afresh per
        // call is what keeps the CLI installing into the SDK that Home then probes.
        var home = @"C:\first";
        var process = new RecordingProcessRunner();
        var runner = new AndroidCliRunner(process, new AndroidCliLocator(new FakeFileProbe().WithFile(Exe)),
            new StubSettings(null), () => Context(@"C:\tools"), () => home);

        runner.Run(["sdk", "install", "platform-tools"]);
        home = @"D:\moved";
        runner.Run(["sdk", "install", "emulator"]);

        Assert.Equal(@"C:\first", process.Calls[0].Env("ANDROID_HOME"));
        Assert.Equal(@"D:\moved", process.Calls[1].Env("ANDROID_HOME"));
    }

    [Fact]
    public void A_cleared_android_home_is_removed_from_the_child_rather_than_inherited()
    {
        var process = new RecordingProcessRunner();
        var runner = new AndroidCliRunner(process, new AndroidCliLocator(new FakeFileProbe().WithFile(Exe)),
            new StubSettings(null), () => Context(@"C:\tools"), () => null);

        runner.Run(["info"]);

        // Empty means "remove" to the process runner — see ProcessRunnerTests.
        Assert.Equal("", process.Calls[0].Env("ANDROID_HOME"));
    }

    [Fact]
    public void The_sdk_source_names_what_the_cli_will_resolve_its_sdk_from()
    {
        string? home = @"C:\sdk";
        var settings = new EmuwrenSettings();
        var runner = new AndroidCliRunner(new RecordingProcessRunner(),
            new AndroidCliLocator(new FakeFileProbe().WithFile(Exe)),
            new StubSettings(settings), () => Context(@"C:\tools"), () => home);

        Assert.Equal(@"ANDROID_HOME=C:\sdk", runner.SdkSource());

        home = null;
        Assert.Equal("", runner.SdkSource());

        // --sdk beats ANDROID_HOME in the CLI, so it does here too.
        home = @"C:\sdk";
        settings.SdkPathOverride = @"E:\sdk";
        Assert.Equal(@"--sdk=E:\sdk", runner.SdkSource());
    }

    [Fact]
    public void Running_without_a_cli_throws_a_legible_error()
    {
        var runner = new AndroidCliRunner(
            new RecordingProcessRunner(),
            new AndroidCliLocator(new FakeFileProbe()),
            new StubSettings(null),
            () => Context(@"C:\nothing-here"));

        var ex = Assert.Throws<AndroidCliMissingException>(() => runner.Run(["info"]));
        Assert.Contains("isn't installed", ex.Message);
    }

    [Fact]
    public void The_runner_reports_a_launch_only_once_the_cli_has_actually_run()
    {
        var (runner, _) = Build();

        Assert.False(runner.HasLaunched);
        runner.Run(["info"]);
        Assert.True(runner.HasLaunched);
    }

    [Fact]
    public void A_missing_cli_is_not_counted_as_a_launch()
    {
        // Nothing spun up, so the JRE is no warmer than before — HasLaunched must stay false.
        var runner = new AndroidCliRunner(
            new RecordingProcessRunner(),
            new AndroidCliLocator(new FakeFileProbe()),
            new StubSettings(null),
            () => Context(@"C:\nothing-here"));

        Assert.Throws<AndroidCliMissingException>(() => runner.Run(["info"]));
        Assert.False(runner.HasLaunched);
    }

    /// <summary>Settings that never touch disk.</summary>
    sealed class StubSettings(EmuwrenSettings? settings) : ISettingsStore
    {
        readonly EmuwrenSettings _settings = settings ?? new EmuwrenSettings();
        public EmuwrenSettings Get() => _settings;
        public void Save(EmuwrenSettings settings) { }
    }
}
