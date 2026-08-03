using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Operations;
using Emuwren.Core.Processes;
using Emuwren.Core.Settings;

namespace Emuwren.Tests.Emulator;

public class EmulatorServiceTests
{
    const string CliExe = @"C:\tools\android.exe";
    const string Sdk = @"C:\sdk";
    static readonly string Adb = Path.Combine(Sdk, "platform-tools", "adb.exe");
    static readonly string EmulatorExe = Path.Combine(Sdk, "emulator", "emulator.exe");

    static (EmulatorService Service, RecordingProcessRunner Process) Build(TempAvdHome home)
    {
        var probe = new FakeFileProbe().WithFile(CliExe, Adb, EmulatorExe);
        var process = new RecordingProcessRunner();

        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var environment = new EnvironmentService(editor, probe);
        var tools = new SdkTools(environment, probe);

        var settings = new StubSettings();
        var cli = new AndroidCliRunner(process, new AndroidCliLocator(probe), settings,
            () => new CliSearchContext(null, [@"C:\tools"], @"C:\nope", @"C:\nope"));

        var adb = new AdbService(process, tools);
        return (new EmulatorService(cli, process, home.Store, adb, tools), process);
    }

    /// <summary>Make adb report <paramref name="avdName"/> running on <paramref name="serial"/>.</summary>
    static void Running(RecordingProcessRunner process, string serial, string avdName, string state = "device")
    {
        process.Responds((exe, args) =>
            exe == Adb && args.Contains("devices")
                ? new ProcessResult("", [], 0, $"List of devices attached\n{serial}\t{state}\n", "")
                : null);
        process.Responds((exe, args) =>
            exe == Adb && args.Contains("avd")
                ? new ProcessResult("", [], 0, $"{avdName}\nOK\n", "")
                : null);
    }

    // --- Listing ---

    [Fact]
    public void Lists_avds_from_disk_rather_than_from_the_cli()
    {
        // The disk is the authority, and `emulator -list-avds` returns nothing at all on a stock Windows
        // box. Reading the folder also gets the full configuration in the same pass.
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);

        var listed = service.List();

