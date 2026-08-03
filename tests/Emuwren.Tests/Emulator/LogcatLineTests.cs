using Emuwren.Core.Emulator;

namespace Emuwren.Tests.Emulator;

public class LogcatLineTests
{
    const string Real = "07-27 21:04:11.123 I/ActivityManager( 1234): Start proc com.example";

    [Fact]
    public void Parses_a_real_time_formatted_line()
    {
        var line = LogcatLine.Parse(Real);

        Assert.Equal("07-27 21:04:11.123", line.Timestamp);
        Assert.Equal(LogLevel.Info, line.Level);
        Assert.Equal("ActivityManager", line.Tag);
        Assert.Equal("1234", line.Pid);
        Assert.Equal("Start proc com.example", line.Message);
        Assert.Equal(Real, line.Raw);
    }

    [Theory]
    [InlineData('V', LogLevel.Verbose)]
    [InlineData('D', LogLevel.Debug)]
    [InlineData('I', LogLevel.Info)]
    [InlineData('W', LogLevel.Warn)]
    [InlineData('E', LogLevel.Error)]
    [InlineData('F', LogLevel.Fatal)]
    public void Maps_every_priority_letter(char letter, LogLevel expected)
    {
        var line = LogcatLine.Parse($"07-27 21:04:11.123 {letter}/Tag( 1): message");

        Assert.Equal(expected, line.Level);
    }

    [Fact]
    public void An_assert_line_is_treated_as_fatal()
    {
        // logcat writes 'A' for assert and 'F' for fatal; both are the top of the scale.
        Assert.Equal(LogLevel.Fatal, LogcatLine.Parse("07-27 21:04:11.123 A/Tag( 1): boom").Level);
    }

    [Fact]
    public void A_tag_containing_spaces_or_dots_parses()
    {
        var line = LogcatLine.Parse("07-27 21:04:11.123 W/com.example.Thing( 42): careful");

        Assert.Equal("com.example.Thing", line.Tag);
        Assert.Equal("careful", line.Message);
    }

    [Fact]
    public void An_empty_message_parses()
        => Assert.Equal("", LogcatLine.Parse("07-27 21:04:11.123 I/Tag( 1): ").Message);

    [Fact]
    public void An_unrecognised_line_keeps_its_whole_text()
    {
        // Stack frames and banners arrive like this, and they're the most useful part of a crash.
        var line = LogcatLine.Parse("        at com.example.Thing.run(Thing.java:42)");

        Assert.Equal(LogLevel.Unknown, line.Level);
        Assert.Equal("        at com.example.Thing.run(Thing.java:42)", line.Message);
        Assert.Equal("", line.Timestamp);
    }

    [Fact]
    public void The_banner_logcat_prints_first_is_kept_as_unknown()
    {
        var line = LogcatLine.Parse("--------- beginning of main");

        Assert.Equal(LogLevel.Unknown, line.Level);
        Assert.Contains("beginning of main", line.Message);
    }

    // --- Filtering ---

    [Fact]
    public void The_level_filter_is_a_severity_floor()
    {
        var info = LogcatLine.Parse(Real);

        Assert.True(info.Matches(LogLevel.Verbose, null));
        Assert.True(info.Matches(LogLevel.Info, null));
        Assert.False(info.Matches(LogLevel.Warn, null));
        Assert.False(info.Matches(LogLevel.Error, null));
    }

    [Fact]
    public void An_unparsed_line_is_never_hidden_by_the_level_filter()
    {
        // Otherwise raising the filter to Error would show an exception's first line and hide every
        // "at …" frame below it — exactly the part you need.
        var frame = LogcatLine.Parse("        at com.example.Thing.run(Thing.java:42)");

        Assert.True(frame.Matches(LogLevel.Fatal, null));
    }

    [Fact]
    public void The_search_matches_the_tag_and_the_message()
    {
        var line = LogcatLine.Parse(Real);

        Assert.True(line.Matches(LogLevel.Verbose, "ActivityManager"));
        Assert.True(line.Matches(LogLevel.Verbose, "com.example"));
        Assert.False(line.Matches(LogLevel.Verbose, "SomethingElse"));
    }

    [Fact]
    public void The_search_is_case_insensitive()
        => Assert.True(LogcatLine.Parse(Real).Matches(LogLevel.Verbose, "activitymanager"));

    [Fact]
    public void Both_filters_have_to_pass()
    {
        var line = LogcatLine.Parse(Real);

        Assert.False(line.Matches(LogLevel.Error, "ActivityManager"));
        Assert.False(line.Matches(LogLevel.Info, "nope"));
        Assert.True(line.Matches(LogLevel.Info, "ActivityManager"));
    }

    [Fact]
    public void The_level_letter_is_shown_for_display()
    {
        Assert.Equal("I", LogcatLine.Parse(Real).LevelLetter);
        Assert.Equal(" ", LogcatLine.Parse("garbage").LevelLetter);
    }

    [Fact]
    public void The_timestamp_renders_in_iso_order_with_the_supplied_year()
    {
        // logcat omits the year, so the caller supplies it; the rest is already big-endian.
        Assert.Equal("2026-07-27 21:04:11.123", LogcatLine.Parse(Real).ToIso(2026));
    }

    [Fact]
    public void An_unparsed_line_has_no_iso_timestamp()
        => Assert.Equal("", LogcatLine.Parse("        at com.example.Thing.run(Thing.java:42)").ToIso(2026));
}
