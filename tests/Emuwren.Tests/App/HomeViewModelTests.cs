using Emuwren.App;
using Emuwren.App.ViewModels;
using Emuwren.Core.Processes;
using Emuwren.Core.Setup;

namespace Emuwren.Tests.App;

/// <summary>
/// The Home page's guided flow, against fakes and a temp store — nothing shells out, and nothing touches the
/// real environment, registry, or SDK. The setup steps come from <see cref="SetupService"/>, so this only
/// checks the wiring: the steps surface, and the two install actions issue the commands they should.
/// </summary>
public class HomeViewModelTests
{
    const string ToolsDir = @"C:\tools";
    const string Exe = @"C:\tools\android.exe";

    static (HomeViewModel Vm, AppServices Services, TempStore Store) Build(
        bool cliPresent = true, string? androidHome = null, bool essentialsInstalled = false)
    {
        var store = new TempStore();
        var probe = new FakeFileProbe();
        if (cliPresent) probe.WithFile(Exe);
        if (essentialsInstalled && androidHome is { Length: > 0 })
            probe.WithFile(Path.Combine(androidHome, "platform-tools", "adb.exe"),
                           Path.Combine(androidHome, "emulator", "emulator.exe"));

        var editor = new FakeEnvironmentEditor().WithPath(ToolsDir);
        if (androidHome is { Length: > 0 }) editor.WithVariable("ANDROID_HOME", androidHome);

        var services = new AppServices(
            store.Root,
            new RecordingProcessRunner(),   // every call returns the empty default
            editor,
            probe,
            avdRoot: Path.Combine(store.Root, "avd"),
            processes: new FakeProcessInspector());

        return (new HomeViewModel(services, new Navigator()), services, store);
    }

    static async Task Settle(HomeViewModel vm)
    {
        for (var i = 0; i < 400 && (vm.IsRefreshing || vm.Steps.Count == 0); i++) await Task.Delay(10);
        Assert.False(vm.IsRefreshing, "the page never finished refreshing");
    }

    static SetupStepViewModel Step(HomeViewModel vm, string id) => vm.Steps.Single(s => s.Id == id);

    [Fact]
    public async Task The_flow_surfaces_its_steps()
    {
        var (vm, _, store) = Build();
        using (store)
        {
            await Settle(vm);
            Assert.NotEmpty(vm.Steps);
            Assert.Contains(vm.Steps, s => s.Id == SetupPlanBuilder.CliStepId);
            Assert.Contains(vm.Steps, s => s.Id == SetupPlanBuilder.PlatformToolsStepId);
        }
    }

    [Fact]
    public async Task With_the_cli_present_but_no_packages_the_package_step_offers_the_install()
    {
        var (vm, _, store) = Build(cliPresent: true, androidHome: null, essentialsInstalled: false);
        using (store)
        {
            await Settle(vm);

            var step = Step(vm, SetupPlanBuilder.PlatformToolsStepId);
            Assert.True(step.HasAction);
            Assert.Equal("Install platform-tools + emulator", step.ActionLabel);
        }
    }

    [Fact]
    public async Task Acting_on_the_package_step_installs_platform_tools_and_the_emulator()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            await Settle(vm);
            var step = Step(vm, SetupPlanBuilder.PlatformToolsStepId);

            await vm.ActCommand.ExecuteAsync(step);
            // Installing raises StateChanged, which kicks a background refresh that keeps appending to the
            // runner's call log — let it finish before snapshotting, or the assertion races the writer.
            await Settle(vm);

            var calls = ((RecordingProcessRunner)services.Runner).Calls.ToArray();
            Assert.Contains(calls, c => c.ArgLine.Contains("sdk install platform-tools"));
            Assert.Contains(calls, c => c.ArgLine.Contains("sdk install emulator"));
        }
    }

    [Fact]
    public async Task The_install_points_the_cli_at_the_same_android_home_home_probes()
    {
        // The regression: the CLI inherited Emuwren's launch-time environment while Home read the registry,
        // so after ANDROID_HOME moved, packages went to one folder and Home looked in another — "success",
        // and the step never ticked.
        var (vm, services, store) = Build(androidHome: @"C:\fresh\sdk");
        using (store)
        {
            await Settle(vm);
            await vm.ActCommand.ExecuteAsync(Step(vm, SetupPlanBuilder.PlatformToolsStepId));
            await Settle(vm);

            var installs = ((RecordingProcessRunner)services.Runner).Calls
                .Where(c => c.ArgLine.Contains("sdk install")).ToArray();
            Assert.NotEmpty(installs);
            Assert.All(installs, c => Assert.Equal(@"C:\fresh\sdk", c.Env("ANDROID_HOME")));
        }
    }

    [Fact]
    public async Task Run_doctor_opens_a_report_naming_the_folder_the_install_steps_probe()
    {
        var (vm, _, store) = Build(androidHome: @"C:\fresh\sdk");
        using (store)
        {
            await Settle(vm);

            DoctorViewModel? opened = null;
            vm.DoctorRequested += doctor => opened = doctor;
            vm.OpenDoctorCommand.Execute(null);

            Assert.NotNull(opened);
            for (var i = 0; i < 400 && opened!.IsRunning; i++) await Task.Delay(10);
            Assert.False(opened!.IsRunning, "the doctor never finished");

            Assert.Contains(@"Probed:          C:\fresh\sdk (from ANDROID_HOME)", opened.Report);
            Assert.Contains("[ ok ] Android CLI", opened.Report);
        }
    }

    [Fact]
    public async Task The_system_image_step_is_offered_when_none_is_installed()
    {
        var (vm, _, store) = Build();
        using (store)
        {
            await Settle(vm);

            var step = Step(vm, SetupPlanBuilder.SystemImageStepId);
            Assert.Equal("Choose a system image…", step.ActionLabel);
        }
    }
}
