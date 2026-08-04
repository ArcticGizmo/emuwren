using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;
using Emuwren.Core.Sdk;
using Emuwren.Core.Settings;
using Emuwren.Core.Store;

namespace Emuwren.Tests.Sdk;

public class SdkServiceTests
{
    const string Exe = @"C:\tools\android.exe";

    static CliSearchContext Context() => new(null, [@"C:\tools"], @"C:\nope", @"C:\nope");

    static (SdkService Service, RecordingProcessRunner Process) Build(
        string listing = "Installed packages:\nAvailable packages:\n",
        SdkChannel channel = SdkChannel.Stable,
        SdkPackageLocks? locks = null,
        AdbServerGuard? adbServer = null)
    {
        var probe = new FakeFileProbe().WithFile(Exe);
        var process = new RecordingProcessRunner
        {
            Default = new ProcessResult("", [], 0, listing, ""),
        };
        var settings = new StubSettings(new EmuwrenSettings { Channel = channel });
        var cli = new AndroidCliRunner(process, new AndroidCliLocator(probe), settings, Context);
        return (new SdkService(cli, settings, locks, adbServer), process);
    }

    /// <summary>An adb guard over <paramref name="processes"/>, sharing the CLI's process runner so the
    /// test can see whether kill-server was actually issued.</summary>
    static AdbServerGuard Guard(FakeProcessInspector processes, RecordingProcessRunner runner)
    {
        var probe = new FakeFileProbe().WithFile(Path.Combine(Sdk, "platform-tools", "adb.exe"));
        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        return new AdbServerGuard(runner, new SdkTools(new EnvironmentService(editor, probe), probe), processes);
    }

    const string Sdk = @"C:\sdk";

    /// <summary>A lock check that sees <paramref name="running"/> living inside the SDK.</summary>
    static SdkPackageLocks LocksWith(params (int Id, string Name, string Relative)[] running)
    {
        var probe = new FakeFileProbe();
        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var tools = new SdkTools(new EnvironmentService(editor, probe), probe);

        var inspector = new FakeProcessInspector();
        foreach (var (id, name, relative) in running)
            inspector.With(id, name, Path.Combine(Sdk, relative));

        return new SdkPackageLocks(
            new AdbServerGuard(new RecordingProcessRunner(), tools, inspector), tools);
    }

    static SdkPackageLocks AdbRunning() => LocksWith((48512, "adb", @"platform-tools\adb.exe"));

    /// <summary>A listing in which <paramref name="installed"/> are present and the rest are available.</summary>
    static string Listing(string[] installed, string[] available)
        => "Installed packages:\n"
         + string.Join("", installed.Select(p => $"  {p}     1.0.0   Something\n"))
         + "Available packages:\n"
         + string.Join("", available.Select(p => $"  {p}     1.0.0   Something\n"));

