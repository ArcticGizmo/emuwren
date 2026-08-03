namespace Emuwren.Core.Emulator;

/// <summary>
/// A flat <c>key=value</c> file (an AVD's <c>config.ini</c> and its sibling <c>&lt;name&gt;.ini</c>), edited
/// <b>in place</b>: reading and writing preserves the original line order, any comments, any blank lines,
/// and every key this app doesn't understand.
/// </summary>
/// <remarks>
/// A real <c>config.ini</c> has ~45 keys, of which Emuwren exposes about eight. The other thirty-odd
/// configure the camera, the sensors, the SD card, the device hash — things the emulator needs and
/// Emuwren has no opinion about. Rewriting the file from a model would throw all of that away and quietly
/// break the AVD, so edits are surgical: change the lines asked for, leave every other byte alone.
/// </remarks>
public sealed class IniFile
{
    /// <summary>The file's lines, verbatim. Mutated in place by <see cref="Set"/>.</summary>
    readonly List<string> _lines;

    IniFile(IEnumerable<string> lines) => _lines = [.. lines];

    /// <summary>Parse from text.</summary>
    public static IniFile Parse(string text)
        => new(text.Replace("\r\n", "\n").Split('\n'));

    /// <summary>Parse from already-split lines.</summary>
    public static IniFile FromLines(IEnumerable<string> lines) => new(lines);

    /// <summary>An empty file, for building one from nothing.</summary>
    public static IniFile Empty() => new([]);

    /// <summary>The value for <paramref name="key"/>, or null if it isn't present.</summary>
    public string? Get(string key)
    {
        foreach (var line in _lines)
            if (SplitKey(line) is { } found && Same(found.Key, key))
                return found.Value;
        return null;
    }

    /// <summary>Every key present, in file order.</summary>
    public IReadOnlyList<string> Keys =>
        _lines.Select(SplitKey).Where(p => p is not null).Select(p => p!.Value.Key).ToArray();

    /// <summary>
    /// Set <paramref name="key"/>, replacing the existing line if there is one and appending otherwise.
    /// A null or empty <paramref name="value"/> removes the key.
    /// </summary>
    public void Set(string key, string? value)
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            if (SplitKey(_lines[i]) is not { } found || !Same(found.Key, key)) continue;

            if (value is null)
            {
                _lines.RemoveAt(i);
            }
            else
            {
                // Keep the key's original spelling — the emulator is case-sensitive about some of these,
                // and a caller's casing shouldn't silently rewrite the file's.
                _lines[i] = $"{found.Key}={value}";
            }
            return;
        }

        if (value is null) return;

        // Appending: drop a trailing blank line first so keys don't end up separated from the block.
        while (_lines.Count > 0 && _lines[^1].Trim().Length == 0) _lines.RemoveAt(_lines.Count - 1);
        _lines.Add($"{key}={value}");
    }

    /// <summary>
    /// Comment out <paramref name="key"/> in place: the line becomes <c>#key=value</c>, so the emulator
    /// ignores it but the value is kept for reference and easy hand-restoring. A no-op if the key isn't
    /// present as a live line (already commented, or never there).
    /// </summary>
    public void Comment(string key)
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            if (SplitKey(_lines[i]) is not { } found || !Same(found.Key, key)) continue;

            _lines[i] = "#" + _lines[i];
            return;
        }
    }

    /// <summary>
    /// Upsert <paramref name="key"/> to a live <c>key=value</c> line or a commented <c>#key=value</c> one,
    /// replacing whichever form already exists — so toggling a key between enabled and commented rewrites the
    /// same line rather than leaving a stale duplicate. Appends if the key is present in neither form.
    /// </summary>
    public void SetLine(string key, string value, bool commented)
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            if (SplitAny(_lines[i]) is not { } found || !Same(found.Key, key)) continue;

            // Keep the key's original spelling; only its value and comment state change.
            _lines[i] = commented ? $"#{found.Key}={value}" : $"{found.Key}={value}";
            return;
        }

        while (_lines.Count > 0 && _lines[^1].Trim().Length == 0) _lines.RemoveAt(_lines.Count - 1);
        _lines.Add(commented ? $"#{key}={value}" : $"{key}={value}");
    }

    /// <summary>
    /// The commented-out <c>key=value</c> lines, in file order — a line whose first non-space character is
    /// <c>#</c> or <c>;</c> and whose remainder (after the marker) parses as <c>key=value</c>. Prose comments
    /// with no '=' are skipped, so this returns only settings that were commented out, not every comment.
    /// </summary>
    public IReadOnlyList<(string Key, string Value)> CommentedEntries
    {
        get
        {
            var entries = new List<(string, string)>();
            foreach (var line in _lines)
            {
                var trimmed = line.TrimStart();
                if (trimmed.Length == 0 || trimmed[0] is not ('#' or ';')) continue;

                var body = trimmed[1..].TrimStart();
                var equals = body.IndexOf('=');
                if (equals <= 0) continue;

                entries.Add((body[..equals].Trim(), body[(equals + 1)..].Trim()));
            }
            return entries;
        }
    }

    /// <summary>The file's text, with a trailing newline.</summary>
    public string ToText()
    {
        var body = string.Join(Environment.NewLine, _lines.Where((l, i) => i < _lines.Count - 1 || l.Length > 0));
        return body.Length == 0 ? "" : body + Environment.NewLine;
    }

    /// <summary>Split a line into key and value, or null if it isn't a <c>key=value</c> line.</summary>
    static (string Key, string Value)? SplitKey(string line)
    {
        // A comment or a blank line carries no key. The emulator writes '#' comments; ';' is accepted too
        // since ini files elsewhere use it and treating one as a key would corrupt the file.
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] is '#' or ';') return null;

        var equals = line.IndexOf('=');
        if (equals <= 0) return null;

        return (line[..equals].Trim(), line[(equals + 1)..].Trim());
    }

    /// <summary>
    /// Split a line into key, value and whether it's commented — recognising both a live <c>key=value</c>
    /// and a <c>#</c>/<c>;</c>-commented one. Null for blank lines and prose comments (no <c>=</c>).
    /// </summary>
    static (string Key, string Value, bool Commented)? SplitAny(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0) return null;

        var commented = trimmed[0] is '#' or ';';
        var body = commented ? trimmed[1..].TrimStart() : trimmed;

        var equals = body.IndexOf('=');
        if (equals <= 0) return null;

        return (body[..equals].Trim(), body[(equals + 1)..].Trim(), commented);
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
