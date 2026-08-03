using Emuwren.Core.Env;

namespace Emuwren.Tests.Env;

public class PathDiffTests
{
    [Fact]
    public void Appending_one_entry_is_a_single_added_row_at_the_end()
    {
        var rows = PathDiff.Between(
            @"C:\a;C:\b",
            @"C:\a;C:\b;%ANDROID_HOME%\platform-tools");

        Assert.Equal(3, rows.Count);
        Assert.All(rows.Take(2), r => Assert.Equal(PathDiffKind.Unchanged, r.Kind));

        var added = rows[^1];
        Assert.Equal(PathDiffKind.Added, added.Kind);
        Assert.Null(added.Before);
        Assert.Equal(@"%ANDROID_HOME%\platform-tools", added.After);
    }

    [Fact]
    public void Removing_an_entry_from_the_middle_is_a_single_removed_row()
    {
        var rows = PathDiff.Between(@"C:\a;C:\gone;C:\b", @"C:\a;C:\b");

        var removed = Assert.Single(rows, r => r.Kind == PathDiffKind.Removed);
        Assert.Equal(@"C:\gone", removed.Before);
        Assert.Null(removed.After);
        Assert.Equal(2, rows.Count(r => r.Kind == PathDiffKind.Unchanged));
    }

    [Fact]
    public void Unchanged_rows_carry_both_sides()
    {
        var rows = PathDiff.Between(@"C:\a", @"C:\a;C:\b");

        var kept = rows[0];
        Assert.Equal(PathDiffKind.Unchanged, kept.Kind);
        Assert.True(kept.HasBefore);
        Assert.True(kept.HasAfter);
    }

    [Fact]
    public void Duplicates_are_not_collapsed()
    {
        // A real PATH can list the same entry more than once; a set-difference diff would lose that.
        var rows = PathDiff.Between(
            @"C:\tools;C:\tools;C:\tools",
            @"C:\tools;C:\tools;C:\tools;C:\new");

        Assert.Equal(3, rows.Count(r => r.Kind == PathDiffKind.Unchanged));
        Assert.Equal(@"C:\new", Assert.Single(rows, r => r.IsAdded).After);
    }

    [Fact]
    public void Entries_are_matched_case_insensitively()
    {
        var rows = PathDiff.Between(@"C:\Windows", @"c:\windows;C:\new");

        // The existing entry aligns despite the case change, so only the new one is Added.
        Assert.Single(rows, r => r.IsAdded);
        Assert.DoesNotContain(rows, r => r.IsRemoved);
    }

    [Fact]
    public void Empty_and_trailing_separators_do_not_become_blank_rows()
    {
        var rows = PathDiff.Between(@"C:\a;;C:\b;", @"C:\a;;C:\b;;C:\c;");

        Assert.DoesNotContain(rows, r => r is { Before: "", After: "" });
        Assert.Equal(@"C:\c", Assert.Single(rows, r => r.IsAdded).After);
    }
}
