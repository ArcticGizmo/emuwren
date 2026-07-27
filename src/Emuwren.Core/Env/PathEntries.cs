namespace Emuwren.Core.Env;

/// <summary>
/// Pure string surgery on a <c>PATH</c> value: does it already contain a directory, add one, remove one.
/// Pulled out of the editor so the fiddly comparison rules are testable without touching a registry.
///
/// Two rules matter, and both come from what real machines look like:
///
/// <list type="bullet">
/// <item><b>An entry can be present in more than one spelling.</b> The same directory may appear
/// unexpanded (<c>%ANDROID_HOME%\platform-tools</c>) or already expanded
/// (<c>C:\Users\you\AppData\Local\Android\Sdk\platform-tools</c>) — this machine has the expanded form.
/// Both must count as "already there", or Emuwren would helpfully add a duplicate.</item>
/// <item><b>Everything not being changed is preserved verbatim.</b> Real user PATHs contain duplicates,
/// trailing separators, and quoted entries. None of that is tidied up: an edit adds or removes exactly one
/// entry and leaves the rest of the string alone, because "helpfully" rewriting somebody's PATH is how you
/// break their machine.</item>
/// </list>
/// </summary>
public static class PathEntries
{
    /// <summary>
    /// Does <paramref name="path"/> already contain <paramref name="entry"/>? Comparison is
    /// case-insensitive and ignores trailing separators and surrounding quotes.
    /// <paramref name="alsoAcceptable"/> lists other spellings of the same directory (typically the
    /// expanded form of an unexpanded entry, or vice versa).
    /// </summary>
    public static bool Contains(string? path, string entry, params string[] alsoAcceptable)
    {
        var wanted = new[] { entry }.Concat(alsoAcceptable)
            .Select(Canonical)
            .Where(e => e.Length > 0)
            .ToArray();
        if (wanted.Length == 0) return false;

        return Split(path).Any(existing => wanted.Contains(Canonical(existing), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <paramref name="path"/> with <paramref name="entry"/> appended, or unchanged if it's already
    /// present in any of the accepted spellings. A separator is inserted only when needed, so an existing
    /// trailing <c>;</c> isn't doubled.
    /// </summary>
    public static string Add(string? path, string entry, params string[] alsoAcceptable)
    {
        if (Contains(path, entry, alsoAcceptable)) return path ?? "";
        if (string.IsNullOrEmpty(path)) return entry;

        return path.EndsWith(Separator) ? path + entry : path + Separator + entry;
    }

    /// <summary>
    /// <paramref name="path"/> with every occurrence of <paramref name="entry"/> (in any accepted
    /// spelling) removed. Other entries keep their original text and order.
    /// </summary>
    public static string Remove(string? path, string entry, params string[] alsoAcceptable)
    {
        var unwanted = new[] { entry }.Concat(alsoAcceptable)
            .Select(Canonical)
            .Where(e => e.Length > 0)
            .ToArray();

        var kept = Split(path)
            .Where(existing => !unwanted.Contains(Canonical(existing), StringComparer.OrdinalIgnoreCase));

        return string.Join(Separator, kept);
    }

    /// <summary>The entries of a <c>PATH</c> value, verbatim (blanks dropped, nothing else touched).</summary>
    public static IReadOnlyList<string> Split(string? path)
        => (path ?? "").Split(Separator, StringSplitOptions.RemoveEmptyEntries).ToArray();

    const char Separator = ';';

    /// <summary>The comparison form of an entry: trimmed, unquoted, and without a trailing slash.</summary>
    static string Canonical(string entry)
        => entry.Trim().Trim('"').TrimEnd('\\', '/');
}
