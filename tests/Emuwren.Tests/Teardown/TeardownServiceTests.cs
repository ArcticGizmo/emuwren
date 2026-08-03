using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;
using Emuwren.Core.Sdk;
using Emuwren.Core.Settings;
using Emuwren.Core.Store;
using Emuwren.Core.Teardown;
using Emuwren.Tests.Emulator;
using ElevationOutcome = Emuwren.Core.Processes.ElevationOutcome;

namespace Emuwren.Tests.Teardown;

/// <summary>
/// Teardown, against fakes and temp directories <b>only</b>.
///
/// Per the teardown section of CLAUDE.md: not one assertion here may reach the real registry, the real
/// <c>%USERPROFILE%</c>, or the real installed CLI. Every dependency is substituted —
/// <see cref="FakeEnvironmentEditor"/> for the environment, <see cref="TempAvdHome"/> for AVDs,
/// <see cref="RecordingProcessRunner"/> for winget, and an injected temp path for the CLI's data directory.
/// A test that touches a real path is a bug in the test however green it goes.
/// </summary>
public class TeardownServiceTests : IDisposable
{
    const string CliExe = @"C:\winget\android.exe";
    const string Winget = @"C:\winget\winget.exe";

    readonly TempAvdHome _avds = new();

    /// <summary>Temp stand-ins for the real directories. The service deletes these recursively.</summary>
    readonly string _sandbox;
    readonly TeardownPaths _paths;

