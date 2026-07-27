using Emuwren.App;
using Emuwren.App.ViewModels;
using Emuwren.Core.Settings;

namespace Emuwren.Tests.App;

/// <summary>
/// The Settings page against a temp store. Uses a recording runner and a fake environment editor, so
/// nothing shells out and the developer's real environment is never touched.
/// </summary>
public class SettingsViewModelTests
{
    static (SettingsViewModel Vm, AppServices Services, TempStore Store) Build()
    {
        var store = new TempStore();
        var services = new AppServices(
            store.Root,
            new RecordingProcessRunner(),
            new FakeEnvironmentEditor().WithPath(""),
            new FakeFileProbe(),
            avdRoot: Path.Combine(store.Root, "avd"));

        return (new SettingsViewModel(services), services, store);
    }

    [Fact]
    public void Loads_the_defaults()
    {
        var (vm, _, store) = Build();
        using (store)
        {
            Assert.True(vm.ShowChangelogOnUpdate);
            Assert.Equal(SdkChannel.Stable, vm.Channel);
            Assert.Equal("", vm.SdkPathOverride);
            Assert.Equal(EmuwrenSettings.DefaultLogcatBufferLines.ToString(), vm.LogcatBufferText);
        }
    }

    [Fact]
    public void The_changelog_toggle_persists_immediately()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.ShowChangelogOnUpdate = false;

            Assert.False(services.Settings.Get().ShowChangelogOnUpdate);
        }
    }

    [Fact]
    public void The_channel_persists_immediately_and_explains_itself()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.Channel = SdkChannel.Canary;

            Assert.Equal(SdkChannel.Canary, services.Settings.Get().Channel);
            Assert.Contains("canary", vm.ChannelHelp);
            // The SDK page caches its catalogue, so the user needs telling that a refresh is required.
            Assert.Contains("Refresh the SDK page", vm.Message);
        }
    }

    [Fact]
    public void Loading_the_page_does_not_look_like_a_user_edit()
    {
        // A load must not fire the persist-and-announce path, or opening Settings would post a message
        // claiming something was saved.
        var (vm, _, store) = Build();
        using (store)
        {
            Assert.Equal("", vm.Message);
        }
    }

    [Fact]
    public void Saving_a_valid_buffer_size_persists_it()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.LogcatBufferText = "1200";
            vm.SaveCommand.Execute(null);

            Assert.Equal(1200, services.Settings.Get().LogcatBufferLines);
            Assert.False(vm.MessageIsError);
        }
    }

    [Fact]
    public void A_buffer_size_that_isnt_a_number_is_refused_plainly()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.LogcatBufferText = "loads";
            vm.SaveCommand.Execute(null);

            Assert.True(vm.MessageIsError);
            Assert.Contains("isn't a number", vm.Message);
            Assert.Equal(EmuwrenSettings.DefaultLogcatBufferLines, services.Settings.Get().LogcatBufferLines);
        }
    }

    [Fact]
    public void An_out_of_range_buffer_size_reports_the_stores_own_reason()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.LogcatBufferText = "5";
            vm.SaveCommand.Execute(null);

            Assert.True(vm.MessageIsError);
            Assert.Contains("logcat buffer", vm.Message);
            Assert.Equal(EmuwrenSettings.DefaultLogcatBufferLines, services.Settings.Get().LogcatBufferLines);
        }
    }

    [Fact]
    public void An_sdk_override_that_exists_is_saved()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.SdkPathOverride = store.Root;
            vm.SaveCommand.Execute(null);

            Assert.Equal(store.Root, services.Settings.Get().SdkPathOverride);
            Assert.Contains("--sdk=", vm.Message);
        }
    }

    [Fact]
    public void An_sdk_override_that_doesnt_exist_is_refused()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.SdkPathOverride = Path.Combine(store.Root, "nope");
            vm.SaveCommand.Execute(null);

            Assert.True(vm.MessageIsError);
            Assert.Null(services.Settings.Get().SdkPathOverride);
        }
    }

    [Fact]
    public void An_empty_override_is_stored_as_null_so_android_home_decides()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.SdkPathOverride = store.Root;
            vm.SaveCommand.Execute(null);

            vm.ClearSdkOverrideCommand.Execute(null);

            Assert.Null(services.Settings.Get().SdkPathOverride);
            Assert.Contains("ANDROID_HOME", vm.Message);
        }
    }

    [Fact]
    public void Whitespace_only_override_counts_as_empty()
    {
        var (vm, services, store) = Build();
        using (store)
        {
            vm.SdkPathOverride = "   ";
            vm.SaveCommand.Execute(null);

            Assert.Null(services.Settings.Get().SdkPathOverride);
            Assert.False(vm.MessageIsError);
        }
    }
}
