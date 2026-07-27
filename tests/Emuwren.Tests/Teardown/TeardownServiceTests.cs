using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;
using Emuwren.Core.Settings;
using Emuwren.Core.Teardown;
using Emuwren.Tests.Emulator;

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
    const string Sdk = @"C:\sdk";
    const string CliExe = @"C:\winget\android.exe";
    const string Winget = @"C:\winget\winget.exe";

    readonly TempAvdHome _avds = new();
    readonly string _cliData;

    public TeardownServiceTests()
    {
        // A temp stand-in for %USERPROFILE%\.android\cli. The service deletes this recursively, so it
        // must never be the real one.
        _cliData = Path.Combine(Path.GetTempPath(), "emuwren-clidata-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        _avds.Dispose();
        try { if (Directory.Exists(_cliData)) Directory.Delete(_cliData, recursive: true); } catch { }
    }

    sealed record Rig(
        TeardownService Service,
        FakeEnvironmentEditor Editor,
        RecordingProcessRunner Process,
        FakeFileProbe Probe);

    Rig Build(
        string? userAndroidHome = Sdk,
        string? machineAndroidHome = null,
        string? userPath = @"C:\a;%ANDROID_HOME%\platform-tools",
        string? machinePath = "",
        bool cliInstalled = true,
        bool hasWinget = true,
        bool cliDataExists = true,
        bool uninstallWorks = true)
    {
        var probe = new FakeFileProbe().WithDirectory(Path.Combine(Sdk, "platform-tools"));
        if (hasWinget) probe.WithFile(Winget);
        if (cliInstalled) probe.WithFile(CliExe);
        if (cliDataExists)
        {
            Directory.CreateDirectory(Path.Combine(_cliData, "bundles"));
            File.WriteAllText(Path.Combine(_cliData, "bundles", "main.jar"), "not really a jar");
            probe.WithDirectory(_cliData);
        }

        var editor = new FakeEnvironmentEditor().WithPath(userPath).WithMachinePath(machinePath);
        if (userAndroidHome is not null) editor.WithVariable(EnvironmentService.AndroidHomeVar, userAndroidHome);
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

        var cliRunner = new AndroidCliRunner(process, locator, settings, Context);
        var cli = new AndroidCliService(cliRunner, new AndroidCliInstaller(process, probe, locator, Context));
        var tools = new SdkTools(environment, probe);
        var adb = new AdbService(process, tools);

        var service = new TeardownService(editor, environment, cli, locator, _avds.Store, adb,
            process, probe, Context, () => _cliData);

        return new Rig(service, editor, process, probe);
    }

    static TeardownItem Item(IReadOnlyList<TeardownItem> items, TeardownAction action)
        => items.Single(i => i.Action == action);

    // --- The confirmation gate ---

    [Fact]
    public void Nothing_runs_without_the_confirmation_phrase()
    {
        var rig = Build();

        var ex = Assert.Throws<ArgumentException>(() => rig.Service.Execute(
            [TeardownAction.ClearAndroidHome], "yes please"));

        Assert.Contains(TeardownService.ConfirmationPhrase, ex.Message);
        // And nothing happened.
        Assert.Equal(Sdk, rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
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
        var rig = Build();
        var pathBefore = rig.Editor.RawPath;

        rig.Service.Inspect();
        rig.Service.Inspect();

        Assert.Equal(Sdk, rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
        Assert.Equal(pathBefore, rig.Editor.RawPath);
        Assert.Equal(0, rig.Editor.PathWrites);
        Assert.True(Directory.Exists(_cliData));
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

        Assert.Contains(Sdk, Item(items, TeardownAction.ClearAndroidHome).Detail);
        Assert.Contains("medium_phone", Item(items, TeardownAction.DeleteAllAvds).Detail);
        Assert.Contains(_cliData, Item(items, TeardownAction.DeleteCliData).Detail);
        Assert.Contains(CliExe, Item(items, TeardownAction.UninstallCli).Detail);
    }

    [Fact]
    public void Deleting_avds_is_flagged_as_unrecoverable()
    {
        _avds.Add("medium_phone");

        Assert.True(Item(Build().Service.Inspect(), TeardownAction.DeleteAllAvds).Irreversible);
    }

    // --- ANDROID_HOME ---

    [Fact]
    public void Clears_a_user_scope_android_home()
    {
        var rig = Build();

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Contains(Sdk, outcome.Message);
        Assert.Null(rig.Editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
    }

    [Fact]
    public void A_machine_scope_android_home_is_reported_as_unclearable_rather_than_offered()
    {
        // This is the case on the development machine: ANDROID_HOME lives in HKLM. Offering to "clear" it
        // would remove a user override that doesn't exist and leave the machine exactly as it was.
        var rig = Build(userAndroidHome: null, machineAndroidHome: Sdk);

        var item = Item(rig.Service.Inspect(), TeardownAction.ClearAndroidHome);

        Assert.False(item.Available);
        Assert.Contains("admin", item.Blocker!);
        Assert.Contains("whole machine", item.Detail);
    }

    [Fact]
    public void Clearing_reports_a_surviving_machine_value_instead_of_a_bare_success()
    {
        // A teardown that silently leaves the value behind is worse than one that refuses: the next setup
        // test starts from a state you believe you cleared.
        var rig = Build(userAndroidHome: @"C:\user\sdk", machineAndroidHome: @"C:\machine\sdk");

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.Contains(@"C:\machine\sdk", outcome.Message);
        Assert.Contains("still there", outcome.Message);
    }

    [Fact]
    public void Clearing_an_unset_variable_that_survives_machine_wide_is_not_a_success()
    {
        var rig = Build(userAndroidHome: null, machineAndroidHome: Sdk);

        var outcome = rig.Service.Execute(
            [TeardownAction.ClearAndroidHome], TeardownService.ConfirmationPhrase).Single();

        Assert.False(outcome.Succeeded);
        Assert.Contains("admin", outcome.Message);
    }

    [Fact]
    public void An_already_unset_variable_reads_as_done()
    {
        var rig = Build(userAndroidHome: null);

        var item = Item(rig.Service.Inspect(), TeardownAction.ClearAndroidHome);

        Assert.True(item.AlreadyDone);
        Assert.Null(item.Blocker);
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
        var rig = Build(userPath: @"C:\a", machinePath: $@"C:\windows;{Sdk}\platform-tools");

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
    public void Deletes_the_cli_data_directory()
    {
        var rig = Build();
        Assert.True(Directory.Exists(_cliData));

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteCliData], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
        Assert.False(Directory.Exists(_cliData));
    }

    [Fact]
    public void Deleting_absent_cli_data_is_a_success_not_an_error()
    {
        var rig = Build(cliDataExists: false);
        if (Directory.Exists(_cliData)) Directory.Delete(_cliData, true);

        var outcome = rig.Service.Execute(
            [TeardownAction.DeleteCliData], TeardownService.ConfirmationPhrase).Single();

        Assert.True(outcome.Succeeded);
    }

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
        var rig = Build();
        var adb = Path.Combine(Sdk, "platform-tools", "adb.exe");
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
            TeardownAction.DeleteAllAvds,
        ], TeardownService.ConfirmationPhrase);

        Assert.Equal(
        [
            TeardownAction.DeleteAllAvds,
            TeardownAction.ClearAndroidHome,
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
        Assert.True(Directory.Exists(_cliData));
        Assert.Equal(0, rig.Editor.PathWrites);
    }

    [Fact]
    public void Every_planned_step_is_settled_so_no_row_is_left_spinning()
    {
        _avds.Add("medium_phone");
        var rig = Build();
        var reported = new List<OperationStepProgress>();

        var actions = new[] { TeardownAction.DeleteAllAvds, TeardownAction.ClearAndroidHome };
        rig.Service.Execute(actions, TeardownService.ConfirmationPhrase,
            new Progress<OperationStepProgress>(reported.Add));

        var settled = reported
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
        var rig = Build();

        var actions = Enum.GetValues<TeardownAction>()
            .Where(a => Item(rig.Service.Inspect(), a).Available)
            .ToArray();

        rig.Service.Execute(actions, TeardownService.ConfirmationPhrase);

        var after = rig.Service.Inspect();
        Assert.All(after, item => Assert.False(item.Available,
            $"“{item.Title}” still reports something to do: {item.Detail}"));
    }

    sealed class StubSettings : ISettingsStore
    {
        readonly EmuwrenSettings _settings = new();
        public EmuwrenSettings Get() => _settings;
        public void Save(EmuwrenSettings settings) { }
    }
}
