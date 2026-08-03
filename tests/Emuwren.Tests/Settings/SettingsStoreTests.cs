using Emuwren.Core.Settings;

namespace Emuwren.Tests.Settings;

public class SettingsStoreTests
{
    [Fact]
    public void Get_returns_defaults_when_nothing_saved()
    {
        using var store = new TempStore();
        var settings = new FileSettingsStore(store.Paths).Get();

        Assert.True(settings.ShowChangelogOnUpdate);
        Assert.Null(settings.LastSeenVersion);
        Assert.Equal(SdkChannel.Stable, settings.Channel);
        Assert.Equal(EmuwrenSettings.DefaultLogcatBufferLines, settings.LogcatBufferLines);
    }

    [Fact]
    public void Save_then_get_round_trips()
    {
        using var store = new TempStore();
        var sut = new FileSettingsStore(store.Paths);

        sut.Save(new EmuwrenSettings
        {
            ShowChangelogOnUpdate = false,
            LastSeenVersion = "0.4.1",
            Channel = SdkChannel.Canary,
            LogcatBufferLines = 250,
        });

        var loaded = sut.Get();
        Assert.False(loaded.ShowChangelogOnUpdate);
        Assert.Equal("0.4.1", loaded.LastSeenVersion);
        Assert.Equal(SdkChannel.Canary, loaded.Channel);
        Assert.Equal(250, loaded.LogcatBufferLines);
    }

    [Fact]
    public void A_corrupt_settings_file_reads_as_defaults_rather_than_throwing()
    {
        using var store = new TempStore();
        File.WriteAllText(store.Paths.SettingsFile, "{ this is not json");

        var settings = new FileSettingsStore(store.Paths).Get();

        Assert.True(settings.ShowChangelogOnUpdate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(EmuwrenSettings.MinLogcatBufferLines - 1)]
    [InlineData(EmuwrenSettings.MaxLogcatBufferLines + 1)]
    public void An_out_of_range_logcat_buffer_is_rejected(int lines)
    {
        using var store = new TempStore();
        var sut = new FileSettingsStore(store.Paths);

        Assert.Throws<ArgumentException>(() => sut.Save(new EmuwrenSettings { LogcatBufferLines = lines }));
    }

    [Fact]
    public void An_sdk_path_override_that_doesnt_exist_is_rejected()
    {
        using var store = new TempStore();
        var sut = new FileSettingsStore(store.Paths);

        var ex = Assert.Throws<ArgumentException>(() => sut.Save(new EmuwrenSettings
        {
            SdkPathOverride = Path.Combine(store.Root, "nope"),
        }));
        Assert.Contains("doesn't exist", ex.Message);
    }

    [Fact]
    public void An_sdk_path_override_that_exists_is_accepted()
    {
        using var store = new TempStore();
        var sut = new FileSettingsStore(store.Paths);

        sut.Save(new EmuwrenSettings { SdkPathOverride = store.Root });

        Assert.Equal(store.Root, sut.Get().SdkPathOverride);
    }
}
