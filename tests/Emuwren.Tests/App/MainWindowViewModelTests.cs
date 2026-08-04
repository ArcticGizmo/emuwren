using Emuwren.App;
using Emuwren.App.ViewModels;

namespace Emuwren.Tests.App;

/// <summary>
/// The nav gate: the SDK manager appears only once platform-tools and the emulator are installed. The
/// "Manage" heading is always present now — it also holds the Projects page, which isn't gated. Driven
/// entirely off a fake file probe, so nothing reads the real SDK.
/// </summary>
public class MainWindowViewModelTests
{
    const string Sdk = @"C:\sdk";

    static (MainWindowViewModel Vm, AppServices Services, FakeFileProbe Probe, TempStore Store) Build(
        bool essentialsInstalled)
    {
        var store = new TempStore();
        var probe = new FakeFileProbe();
        if (essentialsInstalled)
            probe.WithFile(Path.Combine(Sdk, "platform-tools", "adb.exe"),
                           Path.Combine(Sdk, "emulator", "emulator.exe"));

        var services = new AppServices(
            store.Root,
            new RecordingProcessRunner(),
            new FakeEnvironmentEditor().WithPath("").WithVariable("ANDROID_HOME", Sdk),
            probe,
            avdRoot: Path.Combine(store.Root, "avd"),
            processes: new FakeProcessInspector());

        return (new MainWindowViewModel(services), services, probe, store);
    }

    static bool HasSdkNav(MainWindowViewModel vm)
        => vm.NavItems.OfType<SdkViewModel>().Any();

    static bool HasManageHeader(MainWindowViewModel vm)
        => vm.NavItems.OfType<NavHeaderViewModel>().Any(h => h.Label == "Manage");

    static bool HasProjectsNav(MainWindowViewModel vm)
        => vm.NavItems.OfType<ProjectsViewModel>().Any();

    [Fact]
    public void The_sdk_manager_is_hidden_until_the_essentials_are_installed()
    {
        var (vm, _, _, store) = Build(essentialsInstalled: false);
        using (store)
        {
            Assert.False(HasSdkNav(vm));
            // The everyday pages are still there.
            Assert.Contains(vm.NavItems.OfType<EmulatorsViewModel>(), _ => true);
        }
    }

    [Fact]
    public void Projects_and_its_manage_heading_are_present_even_before_the_essentials()
    {
        var (vm, _, _, store) = Build(essentialsInstalled: false);
        using (store)
        {
            // Projects doesn't need the SDK to author or open, so it lives under a "Manage" heading that's
            // always there — the SDK manager just joins it later.
            Assert.True(HasManageHeader(vm));
            Assert.True(HasProjectsNav(vm));
        }
    }

    [Fact]
    public void The_sdk_manager_shows_once_the_essentials_are_installed()
    {
        var (vm, _, _, store) = Build(essentialsInstalled: true);
        using (store)
        {
            Assert.True(HasSdkNav(vm));
            Assert.True(HasManageHeader(vm));
        }
    }

    [Fact]
    public void Installing_the_essentials_unlocks_the_sdk_manager_without_a_restart()
    {
        var (vm, services, probe, store) = Build(essentialsInstalled: false);
        using (store)
        {
            Assert.False(HasSdkNav(vm));

            // Model the install landing, then the state-changed signal the install path raises.
            probe.WithFile(Path.Combine(Sdk, "platform-tools", "adb.exe"),
                           Path.Combine(Sdk, "emulator", "emulator.exe"));
            services.NotifyStateChanged();

            Assert.True(HasSdkNav(vm));
        }
    }
}