    [Fact]
    public void Listing_packages_scrapes_the_system_image_api_levels_into_the_store()
    {
        var root = Path.Combine(Path.GetTempPath(), "emuwren-api-" + Guid.NewGuid().ToString("N"));
        try
        {
            var apiLevels = new ApiLevelStore(new EmuwrenPaths(root));
            var listing = Listing(
                installed: [],
                available:
                [
                    "system-images/android-35/google_apis/x86_64",
                    "system-images/android-33/google_apis/x86_64",
                    "platforms/android-30", // has an API level but no system image → excluded
                ]);

            var probe = new FakeFileProbe().WithFile(Exe);
            var process = new RecordingProcessRunner { Default = new ProcessResult("", [], 0, listing, "") };
            var settings = new StubSettings(new EmuwrenSettings());
            var cli = new AndroidCliRunner(process, new AndroidCliLocator(probe), settings, Context);
            var service = new SdkService(cli, settings, apiLevels: apiLevels);

            service.List();

            // Only system-image levels, newest first — the platform-only 30 doesn't appear.
            Assert.Equal(new[] { "35", "33" }, apiLevels.Read());
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void A_filtered_listing_does_not_overwrite_the_scraped_levels()
    {
        var root = Path.Combine(Path.GetTempPath(), "emuwren-api-" + Guid.NewGuid().ToString("N"));
        try
        {
            var apiLevels = new ApiLevelStore(new EmuwrenPaths(root));
            apiLevels.Write(["36", "35", "34"]); // a prior full fetch

            var listing = Listing(installed: [], available: ["system-images/android-33/google_apis/x86_64"]);
            var probe = new FakeFileProbe().WithFile(Exe);
            var process = new RecordingProcessRunner { Default = new ProcessResult("", [], 0, listing, "") };
            var settings = new StubSettings(new EmuwrenSettings());
            var cli = new AndroidCliRunner(process, new AndroidCliLocator(probe), settings, Context);
            var service = new SdkService(cli, settings, apiLevels: apiLevels);

            service.List(pattern: "android-33"); // a search, not a full listing

            // The earlier full list survives — a filtered query mustn't shrink it to one.
            Assert.Equal(new[] { "36", "35", "34" }, apiLevels.Read());
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // --- Listing ---

    [Fact]
    public void List_asks_for_the_whole_repository_by_default()
    {
        var (service, process) = Build();

        service.List();

        Assert.Equal("sdk list --all", process.Calls[0].ArgLine);
    }

    [Fact]
    public void List_can_be_narrowed_to_what_is_installed()
    {
        var (service, process) = Build();

        service.List(includeAvailable: false);

        Assert.Equal("sdk list", process.Calls[0].ArgLine);
    }

    [Fact]
    public void The_search_pattern_goes_last_because_it_is_positional()
    {
        var (service, process) = Build();

        service.List(pattern: "system-images*");

        Assert.Equal("sdk list --all system-images*", process.Calls[0].ArgLine);
    }

    [Theory]
    [InlineData(SdkChannel.Beta, "--beta")]
    [InlineData(SdkChannel.Canary, "--canary")]
    public void The_channel_flag_goes_on_the_subcommand(SdkChannel channel, string flag)
    {
        // Unlike --sdk, which is global and precedes the subcommand, these belong to `sdk list`.
        var (service, process) = Build(channel: channel);

        service.List();

        Assert.Equal($"sdk list --all {flag}", process.Calls[0].ArgLine);
    }

    [Fact]
    public void The_stable_channel_passes_no_flag()
    {
        var (service, process) = Build();

        service.List();

        Assert.DoesNotContain("--beta", process.Calls[0].ArgLine);
        Assert.DoesNotContain("--canary", process.Calls[0].ArgLine);
    }

    [Fact]
    public void An_exit_code_of_nine_still_yields_a_catalogue()
    {
        // A successful `android sdk list` really does exit 9.
        var probe = new FakeFileProbe().WithFile(Exe);
        var process = new RecordingProcessRunner
        {
            Default = new ProcessResult("", [], 9, Listing(["emulator"], ["platforms/android-36"]), ""),
        };
        var settings = new StubSettings(new EmuwrenSettings());
        var service = new SdkService(
            new AndroidCliRunner(process, new AndroidCliLocator(probe), settings, Context), settings);

        var catalog = service.List();

        Assert.Equal(2, catalog.Packages.Count);
        Assert.Equal(1, catalog.InstalledCount);
    }

    [Fact]
    public void Unrecognisable_output_throws_rather_than_reporting_an_empty_sdk()
    {
        var (service, _) = Build(listing: "something entirely unexpected\n");

        Assert.Throws<SdkListUnreadableException>(() => service.List());
    }

    // --- Installing ---

    [Fact]
    public void Install_runs_one_command_per_package()
    {
        // One call per package on purpose: a single bad package in a batch would otherwise take the whole
        // batch down, leaving the user unable to tell which one was at fault.
        var (service, process) = Build(Listing(["platforms/android-36", "emulator"], []));

        service.Install(["platforms/android-36", "emulator"]);

        var installs = process.Calls.Where(c => c.Arguments.Contains("install")).ToArray();
        Assert.Equal(2, installs.Length);
        Assert.Equal("sdk install platforms/android-36", installs[0].ArgLine);
        Assert.Equal("sdk install emulator", installs[1].ArgLine);
    }

    [Fact]
    public void A_successful_install_is_confirmed_by_relisting()
    {
        var (service, process) = Build(Listing(["platforms/android-36"], []));

        var result = service.Install(["platforms/android-36"]);

        Assert.True(result.Succeeded);
        Assert.Equal("Installed 1 package.", result.Message);
        // The verification listing is the proof, not the install command's exit code.
        Assert.Contains(process.Calls, c => c.ArgLine.StartsWith("sdk list"));
    }

    [Fact]
    public void An_install_the_cli_claims_worked_but_didnt_is_reported_as_failed()
    {
        // The behaviour the unreliable exit codes force: the package is still only "available"
        // afterwards, so despite a clean run the install did not happen.
        var (service, _) = Build(Listing([], ["platforms/android-36"]));

        var result = service.Install(["platforms/android-36"]);

        Assert.False(result.Succeeded);
        Assert.Contains("platforms/android-36", result.Failed.Keys);
        Assert.Contains("still isn't installed", result.Failed["platforms/android-36"]);
    }

    [Fact]
    public void A_real_diagnostic_fails_that_package_and_leaves_the_others_alone()
    {
        var probe = new FakeFileProbe().WithFile(Exe);
        var process = new RecordingProcessRunner();
        process.Responds((_, args) => args.Contains("platforms/android-99")
            ? new ProcessResult("", [], 1, "", "Error: package platforms/android-99 not found\n")
            : null);
        process.Default = new ProcessResult("", [], 0, Listing(["emulator"], ["platforms/android-99"]), "");

        var settings = new StubSettings(new EmuwrenSettings());
        var service = new SdkService(
            new AndroidCliRunner(process, new AndroidCliLocator(probe), settings, Context), settings);

        var result = service.Install(["emulator", "platforms/android-99"]);

        Assert.False(result.Succeeded);
        Assert.Single(result.Failed);
        Assert.Contains("not found", result.Failed["platforms/android-99"]);
        Assert.Contains("Installed 1 of 2", result.Message);
    }

    [Fact]
    public void Channel_flags_apply_to_an_install()
    {
        var (service, process) = Build(Listing(["platforms/android-36"], []), SdkChannel.Canary);

        service.Install(["platforms/android-36"]);

        Assert.Equal("sdk install platforms/android-36 --canary",
            process.Calls.First(c => c.Arguments.Contains("install")).ArgLine);
    }

    // --- Removing ---

    [Fact]
    public void Remove_runs_one_command_per_package_and_takes_no_channel_flag()
    {
        // `sdk remove` has no --beta/--canary; passing one would be rejected as an unknown option.
        var (service, process) = Build(Listing([], ["emulator"]), SdkChannel.Canary);

        service.Remove(["emulator"]);

        var remove = process.Calls.First(c => c.Arguments.Contains("remove"));
        Assert.Equal("sdk remove emulator", remove.ArgLine);
    }

    [Fact]
    public void A_successful_removal_is_confirmed_by_relisting()
    {
        var (service, _) = Build(Listing([], ["emulator"]));

        var result = service.Remove(["emulator"]);

        Assert.True(result.Succeeded);
        Assert.Equal("Removed 1 package.", result.Message);
    }

    [Fact]
    public void A_removal_that_left_the_package_installed_is_reported_as_failed()
    {
        var (service, _) = Build(Listing(["emulator"], []));

        var result = service.Remove(["emulator"]);

        Assert.False(result.Succeeded);
        Assert.Contains("still installed", result.Failed["emulator"]);
    }

    // --- Updating ---

    [Fact]
    public void Update_with_no_packages_updates_everything()
    {
        var (service, process) = Build();

        var result = service.Update();

        Assert.True(result.Succeeded);
        Assert.Equal("sdk update", process.Calls[0].ArgLine);
    }

    // --- Stopping adb first ---

    [Fact]
    public void Installing_stops_a_running_adb_server_before_touching_anything()
    {
        var adb = Path.Combine(Sdk, "platform-tools", "adb.exe");
        var processes = new FakeProcessInspector().With(48512, "adb", adb);

        var probe = new FakeFileProbe().WithFile(Exe);
        var runner = new RecordingProcessRunner { Default = new ProcessResult("", [], 0, Listing(["emulator"], []), "") };
        var settings = new StubSettings(new EmuwrenSettings());
        var cli = new AndroidCliRunner(runner, new AndroidCliLocator(probe), settings, Context);
        var service = new SdkService(cli, settings, null, Guard(processes, runner));

        service.Install(["emulator"]);

        // kill-server before the install, not after it.
        var kill = runner.Calls.FindIndex(c => c.ArgLine == "kill-server");
        var install = runner.Calls.FindIndex(c => c.ArgLine.Contains("sdk install"));
        Assert.True(kill >= 0, "adb kill-server was never issued");
        Assert.True(kill < install, "adb was stopped after the install rather than before it");
    }

    [Fact]
    public void A_stopped_adb_server_is_not_stopped_again()
    {
        // Status is read from the process list, so "is it running" costs nothing and starts nothing.
        var (service, process) = Build(Listing(["emulator"], []),
            adbServer: Guard(new FakeProcessInspector(), new RecordingProcessRunner()));

        service.Install(["emulator"]);

        Assert.DoesNotContain(process.Calls, c => c.ArgLine == "kill-server");
    }

    [Fact]
    public void The_adb_step_settles_as_done_when_the_server_was_not_running()
    {
        var progress = new RecordingProgress<OperationStepProgress>();
        var (service, _) = Build(Listing(["emulator"], []),
            adbServer: Guard(new FakeProcessInspector(), new RecordingProcessRunner()));

        service.Install(["emulator"], progress);

        var last = progress.Reports.Last(r => r.StepId == SdkService.StepStopAdb && r.Output is null);
        Assert.Equal(OperationStepState.Done, last.State);
        Assert.Equal("wasn't running", last.Detail);
    }

    [Fact]
    public void An_adb_server_that_refuses_to_die_is_a_warning_and_the_install_still_runs()
    {
        // The point of "best effort": most packages have nothing to do with platform-tools, so a stubborn
        // adb must not cost the user their system-image install.
        var adb = Path.Combine(Sdk, "platform-tools", "adb.exe");
        var processes = new FakeProcessInspector { TerminateFails = true }.With(48512, "adb", adb);

        var probe = new FakeFileProbe().WithFile(Exe);
        var runner = new RecordingProcessRunner
        {
            Default = new ProcessResult("", [], 0, Listing(["platforms/android-36"], []), ""),
        };
        var settings = new StubSettings(new EmuwrenSettings());
        var cli = new AndroidCliRunner(runner, new AndroidCliLocator(probe), settings, Context);
        var service = new SdkService(cli, settings, null, Guard(processes, runner));

        var progress = new RecordingProgress<OperationStepProgress>();
        var result = service.Install(["platforms/android-36"], progress);

        Assert.True(result.Succeeded);
        Assert.Contains(runner.Calls, c => c.ArgLine == "sdk install platforms/android-36");

        var last = progress.Reports.Last(r => r.StepId == SdkService.StepStopAdb && r.Output is null);
        Assert.Equal(OperationStepState.Warning, last.State);
    }

    [Fact]
    public void A_stubborn_adb_still_cannot_sneak_platform_tools_past_the_lock_check()
    {
        // Stopping is best-effort; refusing is not. If adb survives and still holds the directory, running
        // the CLI would produce the AccessDeniedException crash this all exists to prevent.
        var adb = Path.Combine(Sdk, "platform-tools", "adb.exe");
        var processes = new FakeProcessInspector { TerminateFails = true }.With(48512, "adb", adb);

        var probe = new FakeFileProbe().WithFile(Exe);
        var runner = new RecordingProcessRunner
        {
            Default = new ProcessResult("", [], 0, Listing(["platform-tools"], []), ""),
        };
        var settings = new StubSettings(new EmuwrenSettings());
        var cli = new AndroidCliRunner(runner, new AndroidCliLocator(probe), settings, Context);
        var guard = Guard(processes, runner);
        var tools = new SdkTools(
            new EnvironmentService(
                new FakeEnvironmentEditor().WithPath("").WithVariable(EnvironmentService.AndroidHomeVar, Sdk),
                probe),
            probe);
        var service = new SdkService(cli, settings, new SdkPackageLocks(guard, tools), guard);

        var result = service.Update(["platform-tools"]);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(runner.Calls, c => c.ArgLine.Contains("sdk update platform-tools"));
    }

    // --- Packages whose files are in use ---

    [Fact]
    public void Updating_platform_tools_with_adb_running_never_reaches_the_cli()
    {
        // The CLI's own handling is to throw AccessDeniedException and write a crash report, because it
        // deletes the directory before unzipping the replacement and Windows won't delete a running exe.
        var (service, process) = Build(Listing(["platform-tools"], []), locks: AdbRunning());

        var result = service.Update(["platform-tools"]);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(process.Calls, c => c.ArgLine.Contains("sdk update platform-tools"));
        Assert.Contains("adb (48512)", result.Failed["platform-tools"]);
        Assert.Contains("Stop the adb server", result.Failed["platform-tools"]);
    }

    [Fact]
    public void A_locked_package_does_not_stop_the_others_in_the_batch()
    {
        var (service, process) = Build(
            Listing(["platform-tools", "build-tools/35.0.0"], []), locks: AdbRunning());

        var result = service.Install(["platform-tools", "build-tools/35.0.0"]);

        Assert.False(result.Succeeded);
        Assert.True(result.Failed.ContainsKey("platform-tools"));
        Assert.False(result.Failed.ContainsKey("build-tools/35.0.0"));
        Assert.Contains(process.Calls, c => c.ArgLine == "sdk install build-tools/35.0.0");
    }

    [Fact]
    public void Removing_platform_tools_with_adb_running_is_refused_too()
    {
        // Remove deletes the same directory, so it fails the same way.
        var (service, process) = Build(Listing([], ["platform-tools"]), locks: AdbRunning());

        var result = service.Remove(["platform-tools"]);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(process.Calls, c => c.ArgLine.Contains("sdk remove"));
    }

    [Fact]
    public void Updating_everything_is_refused_while_adb_holds_the_sdk()
    {
        var (service, process) = Build(locks: AdbRunning());

        var result = service.Update();

        Assert.False(result.Succeeded);
        Assert.Contains("adb (48512)", result.Message);
        Assert.DoesNotContain(process.Calls, c => c.ArgLine == "sdk update");
    }

    [Fact]
    public void Nothing_running_leaves_every_operation_alone()
    {
        // The guard must be invisible in the normal case — no extra calls, no changed messages.
        var (service, process) = Build(Listing(["platform-tools"], []), locks: LocksWith());

        var result = service.Update(["platform-tools"]);

        Assert.True(result.Succeeded);
        Assert.Contains(process.Calls, c => c.ArgLine == "sdk update platform-tools");
    }

    [Fact]
    public void Update_of_named_packages_targets_each_one()
    {
        var (service, process) = Build(Listing(["build-tools/35.0.0"], []));

        var result = service.Update(["build-tools/35.0.0"]);

        Assert.True(result.Succeeded);
        Assert.Equal("Updated 1 package.", result.Message);
        Assert.Contains(process.Calls, c => c.ArgLine == "sdk update build-tools/35.0.0");
    }

    [Fact]
    public void A_failed_update_of_everything_surfaces_the_diagnostic()
    {
        var probe = new FakeFileProbe().WithFile(Exe);
        var process = new RecordingProcessRunner
        {
            Default = new ProcessResult("", [], 0, "", "Error: could not reach the repository\n"),
        };
        var settings = new StubSettings(new EmuwrenSettings());
        var service = new SdkService(
            new AndroidCliRunner(process, new AndroidCliLocator(probe), settings, Context), settings);

        var result = service.Update();

        Assert.False(result.Succeeded);
        Assert.Contains("could not reach the repository", result.Message);
    }

    // --- Progress reporting ---

    [Fact]
    public void The_install_plan_has_a_row_per_package_plus_the_verify_step()
    {
        var plan = SdkService.PlanInstall(["platforms/android-36", "emulator"]);

        Assert.Equal(5, plan.Count);
        // Stopping adb leads every package operation — it's what stops a delete failing on a locked file.
        Assert.Equal(SdkService.StepStopAdb, plan[0].Id);
        Assert.Equal("Install 2 packages", plan[1].Label);
        Assert.Equal("platforms/android-36", plan[2].Label);
        Assert.True(plan[2].SubStep);
        Assert.Equal(SdkService.StepVerify, plan[4].Id);
    }

    [Fact]
    public void The_plan_reads_naturally_for_a_single_package()
        => Assert.Equal("Install 1 package", SdkService.PlanInstall(["emulator"])[1].Label);

    [Fact]
    public void Every_plan_opens_by_stopping_adb()
    {
        // Including update-all, which has no per-package rows but rewrites platform-tools all the same.
        Assert.Equal(SdkService.StepStopAdb, SdkService.PlanInstall(["emulator"])[0].Id);
        Assert.Equal(SdkService.StepStopAdb, SdkService.PlanRemove(["emulator"])[0].Id);
        Assert.Equal(SdkService.StepStopAdb, SdkService.PlanUpdate(["emulator"])[0].Id);
        Assert.Equal(SdkService.StepStopAdb, SdkService.PlanUpdateAll()[0].Id);
    }

    [Fact]
    public void Every_planned_step_is_settled_so_no_row_is_left_spinning()
    {
        var paths = new[] { "platforms/android-36", "emulator" };
        var (service, _) = Build(Listing(paths, []));
        var progress = new RecordingProgress<OperationStepProgress>();

        service.Install(paths, progress);

        var settled = progress.Reports
            .Where(r => r.Output is null && r.State != OperationStepState.Running)
            .Select(r => r.StepId)
            .ToHashSet();

        foreach (var step in SdkService.PlanInstall(paths))
            Assert.Contains(step.Id, settled);
    }

    [Fact]
    public void The_cli_output_is_streamed_into_the_package_row()
    {
        var probe = new FakeFileProbe().WithFile(Exe);
        var process = new RecordingProcessRunner();
        process.Responds((_, args) => args.Contains("install")
            ? new ProcessResult("", [], 0, "Downloading…\nUnzipping…\n", "")
            : null);
        process.Default = new ProcessResult("", [], 0, Listing(["emulator"], []), "");

        var settings = new StubSettings(new EmuwrenSettings());
        var service = new SdkService(
            new AndroidCliRunner(process, new AndroidCliLocator(probe), settings, Context), settings);

        var progress = new RecordingProgress<OperationStepProgress>();
        service.Install(["emulator"], progress);

        var streamed = progress.Reports.Where(r => r.Output is not null).Select(r => r.Output!).ToArray();
        Assert.Contains("Downloading…", streamed);
        Assert.Contains("Unzipping…", streamed);
    }

    sealed class StubSettings(EmuwrenSettings settings) : ISettingsStore
    {
        public EmuwrenSettings Get() => settings;
        public void Save(EmuwrenSettings s) { }
    }
}