        var status = Assert.Single(listed);
        Assert.Equal("medium_phone", status.Avd.Name);
        Assert.Equal(2048, status.Avd.Hardware.RamMb);
        Assert.DoesNotContain(process.Calls, c => c.ArgLine.Contains("emulator list"));
    }

    [Fact]
    public void An_avd_with_nothing_running_reads_as_stopped()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, _) = Build(home);

        var status = Assert.Single(service.List());

        Assert.False(status.IsRunning);
        Assert.Equal("Stopped", status.StateLabel);
    }

    [Fact]
    public void A_running_avd_is_matched_to_its_serial()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);
        Running(process, "emulator-5554", "medium_phone");

        var status = Assert.Single(service.List());

        Assert.True(status.IsRunning);
        Assert.True(status.IsReady);
        Assert.Equal("emulator-5554", status.Running!.Serial);
        Assert.Equal("Running (emulator-5554)", status.StateLabel);
    }

    [Fact]
    public void A_booting_avd_reads_as_starting_rather_than_running()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);
        // Offline means it's up but not finished booting — and adb won't answer `emu avd name` yet.
        process.Responds((exe, args) => exe == Adb && args.Contains("devices")
            ? new ProcessResult("", [], 0, "List of devices attached\nemulator-5554\toffline\n", "")
            : null);

        var status = Assert.Single(service.List());

        // Unmatched, because an offline emulator can't tell us which AVD it is.
        Assert.False(status.IsRunning);
    }

    [Fact]
    public void An_emulator_with_no_matching_avd_is_surfaced_as_a_stray()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);
        Running(process, "emulator-5554", "deleted_device");

        var stray = Assert.Single(service.Unmatched());

        Assert.Equal("emulator-5554", stray.Serial);
        Assert.Equal("deleted_device", stray.AvdName);
    }

    // --- Create (synthesised from a blueprint) ---
    //
    // Emuwren writes the AVD's files itself: the Android CLI can only create from a profile, and there is no
    // avdmanager here. So a create is pure disk I/O through the store — no process is shelled out at all.

    static AvdBlueprint Blueprint(
        string name = "test_avd",
        string image = "system-images/android-36/google_apis_playstore/x86_64",
        string device = "medium_phone",
        int? ram = null)
        => new(name, null, DeviceProfiles.ById(device)!, SystemImage.FromPath(image)!, RamMb: ram);

    [Fact]
    public void Creating_writes_the_avd_and_reads_it_back_without_shelling_out()
    {
        using var home = new TempAvdHome();
        var (service, process) = Build(home);

        var name = service.Create(Blueprint("pixel_api36", ram: 4096));

        Assert.Equal("pixel_api36", name);
        var created = home.Store.Load("pixel_api36");
        Assert.NotNull(created);
        Assert.Equal(4096, created!.Hardware.RamMb);
        Assert.Equal("system-images/android-36/google_apis_playstore/x86_64/", created.SystemImage);
        // No tool is involved in a create — not emulator create, not anything.
        Assert.DoesNotContain(process.Calls, c => c.ArgLine.Contains("create"));
    }

    [Fact]
    public void Creating_a_name_that_already_exists_is_refused()
    {
        using var home = new TempAvdHome();
        home.Add("test_avd");
        var (service, _) = Build(home);

        var ex = Assert.Throws<InvalidOperationException>(() => service.Create(Blueprint("test_avd")));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public void An_invalid_name_is_rejected_before_anything_is_written()
    {
        using var home = new TempAvdHome();
        var (service, _) = Build(home);

        Assert.Throws<ArgumentException>(() => service.Create(Blueprint("no spaces allowed")));
        Assert.Empty(home.Store.List());
    }

    /// <summary>Run a create against <paramref name="home"/>, collecting every progress report.</summary>
    static (string? Created, Exception? Failed, IReadOnlyList<OperationStepProgress> Reported) CreateReporting(
        EmulatorService service, AvdBlueprint blueprint)
    {
        var progress = new RecordingProgress<OperationStepProgress>();
        try
        {
            return (service.Create(blueprint, progress), null, progress.Reports);
        }
        catch (Exception ex)
        {
            return (null, ex, progress.Reports);
        }
    }

    static OperationStepProgress Settled(IReadOnlyList<OperationStepProgress> reported, string step)
        => reported.Last(r => r.StepId == step && r.Output is null && r.State != OperationStepState.Running);

    [Fact]
    public void Creating_reports_the_device_it_read_back()
    {
        using var home = new TempAvdHome();
        var (service, _) = Build(home);

        var (created, _, reported) = CreateReporting(service, Blueprint("test_avd"));

        Assert.Equal("test_avd", created);
        var verify = Settled(reported, EmulatorService.StepCreateVerify);
        Assert.Equal(OperationStepState.Done, verify.State);
        Assert.Contains("API 36", verify.Detail);
        Assert.Contains("x86_64", verify.Detail);
        Assert.Contains("google_apis_playstore", verify.Detail);
    }

    [Fact]
    public void A_failed_create_settles_both_rows_rather_than_leaving_one_spinning()
    {
        using var home = new TempAvdHome();
        home.Add("test_avd"); // force a duplicate-name failure
        var (service, _) = Build(home);

        var (_, failed, reported) = CreateReporting(service, Blueprint("test_avd"));

        Assert.NotNull(failed);
        Assert.Equal(OperationStepState.Error, Settled(reported, EmulatorService.StepCreate).State);
        // Pending, not Running — the verify genuinely never happened.
        Assert.Equal(OperationStepState.Pending, Settled(reported, EmulatorService.StepCreateVerify).State);
    }

    [Fact]
    public void The_create_plan_covers_every_step_the_run_reports()
    {
        using var home = new TempAvdHome();
        var (service, _) = Build(home);

        var (_, _, reported) = CreateReporting(service, Blueprint("test_avd"));
        var planned = EmulatorService.PlanCreate("test_avd").Select(s => s.Id).ToHashSet();

        // A report against an unplanned id would never appear in the window.
        Assert.All(reported, r => Assert.Contains(r.StepId, planned));
        Assert.All(planned, id => Assert.Contains(reported, r => r.StepId == id));
    }

    // --- Start / stop ---

    [Fact]
    public void Starting_passes_the_avd_name()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);

        service.Start("medium_phone");

        Assert.Equal("emulator start medium_phone", process.Calls[0].ArgLine);
    }

    [Fact]
    public void A_cold_boot_adds_the_cold_flag_before_the_name()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);

        service.Start("medium_phone", coldBoot: true);

        Assert.Equal("emulator start --cold medium_phone", process.Calls[0].ArgLine);
    }

    [Fact]
    public void Stopping_resolves_the_serial_because_the_cli_wants_one_not_a_name()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);
        Running(process, "emulator-5554", "medium_phone");

        service.Stop("medium_phone");

        Assert.Contains(process.Calls, c => c.ArgLine == "emulator stop emulator-5554");
    }

    [Fact]
    public void Stopping_something_that_isnt_running_says_so()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, _) = Build(home);

        var ex = Assert.Throws<InvalidOperationException>(() => service.Stop("medium_phone"));
        Assert.Contains("doesn't appear to be running", ex.Message);
    }

    // --- Remove / wipe ---

    [Fact]
    public void Removing_a_stopped_avd_goes_through_the_cli()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);

        service.Remove("medium_phone");

        Assert.Contains(process.Calls, c => c.ArgLine == "emulator remove medium_phone");
    }

    [Fact]
    public void Removing_a_running_avd_is_refused()
    {
        // Deleting underneath a running emulator leaves a half-deleted device behind.
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);
        Running(process, "emulator-5554", "medium_phone");

        var ex = Assert.Throws<InvalidOperationException>(() => service.Remove("medium_phone"));
        Assert.Contains("Stop “medium_phone” before deleting", ex.Message);
    }

    [Fact]
    public void Wiping_goes_through_emulator_exe_with_the_avd_home_in_its_environment()
    {
        // The load-bearing bit: without ANDROID_AVD_HOME, emulator.exe finds no AVDs at all on Windows,
        // because it looks under ANDROID_AVD_HOME or HOME and Windows sets neither.
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);

        service.WipeData("medium_phone");

        var call = Assert.Single(process.Calls, c => c.Executable == EmulatorExe);
        Assert.Contains("-wipe-data", call.Arguments);
        Assert.Contains("medium_phone", call.Arguments);
        Assert.Equal(home.Root, call.Env(AvdStore.AvdHomeVar));
    }

    [Fact]
    public void Wiping_a_running_avd_is_refused()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, process) = Build(home);
        Running(process, "emulator-5554", "medium_phone");

        var ex = Assert.Throws<InvalidOperationException>(() => service.WipeData("medium_phone"));
        Assert.Contains("before wiping", ex.Message);
    }

    [Fact]
    public void The_tools_own_avd_list_is_also_given_the_avd_home()
    {
        using var home = new TempAvdHome();
        var (service, process) = Build(home);
        process.Responds((exe, _) => exe == EmulatorExe
            ? new ProcessResult("", [], 0, "medium_phone\n", "")
            : null);

        Assert.Equal(["medium_phone"], service.ToolVisibleAvds());

        var call = Assert.Single(process.Calls, c => c.Executable == EmulatorExe);
        Assert.Equal(home.Root, call.Env(AvdStore.AvdHomeVar));
    }

    sealed class StubSettings : ISettingsStore
    {
        readonly EmuwrenSettings _settings = new();
        public EmuwrenSettings Get() => _settings;
        public void Save(EmuwrenSettings settings) { }
    }
}
