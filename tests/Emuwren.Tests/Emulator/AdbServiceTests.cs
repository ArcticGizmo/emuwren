using Emuwren.Core.Emulator;
using Emuwren.Core.Env;
using Emuwren.Core.Processes;

namespace Emuwren.Tests.Emulator;

public class AdbServiceTests
{
    const string Sdk = @"C:\sdk";
    static readonly string Adb = Path.Combine(Sdk, "platform-tools", "adb.exe");

    static (AdbService Service, RecordingProcessRunner Process) Build(bool hasAdb = true)
    {
        var probe = new FakeFileProbe().WithDirectory(Path.Combine(Sdk, "platform-tools"));
        if (hasAdb) probe.WithFile(Adb);

        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var tools = new SdkTools(new EnvironmentService(editor, probe), probe);

        var process = new RecordingProcessRunner();
        return (new AdbService(process, tools), process);
    }

    /// <summary>Verbatim shape of <c>adb devices -l</c> output.</summary>
    const string DeviceList = """
        List of devices attached
        emulator-5554          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64xa
        emulator-5556          offline
        R58M12345XY            device product:beyond1lte model:SM_G973F device:beyond1
        """;

    [Fact]
    public void Parses_the_device_list()
    {
        var (service, process) = Build();
        process.Returns(DeviceList, "devices", "-l");
        process.Responds((_, args) => args.Contains("avd")
            ? new ProcessResult("", [], 0, "medium_phone\nOK\n", "")
            : null);

        var devices = service.Devices();

        Assert.Equal(3, devices.Count);
        Assert.Equal("emulator-5554", devices[0].Serial);
        Assert.Equal("device", devices[0].State);
        Assert.True(devices[0].Ready);
        Assert.True(devices[0].IsEmulator);
        Assert.Equal("sdk_gphone64_x86_64", devices[0].Model);
    }

    [Fact]
    public void The_banner_line_is_not_mistaken_for_a_device()
    {
        var (service, process) = Build();
        process.Returns("List of devices attached\n", "devices");

        Assert.Empty(service.Devices());
    }

    [Fact]
    public void Daemon_chatter_is_ignored()
    {
        var (service, process) = Build();
        process.Returns("* daemon not running; starting now at tcp:5037\n* daemon started successfully\n" +
                        "List of devices attached\n", "devices");

        Assert.Empty(service.Devices());
    }

    [Fact]
    public void An_offline_emulator_is_reported_but_not_ready()
    {
        var (service, process) = Build();
        process.Returns(DeviceList, "devices", "-l");

        var offline = service.Devices().Single(d => d.Serial == "emulator-5556");

        Assert.False(offline.Ready);
        Assert.True(offline.IsEmulator);
        // Asking an offline emulator for its AVD name just hangs, so it isn't asked.
        Assert.Null(offline.AvdName);
    }

    [Fact]
    public void A_physical_handset_is_listed_but_not_treated_as_an_emulator()
    {
        var (service, process) = Build();
        process.Returns(DeviceList, "devices", "-l");

        var phone = service.Devices().Single(d => d.Serial == "R58M12345XY");

        Assert.False(phone.IsEmulator);
        Assert.Equal("SM_G973F", phone.Model);
        Assert.Null(phone.AvdName);
    }

    [Fact]
    public void The_avd_name_is_resolved_for_a_ready_emulator()
    {
        var (service, process) = Build();
        process.Returns(DeviceList, "devices", "-l");
        process.Responds((_, args) => args.Contains("avd")
            ? new ProcessResult("", [], 0, "medium_phone\nOK\n", "")
            : null);

        var emulator = service.Devices().Single(d => d.Serial == "emulator-5554");

        Assert.Equal("medium_phone", emulator.AvdName);
        // Resolved per-device with an explicit -s, since `devices -l` doesn't carry the AVD name.
        Assert.Contains(process.Calls, c => c.ArgLine == "-s emulator-5554 emu avd name");
    }

    [Fact]
    public void The_OK_acknowledgement_is_not_mistaken_for_the_avd_name()
    {
        var (service, process) = Build();
        process.Returns("OK\nmedium_phone\n", "avd");

        Assert.Equal("medium_phone", service.AvdName("emulator-5554"));
    }

    [Fact]
    public void Devices_is_empty_rather_than_throwing_when_adb_isnt_installed()
    {
        // The Emulators page renders this beside a "platform-tools isn't installed" notice, so it mustn't
        // fall over on the way.
        var (service, _) = Build(hasAdb: false);

        Assert.Empty(service.Devices());
    }

    [Fact]
    public void A_failing_adb_yields_no_devices_rather_than_an_exception()
    {
        var (service, process) = Build();
        process.Default = new ProcessResult("", [], 1, "", "adb: no permissions");

        Assert.Empty(service.Devices());
    }

