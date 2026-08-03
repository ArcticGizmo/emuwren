using System.Text.RegularExpressions;

namespace Emuwren.Core.Emulator;

/// <summary>Android log priorities, in ascending severity — the order the level filter uses.</summary>
public enum LogLevel
{
    Verbose,
    Debug,
    Info,
    Warn,
    Error,
    Fatal,
    /// <summary>A line that didn't match the expected format (a banner, a continuation, a stack frame).</summary>
    Unknown,
}

/// <summary>
/// One parsed <c>adb logcat -v time</c> line:
/// <code>
/// 07-27 21:04:11.123 I/ActivityManager( 1234): Start proc com.example
/// </code>
/// A line that doesn't match keeps its full text with <see cref="LogLevel.Unknown"/> — stack traces and
/// banners arrive that way, and dropping them would lose the most useful part of a crash.
/// </summary>
/// <param name="Timestamp">The <c>MM-DD hh:mm:ss.mmm</c> prefix, verbatim (the year isn't in the output).</param>
/// <param name="Level">The priority letter, mapped.</param>
/// <param name="Tag">The log tag.</param>
/// <param name="Pid">The process id, when present.</param>
/// <param name="Message">Everything after the colon.</param>
/// <param name="Raw">The original line, so a copy-out is faithful.</param>
public sealed record LogcatLine(
    string Timestamp,
    LogLevel Level,
    string Tag,
    string? Pid,
    string Message,
    string Raw)
{
    static readonly Regex TimeFormat = new(
        @"^(?<time>\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3})\s+(?<level>[VDIWEFA])/(?<tag>[^(]*)\(\s*(?<pid>\d+)\s*\):\s?(?<message>.*)$",
        RegexOptions.Compiled);

    /// <summary>Parse one line; never fails.</summary>
    public static LogcatLine Parse(string line)
    {
        if (TimeFormat.Match(line) is { Success: true } m)
        {
            return new LogcatLine(
                m.Groups["time"].Value,
                LevelOf(m.Groups["level"].Value[0]),
                m.Groups["tag"].Value.Trim(),
                m.Groups["pid"].Value,
                m.Groups["message"].Value,
                line);
        }

        return new LogcatLine("", LogLevel.Unknown, "", null, line, line);
    }

    /// <summary>
    /// Does this line pass the Debug tab's filters? <paramref name="minimum"/> is a severity floor;
    /// <paramref name="search"/> is matched against the tag and the message.
    /// </summary>
    /// <remarks>
    /// An unparsed line is never filtered out by level. Those are usually the continuation lines of a
    /// stack trace, and hiding them because they have no priority letter would leave the user staring at
    /// an exception's first line with the cause missing.
    /// </remarks>
    public bool Matches(LogLevel minimum, string? search)
    {
        if (Level != LogLevel.Unknown && Level < minimum) return false;

        if (search is not { Length: > 0 }) return true;
        return Tag.Contains(search, StringComparison.OrdinalIgnoreCase)
            || Message.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The timestamp in ISO-8601 calendar order — <c>YYYY-MM-DD HH:mm:ss.fff</c>. logcat's <c>-v time</c>
    /// prints <c>MM-DD HH:mm:ss.mmm</c>: already big-endian, but with no year, so <paramref name="year"/>
    /// (the app passes the current local year) is prepended. Empty when the line carried no timestamp.
    /// </summary>
    public string ToIso(int year) => Timestamp.Length > 0 ? $"{year:D4}-{Timestamp}" : "";

    /// <summary>The single letter Android uses, for the compact display.</summary>
    public string LevelLetter => Level switch
    {
        LogLevel.Verbose => "V",
        LogLevel.Debug => "D",
        LogLevel.Info => "I",
        LogLevel.Warn => "W",
        LogLevel.Error => "E",
        LogLevel.Fatal => "F",
        _ => " ",
    };

    static LogLevel LevelOf(char letter) => letter switch
    {
        'V' => LogLevel.Verbose,
        'D' => LogLevel.Debug,
        'I' => LogLevel.Info,
        'W' => LogLevel.Warn,
        'E' => LogLevel.Error,
        // logcat writes 'F' for fatal and 'A' for assert; both are the top of the scale.
        'F' or 'A' => LogLevel.Fatal,
        _ => LogLevel.Unknown,
    };
}
