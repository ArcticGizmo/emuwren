using Emuwren.Core.Env;

namespace Emuwren.Tests.Env;

public class PathEntriesTests
{
    const string Entry = @"%ANDROID_HOME%\platform-tools";
    const string Expanded = @"C:\Users\jo\AppData\Local\Android\Sdk\platform-tools";

    [Fact]
    public void Contains_finds_the_unexpanded_entry()
        => Assert.True(PathEntries.Contains($@"C:\a;{Entry};C:\b", Entry));

    [Fact]
    public void Contains_finds_the_expanded_spelling_too()
    {
        // This is the case on a real machine: PATH holds the fully-expanded platform-tools path, so
        // without this Emuwren would cheerfully add a second, redundant entry.
        Assert.True(PathEntries.Contains($@"C:\a;{Expanded}", Entry, Expanded));
    }

    [Theory]
    [InlineData(@"C:\a;%ANDROID_HOME%\platform-tools\")]      // trailing slash
    [InlineData(@"C:\a; %ANDROID_HOME%\platform-tools ")]     // surrounding spaces
    [InlineData(@"C:\a;""%ANDROID_HOME%\platform-tools""")]   // quoted
    [InlineData(@"C:\a;%android_home%\PLATFORM-TOOLS")]       // different case
    public void Contains_ignores_the_cosmetic_differences(string path)
        => Assert.True(PathEntries.Contains(path, Entry));

    [Fact]
    public void Contains_says_no_for_a_merely_similar_entry()
        => Assert.False(PathEntries.Contains(@"C:\a;%ANDROID_HOME%\platform-tools-old", Entry));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Contains_of_an_empty_path_is_false(string? path)
        => Assert.False(PathEntries.Contains(path, Entry));

    [Fact]
    public void Add_appends_and_keeps_everything_else_byte_for_byte()
    {
        // Preserving the rest verbatim is the point: real PATHs have duplicates and odd spacing, and
        // tidying somebody's PATH up uninvited is how you break their machine.
        const string before = @"C:\a;;C:\b ;C:\a";

        Assert.Equal(before + ";" + Entry, PathEntries.Add(before, Entry));
    }

    [Fact]
    public void Add_is_a_no_op_when_already_present_in_either_spelling()
    {
        Assert.Equal($@"C:\a;{Entry}", PathEntries.Add($@"C:\a;{Entry}", Entry));
        Assert.Equal($@"C:\a;{Expanded}", PathEntries.Add($@"C:\a;{Expanded}", Entry, Expanded));
    }

    [Fact]
    public void Add_does_not_double_an_existing_trailing_separator()
        => Assert.Equal($@"C:\a;{Entry}", PathEntries.Add(@"C:\a;", Entry));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Add_to_an_empty_path_yields_just_the_entry(string? path)
        => Assert.Equal(Entry, PathEntries.Add(path, Entry));

    [Fact]
    public void Remove_takes_out_every_spelling_at_once()
    {
        var result = PathEntries.Remove($@"C:\a;{Entry};C:\b;{Expanded}", Entry, Expanded);

        Assert.Equal(@"C:\a;C:\b", result);
    }

    [Fact]
    public void Remove_leaves_an_absent_entry_alone()
        => Assert.Equal(@"C:\a;C:\b", PathEntries.Remove(@"C:\a;C:\b", Entry));

    [Fact]
    public void Other_variable_entries_survive_a_round_trip_unexpanded()
    {
        // The whole reason the editor works on raw values. If %JAVA_HOME% came back expanded and were
        // written like that, this user's Java would break the next time they moved their JDK.
        const string before = @"%JAVA_HOME%\bin;C:\a;%USERPROFILE%\.local\bin";

        var added = PathEntries.Add(before, Entry);
        var restored = PathEntries.Remove(added, Entry);

        Assert.Contains(@"%JAVA_HOME%\bin", added);
        Assert.Contains(@"%USERPROFILE%\.local\bin", added);
        Assert.Equal(before, restored);
    }

    [Fact]
    public void Split_returns_entries_verbatim()
        => Assert.Equal([@"C:\a", @" C:\b "], PathEntries.Split(@"C:\a; C:\b ;"));
}
