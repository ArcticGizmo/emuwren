namespace Emuwren.Core.Env;

/// <summary>How one row of a <see cref="PathDiff"/> relates the two sides.</summary>
public enum PathDiffKind
{
    /// <summary>The entry is in both, at the same place.</summary>
    Unchanged,

    /// <summary>The entry is only in the "after" PATH — what this change adds.</summary>
    Added,

    /// <summary>The entry is only in the "before" PATH — what this change removes.</summary>
    Removed,
}

/// <summary>
/// One aligned row of a side-by-side PATH diff: the entry on the "before" side, the entry on the "after"
/// side, and how they relate. For an <see cref="PathDiffKind.Added"/> row <see cref="Before"/> is null; for a
/// <see cref="PathDiffKind.Removed"/> row <see cref="After"/> is null.
/// </summary>
public sealed record PathDiffRow(string? Before, string? After, PathDiffKind Kind)
{
    public bool HasBefore => Before is { Length: > 0 };
    public bool HasAfter => After is { Length: > 0 };
    public bool IsAdded => Kind == PathDiffKind.Added;
    public bool IsRemoved => Kind == PathDiffKind.Removed;
}

/// <summary>
/// A line-by-line, side-by-side diff of two <c>PATH</c> strings — each <c>;</c>-separated entry becoming a
/// row, aligned so an unchanged entry sits opposite itself and the one entry being added (or removed) stands
/// alone on its side. Used by the confirm-PATH-change dialog so a user can see exactly the single line that
/// moves rather than eyeballing two long semicolon strings.
/// </summary>
/// <remarks>
/// A real user <c>PATH</c> can repeat an entry (this machine lists <c>.dotnet\tools</c> three times), so the
/// alignment is a proper longest-common-subsequence diff rather than a set difference — the latter would
/// mishandle duplicates. Entries are compared case-insensitively, as Windows treats paths and as the add /
/// remove logic (<see cref="PathEntries"/>) already does.
/// </remarks>
public static class PathDiff
{
    public static IReadOnlyList<PathDiffRow> Between(string? before, string? after)
    {
        var b = Split(before);
        var a = Split(after);
        int n = b.Count, m = a.Count;

        // Longest-common-subsequence lengths, filled from the bottom-right so the walk below is forward.
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = Same(b[i], a[j])
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var rows = new List<PathDiffRow>(Math.Max(n, m));
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (Same(b[x], a[y]))
            {
                rows.Add(new PathDiffRow(b[x], a[y], PathDiffKind.Unchanged));
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1])
            {
                rows.Add(new PathDiffRow(b[x], null, PathDiffKind.Removed));
                x++;
            }
            else
            {
                rows.Add(new PathDiffRow(null, a[y], PathDiffKind.Added));
                y++;
            }
        }

        while (x < n) rows.Add(new PathDiffRow(b[x++], null, PathDiffKind.Removed));
        while (y < m) rows.Add(new PathDiffRow(null, a[y++], PathDiffKind.Added));

        return rows;
    }

    static bool Same(string left, string right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    static IReadOnlyList<string> Split(string? value)
        => (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
