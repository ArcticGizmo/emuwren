using Emuwren.Core.Cli;
using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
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

    // --- Profiles ---

    [Fact]
    public void Reads_the_device_profiles()
    {
        using var home = new TempAvdHome();
        var (service, process) = Build(home);
        process.Responds((exe, args) => exe == CliExe && args.Contains("--list-profiles")
            ? new ProcessResult("", [], 0,
                "large_desktop\nmedium_desktop\nmedium_phone\nmedium_tablet\nsmall_desktop\nsmall_phone\n", "")
            : null);

        var profiles = service.Profiles();

        Assert.Equal(6, profiles.Count);
        Assert.Contains("medium_phone", profiles);
        Assert.Equal("emulator create --list-profiles", process.Calls[0].ArgLine);
    }

    [Fact]
    public void A_usage_banner_is_not_mistaken_for_a_profile()
    {
        using var home = new TempAvdHome();
        var (service, process) = Build(home);
        process.Returns("Usage: android emulator create [-h] <profile>\nmedium_phone\n", "--list-profiles");

        Assert.Equal(["medium_phone"], service.Profiles());
    }

    // --- Create ---

    [Fact]
    public void Creating_verifies_against_the_disk_and_reports_the_name_that_appeared()
    {
        using var home = new TempAvdHome();
        var (service, process) = Build(home);
        // The CLI derives the name from the profile and doesn't say what it chose, so the disk decides.
        process.Responds((exe, args) =>
        {
            if (exe != CliExe || !args.Contains("create")) return null;
            home.Add("medium_phone");
            return new ProcessResult("", [], 0, "Created.\n", "");
        });

        Assert.Equal("medium_phone", service.Create("medium_phone"));
    }

    [Fact]
    public void Creating_something_that_already_exists_is_not_a_failure()
    {
        using var home = new TempAvdHome();
        home.Add("medium_phone");
        var (service, _) = Build(home);

        Assert.Equal("medium_phone", service.Create("medium_phone"));
    }

    [Fact]
    public void Creating_reports_a_real_diagnostic()
    {
        using var home = new TempAvdHome();
        var (service, process) = Build(home);
        process.Default = new ProcessResult("", [], 0, "", "Error: no system image for that profile\n");

        var ex = Assert.Throws<InvalidOperationException>(() => service.Create("medium_phone"));
        Assert.Contains("no system image", ex.Message);
    }

    [Fact]
    public void Creating_that_produced_nothing_on_disk_is_reported_as_failed()
    {
        using var home = new TempAvdHome();
        var (service, _) = Build(home);

        var ex = Assert.Throws<InvalidOperationException>(() => service.Create("medium_phone"));
        Assert.Contains("no new AVD appeared", ex.Message);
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
