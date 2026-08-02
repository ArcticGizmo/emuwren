using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class ConfigKeySearchTests
{
    [Theory]
    // The camelCase example from the brief: humps become word breaks.
    [InlineData("softwareKeyName", "software key name", true)]
    [InlineData("softwareKeyName", "software name", true)]
    [InlineData("softwareKeyName", "key", true)]
    // Dotted keys split on the dots.
    [InlineData("hw.gpu.mode", "gpu", true)]
    [InlineData("hw.gpu.mode", "gpu mode", true)]
    [InlineData("hw.lcd.density", "lcd density", true)]
    // Every query word must appear.
    [InlineData("hw.gpu.mode", "gpu ram", false)]
    [InlineData("hw.gpu.mode", "sensor", false)]
    public void Matches_names(string name, string query, bool expected)
        => Assert.Equal(expected, ConfigKeySearch.Matches(name, null, query));

    [Fact]
    public void A_blank_query_matches_everything()
    {
        Assert.True(ConfigKeySearch.Matches("hw.gpu.mode", null, ""));
        Assert.True(ConfigKeySearch.Matches("hw.gpu.mode", null, "   "));
    }

    [Fact]
    public void The_description_is_searched_too()
        => Assert.True(ConfigKeySearch.Matches("hw.gpu.mode", "GPU emulation mode", "emulation"));

    [Fact]
    public void A_run_of_capitals_splits_before_the_trailing_lower_case()
        => Assert.True(ConfigKeySearch.Matches("HTTPServerPort", null, "server port"));
}