    [Fact]
    public void Reads_a_device_property()
    {
        var (service, process) = Build();
        process.Returns("36\n", "getprop");

        Assert.Equal("36", service.GetProperty("emulator-5554", "ro.build.version.sdk"));
        Assert.Contains(process.Calls,
            c => c.ArgLine == "-s emulator-5554 shell getprop ro.build.version.sdk");
    }

    [Fact]
    public void Reads_the_properties_worth_showing()
    {
        var (service, process) = Build();
        process.Returns("value\n", "getprop");

        var properties = service.DeviceProperties("emulator-5554");

        Assert.Contains("ro.build.version.sdk", properties.Keys);
        Assert.Contains("ro.product.cpu.abi", properties.Keys);
    }

    [Fact]
    public void A_property_the_device_doesnt_have_is_simply_absent()
    {
        var (service, process) = Build();
        process.Default = new ProcessResult("", [], 1, "", "");

        Assert.Empty(service.DeviceProperties("emulator-5554"));
    }

    [Fact]
    public void Clearing_the_log_uses_logcat_minus_c()
    {
        var (service, process) = Build();

        service.ClearLogcat("emulator-5554");

        Assert.Equal("-s emulator-5554 logcat -c", process.Calls[0].ArgLine);
    }

    [Fact]
    public void Streaming_the_log_asks_for_the_parseable_time_format()
    {
        var (service, process) = Build();

        service.StreamLogcat("emulator-5554", _ => { }, CancellationToken.None);

        // -v time is what LogcatLine.Parse expects; any other format would parse as Unknown throughout.
        Assert.Equal("-s emulator-5554 logcat -v time", process.Calls[0].ArgLine);
    }

    [Fact]
    public void Streamed_lines_reach_the_caller()
    {
        var (service, process) = Build();
        process.Returns("07-27 21:04:11.123 I/Tag( 1): hello\n", "logcat");

        var lines = new List<string>();
        service.StreamLogcat("emulator-5554", lines.Add, CancellationToken.None);

        Assert.Contains("07-27 21:04:11.123 I/Tag( 1): hello", lines);
    }

    [Fact]
    public void Streaming_without_adb_throws_a_legible_error_naming_the_package()
    {
        var (service, _) = Build(hasAdb: false);

        var ex = Assert.Throws<SdkToolMissingException>(
            () => service.StreamLogcat("emulator-5554", _ => { }, CancellationToken.None));
        Assert.Contains("platform-tools", ex.Message);
    }
}

public class SdkToolsTests
{
    const string Sdk = @"C:\sdk";

    static SdkTools Build(bool adb = true, bool emulator = true, string? androidHome = Sdk,
        Func<string?>? over = null)
    {
        var probe = new FakeFileProbe();
        if (adb) probe.WithFile(Path.Combine(Sdk, "platform-tools", "adb.exe"));
        if (emulator) probe.WithFile(Path.Combine(Sdk, "emulator", "emulator.exe"));
        probe.WithFile(Path.Combine(@"D:\other", "platform-tools", "adb.exe"));

        var editor = new FakeEnvironmentEditor().WithPath("");
        if (androidHome is not null) editor.WithVariable(EnvironmentService.AndroidHomeVar, androidHome);

        return new SdkTools(new EnvironmentService(editor, probe), probe, over);
    }

    [Fact]
    public void Finds_the_tools_under_android_home()
    {
        var tools = Build();

        Assert.Equal(Path.Combine(Sdk, "platform-tools", "adb.exe"), tools.AdbPath);
        Assert.Equal(Path.Combine(Sdk, "emulator", "emulator.exe"), tools.EmulatorPath);
        Assert.True(tools.HasAdb);
        Assert.True(tools.HasEmulator);
    }

    [Fact]
    public void An_explicit_sdk_override_wins_over_android_home()
    {
        var tools = Build(over: () => @"D:\other");

        Assert.Equal(Path.Combine(@"D:\other", "platform-tools", "adb.exe"), tools.AdbPath);
    }

    [Fact]
    public void Without_android_home_there_is_nowhere_to_look()
    {
        var tools = Build(androidHome: null);

        Assert.Null(tools.AdbPath);
        Assert.False(tools.HasAdb);

        var ex = Assert.Throws<SdkToolMissingException>(() => tools.RequireAdb());
        Assert.Contains("ANDROID_HOME isn't set", ex.Message);
    }

    [Fact]
    public void A_missing_tool_names_the_package_that_provides_it()
    {
        var ex = Assert.Throws<SdkToolMissingException>(() => Build(adb: false).RequireAdb());

        Assert.Equal("adb", ex.Tool);
        Assert.Contains("platform-tools", ex.Message);
        Assert.Contains("SDK page", ex.Message);
    }

    [Fact]
    public void A_missing_emulator_is_reported_separately_from_a_missing_adb()
    {
        var tools = Build(emulator: false);

        Assert.True(tools.HasAdb);
        Assert.False(tools.HasEmulator);
        Assert.Throws<SdkToolMissingException>(() => tools.RequireEmulator());
    }
}