    public TeardownServiceTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "emuwren-teardown-" + Guid.NewGuid().ToString("N"));
        _paths = new TeardownPaths(
            AndroidUserHome: Path.Combine(_sandbox, ".android"),
            LocalAppDataAndroid: Path.Combine(_sandbox, "LocalAppData", "Android"));
    }

    /// <summary>The current CLI payload directory, as version 1.0 lays it out today.</summary>
    string CliBin => Path.Combine(_paths.AndroidUserHome, "bin");

    /// <summary>The legacy CLI payload directory, which the launcher migrated away from mid-development.</summary>
    string CliLegacy => Path.Combine(_paths.AndroidUserHome, "cli");

    string SdkRoot => Path.Combine(_paths.LocalAppDataAndroid, "Sdk");

    public void Dispose()
    {
        _avds.Dispose();
        try { if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, recursive: true); } catch { }
    }

    /// <summary>Create a directory with a file of roughly <paramref name="bytes"/> in it.</summary>
    static void Populate(string directory, int bytes = 64)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "payload.bin"), new byte[bytes]);
    }

    sealed record Rig(
        TeardownService Service,
        FakeEnvironmentEditor Editor,
        RecordingProcessRunner Process,
        FakeFileProbe Probe,
        FakeProcessInspector Processes,
        IEmuwrenPaths Store);

    Rig Build(
        string? userAndroidHome = null,
        string? machineAndroidHome = null,
        string? userPath = @"C:\a;%ANDROID_HOME%\platform-tools",
        string? machinePath = "",
        bool cliInstalled = true,
        bool hasWinget = true,
        bool cliDataExists = true,
        bool legacyCliData = false,
        bool sdkExists = true,
        bool uninstallWorks = true,
        FakeProcessInspector? processes = null)
    {
        // Default ANDROID_HOME to the sandbox SDK, so the SDK-deletion path is exercised against temp files.
        userAndroidHome ??= SdkRoot;

        var probe = new FakeFileProbe().WithDirectory(Path.Combine(userAndroidHome, "platform-tools"));
        if (hasWinget) probe.WithFile(Winget);
        if (cliInstalled) probe.WithFile(CliExe);

        if (cliDataExists) Populate(CliBin);
        if (legacyCliData) Populate(Path.Combine(CliLegacy, "bundles"));
        if (sdkExists)
        {
            Populate(Path.Combine(SdkRoot, "platform-tools"));
            Populate(Path.Combine(SdkRoot, "platforms"));
        }

        var editor = new FakeEnvironmentEditor().WithPath(userPath).WithMachinePath(machinePath);
        editor.WithVariable(EnvironmentService.AndroidHomeVar, userAndroidHome);
        if (machineAndroidHome is not null)
            editor.WithMachineVariable(EnvironmentService.AndroidHomeVar, machineAndroidHome);

        var process = new RecordingProcessRunner();
        // winget honours its exit codes; and once it "succeeds", android.exe is gone.
        process.Responds((exe, args) =>
        {
            if (exe != Winget || !args.Contains("uninstall")) return null;
            if (uninstallWorks) probe.Remove(CliExe);
            return new ProcessResult("", [], uninstallWorks ? 0 : 1, "", "");
        });

        var environment = new EnvironmentService(editor, probe);
        var settings = new StubSettings();
        var locator = new AndroidCliLocator(probe);
        CliSearchContext Context() => new(null, [@"C:\winget"], @"C:\nope", @"C:\nope");

        var store = new EmuwrenPaths(Path.Combine(Path.GetTempPath(), "emuwren-td-" + Guid.NewGuid().ToString("N")));
        var cliInfo = new CliInfoCache(store);
        var sdkCache = new SdkCatalogCache(store);

        var cliRunner = new AndroidCliRunner(process, locator, settings, Context);
        var cli = new AndroidCliService(cliRunner, new AndroidCliInstaller(process, probe, locator, Context), cliInfo);
        var tools = new SdkTools(environment, probe);
        var inspector = processes ?? new FakeProcessInspector();
        var guard = new AdbServerGuard(process, tools, inspector);
        var adb = new AdbService(process, tools, guard);

        var service = new TeardownService(editor, environment, cli, locator, _avds.Store, adb,
            process, probe, Context, _paths, guard, sdkCache, cliInfo);

        return new Rig(service, editor, process, probe, inspector, store);
    }

    static TeardownItem Item(IReadOnlyList<TeardownItem> items, TeardownAction action)
        => items.Single(i => i.Action == action);

    // --- The confirmation gate ---

    [Fact]
    public void Nothing_runs_without_the_confirmation_phrase()
    {
        var rig = Build();

        var ex = Assert.Throws<ArgumentException>(() => rig.Service.Execute(
            [TeardownAction.ClearAndroidHome, TeardownAction.DeleteSdkDirectory], "yes please"));

        Assert.Contains(TeardownService.ConfirmationPhrase, ex.Message);
        // And nothing happened.
        Assert.Equal(SdkRoot, rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
        Assert.True(Directory.Exists(SdkRoot));
    }

    [Fact]
    public void An_empty_confirmation_is_refused()
    {
        var rig = Build();

        Assert.Throws<ArgumentException>(() => rig.Service.Execute([TeardownAction.ClearAndroidHome], ""));
    }

    // --- Inspection is read-only ---

    [Fact]
    public void Inspecting_changes_nothing()
    {
        // The page calls this on every visit, so it had better be inert.
        _avds.Add("medium_phone");
        var rig = Build(machineAndroidHome: @"C:\machine\sdk");
        var pathBefore = rig.Editor.RawPath;

        rig.Service.Inspect();
        rig.Service.Inspect();

        Assert.Equal(SdkRoot, rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
        Assert.Equal(pathBefore, rig.Editor.RawPath);
        Assert.Equal(0, rig.Editor.PathWrites);
        Assert.True(Directory.Exists(CliBin));
        Assert.True(Directory.Exists(SdkRoot));
        Assert.Single(_avds.Store.List());
        // Above all: inspection must never raise a UAC prompt.
        Assert.Empty(rig.Editor.MachineWrites);
    }

    [Fact]
    public void Inspection_covers_every_action()
    {
        var items = Build().Service.Inspect();

        foreach (var action in Enum.GetValues<TeardownAction>())
            Assert.Contains(items, i => i.Action == action);
    }

    [Fact]
    public void Inspection_names_the_concrete_thing_it_would_destroy()
    {
        // This detail is the last thing the user reads before agreeing, so it must be specific.
        _avds.Add("medium_phone");
        var items = Build().Service.Inspect();

        Assert.Contains(SdkRoot, Item(items, TeardownAction.ClearAndroidHome).Detail);
        Assert.Contains("medium_phone", Item(items, TeardownAction.DeleteAllAvds).Detail);
        Assert.Contains(CliBin, Item(items, TeardownAction.DeleteCliData).Detail);
        Assert.Contains(CliExe, Item(items, TeardownAction.UninstallCli).Detail);
        Assert.Contains(_paths.LocalAppDataAndroid, Item(items, TeardownAction.DeleteSdkDirectory).Detail);
    }

    [Fact]
    public void Inspection_reports_how_big_the_sdk_is()
    {
        // "Delete the SDK" is a very different decision at 200 MB and at 8 GB, and it's agreed to on the
        // strength of one line of text.
        Directory.CreateDirectory(SdkRoot);
        File.WriteAllBytes(Path.Combine(SdkRoot, "big.bin"), new byte[3 * 1024 * 1024]);

        var detail = Item(Build(sdkExists: false).Service.Inspect(), TeardownAction.DeleteSdkDirectory).Detail;

        Assert.Contains("MB", detail);
    }

    [Fact]
    public void Deleting_the_cli_data_says_what_it_is_leaving_alone()
    {
        // The debug keystore is the one thing under .android you really don't want silently removed.
        var detail = Item(Build().Service.Inspect(), TeardownAction.DeleteCliData).Detail;

        Assert.Contains("debug.keystore", detail);
        Assert.Contains("adbkey", detail);
    }

    [Fact]
    public void Deleting_avds_is_flagged_as_unrecoverable()
    {
        _avds.Add("medium_phone");

        Assert.True(Item(Build().Service.Inspect(), TeardownAction.DeleteAllAvds).Irreversible);
    }

    // --- ANDROID_HOME ---

    [Fact]
    public void Clears_a_user_scope_android_home_without_elevating()
    {
        var rig = Build();

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Contains(SdkRoot, outcome.Message);
        Assert.Null(rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
        // A user-scope write must never raise a prompt.
        Assert.Empty(rig.Editor.MachineWrites);
    }

    [Fact]
    public void Clearing_a_shadowing_user_value_says_the_machine_one_survives()
    {
        // Otherwise it reads as "ANDROID_HOME is now unset", which isn't true — the machine value reappears.
        var rig = Build(userAndroidHome: @"C:\user\sdk", machineAndroidHome: @"C:\machine\sdk");

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Contains(@"C:\machine\sdk", outcome.Message);
        Assert.Contains("still there", outcome.Message);
    }

    [Fact]
    public void The_user_row_points_at_the_machine_row_when_thats_where_the_value_lives()
    {
        // The case on the development machine: ANDROID_HOME is in HKLM and HKCU has nothing, so clearing
        // the user copy would achieve precisely nothing.
        var rig = Build(userAndroidHome: "", machineAndroidHome: @"C:\machine\sdk");

        var item = Item(rig.Service.Inspect(), TeardownAction.ClearAndroidHome);

        Assert.False(item.Available);
        Assert.Contains("row below", item.Detail);
    }

    [Fact]
    public void An_already_unset_variable_reads_as_done()
    {
        var rig = Build(userAndroidHome: "");

        var item = Item(rig.Service.Inspect(), TeardownAction.ClearAndroidHome);

        Assert.True(item.AlreadyDone);
        Assert.Null(item.Blocker);
    }

    // --- The machine-wide ANDROID_HOME, which needs admin ---

    [Fact]
    public void A_machine_wide_android_home_is_offered_as_its_own_action()
    {
        var rig = Build(machineAndroidHome: @"C:\machine\sdk");

        var item = Item(rig.Service.Inspect(), TeardownAction.ClearMachineAndroidHome);

        Assert.True(item.Available);
        Assert.Contains(@"C:\machine\sdk", item.Detail);
        Assert.Contains("administrator", item.Detail);
    }

    [Fact]
    public void Clearing_the_machine_wide_value_elevates_and_verifies()
    {
        var rig = Build(machineAndroidHome: @"C:\machine\sdk");

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearMachineAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Contains(@"C:\machine\sdk", outcome.Message);
        Assert.Null(rig.Editor.GetMachineVariable(EnvironmentService.AndroidHomeVar));
        Assert.Contains((EnvironmentService.AndroidHomeVar, (string?)null), rig.Editor.MachineWrites);
    }

    [Fact]
    public void Declining_the_uac_prompt_is_reported_plainly_and_changes_nothing()
    {
        // Saying no at the prompt is a decision, not a fault.
        var rig = Build(machineAndroidHome: @"C:\machine\sdk");
        rig.Editor.MachineWriteOutcome = ElevationOutcome.Declined;

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearMachineAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.False(outcome.Succeeded);
        Assert.Contains("dismissed the administrator prompt", outcome.Message);
        Assert.Equal(@"C:\machine\sdk", rig.Editor.GetMachineVariable(EnvironmentService.AndroidHomeVar));
    }

    [Fact]
    public void A_nonzero_exit_from_the_elevated_command_is_not_reported_as_success()
    {
        var rig = Build(machineAndroidHome: @"C:\machine\sdk");
        rig.Editor.MachineWriteExitCode = 1;

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearMachineAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.False(outcome.Succeeded);
        Assert.Contains("exited 1", outcome.Message);
    }

    [Fact]
    public void No_machine_wide_value_means_no_prompt_is_raised_at_all()
    {
        var rig = Build();

        var item = Item(rig.Service.Inspect(), TeardownAction.ClearMachineAndroidHome);
        Assert.True(item.AlreadyDone);

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearMachineAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Empty(rig.Editor.MachineWrites);
    }

    [Fact]
    public void Clears_the_legacy_sdk_root()
    {
        var rig = Build();
        rig.Editor.WithVariable(EnvironmentService.LegacySdkRootVar, @"C:\old\sdk");

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearLegacySdkRoot], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Null(rig.Editor.GetUserVariable(EnvironmentService.LegacySdkRootVar));
    }

    // --- PATH ---

    [Fact]
    public void Removes_the_path_entry_and_leaves_the_rest_alone()
    {
        var rig = Build(userPath: @"%JAVA_HOME%\bin;C:\a;%ANDROID_HOME%\platform-tools");

        var outcome = rig.Service.Execute(
            [TeardownAction.RemovePathEntry], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Equal(@"%JAVA_HOME%\bin;C:\a", rig.Editor.RawPath);
    }

    [Fact]
    public void A_machine_wide_path_entry_is_reported_as_unremovable()
    {
        // The expanded spelling of the entry, on the machine PATH — which Emuwren can't edit.
        var rig = Build(userPath: @"C:\a",
            machinePath: $@"C:\windows;{Path.Combine(SdkRoot, "platform-tools")}");

        var item = Item(rig.Service.Inspect(), TeardownAction.RemovePathEntry);

        Assert.False(item.Available);
        Assert.Contains("admin", item.Blocker!);
    }

    [Fact]
    public void An_unreadable_path_is_never_written_to()
    {
        var rig = Build(userPath: null);

        var item = Item(rig.Service.Inspect(), TeardownAction.RemovePathEntry);

        Assert.False(item.Available);
        Assert.Equal("PATH unreadable", item.Blocker);
        Assert.Equal(0, rig.Editor.PathWrites);
    }

    // --- Uninstalling the CLI ---

    [Fact]
    public void Uninstalls_through_winget_and_verifies_by_relocating()
    {
        var rig = Build();

        var outcome = rig.Service.Execute(
            [TeardownAction.UninstallCli], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        var call = Assert.Single(rig.Process.Calls, c => c.Arguments.Contains("uninstall"));
        Assert.Contains("Google.AndroidCLI", call.Arguments);
        Assert.Contains("--exact", call.Arguments);
        Assert.Contains("--disable-interactivity", call.Arguments);
    }

    [Fact]
    public void An_uninstall_that_left_the_exe_behind_is_reported_as_failed()
    {
        // Same rule as the installer: the exit code isn't the proof, discovery is.
        var rig = Build(uninstallWorks: false);

        var outcome = rig.Service.Execute(
            [TeardownAction.UninstallCli], TeardownService.ConfirmationPhrase).Single();

        Assert.False(outcome.Succeeded);
        Assert.Contains("still at", outcome.Message);
    }

    [Fact]
    public void Without_winget_the_uninstall_is_blocked_rather_than_attempted()
    {
        var rig = Build(hasWinget: false);

        var item = Item(rig.Service.Inspect(), TeardownAction.UninstallCli);

        Assert.False(item.Available);
        Assert.Contains("winget", item.Blocker!);
        Assert.Contains("by hand", item.Detail);
    }

    [Fact]
    public void An_absent_cli_reads_as_done()
    {
        var rig = Build(cliInstalled: false);

        Assert.True(Item(rig.Service.Inspect(), TeardownAction.UninstallCli).AlreadyDone);
    }

    // --- The CLI's data ---

    [Fact]
    public void Deletes_the_cli_payload_directory()
    {
        var rig = Build();
        Assert.True(Directory.Exists(CliBin));

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteCliData], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.False(Directory.Exists(CliBin));
    }

    [Fact]
    public void Both_the_current_and_the_legacy_cli_layouts_are_covered()
    {
        // The CLI moved its payload from .android\cli\bundles to .android\bin mid-development, and the
        // hardcoded path silently stopped matching. Whichever layouts are present must both go.
        var rig = Build(cliDataExists: true, legacyCliData: true);
        Assert.True(Directory.Exists(CliBin));
        Assert.True(Directory.Exists(CliLegacy));

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteCliData], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.False(Directory.Exists(CliBin));
        Assert.False(Directory.Exists(CliLegacy));
    }

    [Fact]
    public void Deleting_the_cli_data_leaves_the_debug_keystore_and_adb_key_alone()
    {
        // Losing debug.keystore means installed debug apps can't be updated, only uninstalled; losing
        // adbkey means re-authorising every physical device. Neither is ours to remove.
        Directory.CreateDirectory(_paths.AndroidUserHome);
        var keystore = Path.Combine(_paths.AndroidUserHome, "debug.keystore");
        var adbKey = Path.Combine(_paths.AndroidUserHome, "adbkey");
        File.WriteAllText(keystore, "key");
        File.WriteAllText(adbKey, "key");

        var rig = Build(legacyCliData: true);
        rig.Service.Execute([TeardownAction.DeleteCliData], TeardownService.ConfirmationPhrase);

        Assert.True(File.Exists(keystore));
        Assert.True(File.Exists(adbKey));
    }

    [Fact]
    public void Deleting_absent_cli_data_is_a_success_not_an_error()
    {
        var rig = Build(cliDataExists: false);

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteCliData], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
    }

    // --- The adb server, and locked files ---

    [Fact]
    public void A_running_adb_server_is_offered_as_its_own_action()
    {
        var adbPath = Path.Combine(SdkRoot, "platform-tools", "adb.exe");
        var rig = Build(processes: new FakeProcessInspector().With(48512, "adb", adbPath));

        var item = Item(rig.Service.Inspect(), TeardownAction.StopAdbServer);

        Assert.True(item.Available);
        Assert.Contains("adb (48512)", item.Detail);
        Assert.Contains(adbPath, item.Detail);
        // Reassure: stopping adb costs nothing, unlike everything else on this page.
        Assert.Contains("Nothing is lost", item.Detail);
    }

    [Fact]
    public void A_stopped_adb_server_reads_as_done()
        => Assert.True(Item(Build().Service.Inspect(), TeardownAction.StopAdbServer).AlreadyDone);

    [Fact]
    public void Inspecting_never_starts_the_adb_server()
    {
        // The trap this whole feature exists for: `adb devices` starts the server, so an innocent
        // inspection would leave an adb.exe holding open the SDK it's about to offer to delete.
        var rig = Build();

        rig.Service.Inspect();

        Assert.DoesNotContain(rig.Process.Calls, c => c.Arguments.Contains("devices"));
        Assert.DoesNotContain(rig.Process.Calls, c => c.Arguments.Contains("start-server"));
    }

    [Fact]
    public void Stopping_the_adb_server_runs_before_any_delete()
    {
        // Ordering is the defence: every delete fails on locked files while the server is up.
        var plan = Build().Service.Plan(
        [
            TeardownAction.DeleteSdkDirectory,
            TeardownAction.StopAdbServer,
            TeardownAction.DeleteAllAvds,
        ]);

        Assert.Equal(TeardownAction.StopAdbServer.ToString(), plan[0].Id);
    }

    [Fact]
    public void Deleting_the_sdk_stays_selectable_when_adb_holds_it()
    {
        // Exactly the live situation on the development machine: adb running out of platform-tools inside
        // the SDK that "Delete the SDK" would remove. It must stay selectable — ticking it force-ticks
        // "Stop the adb server", which runs first — rather than being refused so the user can't choose it.
        var adbPath = Path.Combine(SdkRoot, "platform-tools", "adb.exe");
        var rig = Build(processes: new FakeProcessInspector().With(48512, "adb", adbPath));

        var item = Item(rig.Service.Inspect(), TeardownAction.DeleteSdkDirectory);

        Assert.True(item.Available);
        Assert.Null(item.Blocker);
        // The holder is still named, and it says it'll be stopped first.
        Assert.Contains("adb (48512)", item.Detail);
    }

    [Fact]
    public void The_block_is_rechecked_at_run_time_not_just_at_inspection()
    {
        // Inspection and the run can be minutes apart. Opening Android Studio in between would put a lock
        // back, and a stale "it was fine when I looked" would delete into a locked tree.
        var rig = Build();
        Assert.True(Item(rig.Service.Inspect(), TeardownAction.DeleteSdkDirectory).Available);

        rig.Processes.With(48512, "adb", Path.Combine(SdkRoot, "platform-tools", "adb.exe"));

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteSdkDirectory], TeardownService.ConfirmationPhrase).Single();

        Assert.False(outcome.Succeeded);
        Assert.Contains("adb (48512)", outcome.Message);
        Assert.True(Directory.Exists(SdkRoot));
    }

    [Fact]
    public void Stopping_the_server_first_clears_the_way_for_the_delete()
    {
        // The end-to-end defence: both ticked, and the ordering makes the second one possible.
        var adbPath = Path.Combine(SdkRoot, "platform-tools", "adb.exe");
        var rig = Build(processes: new FakeProcessInspector().With(48512, "adb", adbPath));

        var outcomes = rig.Service.Execute(
            [TeardownAction.DeleteSdkDirectory, TeardownAction.StopAdbServer],
            TeardownService.ConfirmationPhrase);

        Assert.All(outcomes, o => Assert.True(o.Succeeded, o.Message));
        Assert.False(Directory.Exists(SdkRoot));
    }

    [Fact]
    public void Deleting_the_cli_data_is_blocked_by_a_running_android_command()
    {
        var rig = Build(processes: new FakeProcessInspector()
            .With(99, "android-cli", Path.Combine(CliBin, "android-cli.exe")));

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteCliData], TeardownService.ConfirmationPhrase).Single();

        Assert.False(outcome.Succeeded);
        Assert.Contains("android-cli (99)", outcome.Message);
        Assert.True(Directory.Exists(CliBin));
    }

    [Fact]
    public void Deleting_avds_is_blocked_by_an_emulator_adb_cant_see()
    {
        // An emulator running with the adb server down, or from another SDK: adb reports nothing, but the
        // disk images are still open.
        _avds.Add("medium_phone");
        var avdDir = Path.Combine(_avds.Root, "medium_phone.avd");
        var rig = Build(processes: new FakeProcessInspector()
            .With(31337, "qemu-system-x86_64", Path.Combine(avdDir, "qemu-system-x86_64.exe")));

        var item = Item(rig.Service.Inspect(), TeardownAction.DeleteAllAvds);

        Assert.False(item.Available);
        Assert.Contains("qemu-system-x86_64 (31337)", item.Blocker!);
    }

    // --- The SDK ---

    [Fact]
    public void Deletes_the_sdk_including_its_appdata_wrapper()
    {
        // Leaving an empty %LOCALAPPDATA%\Android behind isn't a teardown.
        var rig = Build();
        Assert.True(Directory.Exists(SdkRoot));

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteSdkDirectory], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.False(Directory.Exists(SdkRoot));
        Assert.False(Directory.Exists(_paths.LocalAppDataAndroid));
    }

    [Fact]
    public void An_sdk_outside_appdata_is_named_and_deleted_too()
    {
        // A custom SDK location would otherwise survive a "delete the SDK" silently.
        var elsewhere = Path.Combine(_sandbox, "custom-sdk");
        Populate(Path.Combine(elsewhere, "platforms"));
        var rig = Build(userAndroidHome: elsewhere);

        Assert.Contains(elsewhere, Item(rig.Service.Inspect(), TeardownAction.DeleteSdkDirectory).Detail);

        rig.Service.Execute([TeardownAction.DeleteSdkDirectory], TeardownService.ConfirmationPhrase);

        Assert.False(Directory.Exists(elsewhere));
    }

    [Fact]
    public void An_sdk_under_appdata_is_not_listed_twice()
    {
        var detail = Item(Build().Service.Inspect(), TeardownAction.DeleteSdkDirectory).Detail;

        // The wrapper covers it; naming the nested path as well would double-count the size.
        Assert.DoesNotContain(SdkRoot, detail);
        Assert.Contains(_paths.LocalAppDataAndroid, detail);
    }

    [Fact]
    public void Deleting_the_sdk_reports_how_much_it_freed()
    {
        var rig = Build();

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteSdkDirectory], TeardownService.ConfirmationPhrase).Single();

        Assert.Contains("freeing", outcome.Message);
    }

    [Fact]
    public void No_sdk_on_disk_reads_as_nothing_to_do()
    {
        var rig = Build(sdkExists: false);

        Assert.True(Item(rig.Service.Inspect(), TeardownAction.DeleteSdkDirectory).AlreadyDone);
    }

    [Fact]
    public void Deleting_the_sdk_is_flagged_as_unrecoverable()
        => Assert.True(Item(Build().Service.Inspect(), TeardownAction.DeleteSdkDirectory).Irreversible);

    // --- AVDs ---

    [Fact]
    public void Deletes_every_avd_and_its_pointer()
    {
        _avds.Add("medium_phone");
        _avds.Add("small_phone");
        var rig = Build();

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteAllAvds], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Empty(_avds.Store.List());
        Assert.False(Directory.Exists(Path.Combine(_avds.Root, "medium_phone.avd")));
        Assert.False(File.Exists(Path.Combine(_avds.Root, "medium_phone.ini")));
    }

    [Fact]
    public void Deleting_avds_is_refused_while_one_is_running()
    {
        // Deleting the files underneath a live emulator leaves a half-deleted device and a process
        // writing to files that no longer exist.
        _avds.Add("medium_phone");
        // The adb server has to actually be up for adb-based device detection to run at all — teardown
        // asks with startServerIfStopped: false so that checking can't start it.
        var rig = Build(processes: new FakeProcessInspector()
            .With(4242, "adb", Path.Combine(SdkRoot, "platform-tools", "adb.exe")));
        // adb lives under ANDROID_HOME, which Build points at the sandbox SDK.
        var adb = Path.Combine(SdkRoot, "platform-tools", "adb.exe");
        rig.Probe.WithFile(adb);
        rig.Process.Responds((exe, args) => exe == adb && args.Contains("devices")
            ? new ProcessResult("", [], 0, "List of devices attached\nemulator-5554\tdevice\n", "")
            : null);
        rig.Process.Responds((exe, args) => exe == adb && args.Contains("avd")
            ? new ProcessResult("", [], 0, "medium_phone\nOK\n", "")
            : null);

        var item = Item(rig.Service.Inspect(), TeardownAction.DeleteAllAvds);
        Assert.False(item.Available);
        Assert.Equal("a device is running", item.Blocker);

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteAllAvds], TeardownService.ConfirmationPhrase).Single();

        Assert.False(outcome.Succeeded);
        Assert.Contains("Didn't delete anything", outcome.Message);
        // Still there.
        Assert.Single(_avds.Store.List());
    }

    [Fact]
    public void No_avds_reads_as_nothing_to_do()
    {
        Assert.True(Item(Build().Service.Inspect(), TeardownAction.DeleteAllAvds).AlreadyDone);
    }

    [Fact]
    public void Deletes_an_avd_even_when_it_holds_a_read_only_file()
    {
        // The real bug: a read-only pstore.bin makes Directory.Delete throw "access denied" — not a lock, so
        // retrying can't help — and leaves the device half-deleted. The attribute must be cleared first.
        _avds.Add("medium_phone");
        var pstore = Path.Combine(_avds.Root, "medium_phone.avd", "data", "misc", "pstore", "pstore.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(pstore)!);
        File.WriteAllBytes(pstore, new byte[64]);
        File.SetAttributes(pstore, FileAttributes.ReadOnly);

        var outcome = Build().Service.Execute(
            [TeardownAction.DeleteAllAvds], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.False(Directory.Exists(Path.Combine(_avds.Root, "medium_phone.avd")));
        Assert.Empty(_avds.Store.List());
    }

    [Fact]
    public void Deletes_an_avd_even_when_its_pointer_is_read_only()
    {
        _avds.Add("medium_phone");
        var pointer = Path.Combine(_avds.Root, "medium_phone.ini");
        File.SetAttributes(pointer, FileAttributes.ReadOnly);

        var outcome = Build().Service.Execute(
            [TeardownAction.DeleteAllAvds], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.False(File.Exists(pointer));
    }

    // --- Running emulators ---

    /// <summary>emulator.exe under the sandbox SDK, so its directory resolves and detection can run.</summary>
    string EmulatorExe => Path.Combine(SdkRoot, "emulator", "emulator.exe");

    /// <summary>The qemu VM the emulator launches — the process that actually holds pstore.bin open.</summary>
    string QemuExe => Path.Combine(SdkRoot, "emulator", "qemu", "windows-x86_64", "qemu-system-x86_64.exe");

    [Fact]
    public void No_emulator_running_reads_as_nothing_to_do()
        => Assert.True(Item(Build().Service.Inspect(), TeardownAction.StopEmulators).AlreadyDone);

    [Fact]
    public void A_running_emulator_is_offered_as_its_own_action()
    {
        var rig = Build(processes: new FakeProcessInspector().With(31337, "qemu-system-x86_64", QemuExe));
        rig.Probe.WithFile(EmulatorExe);

        var item = Item(rig.Service.Inspect(), TeardownAction.StopEmulators);

        Assert.True(item.Available);
        Assert.Contains("qemu-system-x86_64 (31337)", item.Detail);
        // Honest that it's a forced stop, since that's the one surprising thing about it.
        Assert.Contains("forcibly", item.Detail);
    }

    [Fact]
    public void Stopping_emulators_runs_first_of_all()
    {
        // A live emulator holds both the AVD images and the SDK's qemu binaries, so it has to go before the
        // adb server and before any delete — whatever order the actions were ticked in.
        var plan = Build().Service.Plan(
        [
            TeardownAction.DeleteAllAvds,
            TeardownAction.StopAdbServer,
            TeardownAction.StopEmulators,
        ]);

        Assert.Equal(TeardownAction.StopEmulators.ToString(), plan[0].Id);
        Assert.Equal(TeardownAction.StopAdbServer.ToString(), plan[1].Id);
    }

    [Fact]
    public void Stopping_a_running_emulator_frees_the_avds_so_they_delete()
    {
        // The pstore.bin case: a live emulator holds the AVD's images open, so deleting them would fail on
        // locked files. Stopping it first — which teardown now does — clears the way in one run.
        _avds.Add("medium_phone");
        var rig = Build(processes: new FakeProcessInspector().With(31337, "qemu-system-x86_64", QemuExe));
        rig.Probe.WithFile(EmulatorExe);

        var outcomes = rig.Service.Execute(
            [TeardownAction.StopEmulators, TeardownAction.DeleteAllAvds],
            TeardownService.ConfirmationPhrase);

        Assert.All(outcomes, o => Assert.True(o.Succeeded, o.Message));
        Assert.Contains(31337, rig.Processes.Terminated);
        Assert.Empty(_avds.Store.List());
    }

    [Fact]
    public void An_emulator_from_another_sdk_isnt_claimed_as_ours_to_stop()
    {
        // Detection is by where the executable lives. A qemu from a different SDK holds its own files, not
        // this SDK's, so this page has nothing true to say about it.
        var rig = Build(processes: new FakeProcessInspector()
            .With(9, "qemu-system-x86_64", @"D:\other-sdk\emulator\qemu-system-x86_64.exe"));
        rig.Probe.WithFile(EmulatorExe);

        Assert.True(Item(rig.Service.Inspect(), TeardownAction.StopEmulators).AlreadyDone);
    }

    // --- The reverse lookup: what's locking the AVDs ---

    [Fact]
    public void No_locked_avd_files_means_no_holders()
    {
        _avds.Add("medium_phone");

        Assert.Empty(Build().Service.AvdFileHolders());
    }

    [Fact]
    public void Names_whatever_is_holding_an_avds_files_open()
    {
        // The whole point of the reverse lookup: it catches a holder the image heuristic can't — here an
        // IDE, running from nowhere near the SDK, with a handle on pstore.bin.
        _avds.Add("medium_phone");
        var pstore = Path.Combine(_avds.Root, "medium_phone.avd", "pstore.bin");
        File.WriteAllText(pstore, "");
        var rig = Build(processes: new FakeProcessInspector()
            .WithHolder(pstore, 1234, "studio64", @"C:\Program Files\Android\Android Studio\bin\studio64.exe"));

        var holder = Assert.Single(rig.Service.AvdFileHolders());

        Assert.Equal("studio64 (1234)", holder.Describe);
    }

    [Fact]
    public void The_same_holder_across_several_files_is_listed_once()
    {
        _avds.Add("medium_phone");
        var dir = Path.Combine(_avds.Root, "medium_phone.avd");
        var pstore = Path.Combine(dir, "pstore.bin");
        var userdata = Path.Combine(dir, "userdata-qemu.img");
        File.WriteAllText(pstore, "");
        File.WriteAllText(userdata, "");
        var rig = Build(processes: new FakeProcessInspector()
            .WithHolder(pstore, 31337, "qemu-system-x86_64")
            .WithHolder(userdata, 31337, "qemu-system-x86_64"));

        Assert.Single(rig.Service.AvdFileHolders());
    }

    [Fact]
    public void Killing_a_holder_ends_it_and_it_drops_off_the_list()
    {
        _avds.Add("medium_phone");
        var pstore = Path.Combine(_avds.Root, "medium_phone.avd", "pstore.bin");
        File.WriteAllText(pstore, "");
        var rig = Build(processes: new FakeProcessInspector()
            .WithHolder(pstore, 1234, "studio64"));

        Assert.True(rig.Service.KillHolder(1234));

        Assert.Contains(1234, rig.Processes.Terminated);
        Assert.Empty(rig.Service.AvdFileHolders());
    }

    [Fact]
    public void A_holder_that_wont_die_is_reported_as_still_there()
    {
        _avds.Add("medium_phone");
        var pstore = Path.Combine(_avds.Root, "medium_phone.avd", "pstore.bin");
        File.WriteAllText(pstore, "");
        var processes = new FakeProcessInspector().WithHolder(pstore, 1234, "studio64");
        processes.TerminateFails = true;
        var rig = Build(processes: processes);

        Assert.False(rig.Service.KillHolder(1234));
        // Still holding, so it stays on the list to be dealt with by hand.
        Assert.Single(rig.Service.AvdFileHolders());
    }

    // --- Ordering and reporting ---

    [Fact]
    public void Actions_run_in_reverse_setup_order_whatever_order_they_were_selected_in()
    {
        // The CLI must go last: uninstalling it first would leave the earlier steps unable to inspect
        // anything.
        _avds.Add("medium_phone");
        var rig = Build();

        var outcomes = rig.Service.Execute(
        [
            TeardownAction.DeleteCliData,
            TeardownAction.UninstallCli,
            TeardownAction.ClearAndroidHome,
            TeardownAction.DeleteSdkDirectory,
            TeardownAction.DeleteAllAvds,
        ], TeardownService.ConfirmationPhrase);

        Assert.Equal(
        [
            TeardownAction.DeleteAllAvds,
            TeardownAction.ClearAndroidHome,
            // The SDK before the CLI, so the CLI's own progress.Reports SDK path is still available as a cross-check.
            TeardownAction.DeleteSdkDirectory,
            TeardownAction.UninstallCli,
            TeardownAction.DeleteCliData,
        ], outcomes.Select(o => o.Action).ToArray());
    }

    [Fact]
    public void The_plan_matches_the_execution_order()
    {
        var plan = Build().Service.Plan([TeardownAction.UninstallCli, TeardownAction.DeleteAllAvds]);

        Assert.Equal(
            [TeardownAction.DeleteAllAvds.ToString(), TeardownAction.UninstallCli.ToString()],
            plan.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void Only_the_selected_actions_run()
    {
        _avds.Add("medium_phone");
        var rig = Build();

        rig.Service.Execute([TeardownAction.ClearAndroidHome], TeardownService.ConfirmationPhrase);

        Assert.Null(rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
        // Untouched.
        Assert.Single(_avds.Store.List());
        Assert.True(Directory.Exists(CliBin));
        Assert.True(Directory.Exists(SdkRoot));
        Assert.Equal(0, rig.Editor.PathWrites);
    }

    [Fact]
    public void Every_planned_step_is_settled_so_no_row_is_left_spinning()
    {
        _avds.Add("medium_phone");
        var rig = Build();
        var progress = new RecordingProgress<OperationStepProgress>();

        var actions = new[] { TeardownAction.DeleteAllAvds, TeardownAction.ClearAndroidHome };
        rig.Service.Execute(actions, TeardownService.ConfirmationPhrase,
            progress);

        var settled = progress.Reports
            .Where(r => r.Output is null && r.State != OperationStepState.Running)
            .Select(r => r.StepId)
            .ToHashSet();

        foreach (var step in rig.Service.Plan(actions))
            Assert.Contains(step.Id, settled);
    }

    [Fact]
    public void One_failing_action_doesnt_stop_the_others()
    {
        _avds.Add("medium_phone");
        var rig = Build(uninstallWorks: false);

        var outcomes = rig.Service.Execute(
            [TeardownAction.UninstallCli, TeardownAction.ClearAndroidHome],
            TeardownService.ConfirmationPhrase);

        Assert.False(outcomes.Single(o => o.Action == TeardownAction.UninstallCli).Succeeded);
        Assert.True(outcomes.Single(o => o.Action == TeardownAction.ClearAndroidHome).Succeeded);
        Assert.Null(rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
    }

    [Fact]
    public void A_full_teardown_leaves_nothing_left_to_do()
    {
        // The round trip that matters: tear everything down, then confirm inspection agrees it's clean.
        _avds.Add("medium_phone");
        var rig = Build(machineAndroidHome: @"C:\machine\sdk", legacyCliData: true);

        var actions = Enum.GetValues<TeardownAction>()
            .Where(a => Item(rig.Service.Inspect(), a).Available)
            .ToArray();

        rig.Service.Execute(actions, TeardownService.ConfirmationPhrase);

        var after = rig.Service.Inspect();
        Assert.All(after, item => Assert.False(item.Available,
            $"“{item.Title}” still reports something to do: {item.Detail}"));
    }

    // --- The app's own caches ---

    [Fact]
    public void Teardown_clears_the_stale_sdk_and_cli_caches()
    {
        // The reported bug: teardown removes the CLI and SDK, but the SDK page kept listing packages as
        // "installed" — it was reading sdk-catalog.json, an app-owned cache teardown never invalidated. Both
        // convenience caches must be dropped so the next page load reads reality, not a torn-down machine's
        // ghost. (See the SDK-page cache in SdkCatalogCache — its key doesn't depend on the SDK existing.)
        var rig = Build();
        Directory.CreateDirectory(rig.Store.Root);
        File.WriteAllText(rig.Store.SdkCacheFile, "{}");
        File.WriteAllText(rig.Store.CliInfoCacheFile, "{}");

        try
        {
            rig.Service.Execute([TeardownAction.ClearAndroidHome], TeardownService.ConfirmationPhrase);

            Assert.False(File.Exists(rig.Store.SdkCacheFile), "the SDK catalogue cache should be cleared");
            Assert.False(File.Exists(rig.Store.CliInfoCacheFile), "the cached android info should be cleared");
        }
        finally
        {
            try { if (Directory.Exists(rig.Store.Root)) Directory.Delete(rig.Store.Root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void A_refused_teardown_leaves_the_caches_alone()
    {
        // Cache-clearing is part of a real run, not a side effect of merely calling Execute — a wrong
        // confirmation phrase must change nothing at all, caches included.
        var rig = Build();
        Directory.CreateDirectory(rig.Store.Root);
        File.WriteAllText(rig.Store.SdkCacheFile, "{}");

        try
        {
            Assert.Throws<ArgumentException>(() =>
                rig.Service.Execute([TeardownAction.ClearAndroidHome], "nope"));

            Assert.True(File.Exists(rig.Store.SdkCacheFile), "a refused run must not touch the caches");
        }
        finally
        {
            try { if (Directory.Exists(rig.Store.Root)) Directory.Delete(rig.Store.Root, recursive: true); } catch { }
        }
    }

    sealed class StubSettings : ISettingsStore
    {
        readonly EmuwrenSettings _settings = new();
        public EmuwrenSettings Get() => _settings;
        public void Save(EmuwrenSettings settings) { }
    }
}
